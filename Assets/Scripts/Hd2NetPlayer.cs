using Fusion;
using UnityEngine;

/// <summary>
/// The other player's body in a networked Shootout. The owner keeps their VR rig
/// and hides this copy. Everyone else sees the robot and can shoot it.
///
/// Online the server runs the bots (Hd2EnemyBot) and spawns one of these for each
/// (IsBot): the server sends the bot's pose, guns, shots and whether it stands, and every
/// headset shows it like a player.
///
/// Damage only comes from the server. A headset reports the hits its own shots make, through
/// its own body here; the server checks each against the shots and positions it saw
/// (Hd2HitCheck), then damages the real bot or tells the victim's headset.
/// </summary>
public class Hd2NetPlayer : NetworkBehaviour
{
    public GameObject bodyPrefab;
    public GameObject pistolPrefab;
    public GameObject smgPrefab;
    public GameObject shotgunPrefab;
    public GameObject laserPrefab;
    public GameObject shockPrefab;
    public GameObject rocketPrefab;
    public GameObject burstPrefab;
    public GameObject handMeshLeftPrefab;
    public GameObject handMeshRightPrefab;
    public Vector3 handMeshEulerOffsetL;
    public Vector3 handMeshEulerOffsetR;
    public Hd2Team team = Hd2Team.None;

    // Name and clan tag, set by the server from what the owning headset sends, so late
    // joiners see them too.
    [Networked] NetworkString<_32> NetName { get; set; }
    [Networked] NetworkString<_8> NetClan { get; set; }

    // This player's match numbers, as their own headset counts them (Hd2MatchStats).
    [Networked] public int NetKills { get; private set; }
    [Networked] public int NetDeaths { get; private set; }
    [Networked] public int NetStreak { get; private set; }
    [Networked] public int NetScore { get; private set; }

    /// <summary>The server's bot this body shows (Hd2Session spawns one per bot).</summary>
    [Networked] public NetworkBool IsBot { get; private set; }
    [Networked] byte BotTeam { get; set; }
    Hd2EnemyBot bot; // server only
    Hd2Health botHealth;
    int sentKills = -1;
    int sentDeaths = -1;
    int sentStreak = -1;
    int sentScore = -1;
    float nextStats;

    /// <summary>"[TAG] Name" for this player, as everyone sees it.</summary>
    public string DisplayName
    {
        get
        {
            if (Object == null || !Object.IsValid)
                return "Player";
            string name = NetName.ToString();
            return Hd2Identity.Format(NetClan.ToString(), string.IsNullOrEmpty(name) ? "Player" : name);
        }
    }

    /// <summary>This headset's own networked body, while online.</summary>
    public static Hd2NetPlayer Mine { get; private set; }

    /// <summary>Every player body in the room on this game, own included.</summary>
    public static readonly System.Collections.Generic.List<Hd2NetPlayer> All = new System.Collections.Generic.List<Hd2NetPlayer>(10);

    /// <summary>
    /// Whether this player's own headset last said they are standing, and in which online
    /// round (Hd2NetMatch.Round) it said so. The server's Elimination counts these.
    /// </summary>
    public bool ReportedAlive { get; private set; } = true;
    public int ReportedRound { get; private set; }
    bool shownAlive = true;

    // Server only: what this player did lately, to check the hits they report and take.
    readonly Hd2HitCheck hitCheck = new Hd2HitCheck();
    readonly System.Collections.Generic.Dictionary<uint, float> hurtBy = new System.Collections.Generic.Dictionary<uint, float>();
    int creditedKills;
    float lastAliveAt;
    int refusedHits;
    float nextRefusalLog;
    /// <summary>Server: reported hits from this player it has approved and refused.</summary>
    public int ApprovedHits { get; private set; }
    public int RefusedHits => refusedHits;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        Mine = null;
        All.Clear();
    }

    Hd2Health proxyHealth;
    Hd2Locomotion owner;
    Transform view;
    Transform upperL;
    Transform foreL;
    Transform handL;
    Transform upperR;
    Transform foreR;
    Transform handR;
    Transform thighL;
    Transform shinL;
    Transform thighR;
    Transform shinR;
    Quaternion restUpperL;
    Quaternion restForeL;
    Quaternion restUpperR;
    Quaternion restForeR;
    Quaternion restThighL;
    Quaternion restShinL;
    Quaternion restThighR;
    Quaternion restShinR;
    GameObject gunL;
    GameObject gunR;
    int shownL = -1;
    int shownR = -1;
    Vector3 leftPos;
    Quaternion leftRot = Quaternion.identity;
    Vector3 rightPos;
    Quaternion rightRot = Quaternion.identity;
    int leftGun;
    int rightGun;
    Vector3 lastFeet;
    float nextPose;
    float gait;
    bool sawFeet;
    bool posed;
    Transform handVisualL;
    Transform handVisualR;
    Transform remoteWristL;
    Transform remoteWristR;
    Hd2GripHand gripHandL;
    Hd2GripHand gripHandR;

    public override void Spawned()
    {
        var capsule = GetComponent<MeshRenderer>();
        if (capsule != null)
            capsule.enabled = false;

        var solid = GetComponent<CapsuleCollider>();
        if (solid != null)
        {
            solid.center = new Vector3(0f, 1f, 0f);
            solid.height = 2f;
            solid.radius = 0.35f;
        }

        team = IsBot ? (Hd2Team)BotTeam : TeamFromSpawn();
        if (!All.Contains(this))
            All.Add(this);
        BuildBody();

        proxyHealth = gameObject.AddComponent<Hd2Health>();
        proxyHealth.autoRespawn = false;
        proxyHealth.Configure(60f, true);

        // The owner, and the server for its own bots (the real bot is there), hide this copy.
        if (Object.HasInputAuthority || IsBot && Object.HasStateAuthority)
        {
            Collider[] cols = GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
            {
                if (cols[i] != null)
                    cols[i].enabled = false;
            }

            Renderer[] views = GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < views.Length; i++)
            {
                if (views[i] != null)
                    views[i].enabled = false;
            }

            if (IsBot)
                return;
            Mine = this;
            ClaimLocalPlayer();
            Hd2Session.NoteLocalBody();
            SendIdentity();
            Hd2Identity.Changed += SendIdentity;
        }
        else
        {
            Transform head = FindDeep(transform, "Head");
            Hd2Nameplate.Attach(transform, head, proxyHealth, () => DisplayName, () => team);
        }
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        All.Remove(this);
        if (Mine == this)
            Mine = null;
        Hd2Identity.Changed -= SendIdentity;
    }

    /// <summary>Server: before spawning, makes this the body of bot.</summary>
    public void SetUpBot(Hd2EnemyBot source)
    {
        bot = source;
        botHealth = source != null ? source.GetComponent<Hd2Health>() : null;
        IsBot = true;
        BotTeam = (byte)(source != null ? source.team : Hd2Team.None);
        string name = source != null ? source.displayName : "bot";
        if (name.Length > 30)
            name = name.Substring(0, 30);
        NetName = name;
        NetClan = "";
    }

    /// <summary>The server's bot this shows (server only).</summary>
    public Hd2EnemyBot Bot => bot;

    /// <summary>This body's id in the room, the same on every headset (0 when not spawned).</summary>
    public uint NetId => Object != null && Object.IsValid ? Object.Id.Raw : 0u;

    /// <summary>Server: the body of bot, or null.</summary>
    public static Hd2NetPlayer BodyOf(Hd2EnemyBot source)
    {
        if (source == null)
            return null;
        for (int i = 0; i < All.Count; i++)
        {
            if (All[i] != null && All[i].bot == source)
                return All[i];
        }

        return null;
    }

    static Hd2NetPlayer WithId(uint id)
    {
        if (id == 0)
            return null;
        for (int i = 0; i < All.Count; i++)
        {
            if (All[i] != null && All[i].NetId == id)
                return All[i];
        }

        return null;
    }

    void SendIdentity()
    {
        if (Object == null || !Object.IsValid || !Object.HasInputAuthority)
            return;
        RPC_SetIdentity(Hd2Identity.Name, Hd2Identity.Clan);
    }

    [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority, TickAligned = false)]
    void RPC_SetIdentity(string name, string clan)
    {
        // The server checks again, so a modified client cannot get past the rules.
        name = Hd2Identity.Clean(name);
        clan = Hd2Identity.Clean(clan);
        if (Hd2Identity.CheckName(name) != null)
            name = "Player";
        if (Hd2Identity.CheckClan(clan) != null)
            clan = "";
        NetName = name;
        NetClan = clan;
    }

    static Transform FindDeep(Transform root, string childName)
    {
        if (root == null)
            return null;
        if (root.name == childName)
            return root;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform found = FindDeep(root.GetChild(i), childName);
            if (found != null)
                return found;
        }

        return null;
    }

    /// <summary>
    /// The local player fired gun (Hd2NetShots.Fired). Sends the shot to everyone else, who
    /// replay it on their copy of the gun in that hand. Bots' guns and loose guns are not sent.
    /// </summary>
    public void SendShot(Component gun, Vector3 origin, Vector3 direction, bool charged, Vector3 aim, byte pattern)
    {
        if (gun == null || Object == null || !Object.IsValid || !Object.HasInputAuthority)
            return;
        if (gun.GetComponentInParent<Hd2EnemyBot>() != null)
            return;
        Hd2Locomotion player = gun.GetComponentInParent<Hd2Locomotion>();
        if (player == null)
            return;

        Transform hand;
        byte side;
        if (player.leftHand != null && gun.transform.IsChildOf(player.leftHand))
        {
            hand = player.leftHand;
            side = 0;
        }
        else if (player.rightHand != null && gun.transform.IsChildOf(player.rightHand))
        {
            hand = player.rightHand;
            side = 1;
        }
        else
            return;

        RPC_Shot(side, (byte)GunId(hand), origin, direction, aim, charged, pattern);
    }

    /// <summary>The local player took a pickup (Hd2NetPickups): everyone else hides their copy.</summary>
    public void SendPickup(int id)
    {
        if (Object == null || !Object.IsValid || !Object.HasInputAuthority)
            return;
        RPC_Pickup(id);
    }

    [Rpc(RpcSources.InputAuthority, RpcTargets.All, TickAligned = false)]
    void RPC_Pickup(int id)
    {
        if (Object.HasInputAuthority)
            return;
        Hd2NetPickups.ApplyTaken(id);
    }

    /// <summary>Server: its bot fired gun. Every headset replays it on the bot's body.</summary>
    public void SendBotShot(Component gun, Vector3 origin, Vector3 direction, bool charged, Vector3 aim, byte pattern)
    {
        if (gun == null || bot == null || Object == null || !Object.IsValid || !Object.HasStateAuthority)
            return;
        byte side;
        Transform hand;
        if (bot.LeftHand != null && gun.transform.IsChildOf(bot.LeftHand))
        {
            hand = bot.LeftHand;
            side = 0;
        }
        else if (bot.RightHand != null && gun.transform.IsChildOf(bot.RightHand))
        {
            hand = bot.RightHand;
            side = 1;
        }
        else
            return;

        RPC_BotShot(side, (byte)GunId(hand), origin, direction, aim, charged, pattern);
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    void RPC_BotShot(byte side, byte gunId, Vector3 origin, Vector3 direction, Vector3 aim, NetworkBool charged, byte pattern)
    {
        // The server's bot already fired the real shot.
        if (Object.HasStateAuthority)
            return;
        PlayShot(side, gunId, origin, direction, aim, charged, pattern);
    }

    [Rpc(RpcSources.InputAuthority, RpcTargets.All, TickAligned = false)]
    void RPC_Shot(byte side, byte gunId, Vector3 origin, Vector3 direction, Vector3 aim, NetworkBool charged, byte pattern)
    {
        // The shooter already fired the real shot.
        if (Object.HasInputAuthority)
            return;
        PlayShot(side, gunId, origin, direction, aim, charged, pattern);
        if (!Object.HasStateAuthority || IsBot || Time.unscaledTime - lastAliveAt > 0.5f)
            return;
        GameObject shown = side == 1 ? gunR : gunL;
        if (shown != null)
            hitCheck.NoteShot(side, gunId, shown.GetComponentInChildren<IHd2NetGun>(true), charged, origin, direction, Time.unscaledTime);
    }

    void PlayShot(byte side, byte gunId, Vector3 origin, Vector3 direction, Vector3 aim, bool charged, byte pattern)
    {
        bool right = side == 1;
        GameObject gun;
        if (right)
        {
            rightGun = gunId;
            ShowGun(ref gunR, ref shownR, rightPos, rightRot, rightGun, ref remoteWristR, true);
            gun = gunR;
        }
        else
        {
            leftGun = gunId;
            ShowGun(ref gunL, ref shownL, leftPos, leftRot, leftGun, ref remoteWristL, false);
            gun = gunL;
        }

        if (gun == null)
            return;
        Hd2NetShots.Replay(gun.GetComponentInChildren<IHd2NetGun>(true), origin, direction, charged, aim, pattern);
    }

    /// <summary>This player's id in the room.</summary>
    public int PlayerId => Object != null && Object.IsValid ? Object.InputAuthority.PlayerId : -1;

    /// <summary>
    /// This body took a hit here (its Hd2Health). On a headset only its own shots hit others,
    /// so it reports the hit to the server, which decides. On the server only its bots' shots
    /// do, and those count. hitter is who fired, at is where it landed, and center is where
    /// it went off when it was a blast.
    /// </summary>
    public void RelayHit(float amount, Hd2Team killerTeam, Transform hitter, Vector3 at, bool blast, Vector3 center)
    {
        if (amount <= 0f || Object == null || !Object.IsValid || Object.HasInputAuthority)
            return;
        if (!Object.HasStateAuthority)
        {
            if (Mine != null && Mine != this)
                Mine.RPC_ReportHit(NetId, amount, at, blast, center);
            return;
        }

        if (IsBot)
            return;
        // Where the shot came from and landed, for the victim's red line to their killer.
        bool fresh = proxyHealth != null && Time.time - proxyHealth.KillLineTime <= 0.05f;
        TellVictim(amount, killerTeam, ShooterId(hitter), fresh ? proxyHealth.LastShotOrigin : Vector3.zero, fresh ? at : Vector3.zero);
    }

    // A headset's shot hit someone. This runs on the shooter's own body, which only they can
    // call, so a hit cannot be reported in another player's name.
    [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority, TickAligned = false)]
    void RPC_ReportHit(uint victim, float amount, Vector3 at, NetworkBool blast, Vector3 center)
    {
        Hd2NetPlayer body = WithId(victim);
        // Gone, down, or on our side: nothing to check.
        if (IsBot || body == null || body == this || !body.ReportedAlive || body.team == team && team != Hd2Team.None)
            return;

        float rtt = (float)Runner.GetPlayerRtt(Object.InputAuthority);
        if (!hitCheck.Approve(body.hitCheck, victim, body.transform, amount, at, blast, center, rtt, Time.unscaledTime, out Vector3 from, out string why))
        {
            RefuseHit(body, amount, why);
            return;
        }

        ApprovedHits++;
        if (body.IsBot)
            body.HitBot(amount, this);
        else
            body.TellVictim(amount, team, NetId, from, at);
    }

    // A few refusals are lag. A player who piles them up is worth a look.
    void RefuseHit(Hd2NetPlayer victim, float amount, string why)
    {
        refusedHits++;
        if (Time.unscaledTime < nextRefusalLog)
            return;
        nextRefusalLog = Time.unscaledTime + 1f;
        Debug.LogWarning("Hd2 refused a hit by " + DisplayName + " on " + victim.DisplayName + " for " + amount + ": " + why
            + " (" + refusedHits + " refused, " + ApprovedHits + " approved)");
    }

    // Server: this player's headset takes the damage.
    void TellVictim(float amount, Hd2Team killerTeam, uint shooter, Vector3 from, Vector3 at)
    {
        hurtBy[shooter] = Time.unscaledTime;
        RPC_TakeHit(amount, (int)killerTeam, shooter, from, at);
    }

    // Here only the local player's shots and, on the server, its bots' shots hit bodies.
    static uint ShooterId(Transform hitter)
    {
        Hd2EnemyBot shooterBot = hitter != null ? hitter.GetComponentInParent<Hd2EnemyBot>() : null;
        if (shooterBot != null)
        {
            Hd2NetPlayer body = BodyOf(shooterBot);
            return body != null ? body.NetId : 0u;
        }

        return Mine != null ? Mine.NetId : 0u;
    }

    // Server: an approved hit on this body's bot.
    void HitBot(float amount, Hd2NetPlayer from)
    {
        if (bot == null || botHealth == null || !bot.isActiveAndEnabled || botHealth.IsDead)
            return;
        botHealth.LastAttacker = from.transform;
        botHealth.ApplyHit(amount, false);
        if (botHealth.IsDead)
            from.CreditKill(NetId);
    }

    // Server: the kills it has seen this player make. Their headset cannot claim more.
    void CreditKill(uint victim)
    {
        creditedKills++;
        RPC_CreditKill(victim);
    }

    // The victim's headset reports who killed them; the server tells that shooter's headset.
    [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority, TickAligned = false)]
    void RPC_ReportKill(uint shooter, int killerTeam)
    {
        // Only someone whose hit the server passed on just now can have made the kill.
        if (!hurtBy.TryGetValue(shooter, out float hurtAt) || Time.unscaledTime - hurtAt > 3f)
            return;
        hurtBy.Clear();
        Hd2NetPlayer killer = WithId(shooter);
        if (killer == this)
            killer = null;
        Hd2Team side = killer != null ? killer.team : (Hd2Team)killerTeam;
        // Team Deathmatch online: the server keeps the team score.
        if (Hd2Shootout.Present && side != team && side != Hd2Team.None)
            Hd2Shootout.NoteKill(side);
        if (killer == null)
            return;
        if (killer.IsBot)
            Hd2MatchStats.NoteRemoteKill(killer.botHealth, proxyHealth);
        else
            killer.CreditKill(NetId);
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority, TickAligned = false)]
    void RPC_CreditKill(uint victim)
    {
        Hd2Locomotion player = UnityEngine.Object.FindFirstObjectByType<Hd2Locomotion>();
        Hd2Health killer = player != null ? player.GetComponent<Hd2Health>() : null;
        Hd2NetPlayer body = WithId(victim);
        Hd2MatchStats.NoteRemoteKill(killer, body != null ? body.proxyHealth : null);
    }

    public override void Render()
    {
        if (IsBot && Object.HasStateAuthority)
        {
            SendBotPose();
            return;
        }

        if (Object.HasInputAuthority)
        {
            SendPose();
            SendStats();
            return;
        }

        if (posed)
            PoseRemote();
        if (posed && shownAlive != ReportedAlive)
            ShowAlive(ReportedAlive);
        if (ReportedAlive && proxyHealth != null && proxyHealth.IsDead)
            proxyHealth.HealToFull();

        if (proxyHealth != null && proxyHealth.IsDead && sawFeet)
        {
            if ((transform.position - lastFeet).sqrMagnitude > 9f)
                proxyHealth.HealToFull();
        }

        lastFeet = transform.position;
        sawFeet = true;
    }

    void SendPose()
    {
        if (Time.unscaledTime < nextPose)
            return;
        nextPose = Time.unscaledTime + 0.05f;
        if (owner == null)
            owner = UnityEngine.Object.FindFirstObjectByType<Hd2Locomotion>();
        if (owner == null)
            return;
        if (view == null)
        {
            Camera[] cameras = owner.GetComponentsInChildren<Camera>(true);
            for (int i = 0; i < cameras.Length; i++)
            {
                if (cameras[i] == null)
                    continue;
                if (cameras[i].GetComponentInParent<Hd2NetPlayer>() != null)
                    continue;
                view = cameras[i].transform;
                break;
            }

            if (view == null)
                view = owner.transform;
        }

        Transform left = owner.leftHand;
        Transform right = owner.rightHand;
        Vector3 feet = view.position;
        feet.y -= 1.6f;
        HoldPose(left, feet, out Vector3 leftAt, out Quaternion leftTurn);
        HoldPose(right, feet, out Vector3 rightAt, out Quaternion rightTurn);
        RPC_SubmitPose(
            feet,
            view.eulerAngles.y,
            leftAt,
            leftTurn,
            rightAt,
            rightTurn,
            GunId(left),
            GunId(right),
            LocalAlive(),
            Hd2NetMatch.Current != null ? Hd2NetMatch.Current.Round : 0);
    }

    void SendStats()
    {
        if (owner == null || Time.unscaledTime < nextStats)
            return;
        nextStats = Time.unscaledTime + 0.5f;
        Hd2MatchStats.Totals(owner, out int kills, out int deaths, out int streak, out int score);
        if (kills == sentKills && deaths == sentDeaths && streak == sentStreak && score == sentScore)
            return;
        sentKills = kills;
        sentDeaths = deaths;
        sentStreak = streak;
        sentScore = score;
        RPC_SetStats(kills, deaths, streak, score);
    }

    [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority, TickAligned = false)]
    void RPC_SetStats(int kills, int deaths, int streak, int score)
    {
        NetKills = Mathf.Clamp(kills, 0, creditedKills);
        NetDeaths = Mathf.Max(0, deaths);
        NetStreak = Mathf.Max(0, streak);
        NetScore = Mathf.Max(0, score);
    }

    bool LocalAlive()
    {
        Hd2Health life = owner != null ? owner.GetComponent<Hd2Health>() : null;
        return life == null || !life.IsDead;
    }

    // A player who is down (Elimination holds the dead until the next round) flies a free
    // camera; their pose still comes in, so their robot, guns and hit box are hidden instead.
    void ShowAlive(bool alive)
    {
        shownAlive = alive;
        Transform body = transform.Find("Body");
        var plate = GetComponent<Hd2Nameplate>();
        if (plate != null)
            plate.hidden = !alive;
        if (corpse != null)
            Destroy(corpse);
        corpse = null;
        // A copy of the body falls where they died, as their own headset shows.
        if (!alive && body != null && body.gameObject.activeSelf && !Hd2Session.Hosting)
            corpse = DropCorpse(body);
        if (body != null)
            body.gameObject.SetActive(alive);
        if (gunL != null)
            gunL.SetActive(alive);
        if (gunR != null)
            gunR.SetActive(alive);
        var solid = GetComponent<CapsuleCollider>();
        if (solid != null)
            solid.enabled = alive;
    }

    // Where the held gun is, else the hand. Guns sit at an offset inside the hand, and
    // every headset places its copy of the gun (the same grip prefab) exactly there.
    static void HoldPose(Transform hand, Vector3 fallback, out Vector3 position, out Quaternion rotation)
    {
        Transform held = HeldGun(hand);
        Transform at = held != null ? held : hand;
        position = at != null ? at.position : fallback;
        rotation = at != null ? at.rotation : Quaternion.identity;
    }

    // The hand's child that is the held gun (the grip prefab copy the pickup or bot made).
    static Transform HeldGun(Transform hand)
    {
        if (hand == null)
            return null;
        for (int i = 0; i < hand.childCount; i++)
        {
            Transform child = hand.GetChild(i);
            if (!child.gameObject.activeSelf)
                continue;
            if (child.GetComponentInChildren<IHd2NetGun>(false) != null || child.GetComponentInChildren<Hd2DropShield>(false) != null)
                return child;
        }

        return null;
    }

    /// <summary>
    /// Where this player's hand is as this game sees it, and whether it holds nothing. The
    /// local player's comes from the controllers; anyone else's from their last pose report
    /// (where their avatar's hand is drawn). Bots have no hands to offer.
    /// </summary>
    public bool TryGetHand(bool left, out Vector3 at, out bool empty)
    {
        at = Vector3.zero;
        empty = false;
        if (IsBot || Object == null || !Object.IsValid)
            return false;
        if (Object.HasInputAuthority)
        {
            if (owner == null)
                owner = UnityEngine.Object.FindFirstObjectByType<Hd2Locomotion>();
            Transform hand = owner == null ? null : left ? owner.leftHand : owner.rightHand;
            if (hand == null)
                return false;
            at = hand.position;
            empty = GunId(hand) == 0;
            return true;
        }

        if (!posed)
            return false;
        at = left ? leftPos : rightPos;
        empty = (left ? leftGun : rightGun) == 0;
        return true;
    }

    static int GunId(Transform hand)
    {
        if (hand == null)
            return 0;
        if (hand.GetComponentInChildren<Hd2DropShield>(false) != null)
            return 8;
        if (hand.GetComponentInChildren<Hd2RocketLauncher>(false) != null)
            return 6;
        if (hand.GetComponentInChildren<Hd2Shotgun>(false) != null)
            return 3;
        if (hand.GetComponentInChildren<Hd2Shocks>(false) != null)
            return 5;
        if (hand.GetComponentInChildren<Hd2LaserPistol>(false) != null)
            return 4;
        if (hand.GetComponentInChildren<Hd2BurstPistol>(false) != null)
            return 7;
        if (hand.GetComponentInChildren<Hd2Smg>(false) != null)
            return 2;
        if (hand.GetComponentInChildren<Hd2Pistol>(false) != null)
            return 1;
        return 0;
    }

    // Server: the bot's pose 20 times a second, its numbers twice a second. A bot taken
    // out of the match (a player took its place) shows as down.
    void SendBotPose()
    {
        if (Time.unscaledTime < nextPose)
            return;
        nextPose = Time.unscaledTime + 0.05f;
        bool alive = bot != null && bot.isActiveAndEnabled && botHealth != null && !botHealth.IsDead;
        int round = Hd2NetMatch.Current != null ? Hd2NetMatch.Current.Round : 0;
        ReportedRound = round;
        ReportedAlive = alive;
        if (bot == null)
            return;
        if (Time.unscaledTime >= nextStats)
        {
            nextStats = Time.unscaledTime + 0.5f;
            Hd2MatchStats.Totals(bot, out int kills, out int deaths, out int streak, out int score);
            NetKills = kills;
            NetDeaths = deaths;
            NetStreak = streak;
            NetScore = score;
        }

        Transform root = bot.transform;
        Transform left = bot.LeftHand;
        Transform right = bot.RightHand;
        Vector3 feet = root.position;
        transform.SetPositionAndRotation(feet, Quaternion.Euler(0f, root.eulerAngles.y, 0f));
        hitCheck.NotePose(feet, Time.unscaledTime);
        HoldPose(left, feet, out Vector3 leftAt, out Quaternion leftTurn);
        HoldPose(right, feet, out Vector3 rightAt, out Quaternion rightTurn);
        RPC_BotPose(
            feet,
            root.eulerAngles.y,
            leftAt,
            leftTurn,
            rightAt,
            rightTurn,
            GunId(left),
            GunId(right),
            alive,
            round);
    }

    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    void RPC_BotPose(
        Vector3 feet,
        float yaw,
        Vector3 leftPosition,
        Quaternion leftRotation,
        Vector3 rightPosition,
        Quaternion rightRotation,
        int leftWeapon,
        int rightWeapon,
        NetworkBool alive,
        int round)
    {
        if (Object.HasStateAuthority)
            return;
        TakePose(feet, yaw, leftPosition, leftRotation, rightPosition, rightRotation, leftWeapon, rightWeapon, alive, round);
    }

    [Rpc(RpcSources.InputAuthority, RpcTargets.All, TickAligned = false)]
    void RPC_SubmitPose(
        Vector3 feet,
        float yaw,
        Vector3 leftPosition,
        Quaternion leftRotation,
        Vector3 rightPosition,
        Quaternion rightRotation,
        int leftWeapon,
        int rightWeapon,
        NetworkBool alive,
        int round)
    {
        if (Object.HasInputAuthority)
            return;
        TakePose(feet, yaw, leftPosition, leftRotation, rightPosition, rightRotation, leftWeapon, rightWeapon, alive, round);
    }

    void TakePose(
        Vector3 feet,
        float yaw,
        Vector3 leftPosition,
        Quaternion leftRotation,
        Vector3 rightPosition,
        Quaternion rightRotation,
        int leftWeapon,
        int rightWeapon,
        bool alive,
        int round)
    {

        // A report from before the current round (sent before the player respawned) is stale.
        if (round >= ReportedRound)
        {
            ReportedRound = round;
            ReportedAlive = alive;
        }

        if (Object.HasStateAuthority)
        {
            hitCheck.NotePose(feet, Time.unscaledTime);
            if (ReportedAlive)
                lastAliveAt = Time.unscaledTime;
        }

        transform.SetPositionAndRotation(feet, Quaternion.Euler(0f, yaw, 0f));
        leftPos = leftPosition;
        leftRot = leftRotation;
        rightPos = rightPosition;
        rightRot = rightRotation;
        leftGun = leftWeapon;
        rightGun = rightWeapon;
        posed = true;
    }

    void PoseRemote()
    {
        Vector3 moved = transform.position - lastFeet;
        moved.y = 0f;
        float speed = sawFeet ? moved.magnitude / Mathf.Max(0.01f, Time.deltaTime) : 0f;
        if (speed > 0.2f)
            gait += speed * 1.4f * Time.deltaTime;
        float step = speed > 0.2f ? Mathf.Sin(gait) : 0f;
        SwingLeg(thighL, shinL, restThighL, restShinL, step);
        SwingLeg(thighR, shinR, restThighR, restShinR, -step);
        AimArm(upperL, foreL, handL, restUpperL, restForeL, leftPos);
        AimArm(upperR, foreR, handR, restUpperR, restForeR, rightPos);
        ShowGun(ref gunL, ref shownL, leftPos, leftRot, leftGun, ref remoteWristL, false);
        ShowGun(ref gunR, ref shownR, rightPos, rightRot, rightGun, ref remoteWristR, true);
        RefineRemoteArm(true);
        RefineRemoteArm(false);
        PoseGripFingers(gripHandL, gunL);
        PoseGripFingers(gripHandR, gunR);
        PoseEmptyHand(true);
        PoseEmptyHand(false);
    }

    // The bones of a hand that closes into a fist when empty, with their rest turns.
    sealed class Fist
    {
        public Vector3 fingerLocal;   // Wrist to middle knuckle, in the hand's space.
        public Vector3 acrossLocal;   // Index knuckle to pinky knuckle.
        public Vector3 palmLocal;     // Out of the palm.
        public readonly System.Collections.Generic.List<Transform> joints = new System.Collections.Generic.List<Transform>();
        public readonly System.Collections.Generic.List<Transform> next = new System.Collections.Generic.List<Transform>();
        public readonly System.Collections.Generic.List<Quaternion> rest = new System.Collections.Generic.List<Quaternion>();
    }

    Fist fistL;
    Fist fistR;
    const float FistCurl = 85f;

    static Fist BuildFist(Transform hand, bool right)
    {
        if (hand == null)
            return null;
        string side = right ? ".R" : ".L";
        Transform index = Find(hand, "Index" + side);
        Transform middle = Find(hand, "Middle" + side);
        Transform pinky = Find(hand, "Pinky" + side);
        if (index == null || middle == null || pinky == null)
            return null;
        Vector3 along = middle.position - hand.position;
        Vector3 across = pinky.position - index.position;
        Vector3 palm = Vector3.Cross(along, across);
        if (along.sqrMagnitude < 0.000001f || across.sqrMagnitude < 0.000001f || palm.sqrMagnitude < 0.000001f)
            return null;
        // The right hand is the mirror image, so its cross product comes out the other way.
        if (right)
            palm = -palm;
        var fist = new Fist
        {
            fingerLocal = hand.InverseTransformDirection(along).normalized,
            acrossLocal = hand.InverseTransformDirection(across).normalized,
            palmLocal = hand.InverseTransformDirection(palm).normalized
        };
        foreach (string name in new[] { "Index", "Middle", "Ring", "Pinky" })
        {
            Transform bone = Find(hand, name + side);
            Transform mid = bone != null ? Find(bone, name + side + ".001") : null;
            Transform tip = mid != null ? Find(mid, name + side + ".Tip") : null;
            if (bone == null || mid == null || tip == null)
                continue;
            fist.joints.Add(bone); fist.next.Add(mid); fist.rest.Add(bone.localRotation);
            fist.joints.Add(mid); fist.next.Add(tip); fist.rest.Add(mid.localRotation);
        }
        return fist;
    }

    // An empty hand (the Lobby) reaches its controller and closes into a fist round it, held
    // the way Hd2Body holds the local player's empty hand: knuckles along the controller's -Y,
    // index up its +Z. The wrist sits behind the fist, so the grip runs through the fist's
    // middle, and fists bump where the controllers meet.
    void PoseEmptyHand(bool left)
    {
        if (IsBot || !posed || (left ? leftGun : rightGun) != 0)
            return;
        Transform upper = left ? upperL : upperR;
        Transform fore = left ? foreL : foreR;
        Transform hand = left ? handL : handR;
        if (upper == null || fore == null || hand == null)
            return;
        Fist fist = left ? fistL : fistR;
        if (fist == null)
            return;

        Quaternion turn = left ? leftRot : rightRot;
        Vector3 grip = turn * Vector3.forward;
        Vector3 up = turn * Vector3.up;
        Vector3 wrist = (left ? leftPos : rightPos) + up * 0.07f;
        Vector3 outward = left ? -transform.right : transform.right;
        ReachArm(upper, fore, hand, wrist, Vector3.down + outward * 0.6f - transform.forward * 0.2f);
        hand.rotation = MapAxes(fist.fingerLocal, fist.acrossLocal, -up, -grip);

        Vector3 palm = hand.TransformDirection(fist.palmLocal);
        for (int i = 0; i < fist.joints.Count; i++)
        {
            Transform joint = fist.joints[i];
            joint.localRotation = fist.rest[i];
            Vector3 dir = fist.next[i].position - joint.position;
            Vector3 axis = Vector3.Cross(dir, palm);
            if (dir.sqrMagnitude < 0.0000001f || axis.sqrMagnitude < 0.0000001f)
                continue;
            joint.rotation = Quaternion.AngleAxis(FistCurl, axis.normalized) * joint.rotation;
        }
    }

    // Two-bone reach: the elbow bends toward the pole so the wrist lands on the target
    // (or as near as the arm allows).
    static void ReachArm(Transform upper, Transform fore, Transform hand, Vector3 target, Vector3 pole)
    {
        Vector3 shoulder = upper.position;
        float a = Vector3.Distance(shoulder, fore.position);
        float b = Vector3.Distance(fore.position, hand.position);
        Vector3 toTarget = target - shoulder;
        if (a < 0.001f || b < 0.001f || toTarget.sqrMagnitude < 0.000001f)
            return;
        float d = Mathf.Clamp(toTarget.magnitude, Mathf.Abs(a - b) + 0.001f, a + b - 0.001f);
        Vector3 dir = toTarget.normalized;
        float x = (a * a - b * b + d * d) / (2f * d);
        float h = Mathf.Sqrt(Mathf.Max(0f, a * a - x * x));
        Vector3 bend = Vector3.ProjectOnPlane(pole, dir);
        if (bend.sqrMagnitude < 0.000001f)
            bend = Vector3.ProjectOnPlane(Vector3.down, dir);
        Vector3 elbow = shoulder + dir * x + bend.normalized * h;
        upper.rotation = Quaternion.FromToRotation(fore.position - shoulder, elbow - shoulder) * upper.rotation;
        fore.rotation = Quaternion.FromToRotation(hand.position - fore.position, target - fore.position) * fore.rotation;
    }

    static Quaternion MapAxes(Vector3 fromPrimary, Vector3 fromSecondary, Vector3 toPrimary, Vector3 toSecondary)
    {
        Vector3 from = fromPrimary.normalized;
        Vector3 to = toPrimary.normalized;
        Vector3 fromSide = Vector3.ProjectOnPlane(fromSecondary, from);
        Vector3 toSide = Vector3.ProjectOnPlane(toSecondary, to);
        Quaternion swing = Quaternion.FromToRotation(from, to);
        if (fromSide.sqrMagnitude < 0.000001f || toSide.sqrMagnitude < 0.000001f)
            return swing;
        return Quaternion.FromToRotation(swing * fromSide.normalized, toSide.normalized) * swing;
    }

    // Baked guns put the hand exactly on the Wrist marker; the fingers follow the markers.
    static void PoseGripFingers(Hd2GripHand grip, GameObject gun)
    {
        if (grip == null)
            return;

        grip.Track(gun != null ? gun.transform : null);
        if (gun == null)
            return;

        grip.PinHand();
        grip.ApplyFingers();
    }

    void CacheLimbs(Transform robot)
    {
        upperL = Find(robot, "Arm.L");
        if (upperL == null)
            upperL = Find(robot, "UpperArm_L");
        foreL = Find(robot, "Arm.L.002");
        if (foreL == null)
            foreL = Find(robot, "Forearm_L");
        handL = Find(robot, "Hand.L");
        if (handL == null)
            handL = Find(robot, "Hand_L");
        upperR = Find(robot, "Arm.R");
        if (upperR == null)
            upperR = Find(robot, "UpperArm_R");
        foreR = Find(robot, "Arm.R.002");
        if (foreR == null)
            foreR = Find(robot, "Forearm_R");
        handR = Find(robot, "Hand.R");
        if (handR == null)
            handR = Find(robot, "Hand_R");
        thighL = Find(robot, "Thigh.L");
        if (thighL == null)
            thighL = Find(robot, "Thigh_L");
        shinL = Find(robot, "Thigh.L.001");
        if (shinL == null)
            shinL = Find(robot, "Shin_L");
        thighR = Find(robot, "Thigh.R");
        if (thighR == null)
            thighR = Find(robot, "Thigh_R");
        shinR = Find(robot, "Thigh.R.001");
        if (shinR == null)
            shinR = Find(robot, "Shin_R");
        restUpperL = Local(upperL);
        restForeL = Local(foreL);
        restUpperR = Local(upperR);
        restForeR = Local(foreR);
        restThighL = Local(thighL);
        restShinL = Local(shinL);
        restThighR = Local(thighR);
        restShinR = Local(shinR);
        fistL = BuildFist(handL, false);
        fistR = BuildFist(handR, true);
        if (handL != null && handR != null)
        {
            gripHandL = new Hd2GripHand(handL, false);
            gripHandR = new Hd2GripHand(handR, true);
            Hd2GripHand.BuildMirror(robot, gripHandL, gripHandR);
        }

        EnsureRemoteHandVisuals();
    }

    void EnsureRemoteHandVisuals()
    {
        if (handMeshLeftPrefab != null && handL != null && handVisualL == null)
        {
            GameObject go = Instantiate(handMeshLeftPrefab, handL);
            go.name = "HandMesh";
            handVisualL = go.transform;
        }

        if (handMeshRightPrefab != null && handR != null && handVisualR == null)
        {
            GameObject go = Instantiate(handMeshRightPrefab, handR);
            go.name = "HandMesh";
            handVisualR = go.transform;
        }
    }

    void RefineRemoteArm(bool left)
    {
        int gunId = left ? leftGun : rightGun;
        GameObject gun = left ? gunL : gunR;
        Transform wrist = left ? remoteWristL : remoteWristR;
        Transform upper = left ? upperL : upperR;
        Transform fore = left ? foreL : foreR;
        Transform hand = left ? handL : handR;
        Transform visual = left ? handVisualL : handVisualR;
        Quaternion restUpper = left ? restUpperL : restUpperR;
        Quaternion restFore = left ? restForeL : restForeR;
        Vector3 offset = left ? handMeshEulerOffsetL : handMeshEulerOffsetR;

        if (gunId == 0 || gun == null || wrist == null)
        {
            RestRemoteHandMesh(visual);
            return;
        }

        AimArm(upper, fore, hand, restUpper, restFore, wrist.position);
        if (visual != null && hand != null)
            visual.SetPositionAndRotation(wrist.position, wrist.rotation * Quaternion.Euler(offset));
    }

    static void RestRemoteHandMesh(Transform visual)
    {
        if (visual == null)
            return;
        visual.localPosition = Vector3.zero;
        visual.localRotation = Quaternion.identity;
    }

    static Quaternion Local(Transform bone)
    {
        return bone != null ? bone.localRotation : Quaternion.identity;
    }

    static void SwingLeg(Transform thigh, Transform shin, Quaternion thighRest, Quaternion shinRest, float step)
    {
        if (thigh != null)
            thigh.localRotation = thighRest * Quaternion.Euler(step * 28f, 0f, 0f);
        if (shin != null)
            shin.localRotation = shinRest * Quaternion.Euler(Mathf.Max(0f, -step) * 35f, 0f, 0f);
    }

    static void AimArm(
        Transform upper,
        Transform fore,
        Transform hand,
        Quaternion upperRest,
        Quaternion foreRest,
        Vector3 target)
    {
        if (upper != null)
            upper.localRotation = upperRest;
        if (fore != null)
            fore.localRotation = foreRest;
        if (upper == null)
            return;

        Vector3 from = (fore != null ? fore.position : hand != null ? hand.position : upper.position) - upper.position;
        Vector3 to = target - upper.position;
        if (from.sqrMagnitude > 0.0001f && to.sqrMagnitude > 0.0001f)
            upper.rotation = Quaternion.FromToRotation(from.normalized, to.normalized) * upper.rotation;
        if (fore == null || hand == null)
            return;

        Vector3 fromHand = hand.position - fore.position;
        Vector3 toHand = target - fore.position;
        if (fromHand.sqrMagnitude > 0.0001f && toHand.sqrMagnitude > 0.0001f)
            fore.rotation = Quaternion.FromToRotation(fromHand.normalized, toHand.normalized) * fore.rotation;
    }

    void ShowGun(ref GameObject shown, ref int shownId, Vector3 position, Quaternion rotation, int gun, ref Transform wristCache, bool right)
    {
        if (shownId != gun)
        {
            if (shown != null)
                Destroy(shown);
            shown = null;
            shownId = gun;
            wristCache = null;
            GameObject prefab = GunPrefab(gun);
            if (prefab != null)
            {
                shown = Instantiate(prefab);
                shown.name = "RemoteGun";
                // Under this body, so the shots it replays count this player as their owner
                // (Hd2SpawnField.FighterBody) and fly through this body like the real ones.
                shown.transform.SetParent(transform, true);
                MonoBehaviour[] parts = shown.GetComponentsInChildren<MonoBehaviour>(true);
                for (int i = 0; i < parts.Length; i++)
                {
                    if (parts[i] != null)
                        parts[i].enabled = false;
                }

                Collider[] cols = shown.GetComponentsInChildren<Collider>(true);
                for (int i = 0; i < cols.Length; i++)
                {
                    if (cols[i] != null)
                        cols[i].enabled = false;
                }

                // Grip prefabs are authored for the left hand. Mirror them for the right,
                // the same way the local pickup does, so the finger markers fit that hand.
                if (right && Hd2GripFingers.Find(shown.transform, "GripFingers") != null)
                    Hd2ShotgunPickup.MirrorGrip(shown.transform);
                wristCache = FindWrist(shown.transform);
                // After mirroring, so the gun finds the mirrored muzzle.
                Hd2NetShots.AddReplayGun(shown, gun);
                if (!shownAlive)
                    shown.SetActive(false);
            }
        }

        if (shown == null)
            return;
        shown.transform.SetPositionAndRotation(position, rotation);
    }

    static Transform FindWrist(Transform gun)
    {
        if (gun == null)
            return null;
        for (int i = 0; i < gun.childCount; i++)
        {
            Transform child = gun.GetChild(i);
            if (child.name == "Wrist")
                return child;
            Transform nested = FindWrist(child);
            if (nested != null)
                return nested;
        }

        return null;
    }

    GameObject GunPrefab(int gun)
    {
        switch (gun)
        {
            // An empty hand (the Lobby): nothing to show.
            case 0: return null;
            case 1: return pistolPrefab;
            case 2: return smgPrefab;
            case 3: return shotgunPrefab;
            case 4: return laserPrefab;
            case 5: return shockPrefab;
            case 6: return rocketPrefab;
            case 7: return burstPrefab;
            case 8: return pistolPrefab;
            default: return pistolPrefab;
        }
    }

    // Only the server may send this: damage it approved, or its own bots' shots.
    [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority, TickAligned = false)]
    void RPC_TakeHit(float amount, int killerTeam, uint shooter, Vector3 from, Vector3 at)
    {
        Hd2Locomotion player = UnityEngine.Object.FindFirstObjectByType<Hd2Locomotion>();
        if (player == null)
            return;
        Hd2Health life = player.GetComponent<Hd2Health>();
        if (life == null || life.IsDead)
            return;

        // Who fired (their body here) names the killer on the death screen.
        Hd2NetPlayer killer = WithId(shooter);
        life.LastAttacker = killer != null && killer != this ? killer.transform : null;
        if (from != at)
            life.MarkKillLine(from, at);
        life.ApplyHit(amount, false, true);
        if (life.IsDead)
            RPC_ReportKill(shooter, killerTeam);
        Hd2Team side = (Hd2Team)killerTeam;
        if (life.IsDead && Hd2Shootout.Present && side != Hd2Team.None && side != player.team)
            Hd2Shootout.NoteKill(side);
    }

    void ClaimLocalPlayer()
    {
        Hd2Locomotion player = UnityEngine.Object.FindFirstObjectByType<Hd2Locomotion>();
        if (player == null)
            return;

        player.team = team;
        player.teamColor = Hd2Locomotion.ArmorOf(team);
        Hd2Body avatar = player.GetComponent<Hd2Body>();
        if (avatar != null)
            avatar.SetArmorColor(player.teamColor);
        // This player stands where the server seated their body, now and at every round's start.
        // Pinned first: without a seat they would go to the team's point nearest the scene's own
        // player, which is the same one for everybody.
        Hd2Health life = player.GetComponent<Hd2Health>();
        if (life != null)
            life.PinSpawn(transform.position, transform.rotation);
        player.ReturnToBase();
    }

    void BuildBody()
    {
        if (bodyPrefab == null || transform.Find("Body") != null)
            return;

        GameObject robot = Instantiate(bodyPrefab, transform);
        robot.name = "Body";
        robot.transform.localPosition = Vector3.zero;
        robot.transform.localRotation = Quaternion.identity;
        robot.transform.localScale = Vector3.one;
        Camera[] cameras = robot.GetComponentsInChildren<Camera>(true);
        for (int i = 0; i < cameras.Length; i++)
        {
            if (cameras[i] != null)
                Destroy(cameras[i]);
        }

        AudioListener[] ears = robot.GetComponentsInChildren<AudioListener>(true);
        for (int i = 0; i < ears.Length; i++)
        {
            if (ears[i] != null)
                Destroy(ears[i]);
        }

        Stand(robot.transform);
        Fit(robot.transform);
        Tint(robot.transform, Hd2Locomotion.ArmorOf(team));
        Hd2PracticeBot.FitHitboxes(robot.transform);
        CacheLimbs(robot.transform);
    }

    GameObject corpse;
    const float CorpseSeconds = 8f;

    static GameObject DropCorpse(Transform body)
    {
        GameObject copy = Instantiate(body.gameObject);
        copy.name = "RemoteRagdoll";
        copy.transform.SetPositionAndRotation(body.position, body.rotation);
        copy.transform.localScale = body.lossyScale;
        MonoBehaviour[] parts = copy.GetComponentsInChildren<MonoBehaviour>(true);
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] != null)
                Destroy(parts[i]);
        }

        var animators = copy.GetComponentsInChildren<Animator>(true);
        for (int i = 0; i < animators.Length; i++)
            animators[i].enabled = false;
        var skins = copy.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        for (int i = 0; i < skins.Length; i++)
            skins[i].updateWhenOffscreen = true;
        var colliders = copy.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < colliders.Length; i++)
            colliders[i].enabled = true;

        Hd2PlayerDeath.ActivateRagdoll(copy, Vector3.zero, false);
        Destroy(copy, CorpseSeconds);
        return copy;
    }

    static void Stand(Transform robot)
    {
        Transform head = Find(robot, "Head");
        Transform hips = Find(robot, "Hips");
        if (head == null || hips == null)
            return;
        if (head.position.y > hips.position.y + 0.25f)
            return;
        robot.localRotation = Quaternion.Euler(-90f, 0f, 0f);
        if (head.position.y > hips.position.y + 0.25f)
            return;
        robot.localRotation = Quaternion.Euler(90f, 0f, 0f);
    }

    static void Fit(Transform robot)
    {
        Transform head = Find(robot, "Head");
        if (head == null)
            return;
        float height = head.position.y - robot.parent.position.y;
        if (height < 0.2f)
            return;
        robot.localScale = Vector3.one * (1.8f / height);
    }

    static void Tint(Transform root, Color color)
    {
        Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (renderer == null || renderer is ParticleSystemRenderer)
                continue;
            Material[] materials = renderer.materials;
            for (int m = 0; m < materials.Length; m++)
            {
                Material material = materials[m];
                if (material == null)
                    continue;
                if (material.HasProperty("_BaseColor"))
                    material.SetColor("_BaseColor", color);
                if (material.HasProperty("_Color"))
                    material.SetColor("_Color", color);
            }
        }
    }

    Hd2Team TeamFromSpawn()
    {
        var points = UnityEngine.Object.FindObjectsByType<Hd2SpawnPoint>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        Hd2SpawnPoint nearest = null;
        float best = float.MaxValue;
        for (int i = 0; i < points.Length; i++)
        {
            if (points[i] == null || points[i].team == null)
                continue;
            float gap = (points[i].transform.position - transform.position).sqrMagnitude;
            if (gap >= best)
                continue;
            best = gap;
            nearest = points[i];
        }

        if (nearest == null || nearest.team == null)
            return Hd2Team.Blue;
        return nearest.team.Value;
    }

    static Transform Find(Transform root, string name)
    {
        if (root.name == name)
            return root;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform found = Find(root.GetChild(i), name);
            if (found != null)
                return found;
        }

        return null;
    }
}
