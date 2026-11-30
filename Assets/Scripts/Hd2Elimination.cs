using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Elimination, played in the Shootout scene (chosen on the title screen).
/// Rounds: everyone starts at their base with their team's weapon in both hands and one
/// life. After a 3 s countdown the gates open and the 30 s round clock runs. The round ends
/// when a team has nobody left standing: the other team scores a point. If the clock runs
/// out first, nobody scores and the round is replayed. Every 3 points a team moves up to the
/// next weapon: pistols, shotguns, shocks, SMGs, burst, rockets, lasers. First to 21 wins.
/// The weapon pickups are hidden; health, thrust and drop shield pickups stay.
/// The dead stay down until the next round and get a free camera (Hd2PlayerDeath).
///
/// After each round the announcer calls the scoring team and the score, winner's points
/// first ("Red Team Scores, five, three"), from clips in Resources/Audio/Elimination.
///
/// Online (Hd2Session) the server runs the rounds for everyone and publishes them on
/// Hd2NetMatch; each client follows that instead of keeping its own clock. A player's
/// own headset says whether they are still standing (Hd2NetPlayer.ReportedAlive), and the
/// server counts those. Online matches have no bots yet, and wait until both teams have
/// a player. Blitz Ace is offline only for now (kills are not shared yet).
/// </summary>
public class Hd2Elimination : MonoBehaviour
{
    public const int PointsToWin = 21;
    public const int PointsPerWeapon = 3;
    public const float RoundSeconds = 30f;
    public const float CountdownSeconds = 3f;
    public const float BetweenRoundsSeconds = 3f;

    /// <summary>An Elimination match is running in this scene.</summary>
    public static bool Active { get; private set; }
    /// <summary>Fighters who die stay down until the next round.</summary>
    public static bool HoldsDead => Active;
    public static int RedPoints { get; private set; }
    public static int BluePoints { get; private set; }
    /// <summary>Shown under the HUD clock until the next round (DRAW when time runs out).</summary>
    public static string HudNote { get; private set; }
    public static readonly string[] WeaponNames = { "Pistols", "Shotguns", "Shocks", "SMGs", "Burst", "Rockets", "Lasers" };

    enum Phase { Starting, Arming, Seating, Countdown, Live, Between, Over }

    /// <summary>How long GO! stays in the middle of the HUD after the gates open.</summary>
    const float GoShownSeconds = 1f;

    static Hd2Elimination current;

    // ---- Blitz Ace: one fighter kills the whole other team in a round ----
    // Enemy kills per fighter this round, and each team's size at GO.
    readonly Dictionary<Hd2Health, int> roundKills = new Dictionary<Hd2Health, int>();
    int redAtGo;
    int blueAtGo;
    static readonly Color AceGold = new Color(1f, 0.84f, 0.35f, 1f);
    Phase phase = Phase.Starting;
    float phaseEndsAt;

    // ---- Online ----
    const string WaitingNote = "WAITING FOR PLAYERS";
    // Rounds begun (server and offline), or the server's round last followed (client).
    int round;
    int followedRound = -1;
    bool botsPulled;
    float goShownUntil = -1f;
    AudioSource voice;
    AudioClip buzzer;
    AudioClip countdownClip;
    // Its own source: the announcer stops its source before each queued line, which would
    // cut the countdown off when a score call runs into the next round.
    AudioSource countdownSource;

    /// <summary>
    /// The round is being set up or counting down: fighters stay in place until GO.
    /// </summary>
    public static bool HoldingForGo
    {
        get
        {
            if (!Active || current == null)
                return false;
            Phase p = current.phase;
            return p == Phase.Starting || p == Phase.Arming || p == Phase.Seating || p == Phase.Countdown;
        }
    }

    /// <summary>Seconds until GO, while holding for it. 0 once the round is live.</summary>
    public static float SecondsToGo
    {
        get
        {
            if (!HoldingForGo)
                return 0f;
            if (current.phase != Phase.Countdown)
                return CountdownSeconds;
            return Mathf.Max(0f, current.phaseEndsAt - Time.time);
        }
    }

    /// <summary>
    /// A gun with this charge time must not start charging yet: it would be full before GO.
    /// A trigger held through the countdown starts charging chargeSeconds before GO, so the
    /// charge is ready the moment shots are allowed.
    /// </summary>
    public static bool ChargeWaits(float chargeSeconds)
    {
        return HoldingForGo && SecondsToGo > Mathf.Max(0f, chargeSeconds);
    }

    /// <summary>"3", "2", "1" during the countdown, then "GO!" briefly. Null otherwise.</summary>
    public static string CountdownText
    {
        get
        {
            if (!Active || current == null)
                return null;
            if (current.phase == Phase.Countdown)
                return Mathf.Clamp(Mathf.CeilToInt(current.phaseEndsAt - Time.time), 1, Mathf.CeilToInt(CountdownSeconds)).ToString();
            if (current.phase == Phase.Live && Time.time < current.goShownUntil)
                return "GO!";
            return null;
        }
    }
    readonly System.Func<Transform, bool>[] weapons = new System.Func<Transform, bool>[7];

    void Awake()
    {
        Active = true;
        current = this;
        Hd2MatchStats.EnemyKilled += OnEnemyKilled;
        RedPoints = 0;
        BluePoints = 0;
        voice = gameObject.AddComponent<AudioSource>();
        Hd2Audio.Route(voice, Hd2Audio.Channel.Announcer);
        voice.playOnAwake = false;
        voice.spatialBlend = 0f;
        buzzer = Resources.Load<AudioClip>("Audio/Buzzer");
        countdownClip = Resources.Load<AudioClip>("Audio/CountdownGo");
        countdownSource = gameObject.AddComponent<AudioSource>();
        Hd2Audio.Route(countdownSource, Hd2Audio.Channel.Announcer);
        countdownSource.playOnAwake = false;
        countdownSource.spatialBlend = 0f;
        countdownSource.clip = countdownClip;
        HudNote = null;
        HideWeaponPickups();
    }

    void OnDestroy()
    {
        Active = false;
        if (current == this)
            current = null;
        Hd2MatchStats.EnemyKilled -= OnEnemyKilled;
        Hd2GrayscaleFeature.Active = false;
    }

    // Elimination's own content has no weapon pickups. The round weapons come from the
    // map's weapon pickups wherever they are, switched off or not (on a multi-mode map they
    // sit under Team Death Match, which is off). An old single-mode map's WeaponPickups
    // folder is switched off here.
    void HideWeaponPickups()
    {
        weapons[1] = Source<Hd2ShotgunPickup>(p => p.GiveTo);
        weapons[2] = Source<Hd2ShocksPickup>(p => p.GiveTo);
        weapons[3] = Source<Hd2SmgPickup>(p => p.GiveTo);
        weapons[4] = Source<Hd2BurstPickup>(p => p.GiveTo);
        weapons[5] = Source<Hd2RocketPickup>(p => p.GiveTo);
        weapons[6] = Source<Hd2LaserPickup>(p => p.GiveTo);

        GameObject folder = FindFolder("WeaponPickups");
        if (folder != null)
            folder.SetActive(false);
    }

    static System.Func<Transform, bool> Source<T>(System.Func<T, System.Func<Transform, bool>> give) where T : Component
    {
        T pickup = FindFirstObjectByType<T>(FindObjectsInactive.Include);
        return pickup != null ? give(pickup) : null;
    }

    static GameObject FindFolder(string name)
    {
        var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        var roots = scene.GetRootGameObjects();
        for (int i = 0; i < roots.Length; i++)
        {
            Transform found = Find(roots[i].transform, name);
            if (found != null)
                return found.gameObject;
        }

        return null;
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

    public static int WeaponOf(Hd2Team team)
    {
        int points = team == Hd2Team.Red ? RedPoints : team == Hd2Team.Blue ? BluePoints : 0;
        return Mathf.Clamp(points / PointsPerWeapon, 0, WeaponNames.Length - 1);
    }

    void Update()
    {
        if (Hd2Session.Online)
        {
            PullBots();
            if (!Hd2Session.Hosting)
            {
                if (Hd2NetMatch.Following)
                    Follow();
                else
                    HudNote = WaitingNote;
                return;
            }
        }

        switch (phase)
        {
            case Phase.Starting:
                // First frame: Hd2Shootout has filled and placed the teams.
                // Online, the server waits for a player on each team.
                if (Hd2Session.Online && !RoomReady())
                {
                    if (HudNote != WaitingNote)
                    {
                        HudNote = WaitingNote;
                        Publish(Phase.Starting, 0f);
                    }
                    Show(RoundSeconds);
                    break;
                }
                BeginRound();
                break;

            // The reset's old guns are only removed at the end of the frame, and a hand
            // that still holds, say, a shotgun refuses another one. So the round weapons
            // go in one frame after the reset, and bots line them up one frame after that.
            case Phase.Arming:
                ArmEveryone();
                phase = Phase.Seating;
                break;

            case Phase.Seating:
                SeatBots();
                phase = Phase.Countdown;
                phaseEndsAt = Time.time + CountdownSeconds;
                PlayCountdown();
                Publish(Phase.Countdown, CountdownSeconds);
                break;

            case Phase.Countdown:
                Show(RoundSeconds);
                if (Time.time >= phaseEndsAt)
                {
                    OpenGates(RoundSeconds);
                    Publish(Phase.Live, RoundSeconds);
                }
                break;

            case Phase.Live:
                Show(phaseEndsAt - Time.time);
                CountAlive(out int red, out int blue);
                if (red == 0 || blue == 0)
                    EndRound(red > 0 ? Hd2Team.Red : blue > 0 ? Hd2Team.Blue : Hd2Team.None);
                else if (Time.time >= phaseEndsAt)
                    EndRound(Hd2Team.None);
                break;

            case Phase.Between:
                if (Time.time < phaseEndsAt)
                    break;
                if (Hd2Session.Online && !RoomReady())
                {
                    phase = Phase.Starting;
                    break;
                }
                BeginRound();
                break;
        }
    }

    void PlayCountdown()
    {
        if (countdownClip == null)
            return;
        countdownSource.Stop();
        countdownSource.Play();
    }

    void OpenGates(float roundSeconds)
    {
        Hd2SpawnField.SetLocked(false);
        ShowBaseShields(false);
        phase = Phase.Live;
        phaseEndsAt = Time.time + roundSeconds;
        goShownUntil = Time.time + GoShownSeconds;
        roundKills.Clear();
        CountAlive(out redAtGo, out blueAtGo);
    }

    // ---- Online ----

    // Online matches are players only for now: every bot leaves the match.
    void PullBots()
    {
        if (botsPulled)
            return;
        botsPulled = true;
        var bots = FindObjectsByType<Hd2EnemyBot>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < bots.Length; i++)
        {
            if (bots[i] != null)
                bots[i].PullFromMatch();
        }
    }

    /// <summary>Online: the room has at least one player on each team (needed to play).</summary>
    public static bool RoomReady()
    {
        bool red = false;
        bool blue = false;
        var players = Hd2NetPlayer.All;
        for (int i = 0; i < players.Count; i++)
        {
            if (players[i] == null)
                continue;
            if (players[i].team == Hd2Team.Red)
                red = true;
            else if (players[i].team == Hd2Team.Blue)
                blue = true;
        }

        return red && blue;
    }

    void Publish(Phase published, float seconds, Hd2Team winner = Hd2Team.None)
    {
        if (Hd2NetMatch.Serving)
            Hd2NetMatch.Current.Publish(round, (byte)published, seconds, RedPoints, BluePoints, winner);
    }

    // A client plays the server's rounds: the same reset, arming, countdown, gates and
    // round call as offline, each step when the server's match reaches it.
    void Follow()
    {
        Hd2NetMatch match = Hd2NetMatch.Current;
        RedPoints = match.Red;
        BluePoints = match.Blue;
        Phase server = (Phase)match.Phase;

        if (server == Phase.Starting)
        {
            HudNote = WaitingNote;
            Show(RoundSeconds);
            return;
        }

        // A new round (the server starts each one at its countdown). A player who joins
        // mid-round joins in at once.
        if (match.Round != followedRound && (server == Phase.Countdown || server == Phase.Live))
        {
            followedRound = match.Round;
            BeginRound();
            return;
        }

        switch (phase)
        {
            case Phase.Arming:
                ArmEveryone();
                phase = Phase.Seating;
                break;

            case Phase.Seating:
                SeatBots();
                phase = Phase.Countdown;
                phaseEndsAt = Time.time + (server == Phase.Countdown ? match.SecondsLeft : 0f);
                // The 3, 2, 1, GO call plays only from the top, or it would end after GO.
                if (server == Phase.Countdown && match.SecondsLeft > CountdownSeconds - 0.4f)
                    PlayCountdown();
                break;

            case Phase.Countdown:
                if (server == Phase.Countdown)
                    phaseEndsAt = Time.time + match.SecondsLeft;
                Show(RoundSeconds);
                if (server == Phase.Live || server == Phase.Between || server == Phase.Over)
                    OpenGates(server == Phase.Live ? match.SecondsLeft : 0f);
                break;

            case Phase.Live:
                if (server == Phase.Live)
                {
                    phaseEndsAt = Time.time + match.SecondsLeft;
                    Show(match.SecondsLeft);
                }
                else if ((server == Phase.Between || server == Phase.Over) && match.Round == followedRound)
                    Present((Hd2Team)match.Winner);
                break;
        }
    }

    void Show(float timeLeft)
    {
        Hd2Shootout.ShowRound(RedPoints, BluePoints, timeLeft);
    }

    void BeginRound()
    {
        if (!Hd2NetMatch.Following)
            round++;
        ShowBaseShields(true);
        Hd2SpawnField.SetLocked(true);
        HudNote = null;
        Show(RoundSeconds);
        ClearShields();
        ResetPickups();
        CancelPlayerTravel();

        var players = FindObjectsByType<Hd2Locomotion>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < players.Length; i++)
        {
            Hd2Locomotion player = players[i];
            if (player == null)
                continue;
            // Back to the seat Hd2Shootout gave this player at the start, not the
            // nearest spawn point to wherever the last round ended.
            var death = player.GetComponent<Hd2PlayerDeath>();
            if (death != null)
                death.RecoverAtSpawn();
            else
                player.ReturnToBase();
        }

        var bots = FindObjectsByType<Hd2EnemyBot>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < bots.Length; i++)
        {
            Hd2EnemyBot bot = bots[i];
            if (bot == null)
                continue;
            bot.ReturnToBase();
            bot.ResetLoadout();
        }

        phase = Phase.Arming;
    }

    void ArmEveryone()
    {
        var players = FindObjectsByType<Hd2Locomotion>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < players.Length; i++)
        {
            if (players[i] != null)
                Arm(players[i].leftHand, players[i].rightHand, WeaponOf(players[i].team));
        }

        var bots = FindObjectsByType<Hd2EnemyBot>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < bots.Length; i++)
        {
            if (bots[i] != null)
                Arm(bots[i].LeftHand, bots[i].RightHand, WeaponOf(bots[i].team));
        }
    }

    static void SeatBots()
    {
        var bots = FindObjectsByType<Hd2EnemyBot>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < bots.Length; i++)
        {
            if (bots[i] != null)
                bots[i].SeatHands();
        }
    }

    // Deployed and held drop shields are gone at the start of every round.
    // Base shields close each round in until GO, then vanish: a lone survivor can't sit
    // in the base until the clock runs out to force a draw.
    readonly System.Collections.Generic.List<GameObject> baseShields = new System.Collections.Generic.List<GameObject>();

    void ShowBaseShields(bool on)
    {
        if (baseShields.Count == 0)
        {
            var fields = FindObjectsByType<Hd2SpawnField>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < fields.Length; i++)
            {
                if (fields[i] != null && fields[i].gameObject.scene == gameObject.scene)
                    baseShields.Add(fields[i].gameObject);
            }
        }

        for (int i = 0; i < baseShields.Count; i++)
        {
            if (baseShields[i] != null && baseShields[i].activeSelf != on)
                baseShields[i].SetActive(on);
        }
    }

    static void ClearShields()
    {
        var shields = FindObjectsByType<Hd2DropShield>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < shields.Length; i++)
        {
            if (shields[i] != null)
                Destroy(shields[i].gameObject);
        }
    }

    // Health, thrust and drop shield pickups are all ready again each round.
    static void ResetPickups()
    {
        var health = FindObjectsByType<Hd2HealthPickup>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < health.Length; i++)
            health[i].ResetForRound();
        var thrust = FindObjectsByType<Hd2ThrustPickup>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < thrust.Length; i++)
            thrust[i].ResetForRound();
        var shields = FindObjectsByType<Hd2DropShieldPickup>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < shields.Length; i++)
            shields[i].ResetForRound();
    }

    // Pistols come back with the reset; any later weapon replaces them in both hands.
    void Arm(Transform left, Transform right, int weapon)
    {
        if (weapon <= 0 || weapon >= weapons.Length || weapons[weapon] == null)
            return;
        if (right != null)
            weapons[weapon](right);
        if (left != null)
            weapons[weapon](left);
    }

    void CountAlive(out int red, out int blue)
    {
        red = 0;
        blue = 0;
        if (Hd2Session.Hosting)
        {
            // Online the server has no fighters of its own: each player's headset says
            // whether they are standing. One that has not reported this round yet is
            // still getting up at their base, so they count as standing.
            var net = Hd2NetPlayer.All;
            for (int i = 0; i < net.Count; i++)
            {
                if (net[i] == null)
                    continue;
                if (net[i].ReportedRound < round || net[i].ReportedAlive)
                    Tally(net[i].team, ref red, ref blue);
            }

            return;
        }

        var players = FindObjectsByType<Hd2Locomotion>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < players.Length; i++)
        {
            Hd2Health life = players[i] != null ? players[i].GetComponent<Hd2Health>() : null;
            if (life == null || life.IsDead)
                continue;
            Tally(players[i].team, ref red, ref blue);
        }

        var bots = FindObjectsByType<Hd2EnemyBot>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < bots.Length; i++)
        {
            if (bots[i] != null && bots[i].Alive)
                Tally(bots[i].team, ref red, ref blue);
        }
    }

    static void Tally(Hd2Team team, ref int red, ref int blue)
    {
        if (team == Hd2Team.Red)
            red++;
        else if (team == Hd2Team.Blue)
            blue++;
    }

    // Round over or reset: nobody keeps flying, grinding or aiming a thrust into the next round.
    static void CancelPlayerTravel()
    {
        var players = FindObjectsByType<Hd2Locomotion>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < players.Length; i++)
        {
            if (players[i] != null)
                players[i].CancelTravelAndAim();
        }
    }

    void OnEnemyKilled(Hd2Health victim, Hd2Health killer)
    {
        if (phase != Phase.Live || killer == null)
            return;
        roundKills.TryGetValue(killer, out int kills);
        roundKills[killer] = kills + 1;
    }

    // The winner who, alone, killed every member the other team had at GO (two or more).
    Hd2Health FindAce(Hd2Team winner)
    {
        if (winner == Hd2Team.None)
            return null;
        int loserCount = winner == Hd2Team.Red ? blueAtGo : redAtGo;
        if (loserCount < 2)
            return null;
        foreach (var entry in roundKills)
        {
            if (entry.Key != null && entry.Value >= loserCount && Hd2SpawnField.TeamOf(entry.Key) == winner)
                return entry.Key;
        }

        return null;
    }

    void EndRound(Hd2Team winner)
    {
        if (winner == Hd2Team.Red)
            RedPoints++;
        else if (winner == Hd2Team.Blue)
            BluePoints++;
        Present(winner);
        if (phase == Phase.Over)
            Publish(Phase.Over, 0f, winner);
        else
            Publish(Phase.Between, BetweenRoundsSeconds, winner);
    }

    // The round is decided and the points are counted: stop the round and call it. Online
    // clients run this when the server's round ends, with the server's points.
    void Present(Hd2Team winner)
    {
        // Guns go quiet the moment the round is decided, until the next round's GO.
        Hd2SpawnField.SetLocked(true);
        CancelPlayerTravel();
        Show(0f);

        // A Blitz Ace is called first, then the usual score call.
        Hd2Health ace = Hd2Session.Online ? null : FindAce(winner);
        if (ace != null)
        {
            Hd2MatchStats.NameAndColor(ace, out string aceName, out Color aceColor);
            Hd2Hud.Announce("BLITZ ACE!", aceName, AceGold, aceColor);
        }

        if (RedPoints >= PointsToWin || BluePoints >= PointsToWin)
        {
            phase = Phase.Over;
            // The winning point is announced only as "Red/Blue Team Wins".
            string champ = winner == Hd2Team.Red ? "Red" : "Blue";
            if (ace != null)
                Announce("BlitzAce", champ + "Wins");
            else
                Announce(champ + "Wins");
            Hd2Shootout.DeclareWinner(winner);
            return;
        }

        if (winner == Hd2Team.None)
        {
            HudNote = "DRAW";
            if (buzzer != null)
                voice.PlayOneShot(buzzer);
            Queue("RoundDraw");
        }
        else
        {
            string team = winner == Hd2Team.Red ? "Red" : "Blue";
            int mine = winner == Hd2Team.Red ? RedPoints : BluePoints;
            int theirs = winner == Hd2Team.Red ? BluePoints : RedPoints;
            // "Red Team Scores ... five ... three": the round winner's score first.
            if (ace != null)
                Announce("BlitzAce", team + "Scored", "Number" + mine, "Number" + theirs);
            else
                Announce(team + "Scored", "Number" + mine, "Number" + theirs);
            if (mine == PointsToWin - 1)
                Queue("MatchPoint" + team);
        }

        phase = Phase.Between;
        phaseEndsAt = Time.time + BetweenRoundsSeconds;
    }

    // ---- Announcer ----
    // Clips in Resources/Audio/Elimination: RedScored, BlueScored, Number0..Number20, and
    // (when recorded) MatchPointRed, MatchPointBlue, RoundDraw, RedWins, BlueWins. Missing
    // clips are skipped. Each clip starts as soon as the one before stops speaking, so the
    // silence recorded at the end of a clip doesn't leave gaps.

    const float LineGap = 0.08f;
    readonly Queue<AudioClip> lines = new Queue<AudioClip>();
    static readonly Dictionary<AudioClip, float> spoken = new Dictionary<AudioClip, float>();
    float nextLineAt;

    void Announce(params string[] names)
    {
        lines.Clear();
        nextLineAt = 0f;
        for (int i = 0; i < names.Length; i++)
            Queue(names[i]);
    }

    void Queue(string name)
    {
        AudioClip clip = Resources.Load<AudioClip>("Audio/Elimination/" + name);
        if (clip != null)
            lines.Enqueue(clip);
    }

    void LateUpdate()
    {
        if (lines.Count == 0 || voice == null || Time.time < nextLineAt)
            return;
        AudioClip clip = lines.Dequeue();
        voice.Stop();
        voice.clip = clip;
        voice.Play();
        nextLineAt = Time.time + SpokenLength(clip) + LineGap;
    }

    // Seconds until the clip's last audible sample, measured once per clip.
    static float SpokenLength(AudioClip clip)
    {
        if (spoken.TryGetValue(clip, out float known))
            return known;

        float length = clip.length;
        if (clip.loadState != AudioDataLoadState.Loaded)
            clip.LoadAudioData();
        int channels = Mathf.Max(1, clip.channels);
        var data = new float[clip.samples * channels];
        if (clip.loadState == AudioDataLoadState.Loaded && clip.GetData(data, 0))
        {
            for (int i = data.Length - 1; i >= 0; i--)
            {
                if (Mathf.Abs(data[i]) > 0.02f)
                {
                    length = Mathf.Min(clip.length, (i / channels) / (float)clip.frequency + 0.05f);
                    break;
                }
            }
        }

        spoken[clip] = length;
        return length;
    }
}
