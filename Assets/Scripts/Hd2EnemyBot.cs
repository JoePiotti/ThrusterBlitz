using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public enum Hd2PayloadRole
{
    None = 0,
    Ride = 1,
    Defend = 2,
    Stop = 3
}

public enum Hd2BotDifficulty
{
    Hard = 0,
    Easy = 1,
    Medium = 2
}

/// <summary>
/// Deathmatch bot. Wanders until it sees an enemy or takes a hit, then shoots the body
/// while sprinting, strafing, or blitzing. Walk, blitz, and guns match the player.
/// Hard keeps that pace. Easy and medium use the same logic, slowed by the pace table.
/// A jump spends thrust the same way a player's does, and the meter refills only
/// while the bot is not sprinting. Combat sidesteps are a little slower than a player sprint.
/// With domination on, the same body holds a point, walks to a weak or contested one,
/// fights, and falls back to heal.
/// </summary>
[DefaultExecutionOrder(-50)]
public partial class Hd2EnemyBot : MonoBehaviour
{
    public GameObject robotPrefab;
    public GameObject pistolModel;
    public Color bodyColor = Color.white;
    [Tooltip("Spawn shields of this team let this bot through.")]
    public Hd2Team team;
    [Tooltip("Picked from the bot name pool for this difficulty when the bot boots.")]
    public string displayName = "bot";
    bool named;

    /// <summary>Name with the BOT clan tag, as shown on nameplates and the scoreboard.</summary>
    public string FullName
    {
        get
        {
            EnsureName();
            return Hd2Identity.Format(Hd2Identity.BotClan, displayName);
        }
    }

    /// <summary>Takes a name from this difficulty's pool the first time it is needed.</summary>
    public void EnsureName()
    {
        if (named)
            return;
        named = true;
        displayName = Hd2BotNames.Take(difficulty);
    }
    public bool useBodyColor;
    [Tooltip("Rome domination. Holds and walks points, fights enemies, and falls back to heal.")]
    public bool domination;
    [Tooltip("Payload match. The bot walks to one of the four points nearest the cart, or onto the cart.")]
    public Hd2PayloadRole payloadRole;
    Hd2Poi payloadPoi;
    bool payloadGoalOnCart;
    bool payloadGoalReady;
    bool payloadRailRide;
    float payloadGoalUntil;
    float payloadClosestGap = float.MaxValue;
    float payloadProgressAt;
    Transform returnFire;
    [Tooltip("0 walks to the nearest point. Higher values prefer a contested or enemy-held point.")]
    public float objectiveWeight = 1f;
    [Tooltip("Leaves the fight when health falls to this fraction of max.")]
    public float retreatFraction = 0.34f;
    [Tooltip("Health restored each second while falling back.")]
    public float retreatHealPerSecond = 8f;
    [Tooltip("Tie break so this bot leans toward one point.")]
    public string pointBias = "A";
    [Tooltip("Which reserved spawn of this team this bot uses.")]
    public int spawnSlot;
    [Tooltip("Hard is the original pace. Easy and medium move, turn, react, and shoot slower.")]
    public Hd2BotDifficulty difficulty = Hd2BotDifficulty.Hard;

    static readonly Hd2Poi[] poiNear = new Hd2Poi[4];
    static readonly float[] poiNearDist = new float[4];
    static Component[] cachedWeapons;
    static bool weaponListReady;

    const float WalkSpeed = 2.5f;
    const float ObjectiveSpeed = 6.5f;
    const float SidestepSpeed = 4.6f;
    const float BlitzSpeed = 30f;
    const float BlitzRange = 13f;
    const float BlitzHop = 0.5f;
    float travelHop = BlitzHop;

    // A blitz down off a ledge arcs higher, so it clears the ledge's lip instead of
    // flying through it.
    static float HopFor(Vector3 from, Vector3 to)
    {
        return BlitzHop + Mathf.Max(0f, from.y - to.y) * 0.6f;
    }
    const float GrindSpeed = 8f;
    const float SeeRange = 20f;
    const float SeeHalfAngle = 15f;
    const float AimError = 6.5f;
    // Arms only reach this far off the body's facing, left/right and up/down.
    // Past it the bot has to turn (yaw) or back up (pitch) to get the shot.
    const float AimReachDegrees = 75f;
    const float ChestHeight = 1.2f;
    const float NoticeDelay = 0.4f;
    const float DropCombatRange = 30f;
    const float RagdollSeconds = 5f;
    const float TurnStep = 45f;
    const float TurnRate = 120f;

    struct Pace
    {
        public float move;
        public float notice;
        public float fire;
        public float turn;
    }

    // Hard is the first row and keeps the speeds, 120 deg/s turn, 0.4s notice, and shot gaps.
    // Easy and medium keep the same logic. Move, turn, and fire are multipliers. Notice is seconds.
    static readonly Pace[] paces =
    {
        new Pace { move = 1f, notice = NoticeDelay, fire = 1f, turn = 1f },
        new Pace { move = 0.55f, notice = 0.8f, fire = 0.55f, turn = 0.55f },
        new Pace { move = 0.75f, notice = 0.6f, fire = 0.75f, turn = 0.75f }
    };

    static Pace PaceFor(Hd2BotDifficulty level)
    {
        int index = (int)level;
        if ((uint)index >= (uint)paces.Length)
            return paces[0];
        return paces[index];
    }

    float MoveAt(float hardSpeed)
    {
        float scale = PaceFor(difficulty).move;
        if (scale < 1f)
            return hardSpeed * scale;
        return hardSpeed;
    }

    float TurnAt(float hardRate)
    {
        float scale = PaceFor(difficulty).turn;
        if (scale < 1f)
            return hardRate * scale;
        return hardRate;
    }

    float NoticeAt()
    {
        if (difficulty == Hd2BotDifficulty.Hard)
            return NoticeDelay;
        return PaceFor(difficulty).notice;
    }

    // Every bot waits this much longer between shots than its difficulty pace alone gives.
    const float BotFireSlowdown = 1.5f;

    float GapAt(float hardGap)
    {
        float fire = PaceFor(difficulty).fire / BotFireSlowdown;
        if (fire > 0f && fire < 1f)
            return hardGap / fire;
        return hardGap;
    }

    public static float FireScaleOf(Component gun)
    {
        if (gun == null)
            return 1f;
        Hd2EnemyBot bot = gun.GetComponentInParent<Hd2EnemyBot>();
        if (bot == null)
            return 1f;
        return PaceFor(bot.difficulty).fire / BotFireSlowdown;
    }

    public int ReplaceRank
    {
        get
        {
            if (difficulty == Hd2BotDifficulty.Easy)
                return 0;
            if (difficulty == Hd2BotDifficulty.Medium)
                return 1;
            return 2;
        }
    }

    const float JumpGravity = 15f;
    const float JumpAccelGs = 3f;
    const float JumpMaxTime = 0.3f;
    const float JumpThrustPerSecond = 1f;

    enum Mode
    {
        Wander,
        Combat
    }

    enum WanderKind
    {
        Walk,
        Rail,
        Blitz,
        Pickup,
        Turn
    }

    enum CombatKind
    {
        Sprint,
        Blitz,
        Strafe
    }

    CharacterController body;
    Hd2Health health;
    Hd2ThrustMeter meter;
    Transform rightHand;
    Transform leftHand;
    Transform eye;
    readonly List<Transform> seen = new List<Transform>();
    readonly Transform[] fightChoices = new Transform[12];
    readonly float[] fightDistance = new float[12];
    readonly int[] fightShooters = new int[12];
    readonly bool[] fightOnPoint = new bool[12];
    int fightCount;
    static readonly RaycastHit[] sightHits = new RaycastHit[32];
    static readonly RaycastHit[] stepHits = new RaycastHit[8];
    // Floor, water, and wall probes run one at a time. RaycastAll allocated a new array on every
    // probe, and a control-point match keeps every bot doing that for the whole clock.
    static readonly RaycastHit[] probeHits = new RaycastHit[96];
    static readonly Collider[] platformHits = new Collider[32];
    static readonly Hd2Locomotion[] huntPlayers = new Hd2Locomotion[8];
    static int huntPlayerCount;
    static float huntPlayerAt;
    readonly List<Hd2Smg> heldSmgs = new List<Hd2Smg>(4);
    readonly List<Hd2LaserPistol> heldLasers = new List<Hd2LaserPistol>(4);
    readonly List<Hd2Pistol> heldPistols = new List<Hd2Pistol>(4);
    readonly List<Hd2Shotgun> heldShotguns = new List<Hd2Shotgun>(2);
    readonly List<Hd2Shocks> heldShocks = new List<Hd2Shocks>(2);
    readonly List<Hd2BurstPistol> heldBursts = new List<Hd2BurstPistol>(2);
    readonly List<Hd2RocketLauncher> heldRockets = new List<Hd2RocketLauncher>(2);
    Mode mode = Mode.Wander;
    WanderKind wander = WanderKind.Walk;
    CombatKind combat = CombatKind.Sprint;

    // How a bot fights depends on what it holds: shotguns rush in close, rockets take the
    // high ground and aim at the feet, shocks charge orbs at the feet or tap bolts at the body.
    enum GunStyle
    {
        Standard,
        Shotgun,
        Rockets,
        Shocks
    }

    const float ShotgunReach = 15f;
    GunStyle gunStyle = GunStyle.Standard;
    float gunStyleAt;
    float nextRushAt;
    float nextShockChargeAt;
    Transform target;
    bool boardingBeforeGo;
    Hd2DropShield shelter;
    float lostTargetAt = -1f;

    public Transform CombatTarget => mode == Mode.Combat ? target : null;
    Vector3 moveDir = Vector3.forward;
    Vector3 smoothedMove;
    Vector3 mapCenter;
    float playRadius;
    bool hasCenter;
    float modeUntil;
    float verticalVelocity;
    float fallTime;
    bool jumpBoosting;
    float jumpTime;
    float lastMovedAt;
    Vector3 stuckAnchor;
    float stuckSince;
    float nextPump;
    float nextPistolFire;
    float strafeFlipAt;
    int strafeSign = 1;
    bool wallReversed;
    bool traveling;
    public bool IsBlitzing => traveling;

    /// <summary>Off the ground (a jump, a blitz or a fall) and not on a rail. Thrust does not refill then.</summary>
    public bool IsInAir => !grinding && (traveling || jumpBoosting || airborneTime > 0.15f);

    public bool OnRail(Hd2GrindRail rail)
    {
        return grinding && grindRail == rail;
    }

    public float RailDistance => grindDistance;

    public float RailDirection => grindSign;

    public void BoardFromRear(Vector3 deck)
    {
        bool keepGoing = !payloadGoalOnCart && GoalAheadOfCart();
        DismountRail();
        transform.position = deck;
        payloadRailRide = false;
        moveDir = Vector3.zero;
        if (keepGoing)
            BlitzOverFront();
    }
    public bool PassingFront { get; set; }
    static readonly List<Hd2EnemyBot> active = new List<Hd2EnemyBot>();
    static readonly Collider[] shieldTouch = new Collider[16];

    public static int ActiveCount => active.Count;

    public static Hd2EnemyBot ActiveAt(int index)
    {
        return active[index];
    }

    public bool HitsShield(Hd2Payload cart)
    {
        if (body == null)
            return false;

        Vector3 up = transform.up;
        Vector3 center = transform.TransformPoint(body.center);
        float half = Mathf.Max(body.height * 0.5f - body.radius, 0f);
        float radius = Mathf.Max(0.05f, body.radius + body.skinWidth);
        int count = Physics.OverlapCapsuleNonAlloc(center - up * half, center + up * half, radius, shieldTouch, ~0, QueryTriggerInteraction.Collide);
        for (int i = 0; i < count; i++)
        {
            Collider collider = shieldTouch[i];
            if (collider == null)
                continue;
            if (!collider.TryGetComponent(out Hd2PayloadFront front))
                continue;
            if (cart == null || front.payload == cart)
                return true;
        }

        return false;
    }
    Vector3 travelStart;
    Vector3 travelEnd;
    float travelElapsed;
    Hd2GrindRail travelRail;
    float travelSign = 1f;
    bool grinding;
    Hd2GrindRail grindRail;
    float grindDistance;
    float grindSign = 1f;
    Component pickup;
    float lastHealth = 60f;
    bool combatBlitzSent;
    Transform upperL;
    Transform foreL;
    Transform handL;
    Transform upperR;
    Transform foreR;
    Transform handR;
    Hd2GripHand gripHandL;
    Hd2GripHand gripHandR;
    float tipReachL = 0.06f;
    float tipReachR = 0.06f;
    Vector3 tipLocalL = new Vector3(0f, 0.06f, 0f);
    Vector3 tipLocalR = new Vector3(0f, 0.06f, 0f);
    SkinnedMeshRenderer fistSkinR;
    SkinnedMeshRenderer fistSkinL;
    Vector3 fistLocalR;
    Vector3 fistLocalL;
    float fistAlongR = 0.12f;
    float fistAlongL = 0.12f;
    bool fistReadyR;
    bool fistReadyL;
    Transform thighL;
    Transform thighR;
    Transform shinL;
    Transform shinR;
    Transform footL;
    Transform footR;
    Transform toeL;
    Transform toeR;
    Quaternion restThighL;
    Quaternion restThighR;
    Quaternion restShinL;
    Quaternion restShinR;
    Quaternion restFootL;
    Quaternion restFootR;
    float gait;
    float gaitWeight;
    int turnSign;
    Vector3 aimDir;
    bool aimReady;
    bool aimOnTarget;
    Quaternion lastFacing;
    bool facingReady;
    float attackAt;
    Transform noticed;
    bool ragdolling;
    float killMarkUntil;
    Transform killMark;
    readonly List<Transform> poseBones = new List<Transform>();
    readonly List<Vector3> posePositions = new List<Vector3>();
    readonly List<Quaternion> poseRotations = new List<Quaternion>();
    readonly List<Rigidbody> ragdollBodies = new List<Rigidbody>();
    readonly List<CharacterJoint> ragdollJoints = new List<CharacterJoint>();
    readonly List<Collider> silencedGunColliders = new List<Collider>();
    bool retreating;
    Hd2TeamButton objective;
    float nextObjectiveAt;
    float nextHopAt;
    float nextPlatformAt;
    float huntRefreshAt;
    Transform huntTarget;
    Transform homeSpawn;
    Transform pressHand;
    bool pressingButton;
    AudioSource walkLoop;
    AudioSource grindLoop;
    AudioSource thrustLoop;
    AudioSource blitzSource;
    AudioSource landSource;
    AudioSource grindStartSource;
    bool wasGrinding;
    float airborneTime;
    ParticleSystem[] jumpExhaust;
    ParticleSystem[] blitzExhaust;
    float blitzSmokeUntil;
    bool blitzSmokeOn;
    ParticleSystem blitzTrail;
    bool jumpExhaustOn;

    bool booted;

    // Victory dance (winning team's bots, after the match ends).
    const float DanceBeatsPerSecond = 2f;
    bool dancing;
    float danceAt = -1f;
    float danceStart;
    float danceOffset;
    float danceYaw;
    Transform danceHips;
    Transform danceChest;
    Transform danceHead;
    Quaternion danceHipsRest;
    Quaternion danceChestRest;
    Quaternion danceHeadRest;

    void Start()
    {
        Boot();
    }

    public void Boot()
    {
        if (booted)
            return;
        booted = true;
        EnsureName();

        body = gameObject.AddComponent<CharacterController>();
        body.height = 1.8f;
        body.radius = 0.25f;
        body.center = new Vector3(0f, 0.95f, 0f);
        body.stepOffset = 0.5f;
        body.skinWidth = 0.02f;
        body.minMoveDistance = 0.001f;
        Hd2SpawnField.ApplyPass(this, body);

        health = gameObject.AddComponent<Hd2Health>();
        health.autoRespawn = false;
        health.Changed += OnHealth;
        meter = gameObject.AddComponent<Hd2ThrustMeter>();
        lastHealth = health.Health;

        var eyeObject = new GameObject("Eye");
        eyeObject.transform.SetParent(transform, false);
        eyeObject.transform.localPosition = new Vector3(0f, 1.45f, 0.1f);
        eye = eyeObject.transform;

        rightHand = MakeHand("RightHand", new Vector3(0.22f, 1.2f, 0.28f));
        leftHand = MakeHand("LeftHand", new Vector3(-0.22f, 1.2f, 0.28f));
        if (pistolModel != null)
        {
            GivePistol(rightHand, pistolModel);
            GivePistol(leftHand, pistolModel);
        }

        if (robotPrefab != null)
        {
            var robot = Instantiate(robotPrefab, transform);
            robot.name = "Body";
            robot.transform.localPosition = Vector3.zero;
            robot.transform.localRotation = Quaternion.identity;
            robot.transform.localScale = Vector3.one;
            Hd2RobotCleanup.StripImportedDevices(robot);
            var animators = robot.GetComponentsInChildren<Animator>(true);
            for (int i = 0; i < animators.Length; i++)
                animators[i].enabled = false;
            StandBody(robot.transform);
            FitHeight(robot.transform);
            Hd2PracticeBot.FitHitboxes(robot.transform);
            IgnoreOwnColliders(robot);
            BindLimbs(robot.transform);
            SeatHands();
            if (useBodyColor)
                TintRenderers(robot.transform, bodyColor);
            Hd2HeadPop.Prepare(robot.transform);
        }

        Transform headBone = FindNamed(transform, "Head");
        Hd2Nameplate.Attach(transform, headBone != null ? headBone : eye, health, () => FullName, () => team);

        Hd2VisionCone.Register(transform);
        var players = FindObjectsByType<Hd2Locomotion>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < players.Length; i++)
        {
            if (players[i] != null)
                Hd2VisionCone.Register(players[i].transform);
        }

        CacheCenter();
        CacheHome();
        CreateBodyAudio();
        EnterWander();
        lastMovedAt = Time.time;
        stuckAnchor = transform.position;
        stuckSince = Time.time;
    }

    void CreateBodyAudio()
    {
        walkLoop = LoopVoice("Audio/RobotWalk", Hd2Locomotion.WalkVolume);
        grindLoop = LoopVoice("Audio/RailGrindLoop", 0.5f);
        thrustLoop = LoopVoice("Audio/JumpThrust", 1f);
        blitzSource = ShotVoice("Audio/RobotBlitz");
        landSource = ShotVoice("Audio/RobotLand");
        grindStartSource = ShotVoice("Audio/RailGrindStart");
    }

    AudioSource LoopVoice(string path, float volume)
    {
        AudioClip clip = Resources.Load<AudioClip>(path);
        if (clip == null)
            return null;

        var source = gameObject.AddComponent<AudioSource>();
        source.clip = clip;
        source.loop = true;
        source.playOnAwake = false;
        source.volume = volume;
        PlaceVoice(source);
        return source;
    }

    AudioSource ShotVoice(string path)
    {
        AudioClip clip = Resources.Load<AudioClip>(path);
        if (clip == null)
            return null;

        var source = gameObject.AddComponent<AudioSource>();
        source.clip = clip;
        source.loop = false;
        source.playOnAwake = false;
        PlaceVoice(source);
        return source;
    }

    static void PlaceVoice(AudioSource source)
    {
        source.spatialBlend = 1f;
        source.dopplerLevel = 0f;
        source.rolloffMode = AudioRolloffMode.Linear;
        source.minDistance = 2f;
        source.maxDistance = 14f;
    }

    void UpdateBodyAudio()
    {
        bool dead = health != null && health.IsDead;
        bool walking = !dead && !traveling && !grinding && body != null && body.enabled && body.isGrounded
            && moveDir.sqrMagnitude > 0.04f;
        SetLoop(walkLoop, walking);
        if (walking && walkLoop != null)
        {
            bool fast = (mode == Mode.Combat && combat == CombatKind.Sprint)
                || (domination && mode == Mode.Wander && !retreating);
            walkLoop.pitch = fast ? 1.55f : 1f;
            walkLoop.volume = Hd2Locomotion.WalkVolume;
        }

        bool onRail = !dead && grinding && grindRail != null;
        // One shot as the bot lands on a rail; the loop then runs for the whole grind.
        if (onRail && !wasGrinding && grindStartSource != null && grindStartSource.clip != null)
            grindStartSource.PlayOneShot(grindStartSource.clip, 0.8f);
        wasGrinding = onRail;
        SetLoop(grindLoop, onRail);
        // The thrust sound only while a jump boosts or a blitz puffs its smoke, like a player.
        SetLoop(thrustLoop, !dead && (jumpBoosting || Time.time < blitzSmokeUntil));
        SetJumpExhaust(!dead && jumpBoosting);
        SetBlitzSmoke(!dead && Time.time < blitzSmokeUntil);
        if (dead)
        {
            airborneTime = 0f;
            return;
        }

        bool airborne = !traveling && !grinding && body != null && body.enabled && !body.isGrounded;
        if (airborne)
        {
            airborneTime += Time.deltaTime;
            return;
        }

        if (airborneTime > 0.2f && landSource != null && landSource.clip != null)
            landSource.PlayOneShot(landSource.clip, 0.85f);
        airborneTime = 0f;
    }

    void SetBlitzSmoke(bool playing)
    {
        if (playing == blitzSmokeOn)
            return;
        if (playing && blitzExhaust == null)
        {
            Transform robot = transform.Find("Body");
            if (robot == null)
                return;
            blitzExhaust = Hd2Locomotion.BuildBlitzExhaust(robot);
        }

        Hd2Locomotion.DriveJumpExhaust(blitzExhaust, playing);
        blitzSmokeOn = playing;
    }

    void SetJumpExhaust(bool playing)
    {
        if (playing == jumpExhaustOn && jumpExhaust != null)
            return;

        if (playing && jumpExhaust == null)
        {
            Transform robot = transform.Find("Body");
            if (robot == null)
                return;
            jumpExhaust = Hd2Locomotion.BuildJumpExhaust(robot);
        }

        if (jumpExhaust == null)
            return;

        Hd2Locomotion.DriveJumpExhaust(jumpExhaust, playing);
        jumpExhaustOn = playing;
    }

    static void SetLoop(AudioSource source, bool play)
    {
        if (source == null)
            return;
        if (play)
        {
            if (!source.isPlaying)
                source.Play();
        }
        else if (source.isPlaying)
            source.Stop();
    }

    /// <summary>
    /// Round reset. Clears a ragdoll and stands the bot on its base spawn.
    /// </summary>
    void OnControllerColliderHit(ControllerColliderHit hit)
    {
        // The bot's own limb and gun colliders are ignored at setup, but Unity drops that
        // ignore whenever the controller is switched off and on (every spawn and teleport
        // does that). The controller then stood on the bot's own feet and walked off ledges
        // on air, sinking only as the walk cycle moved the feet. Ignore it again on touch.
        if (body != null && hit.collider != null && hit.collider != body
            && hit.collider.transform.IsChildOf(transform))
        {
            Physics.IgnoreCollision(body, hit.collider, true);
        }
    }

    public Transform RightHand => rightHand;
    public Transform LeftHand => leftHand;
    public bool Alive => health != null && !health.IsDead;

    /// <summary>Back to two pistols with full magazines (Elimination round start).</summary>
    public void ResetLoadout()
    {
        RestorePistols();
    }

    public void ReturnToBase()
    {
        ArmSpawnBurst();
        StopAllCoroutines();
        Hd2Dissolve.Restore(dissolved);
        HideForRespawn(false);
        Hd2HeadPop.Restore(transform);
        if (ragdolling)
        {
            FreezeRagdoll();
            for (int i = ragdollJoints.Count - 1; i >= 0; i--)
            {
                if (ragdollJoints[i] != null)
                    Destroy(ragdollJoints[i]);
            }

            ragdollJoints.Clear();
            RestorePose();
            for (int i = ragdollBodies.Count - 1; i >= 0; i--)
            {
                if (ragdollBodies[i] != null)
                    Destroy(ragdollBodies[i]);
            }

            ragdollBodies.Clear();
            RestoreGunColliders();
            ragdolling = false;
        }

        retreating = false;
        if (homeSpawn == null)
            CacheHome();
        if (health != null)
        {
            health.Respawn();
            lastHealth = health.Health;
        }

        if (homeSpawn != null)
        {
            if (body != null)
                body.enabled = false;
            transform.SetPositionAndRotation(homeSpawn.position, homeSpawn.rotation);
            if (body != null)
                body.enabled = true;
            if (health != null)
                health.RememberSpawn();
        }

        ApplyBodyColor();
        EnterWander();
        lastMovedAt = Time.time;
    }

    Transform MakeHand(string handName, Vector3 local)
    {
        var hand = new GameObject(handName);
        hand.transform.SetParent(transform, false);
        hand.transform.localPosition = local;
        hand.transform.localRotation = Quaternion.identity;
        return hand.transform;
    }

    void GivePistol(Transform hand, GameObject model)
    {
        var gun = Instantiate(model, hand);
        gun.name = "Pistol";
        gun.transform.localPosition = new Vector3(0f, 0.01f, 0.05f);
        gun.SetActive(false);
        var pistol = gun.AddComponent<Hd2Pistol>();
        pistol.hand = hand.name == "LeftHand" ? Hd2Pistol.Hand.Left : Hd2Pistol.Hand.Right;
        // Grip prefabs are left-handed; mirror the right-hand copy like the player's.
        if (pistol.hand == Hd2Pistol.Hand.Right && gun.GetComponent<Hd2GripPose>() != null)
            Hd2ShotgunPickup.MirrorGrip(gun.transform);
        Transform muzzle = FindNamed(gun.transform, "Muzzle");
        if (muzzle != null)
            pistol.muzzle = muzzle;

        gun.SetActive(true);
    }

    // Fists moved onto the robot's hand bones when its guns dropped at death (Hd2GunDrop).
    readonly List<Transform> droppedFists = new List<Transform>();

    // On death the guns fall free and each gun's fist stays on the robot's hand bone, so the
    // fist falls with the arm instead of stretching toward a gun left where the hand was.
    void DropGuns()
    {
        droppedFists.AddRange(Hd2GunDrop.Drop(GunOn(rightHand), handR, transform));
        droppedFists.AddRange(Hd2GunDrop.Drop(GunOn(leftHand), handL, transform));
    }

    void ClearDroppedFists()
    {
        for (int i = 0; i < droppedFists.Count; i++)
        {
            if (droppedFists[i] != null)
                Destroy(droppedFists[i].gameObject);
        }

        droppedFists.Clear();
    }

    void RestorePistols()
    {
        ClearDroppedFists();
        if (pistolModel == null)
            return;

        ClearGuns(rightHand);
        ClearGuns(leftHand);
        if (rightHand != null)
            GivePistol(rightHand, pistolModel);
        if (leftHand != null)
            GivePistol(leftHand, pistolModel);
        SeatOneHand(rightHand);
        SeatOneHand(leftHand);
    }

    static void ClearGuns(Transform hand)
    {
        if (hand == null)
            return;

        DestroyGuns<Hd2Smg>(hand);
        DestroyGuns<Hd2RocketLauncher>(hand);
        DestroyGuns<Hd2Shocks>(hand);
        DestroyGuns<Hd2LaserPistol>(hand);
        DestroyGuns<Hd2Shotgun>(hand);
        DestroyGuns<Hd2BurstPistol>(hand);
        DestroyGuns<Hd2Pistol>(hand);
    }

    static void DestroyGuns<T>(Transform hand) where T : Component
    {
        T[] guns = hand.GetComponentsInChildren<T>(true);
        for (int i = 0; i < guns.Length; i++)
        {
            if (guns[i] == null)
                continue;
            // Off the hand now: Destroy waits for the end of the frame, and until then the
            // old gun was still found on the hand and got the new gun's seating and fist fit.
            guns[i].gameObject.SetActive(false);
            guns[i].transform.SetParent(null, false);
            Object.Destroy(guns[i].gameObject);
        }
    }

    void OnHealth(Hd2Health current)
    {
        if (current.Health < lastHealth)
        {
            Transform attacker = FighterBody(current.LastAttacker);
            if (attacker != null && attacker != transform && !Friendly(attacker))
                AnswerFire(attacker);
        }

        if (current.Health <= 0f)
        {
            returnFire = null;
            answering = null;
            noticed = null;
            shelter = null;
            payloadGoalReady = false;
            StopMotion();
            if (body != null)
                body.enabled = false;
            lastHealth = current.maxHealth;
            if (!ragdolling)
                StartCoroutine(Die(current.LastAttacker, current.LastHitPoint));
            return;
        }

        lastHealth = current.Health;
    }

    // ---- Answering fire ----
    // A bot that isn't in a fight turns on whoever shoots it, from any distance and any side,
    // and keeps at them for a few seconds after their last hit. It gives up early once it has
    // turned and had no clear line to them for a moment. A bot already fighting someone in its normal
    // range ignores hits from farther away.
    const float AnswerSeconds = 6f;
    const float AnswerBlindSeconds = 1.5f;
    Transform answering;
    float answerUntil;
    float answerSeenAt;
    int answerFrame = -1;
    float huntClearAt = -10f;

    void AnswerFire(Transform attacker)
    {
        bool far = Vector3.Distance(transform.position, attacker.position) > DropCombatRange;
        if (Busy(attacker))
        {
            if (far)
                return;
            answering = null;
        }
        else if (!retreating)
        {
            if (answering != attacker)
                answerSeenAt = Time.time;
            answering = attacker;
            answerUntil = Time.time + AnswerSeconds;
            answerFrame = -1;
        }

        if (payloadRole != Hd2PayloadRole.None || Hd2PayloadRace.Present)
            returnFire = attacker;
        else
            Engage(attacker);
    }

    // Fighting someone else who matters more than this attacker: in normal range, or nearer.
    bool Busy(Transform attacker)
    {
        Transform foe;
        if (Hd2PayloadRace.Present || payloadRole != Hd2PayloadRole.None)
            foe = noticed;
        else if (Hd2Shootout.Present)
            foe = Time.time - huntClearAt < 0.5f ? huntTarget : null;
        else
            foe = mode == Mode.Combat ? target : null;
        if (foe == null || foe == attacker || !HuntAlive(foe))
            return false;
        float gap = Vector3.Distance(transform.position, foe.position);
        return gap <= DropCombatRange || gap <= Vector3.Distance(transform.position, attacker.position);
    }

    /// <summary>Still shooting back at someone who hit this bot (see AnswerFire).</summary>
    bool Answering()
    {
        if (answering == null)
            return false;
        if (answerFrame == Time.frameCount)
            return true;

        answerFrame = Time.frameCount;
        if (eye != null)
        {
            Vector3 to = answering.position + Vector3.up * 1.1f - eye.position;
            float distance = to.magnitude;
            // Still turning round counts as seeing them: always finish the turn and look.
            if (distance < 0.4f || Vector3.Angle(transform.forward, Flat(to)) > 45f
                || !Blocked(eye.position, to / distance, distance, answering))
                answerSeenAt = Time.time;
        }

        if (Time.time >= answerUntil || Time.time - answerSeenAt > AnswerBlindSeconds
            || !HuntAlive(answering) || Friendly(answering))
            answering = null;
        return answering != null;
    }

    void Update()
    {
        NoteFacingJump();
        pressingButton = false;
        if (Hd2Deathmatch.Over || Hd2Shootout.Decided || (domination && MatchDecided()))
        {
            RetractPress();
            StopMotion();
            if (body != null && !body.enabled && health != null && health.Health > 0f)
                body.enabled = true;
            SettleToGround();
            ReleaseGuns();
            TickDance();
            UpdateBodyAudio();
            return;
        }

        FaceKillMark();
        if (health != null && health.IsDead)
        {
            // Dead bots stop thrusting at once: no blitz trail, jump boost or thrust sound.
            if (traveling || jumpBoosting)
            {
                traveling = false;
                jumpBoosting = false;
                jumpTime = 0f;
            }

            StopBlitzTrail();
            blitzPending = false;
            blitzSmokeUntil = 0f;
            // Choose a job, and a way across, afresh after respawning.
            flagJob = FlagJob.Defend;
            flagPlanAt = 0f;
            RetractPress();
            ReleaseGuns();
            UpdateBodyAudio();
            return;
        }

        // Back in control after a respawn or ragdoll. A blitz and a grind switch the body off on
        // purpose while they carry the bot; treating that as a respawn cancelled every blitz a
        // frame after launch (the thrust charge already spent).
        if (body != null && !body.enabled && !traveling && !grinding && health != null && health.Health > 0f)
        {
            body.enabled = true;
            EnterWander();
            stuckAnchor = transform.position;
            stuckSince = Time.time;
        }

        if (domination)
        {
            TickDominationGate();
            TrySpawnBurst();
        }

        if (health == null || !health.IsDead)
            GrabNearbyWeapon();
        UseShield();

        if (!retreating)
        {
            if (domination)
                TrackEnemies();
            else if (payloadRole == Hd2PayloadRole.None && !Hd2PayloadRace.Present && mode == Mode.Wander && SeesEnemy(out Transform seen))
                Engage(seen);
        }

        if (mode == Mode.Combat && domination && target != null && Friendly(target))
            EnterWander();

        // Shootout modes pick their own target each frame and hunt it at any range. This
        // check dropped them back to wandering whenever the enemy was past combat range
        // (at every round start), the hunt set combat again, and the bot flipped every
        // frame. Each flip zeroed the fall speed, so bots floated off ledges.
        if (mode == Mode.Combat && !Hd2Shootout.Present && !TargetAlive())
            EnterWander();

        bool finishingRail = grinding || (traveling && travelRail != null);
        bool waitingToAttack = mode == Mode.Combat && Time.time < attackAt;
        if (!Hd2Shootout.Present && !Hd2PayloadRace.Present && payloadRole == Hd2PayloadRole.None && Time.time >= modeUntil && !finishingRail && !waitingToAttack && (!domination || mode == Mode.Combat))
            PickSubmode();

        boardingBeforeGo = false;
        if (retreating)
            TickRetreat();
        else if (Hd2PayloadRace.Present)
            TickRace();
        else if (payloadRole != Hd2PayloadRole.None)
            TickPayload();
        else if (Hd2Shootout.Present)
            TickShootout();
        else if (domination && mode == Mode.Wander)
            TickObjective();
        else if (mode == Mode.Wander)
            TickWander();
        else
            TickCombat();

        TickBlitzAim();
        TickTravel();
        if (!traveling && !grinding)
            TickWalk();
        EscapeIfStuck();
        DrownIfOnWater();
        KeepHold();
        if (!pressingButton)
            RetractPress();
        UpdateBodyAudio();
        lastFacing = transform.rotation;
        facingReady = true;
    }

    void NoteFacingJump()
    {
        if (!facingReady)
            return;

        // A respawn or other teleport can yaw the body in one frame. Start the
        // aim sweep from the new facing instead of the pre-teleport direction.
        float jumped = Quaternion.Angle(lastFacing, transform.rotation);
        if (jumped > TurnBudget() + 2f)
            aimReady = false;
    }

    float TurnBudget()
    {
        return TurnAt(TurnRate) * Mathf.Min(Time.deltaTime, 0.05f);
    }

    void LateUpdate()
    {
        FaceKillMark();
        if (health != null && health.IsDead)
            return;
        if (dancing)
        {
            PoseDance();
            return;
        }

        TickReach();
        PoseBlitzAim();
        PoseLegs();
        PointToesInAir(!grinding && (traveling || airborneTime > 0.12f) && (health == null || !health.IsDead));
    }

    void OnEnable()
    {
        if (!active.Contains(this))
            active.Add(this);
    }

    void OnDisable()
    {
        active.Remove(this);
    }

    void OnDestroy()
    {
        Hd2VisionCone.Unregister(transform);
        if (killMark != null)
            Destroy(killMark.gameObject);
    }

    void EnterWander()
    {
        mode = Mode.Wander;
        target = null;
        noticed = null;
        lostTargetAt = -1f;
        StopMotion();
        ReleaseGuns();
        if (domination)
        {
            moveDir = Vector3.zero;
            modeUntil = Time.time;
            return;
        }

        PickSubmode();
    }

    void TickDominationGate()
    {
        if (health == null || health.maxHealth <= 0f)
            return;
        // The base is too far from the hill or the enemy flag to walk home and heal.
        if (Hd2KingOfTheHill.Playing || Hd2CaptureTheFlag.Playing)
            return;

        float frac = health.Health / health.maxHealth;
        if (frac <= retreatFraction)
        {
            if (!retreating)
            {
                retreating = true;
                StopMotion();
            }

            target = null;
            noticed = null;
            mode = Mode.Wander;
            ReleaseGuns();
        }
        else if (retreating && frac >= retreatFraction + 0.3f)
        {
            retreating = false;
        }
    }

    void TickRetreat()
    {
        ReleaseGuns();
        Vector3 at = FallbackPoint();
        float gap = Horizontal(at);
        moveDir = gap < 1.5f ? Vector3.zero : Flat(at - transform.position);
        if (gap < 1.5f && health != null)
            health.Heal(retreatHealPerSecond * Time.deltaTime);
        moveDir = ClearOfWater(moveDir);
        if (WallAhead(1.6f, out Vector3 away) && moveDir.sqrMagnitude > 0.0001f)
            moveDir = Vector3.Slerp(moveDir, away, 0.5f).normalized;
        if (moveDir.sqrMagnitude > 0.0001f)
            Face(moveDir);
        AimAt(transform.position + Vector3.up * 1.2f + transform.forward * 6f, false);
    }

    void TickObjective()
    {
        if (Hd2KingOfTheHill.Playing)
        {
            TickHill();
            return;
        }

        if (Hd2CaptureTheFlag.Playing)
        {
            TickFlag();
            return;
        }

        ReleaseGuns();
        if (Time.time >= nextObjectiveAt || objective == null)
        {
            objective = ChoosePoint();
            nextObjectiveAt = Time.time + 1.2f;
        }

        Vector3 at = objective != null ? objective.transform.position : HomePosition();
        float gap = Horizontal(at);
        Hd2Team enemy = EnemyOf(team);
        bool ours = objective != null && team != Hd2Team.None && objective.Owner == team
            && objective.OccupantTeam != enemy;
        if (ours && Hd2ControlPoint.Present)
        {
            // Hold a post on the ring around the point, watching outward.
            Vector3 post = GuardPost(objective);
            float postGap = Horizontal(post);
            Vector3 outward = Flat(post - objective.transform.position);
            if (outward.sqrMagnitude < 0.0001f)
                outward = Flat(transform.forward);
            if (postGap > 1.2f)
            {
                moveDir = ClearOfWater(Flat(post - transform.position).normalized);
                Face(moveDir);
            }
            else
            {
                moveDir = Vector3.zero;
                Face(outward);
            }

            AimAt(transform.position + Vector3.up * 1.2f + outward.normalized * 8f, false);
            return;
        }

        if (gap < 1.35f && ours)
        {
            moveDir = Vector3.zero;
            AimAt(transform.position + Vector3.up * 1.2f + transform.forward * 8f, false);
            return;
        }

        moveDir = gap < 0.55f ? Vector3.zero : Flat(at - transform.position);
        if (WallAhead(1.6f, out Vector3 away) && moveDir.sqrMagnitude > 0.0001f)
        {
            Vector3 blended = Vector3.Slerp(moveDir, away, 0.5f).normalized;
            if (!WaterAlong(blended, 2.4f))
                moveDir = blended;
        }

        moveDir = ClearOfWater(moveDir);
        if (moveDir.sqrMagnitude > 0.0001f)
            Face(moveDir);
        if (gap < 1.6f && objective != null)
            AimAt(at + Vector3.up * 0.7f, false);
        else
            AimAt(transform.position + Vector3.up * 1.2f + transform.forward * 8f, false);

        if (objective != null && !ours && gap < 1.25f)
        {
            ReachButton(objective);
            if (StandingOver(objective, out Vector3 off))
                moveDir = off;
        }

        if (!traveling && !grinding && gap > 14f && meter != null && meter.Charges >= 1f && moveDir.sqrMagnitude > 0.0001f)
            TryBlitz(BlitzLanding(moveDir, false), null, 1f);
    }

    // ---- Payload Race (Hd2PayloadRace) ----
    // Simple plan, checked every frame:
    //  - On our own cart: stay on it no matter what and fight from the deck.
    //  - Not on it and 0 or 1 teammates are on it: go to our cart and get on, fighting whoever
    //    is in the way.
    //  - Not on it and 2 or more teammates are on it: go to the enemy cart, shoot its riders
    //    first, and get on it (an enemy on a cart stops it).
    Hd2Payload raceCart;

    void TickRace()
    {
        payloadGoalOnCart = true;
        Hd2Payload mine = Hd2Payload.ForTeam(team);
        Hd2Payload theirs = Hd2Payload.ForTeam(team == Hd2Team.Red ? Hd2Team.Blue : Hd2Team.Red);
        if (mine == null)
        {
            TickWander();
            return;
        }

        bool onMine = mine.FeetOnDeck(transform.position);
        int teammatesOnMine = mine.RidersOf(team) - (onMine ? 1 : 0);
        Hd2Payload cart = onMine || teammatesOnMine <= 1 || theirs == null ? mine : theirs;
        if (cart != raceCart)
        {
            raceCart = cart;
            payloadRailRide = false;
            payloadClosestGap = float.MaxValue;
            payloadProgressAt = Time.time;
        }

        Vector3 goal = cart.StandOnDeck(spawnSlot);
        bool onDeck = cart.FeetOnDeck(transform.position);
        // During the countdown, bots bound for their own cart (it starts inside the base) may
        // walk and hop aboard, so it rolls the moment GO sounds. Everyone else waits.
        boardingBeforeGo = Hd2SpawnField.Locked && cart == mine && !onDeck;
        float gap = Horizontal(goal);
        bool riding = false;
        // Our cart is up (two teammates on it) and theirs is down (nobody of theirs on it):
        // attackers arm up and hold high ground near it instead of standing on it.
        Hd2Team theirTeam = team == Hd2Team.Red ? Hd2Team.Blue : Hd2Team.Red;
        bool overwatch = cart == theirs && !onDeck && teammatesOnMine >= 2 && theirs.RidersOf(theirTeam) == 0;
        bool routed = false;
        if (overwatch)
        {
            ClearRaceRoute();
            routed = TickOverwatch(theirs);
        }
        else
        {
            hasOverwatchSpot = false;
            routed = !onDeck && FollowRaceRoute(mine, theirs, cart);
        }

        if (routed)
        {
            // A planned route (or overwatch) is steering.
        }
        else if (onDeck)
        {
            // On the cart we want: stay put and fight from here.
            payloadRailRide = false;
            if (grinding)
                DismountRail();
            moveDir = Vector3.zero;
        }
        else if (RoundCartFront(cart, out Vector3 around))
        {
            // Ahead of the cart (the track loops back past the bases): its front kills,
            // so stay off the rail and walk wide around its side to board from behind.
            payloadRailRide = false;
            payloadClosestGap = float.MaxValue;
            if (grinding)
                DismountRail();
            moveDir = Flat(around - transform.position);
            moveDir = ClearOfWater(moveDir);
            if (WallAhead(1.6f, out Vector3 away) && moveDir.sqrMagnitude > 0.0001f)
                moveDir = Vector3.Slerp(moveDir, away, 0.5f).normalized;
        }
        else
        {
            bool holdRail = grinding && grindRail == cart.rail && grindSign >= 0f && StillBehindCart(cart);
            if (!holdRail && gap <= 3.5f)
            {
                payloadRailRide = false;
                if (grinding)
                    DismountRail();
            }
            else if (cart.rail != null && !raceDirect && (payloadRailRide || PathBlocked(goal) || PayloadStalled(gap)))
            {
                // Grind up the cart's rail from behind: catching the tail steps onto the deck.
                payloadRailRide = true;
                riding = GuideToRail(cart.rail, goal);
            }

            if (!riding)
            {
                moveDir = gap < 0.4f ? Vector3.zero : Flat(goal - transform.position);
                moveDir = ClearOfWater(moveDir);
                if (WallAhead(1.6f, out Vector3 away) && moveDir.sqrMagnitude > 0.0001f)
                    moveDir = Vector3.Slerp(moveDir, away, 0.5f).normalized;
                if (!traveling && !grinding && gap > 7f && gap < 30f && meter != null && meter.Charges >= 1f)
                    TryBlitz(goal, null, 1f);
            }
            else if (!grinding)
            {
                moveDir = ClearOfWater(moveDir);
                if (WallAhead(1.6f, out Vector3 away) && moveDir.sqrMagnitude > 0.0001f)
                    moveDir = Vector3.Slerp(moveDir, away, 0.5f).normalized;
            }
        }

        // Enemies on the cart we are going to (or standing on) come first: on ours they stop
        // it, on theirs they are the riders we came to kill. Otherwise whoever is in the way.
        Transform foe = RiderFoe(cart);
        if (foe == null)
            foe = PayloadFoe();
        if (foe != null)
        {
            ArmNotice(FighterBody(foe));
            Vector3 to = Flat(foe.position - transform.position);
            if (to.sqrMagnitude > 0.0001f)
                Face(to);
            AimAt(CombatAimPoint(foe), true);
            Shoot(true);
        }
        else
        {
            noticed = null;
            ReleaseGuns();
            if (moveDir.sqrMagnitude > 0.0001f)
                Face(moveDir);
            if (grinding && grindRail != null)
            {
                Vector3 ahead = grindRail.PointAlong(Mathf.Clamp(grindDistance + grindSign * 2f, 0f, grindRail.length));
                Face(Flat(ahead - transform.position));
            }
            AimAt(transform.position + Vector3.up * 1.2f + transform.forward * 8f, false);
        }
    }

    const float RoundWidth = 3f;

    // When this bot is ahead of the cart's nose (or out beside the cart), a waypoint that takes
    // it wide around the cart's side to behind its tail: first out to the side, then back past
    // the cart. False once it is behind the cart (board as usual) or the cart has no rail.
    bool RoundCartFront(Hd2Payload cart, out Vector3 waypoint)
    {
        waypoint = Vector3.zero;
        Hd2GrindRail rail = cart != null ? cart.rail : null;
        if (rail == null || rail.length < 1f)
            return false;

        cart.RailSpan(out float tail, out float nose);
        float along = rail.DistanceAlong(transform.position);
        if (along < tail)
            return false;

        // Rail direction at the nose and which side of the track this bot is on.
        Vector3 ahead = rail.PointAlong(Mathf.Min(rail.length, nose + 0.5f));
        Vector3 back = rail.PointAlong(Mathf.Max(0f, nose - 0.5f));
        Vector3 forward = Flat(ahead - back);
        if (forward.sqrMagnitude < 0.0001f)
            return false;
        forward.Normalize();
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        Vector3 nearest = rail.PointAlong(along);
        float side = Vector3.Dot(transform.position - nearest, right);
        Vector3 outward = side >= 0f ? right : -right;
        float off = Mathf.Abs(side);
        // Beside the cart but not ahead of it: keep going round only if out to the side (a bot
        // on the track here is stepping on from behind).
        if (along < nose - 0.5f && off < 1.5f)
            return false;

        if (along >= nose - 0.5f && off < RoundWidth - 0.5f)
        {
            // Too close to the track: step out to the side, a little ahead of the nose.
            waypoint = rail.PointAlong(Mathf.Min(rail.length, Mathf.Max(along, nose + 1.5f))) + outward * RoundWidth;
            return true;
        }

        // Out to the side: walk back past the cart to behind its tail.
        waypoint = rail.PointAlong(Mathf.Max(0f, tail - 1.5f)) + outward * (RoundWidth * 0.7f);
        return true;
    }

    // The nearest living enemy standing on the cart that this bot can see (any direction).
    Transform RiderFoe(Hd2Payload cart)
    {
        if (cart == null || eye == null)
            return null;
        Transform best = null;
        float bestDistance = 60f;
        for (int i = 0; i < cart.RiderCount; i++)
        {
            Transform rider = cart.RiderAt(i);
            if (rider == null || rider == transform || Friendly(rider))
                continue;
            var life = rider.GetComponent<Hd2Health>();
            if (life != null && life.IsDead)
                continue;
            Vector3 to = rider.position + Vector3.up * 1.1f - eye.position;
            float distance = to.magnitude;
            if (distance > bestDistance || distance < 0.4f)
                continue;
            if (Blocked(eye.position, to / distance, distance, rider))
                continue;
            best = rider;
            bestDistance = distance;
        }

        return best;
    }

    void TickPayload()
    {
        Hd2Payload cart = FindFirstObjectByType<Hd2Payload>();
        if (cart == null)
        {
            TickWander();
            return;
        }

        RefreshPayloadGoal(cart);
        Vector3 goal = payloadGoalOnCart || payloadPoi == null
            ? cart.StandOnDeck(spawnSlot)
            : payloadPoi.transform.position;
        float gap = Horizontal(goal);
        bool onDeck = cart.FeetOnDeck(transform.position);
        bool riding = false;
        bool holdRail = grinding && grindRail == cart.rail && grindSign >= 0f && StillBehindCart(cart);
        float hopOff = payloadGoalOnCart ? 3.5f : 8f;
        if (!holdRail && (onDeck || gap <= hopOff))
        {
            payloadRailRide = false;
            if (grinding)
                DismountRail();
        }
        else if (cart.rail != null && (payloadRailRide || (team == Hd2Team.Blue && payloadGoalOnCart) || PathBlocked(goal) || PayloadStalled(gap)))
        {
            payloadRailRide = true;
            riding = GuideToRail(cart.rail, goal);
        }

        if (!riding)
        {
            bool ahead = onDeck && !payloadGoalOnCart && GoalAheadOfCart();
            if (ahead && !traveling)
            {
                moveDir = Vector3.zero;
                BlitzOverFront();
            }
            else if (onDeck || gap < 1.6f)
                moveDir = Vector3.zero;
            else
                moveDir = Flat(goal - transform.position);

            moveDir = ClearOfWater(moveDir);
            if (WallAhead(1.6f, out Vector3 away) && moveDir.sqrMagnitude > 0.0001f)
                moveDir = Vector3.Slerp(moveDir, away, 0.5f).normalized;

            if (!onDeck && !traveling && !grinding && gap > 7f && gap < 30f && meter != null && meter.Charges >= 1f)
                TryBlitz(goal, null, 1f);
        }
        else if (!grinding)
        {
            moveDir = ClearOfWater(moveDir);
            if (WallAhead(1.6f, out Vector3 away) && moveDir.sqrMagnitude > 0.0001f)
                moveDir = Vector3.Slerp(moveDir, away, 0.5f).normalized;
        }

        Transform foe = PayloadFoe();
        if (foe != null)
        {
            ArmNotice(FighterBody(foe));
            Vector3 to = Flat(foe.position - transform.position);
            if (to.sqrMagnitude > 0.0001f)
                Face(to);
            AimAt(CombatAimPoint(foe), true);
            Shoot(true);
            BackUpFrom(foe.position + Vector3.up * 1.1f);
        }
        else
        {
            noticed = null;
            ReleaseGuns();
            if (moveDir.sqrMagnitude > 0.0001f)
                Face(moveDir);
            if (grinding && grindRail != null)
            {
                Vector3 ahead = grindRail.PointAlong(Mathf.Clamp(grindDistance + grindSign * 2f, 0f, grindRail.length));
                Face(Flat(ahead - transform.position));
            }
            AimAt(transform.position + Vector3.up * 1.2f + transform.forward * 8f, false);
        }
    }

    bool GuideToRail(Hd2GrindRail rail, Vector3 goal)
    {
        if (rail == null || rail.length < 1f || traveling)
            return false;

        float along = grinding && grindRail == rail ? grindDistance : rail.DistanceAlong(transform.position);
        float bestAlong = rail.DistanceAlong(goal);
        if (!payloadGoalOnCart && FlatDistance(rail.PointAlong(bestAlong), goal) + 2f >= FlatDistance(transform.position, goal))
        {
            payloadRailRide = false;
            if (grinding && grindRail == rail)
                DismountRail();
            return false;
        }
        if (grinding && grindRail == rail)
        {
            float nextAlong = Mathf.Clamp(along + grindSign * 4f, 0f, rail.length);
            Vector3 nextPoint = rail.PointAlong(nextAlong);
            Hd2Payload cart = Hd2Payload.OnRail(rail);
            bool intoCart = cart != null && grindSign >= 0f && StillBehindCart(cart);
            if (!intoCart && Hd2Payload.BlocksRoute(transform.position, nextPoint))
            {
                payloadRailRide = false;
                DismountRail();
                return false;
            }

            float here = FlatDistance(transform.position, goal);
            float next = FlatDistance(nextPoint, goal);
            if (!payloadGoalOnCart && next > here + 0.75f)
            {
                payloadRailRide = false;
                DismountRail();
                return false;
            }

            grindSign = SignToward(rail, along, goal);
            return true;
        }

        // Aiming the blitz onto the rail: wait for it to launch (snapping on here teleported).
        if (blitzPending)
        {
            moveDir = Vector3.zero;
            return true;
        }

        Vector3 mount = rail.PointAlong(along);
        float sign = SignToward(rail, along, goal);
        float mountGap = Horizontal(mount);
        if (mountGap >= 0.8f && mountGap <= BlitzRange && FindFlight(mount, rail, out _) && (meter == null || meter.TrySpend()))
        {
            BeginTravel(mount, rail, sign);
            moveDir = Vector3.zero;
            return true;
        }

        // Too far to blitz, or no thrust left: walk to the rail and step on once beside it.
        if (mountGap >= 0.8f)
        {
            moveDir = Flat(mount - transform.position);
            return true;
        }

        grinding = true;
        grindRail = rail;
        grindDistance = along;
        grindSign = sign;
        moveDir = Vector3.zero;
        smoothedMove = Vector3.zero;
        if (body != null)
            body.enabled = false;
        return true;
    }

    static float SignToward(Hd2GrindRail rail, float along, Vector3 goal)
    {
        float targetAlong = rail.DistanceAlong(goal);
        if (targetAlong >= along)
            return 1f;
        return -1f;
    }

    static float FlatDistance(Vector3 a, Vector3 b)
    {
        a.y = 0f;
        b.y = 0f;
        return Vector3.Distance(a, b);
    }

    bool StillBehindCart(Hd2Payload cart)
    {
        if (cart == null || cart.rail == null)
            return false;
        cart.RailSpan(out _, out float nose);
        return grindDistance < nose - 0.5f;
    }

    bool GoalAheadOfCart()
    {
        Hd2Payload cart = Hd2Payload.Current;
        if (cart == null || cart.rail == null || payloadPoi == null)
            return false;
        cart.RailSpan(out _, out float nose);
        return cart.rail.DistanceAlong(payloadPoi.transform.position) > nose + 2f;
    }

    void BlitzOverFront()
    {
        Hd2Payload cart = Hd2Payload.Current;
        if (cart == null || cart.rail == null || traveling || blitzPending)
            return;
        if (meter != null && !meter.TrySpend())
            return;
        BeginTravel(cart.PointPastNose(4f), cart.rail, 1f);
    }

    bool CatchCart(Hd2Payload cart)
    {
        if (!cart.TryPlaceFromRear(grindDistance, grindSign, out Vector3 deck))
            return false;
        BoardFromRear(deck);
        return true;
    }

    void DismountRail()
    {
        grinding = false;
        grindRail = null;
        traveling = false;
        travelRail = null;
        smoothedMove = Vector3.zero;
        StopBlitzTrail();
        if (body != null)
            body.enabled = true;
    }

    TrailRenderer blitzRibbon;

    Transform RibbonRobot()
    {
        Transform robot = transform.Find("Body");
        return robot != null ? robot : transform;
    }

    void PlayBlitzTrail()
    {
        if (blitzRibbon == null)
            blitzRibbon = Hd2Locomotion.CreateBlitzRibbon(transform);
        Hd2Locomotion.StartBlitzRibbon(blitzRibbon, RibbonRobot(), travelEnd - travelStart, bodyColor);
    }

    void StopBlitzTrail()
    {
        if (blitzRibbon != null)
            blitzRibbon.emitting = false;
    }

    void EnsureBlitzTrail()
    {
        if (blitzTrail != null)
            return;

        var trail = new GameObject("BlitzTrail");
        trail.hideFlags = HideFlags.DontSave;
        trail.transform.SetParent(transform, false);
        trail.transform.localPosition = new Vector3(0f, 1.05f, 0f);
        trail.transform.localRotation = Quaternion.identity;

        blitzTrail = trail.AddComponent<ParticleSystem>();
        blitzTrail.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = blitzTrail.main;
        main.playOnAwake = false;
        main.loop = true;
        main.duration = 1f;
        main.startLifetime = 2.5f;
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.04f, 0.16f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.05f, 0.1f);
        main.gravityModifier = 0f;
        main.maxParticles = 500; // 200 a second for 2.5 seconds
        main.simulationSpace = ParticleSystemSimulationSpace.World;

        var emission = blitzTrail.emission;
        emission.rateOverTime = 200f;

        var shape = blitzTrail.shape;
        shape.shapeType = ParticleSystemShapeType.Sphere;
        shape.radius = 0.22f;

        var size = blitzTrail.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
            new Keyframe(0f, 1f),
            new Keyframe(0.75f, 0.85f),
            new Keyframe(1f, 0.2f)));

        var color = blitzTrail.colorOverLifetime;
        color.enabled = true;
        var gradient = new Gradient();
        gradient.SetKeys(
            new[]
            {
                new GradientColorKey(Color.white, 0f),
                new GradientColorKey(Color.white, 1f)
            },
            new[]
            {
                new GradientAlphaKey(0.9f, 0f),
                new GradientAlphaKey(0.75f, 0.78f),
                new GradientAlphaKey(0f, 1f)
            });
        color.color = gradient;

        var renderer = trail.GetComponent<ParticleSystemRenderer>();
        Material trailMaterial = Hd2Shot.ParticleMaterial();
        if (trailMaterial != null)
            renderer.sharedMaterial = trailMaterial;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
    }

    bool PayloadStalled(float gap)
    {
        if (grinding || payloadRailRide)
            return false;
        if (gap + 0.75f < payloadClosestGap)
        {
            payloadClosestGap = gap;
            payloadProgressAt = Time.time;
            return false;
        }

        if (payloadProgressAt <= 0f)
            payloadProgressAt = Time.time;
        return Time.time - payloadProgressAt > 2.5f;
    }

    bool PathBlocked(Vector3 goal)
    {
        Vector3 flat = goal - transform.position;
        flat.y = 0f;
        float distance = flat.magnitude;
        if (distance < 3f)
            return false;

        Vector3 dir = flat / distance;
        int count = Probe(transform.position + Vector3.up * 0.9f, dir, distance);
        for (int i = 0; i < count; i++)
        {
            Collider collider = probeHits[i].collider;
            if (collider == null || collider.transform.root == transform)
                continue;
            if (probeHits[i].normal.y > 0.5f)
                continue;
            if (collider.GetComponentInParent<Hd2GrindRail>() != null)
                continue;
            if (collider.GetComponentInParent<Hd2Payload>() != null)
                continue;
            if (probeHits[i].distance < distance - 1.5f)
                return true;
        }

        return false;
    }

    void RefreshPayloadGoal(Hd2Payload cart)
    {
        if (payloadGoalReady && Time.time < payloadGoalUntil && (payloadGoalOnCart || payloadPoi != null))
            return;

        Hd2Poi.AdoptNamed();
        int count = ClosestPois(cart.transform.position);
        float payloadWeight = team == Hd2Team.Blue ? 2f : 1f;
        float total = payloadWeight + count;
        float roll = Random.value * total;
        payloadGoalOnCart = count == 0 || roll < payloadWeight;
        payloadPoi = payloadGoalOnCart ? null : poiNear[Mathf.Min(count - 1, (int)(roll - payloadWeight))];
        payloadGoalReady = true;
        payloadGoalUntil = Time.time + Random.Range(6f, 10f);
        payloadClosestGap = float.MaxValue;
        payloadProgressAt = Time.time;
    }

    static int ClosestPois(Vector3 cart)
    {
        for (int i = 0; i < poiNear.Length; i++)
        {
            poiNear[i] = null;
            poiNearDist[i] = float.MaxValue;
        }

        List<Hd2Poi> points = Hd2Poi.All;
        int count = 0;
        for (int i = 0; i < points.Count; i++)
        {
            Hd2Poi point = points[i];
            if (point == null)
                continue;
            Vector3 delta = point.transform.position - cart;
            delta.y = 0f;
            float distance = delta.sqrMagnitude;
            int slot = count < poiNear.Length ? count : poiNear.Length - 1;
            if (count < poiNear.Length)
                count++;
            else if (distance >= poiNearDist[slot])
                continue;

            while (slot > 0 && distance < poiNearDist[slot - 1])
            {
                poiNear[slot] = poiNear[slot - 1];
                poiNearDist[slot] = poiNearDist[slot - 1];
                slot--;
            }

            poiNear[slot] = point;
            poiNearDist[slot] = distance;
        }

        return count;
    }

    Transform PayloadFoe()
    {
        if (returnFire != null)
        {
            var life = returnFire.GetComponent<Hd2Health>();
            bool gone = returnFire == transform
                || Friendly(returnFire)
                || (life != null && life.IsDead)
                || (Horizontal(returnFire.position) > DropCombatRange && !(Answering() && answering == returnFire));
            if (gone)
                returnFire = null;
            else
                return returnFire;
        }

        if (LookForEnemy(out Transform seen, 22f, 75f))
            return seen;
        return null;
    }

    // Landed on top of the button (or dropping onto it), where no hand can reach it: the way
    // off. Wide enough that the bot is clear of the button before it turns back to press it.
    bool StandingOver(Hd2TeamButton point, out Vector3 off)
    {
        Vector3 at = point.TouchPoint;
        off = Vector3.zero;
        if (transform.position.y < at.y || Horizontal(at) > 1f)
            return false;
        off = Flat(transform.position - at);
        off = off.sqrMagnitude > 0.01f ? off.normalized : Flat(transform.forward).normalized;
        return true;
    }

    // Same rule as pickups: the button has to be within an arm's length of a shoulder, so not
    // from a roof or ledge above it.
    bool CanPress(Hd2TeamButton point)
    {
        Vector3 chest = transform.position + Vector3.up * 1.4f;
        float left = point.DistanceToPress(upperL != null ? upperL.position : chest);
        float right = point.DistanceToPress(upperR != null ? upperR.position : chest);
        return Mathf.Min(left, right) <= BotArmReach;
    }

    void ReachButton(Hd2TeamButton point)
    {
        if (point == null || !CanPress(point))
            return;

        if (pressHand == null)
        {
            var hand = new GameObject("RightHand");
            hand.transform.SetParent(transform, false);
            var sphere = hand.AddComponent<SphereCollider>();
            sphere.isTrigger = true;
            sphere.radius = 0.05f;
            pressHand = hand.transform;
        }

        pressingButton = true;
        if (!pressHand.gameObject.activeSelf)
            pressHand.gameObject.SetActive(true);
        pressHand.position = point.TouchPoint;
        point.OfferTouch(this);
    }

    // Keep the hand on the button just pressed until walking off to guard it. Letting go the
    // moment it turned our color gave it straight to a rival beside us, who lost it the same way:
    // the color flipped every frame.
    void KeepHold()
    {
        Hd2TeamButton point = Hd2ControlPoint.Point;
        if (!domination || pressingButton || !Hd2ControlPoint.Present || point == null || !point.HeldBy(this))
            return;
        if (Horizontal(point.transform.position) < 1.25f)
            ReachButton(point);
    }

    void RetractPress()
    {
        pressingButton = false;
        if (pressHand != null && pressHand.gameObject.activeSelf)
            pressHand.gameObject.SetActive(false);
    }

    static bool MatchDecided()
    {
        if (Hd2Shootout.Present)
            return Hd2Shootout.Decided;
        if (Hd2ControlPoint.Present)
            return Hd2ControlPoint.Decided;
        return Hd2Domination.Decided;
    }

    Hd2TeamButton ChoosePoint()
    {
        if (Hd2ControlPoint.Present)
        {
            if (Hd2ControlPoint.Point != null)
                return Hd2ControlPoint.Point;

            var buttons = Hd2TeamButton.All;
            for (int i = 0; i < buttons.Count; i++)
            {
                if (buttons[i] != null)
                    return buttons[i];
            }

            return null;
        }

        var all = Hd2TeamButton.All;
        Hd2TeamButton best = null;
        float bestScore = float.NegativeInfinity;
        float weight = Mathf.Clamp(objectiveWeight, 0f, 2f) * 0.5f;
        for (int i = 0; i < all.Count; i++)
        {
            Hd2TeamButton point = all[i];
            if (point == null)
                continue;
            float score = ScorePoint(point, weight);
            if (score <= bestScore)
                continue;
            bestScore = score;
            best = point;
        }

        return best;
    }

    float ScorePoint(Hd2TeamButton point, float weight)
    {
        float distance = Horizontal(point.transform.position);
        float near = 1f / (1f + distance * 0.04f);
        Hd2Team enemy = EnemyOf(team);
        float weakness = point.Owner == enemy ? 1f : point.Owner == Hd2Team.None ? 0.55f : 0.12f;
        float contested = 0f;
        if (point.Occupied && point.OccupantTeam == enemy)
            contested = 1f;
        else if (point.Occupied && point.Owner == Hd2Team.None)
            contested = 0.45f;

        float score = Mathf.Lerp(near, weakness + contested * 0.85f, weight);
        if (!string.IsNullOrEmpty(pointBias) && point.Label == pointBias)
            score += 0.08f;
        return score;
    }

    Vector3 FallbackPoint()
    {
        var all = Hd2TeamButton.All;
        Vector3 pick = HomePosition();
        float best = float.MaxValue;
        bool found = false;
        for (int i = 0; i < all.Count; i++)
        {
            Hd2TeamButton point = all[i];
            if (point == null || point.Owner != team)
                continue;
            float distance = Horizontal(point.transform.position);
            if (distance >= best)
                continue;
            best = distance;
            pick = point.transform.position;
            found = true;
        }

        if (!found && homeSpawn != null)
            return homeSpawn.position;
        return pick;
    }

    Vector3 HomePosition()
    {
        return homeSpawn != null ? homeSpawn.position : transform.position;
    }

    public Transform Home => homeSpawn;

    public int CopyArmPoints(Vector3[] points, int count)
    {
        count = ArmSegment(upperL, foreL, points, count);
        count = ArmSegment(foreL, handL, points, count);
        count = ArmSegment(upperR, foreR, points, count);
        count = ArmSegment(foreR, handR, points, count);
        return count;
    }

    static int ArmSegment(Transform from, Transform to, Vector3[] points, int count)
    {
        if (from == null || to == null || count >= points.Length - 2)
            return count;
        points[count++] = from.position;
        points[count++] = Vector3.Lerp(from.position, to.position, 0.5f);
        if (count < points.Length)
            points[count++] = to.position;
        return count;
    }

    public void TakePlace(Hd2Team side, Color color, int slot, Transform spawn)
    {
        ArmSpawnBurst();
        team = side;
        bodyColor = color;
        useBodyColor = true;
        spawnSlot = slot;

        CacheHome();
        if (spawn != null)
            homeSpawn = spawn;

        Transform suit = transform.Find("Body");
        if (suit != null)
            TintRenderers(suit, color);
        if (health != null && health.IsDead)
            return;
        if (homeSpawn == null)
            return;

        retreating = false;
        if (body != null)
            body.enabled = false;
        transform.SetPositionAndRotation(homeSpawn.position, homeSpawn.rotation);
        if (body != null)
            body.enabled = true;
        if (health != null)
            health.RememberSpawn();
        EnterWander();
    }

    /// <summary>Payload Race: the team's spawn moved up. Respawn at this point from now on.</summary>
    public void PullFromMatch()
    {
        ReleaseGuns();
        StopMotion();
        gameObject.SetActive(false);
    }

    void CacheHome()
    {
        if (team == Hd2Team.None)
            return;
        if (!domination && payloadRole == Hd2PayloadRole.None && !Hd2Shootout.Present && !Hd2PayloadRace.Present)
            return;

        var points = FindObjectsByType<Hd2SpawnPoint>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < points.Length; i++)
        {
            Hd2SpawnPoint point = points[i];
            if (point == null || point.team != team)
                continue;

            int rank = 0;
            for (int j = 0; j < points.Length; j++)
            {
                Hd2SpawnPoint other = points[j];
                if (other == null || other == point || other.team != team)
                    continue;
                if (other.index < point.index || (other.index == point.index && j < i))
                    rank++;
            }

            if (rank != spawnSlot)
                continue;

            homeSpawn = point.transform;
            return;
        }
    }

    // Same team as this bot: other bots, the local player, and networked players.
    bool Friendly(Transform other)
    {
        if (other == null || team == Hd2Team.None)
            return false;
        return Hd2SpawnField.TeamOf(other) == team;
    }

    static Hd2Team EnemyOf(Hd2Team side)
    {
        if (side == Hd2Team.Red)
            return Hd2Team.Blue;
        if (side == Hd2Team.Blue)
            return Hd2Team.Red;
        return Hd2Team.None;
    }

    void Engage(Transform enemy)
    {
        if (retreating)
            return;

        Transform body = FighterBody(enemy);
        if (body == null || body == transform)
            return;
        // Never turn on a teammate, in any mode (a stray blast from one used to start a fight).
        if (Friendly(body))
            return;
        bool same = mode == Mode.Combat && noticed == body;
        target = body;
        mode = Mode.Combat;
        lostTargetAt = -1f;
        ArmNotice(body);
        if (same)
            return;

        moveDir = Vector3.zero;
    }

    void ArmNotice(Transform body)
    {
        if (body == null)
        {
            noticed = null;
            return;
        }

        if (noticed == body)
            return;

        if (noticed == null || Time.time < attackAt)
        {
            attackAt = Time.time + NoticeAt();
            modeUntil = attackAt;
        }

        noticed = body;
    }

    static Transform FighterBody(Transform enemy)
    {
        if (enemy == null)
            return null;

        Hd2EnemyBot bot = enemy.GetComponentInParent<Hd2EnemyBot>();
        if (bot != null)
            return bot.transform;

        Hd2Locomotion player = enemy.GetComponentInParent<Hd2Locomotion>();
        if (player != null)
            return player.transform;

        return enemy;
    }

    bool TargetAlive()
    {
        if (target == null)
            return false;
        var life = target.GetComponentInChildren<Hd2Health>();
        if (life != null && life.IsDead)
            return false;
        return Vector3.Distance(transform.position, target.position) <= DropCombatRange
            || (Answering() && answering == target);
    }

    void PickSubmode()
    {
        if (mode == Mode.Wander)
        {
            bool chosen = false;
            for (int attempt = 0; attempt < 8 && !chosen; attempt++)
            {
                wander = (WanderKind)Random.Range(0, 5);
                if (wander == WanderKind.Rail)
                {
                    chosen = TryStartRail();
                    continue;
                }

                if (wander == WanderKind.Pickup)
                {
                    chosen = FindWeapon(10f, out pickup);
                    continue;
                }

                chosen = true;
            }

            if (!chosen)
                wander = WanderKind.Walk;
            if (wander == WanderKind.Walk || wander == WanderKind.Blitz)
                moveDir = WanderDirection();
            else if (wander == WanderKind.Turn)
            {
                Turn();
                moveDir = Vector3.zero;
            }

            modeUntil = Time.time + Random.Range(1f, 10f);
        }
        else
        {
            combat = (CombatKind)Random.Range(0, 3);
            if (combat == CombatKind.Blitz && Answering())
                combat = CombatKind.Strafe;
            modeUntil = Time.time + Random.Range(2f, 5f);
            BeginSideStep();
            combatBlitzSent = false;
            if (combat == CombatKind.Blitz)
                combatBlitzSent = TryBlitzBehind();
        }
    }

    void TickShootout()
    {
        RefreshHuntPlayers();
        bool answer = Answering();
        if (answer)
            huntTarget = answering;
        else if (huntTarget == null || !HuntAlive(huntTarget) || Time.time >= huntRefreshAt)
        {
            huntRefreshAt = Time.time + 0.4f;
            huntTarget = NearestFoe();
        }

        if (huntTarget == null)
        {
            noticed = null;
            Shoot(false);
            if (moveDir.sqrMagnitude < 0.01f)
                moveDir = transform.forward;
            AimAt(transform.position + Vector3.up * 1.2f + transform.forward * 8f, false);
            TryMountPlatform();
            return;
        }

        mode = Mode.Combat;
        ArmNotice(huntTarget);
        target = huntTarget;
        Vector3 to = huntTarget.position - transform.position;
        Vector3 flat = to;
        flat.y = 0f;
        float distance = flat.magnitude;
        bool clear = eye != null && distance > 0.4f && (distance < 32f || answer) && !Blocked(eye.position, to.normalized, to.magnitude, huntTarget);
        if (clear)
            huntClearAt = Time.time;
        // Close and in sight: circle and fight. Otherwise walk the baked route round walls
        // (straight at the foe when the scene has no map), facing the way it goes until the foe shows.
        Vector3 routed = flat;
        // Answering fire: turn to the shooter first and sidestep there, instead of walking on.
        bool route = !answer && !traveling && !grinding && !(distance < 6f && clear) && RouteToward(huntTarget.position, out routed);
        if (!traveling && distance > 0.05f)
            Face(route && !clear ? routed : flat);

        AimAt(CombatAimPoint(huntTarget), true);
        Shoot(clear);
        if (!traveling && !grinding)
        {
            Vector3 forward = distance > 0.05f ? flat / distance : transform.forward;
            if (route)
                moveDir = routed;
            else if (answer && Vector3.Angle(transform.forward, flat) > 45f)
                moveDir = Vector3.zero;
            else if (distance < 6f || answer)
            {
                float side = (spawnSlot & 1) == 0 ? 1f : -1f;
                moveDir = (forward * 0.25f + Vector3.Cross(Vector3.up, forward) * side).normalized;
            }
            else
                moveDir = forward;
            moveDir = ClearOfWater(moveDir);
        }

        if (!traveling && !grinding)
            JitterCombatMove(route ? routed : flat);
        StyleMove(huntTarget, flat, distance);
        BackUpFrom(huntTarget.position + Vector3.up * 1.1f);
        TryMountPlatform();
    }

    static void RefreshHuntPlayers()
    {
        if (Time.time < huntPlayerAt)
            return;

        huntPlayerAt = Time.time + 0.5f;
        huntPlayerCount = 0;
        var found = FindObjectsByType<Hd2Locomotion>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < found.Length && huntPlayerCount < huntPlayers.Length; i++)
        {
            if (found[i] != null)
                huntPlayers[huntPlayerCount++] = found[i];
        }
    }

    Transform NearestFoe()
    {
        Transform best = null;
        float bestSqr = 80f * 80f;
        for (int i = 0; i < active.Count; i++)
        {
            Hd2EnemyBot other = active[i];
            if (other == null || other == this || other.team == team || other.team == Hd2Team.None)
                continue;
            if (!HuntAlive(other.transform))
                continue;
            float sqr = (other.transform.position - transform.position).sqrMagnitude;
            if (sqr >= bestSqr)
                continue;
            bestSqr = sqr;
            best = other.transform;
        }

        for (int i = 0; i < huntPlayerCount; i++)
        {
            Hd2Locomotion player = huntPlayers[i];
            if (player == null || player.team == team || player.team == Hd2Team.None)
                continue;
            if (!HuntAlive(player.transform))
                continue;
            float sqr = (player.transform.position - transform.position).sqrMagnitude;
            if (sqr >= bestSqr)
                continue;
            bestSqr = sqr;
            best = player.transform;
        }

        // Online, on the server: the players' bodies (their headsets say if they stand).
        if (Hd2Session.Hosting)
        {
            var net = Hd2NetPlayer.All;
            for (int i = 0; i < net.Count; i++)
            {
                Hd2NetPlayer player = net[i];
                if (player == null || player.IsBot || !player.ReportedAlive)
                    continue;
                if (player.team == team || player.team == Hd2Team.None)
                    continue;
                float sqr = (player.transform.position - transform.position).sqrMagnitude;
                if (sqr >= bestSqr)
                    continue;
                bestSqr = sqr;
                best = player.transform;
            }
        }

        return best;
    }

    static bool HuntAlive(Transform body)
    {
        if (body == null)
            return false;
        Hd2Health life = body.GetComponent<Hd2Health>();
        return life == null || !life.IsDead;
    }

    void TryMountPlatform()
    {
        if (traveling || grinding || body == null || !body.isGrounded || Time.time < nextPlatformAt)
            return;
        if (meter == null || meter.Charges < 1f)
            return;

        int count = Physics.OverlapSphereNonAlloc(transform.position, 12f, platformHits, ~0, QueryTriggerInteraction.Ignore);
        Vector3 best = transform.position;
        float bestRise = 0.8f;
        bool found = false;
        for (int i = 0; i < count; i++)
        {
            Collider collider = platformHits[i];
            platformHits[i] = null;
            if (collider == null || !IsPlatform(collider))
                continue;

            Bounds box = collider.bounds;
            float rise = box.max.y - transform.position.y;
            if (rise < 0.8f || rise > 6f)
                continue;
            if (transform.position.y > box.max.y - 0.35f
                && transform.position.x > box.min.x && transform.position.x < box.max.x
                && transform.position.z > box.min.z && transform.position.z < box.max.z)
                continue;

            Vector3 stand = new Vector3(
                Mathf.Clamp(transform.position.x, box.min.x + 0.4f, box.max.x - 0.4f),
                box.max.y,
                Mathf.Clamp(transform.position.z, box.min.z + 0.4f, box.max.z - 0.4f));
            float gap = Horizontal(stand);
            if (gap < 1.2f || gap > 12f || rise <= bestRise)
                continue;
            bestRise = rise;
            best = stand;
            found = true;
        }

        if (!found)
            return;

        nextPlatformAt = Time.time + 2.5f;
        if (!TryBlitz(best, null, 1f) && bestRise < 1.4f)
        {
            jumpBoosting = true;
            jumpTime = 0f;
        }
    }

    static bool IsPlatform(Collider collider)
    {
        Transform node = collider.transform;
        while (node != null)
        {
            if (node.GetComponent<Hd2Platform>() != null)
                return true;
            if (node.name.IndexOf("platform", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            node = node.parent;
        }

        return false;
    }

    void TickWander()
    {
        ReleaseGuns();
        if (wander == WanderKind.Pickup)
        {
            if (pickup == null || !FindWeapon(10f, out pickup))
            {
                wander = WanderKind.Walk;
                return;
            }

            Vector3 at = PickupPoint(pickup);
            moveDir = Flat(at - transform.position);
            if (moveDir.sqrMagnitude < 0.0001f || Horizontal(at) < 0.7f)
            {
                Transform hand = PistolHand();
                if (hand != null)
                    TakeWeapon(pickup, hand);
                wander = WanderKind.Walk;
                moveDir = WanderDirection();
            }
        }
        else if (wander == WanderKind.Turn)
        {
            moveDir = Vector3.zero;
        }
        else if (wander == WanderKind.Walk || wander == WanderKind.Blitz)
        {
            if (WallAhead(1.6f, out Vector3 away))
            {
                Vector3 blended = Vector3.Slerp(moveDir, away, 0.5f).normalized;
                if (!WaterAlong(blended, 2.4f))
                    moveDir = blended;
            }

            moveDir = ClearOfWater(moveDir);
            if (wander == WanderKind.Blitz && !traveling && !grinding && meter != null && meter.Charges >= 1f)
                TryBlitz(BlitzLanding(moveDir, true), null, 1f);
        }

        if (!traveling && !grinding)
            moveDir = ClearOfWater(moveDir);
        if (moveDir.sqrMagnitude > 0.0001f && !traveling && !grinding)
            Face(moveDir);
        AimAt(transform.position + Vector3.up * 1.2f + transform.forward * 8f, false);
    }

    void TickCombat()
    {
        if (target == null)
            return;

        if (Time.time < attackAt)
        {
            moveDir = Vector3.zero;
            Shoot(false);
            return;
        }

        Vector3 to = Flat(target.position - transform.position);
        if (!traveling && to.sqrMagnitude > 0.0001f)
            Face(to);
        AimAt(CombatAimPoint(target), true);
        Shoot(true);

        // Shot from behind: turn round first, then move.
        if (Answering() && !traveling && !grinding && Vector3.Angle(transform.forward, to) > 45f)
        {
            moveDir = Vector3.zero;
            return;
        }

        // Someone carrying a flag home doesn't jump around an enemy.
        bool carryingFlag = Hd2CaptureTheFlag.Playing && flagJob == FlagJob.Carry;
        if (combat == CombatKind.Blitz && !carryingFlag)
        {
            moveDir = Vector3.zero;
            if (!combatBlitzSent && !traveling && meter != null && meter.Charges >= 1f)
                combatBlitzSent = TryBlitzBehind();
            return;
        }

        if (combat == CombatKind.Sprint || combat == CombatKind.Strafe)
        {
            if (Time.time >= strafeFlipAt)
                FlipSideStep(false);
            else if (combat == CombatKind.Strafe && !wallReversed && WallAhead(1.2f, out _))
                FlipSideStep(true);

            Vector3 side = Vector3.Cross(Vector3.up, to.sqrMagnitude > 0.0001f ? to : transform.forward).normalized * strafeSign;
            moveDir = combat == CombatKind.Strafe ? (side + to.normalized * 0.45f).normalized : side;
            moveDir = ClearOfWater(moveDir);
        }

        if (!traveling && !grinding)
            JitterCombatMove(to);
        if (!traveling && !grinding)
            HoldPointWhileFighting();
        Vector3 toFlat = Flat(target.position - transform.position);
        StyleMove(target, toFlat, toFlat.magnitude);
        BackUpFrom(target.position + Vector3.up * 1.1f);
    }

    // ---- Control Point ----
    // Leaving the base: right after a spawn (and at GO) each bot blitzes out at a random
    // angle toward the point instead of walking out the door into the other team's fire.
    // At the point: a bot whose team doesn't own it goes and presses it, fighting on the
    // way. Once it's theirs they spread out on a ring around it, each at its own post,
    // facing out, and fight from there instead of chasing.
    bool spawnBurstArmed;
    float spawnBurstUntil;
    float spawnBurstAt;
    float guardRadius = -1f;
    Vector3 guardPost;
    float guardPostAt = -1f;

    // Up to two blitzes to clear the base; the second only while still near the spawn.
    const int SpawnBursts = 2;
    const float SpawnBurstNear = 20f;
    int spawnBurstsLeft;
    Vector3 spawnBurstFrom;

    void ArmSpawnBurst()
    {
        spawnBurstArmed = true;
        spawnBurstsLeft = SpawnBursts;
        spawnBurstFrom = transform.position;
        spawnBurstUntil = Time.time + 4f;
        spawnBurstAt = Time.time + Random.Range(0.05f, 0.6f);
    }

    void TrySpawnBurst()
    {
        if (!spawnBurstArmed)
            return;
        if (Hd2SpawnField.Locked)
        {
            // Waiting for GO: go the moment the gates open, each bot a little apart.
            spawnBurstUntil = Time.time + 4f;
            spawnBurstAt = Time.time + Random.Range(0.05f, 0.6f);
            return;
        }

        if (Time.time > spawnBurstUntil || (health != null && health.IsDead))
        {
            spawnBurstArmed = false;
            return;
        }

        if (Time.time < spawnBurstAt || traveling || grinding || blitzPending || body == null || !body.isGrounded)
            return;
        if (meter == null || meter.Charges < 1f)
        {
            spawnBurstArmed = false;
            return;
        }

        Hd2TeamButton point = ChoosePoint();
        Hd2Hill hill = Hd2KingOfTheHill.Hill;
        Hd2Flag enemyFlag = Hd2CaptureTheFlag.FlagOf(EnemyOf(team));
        Vector3 toward = hill != null ? Flat(hill.Center - transform.position)
            : enemyFlag != null ? Flat(enemyFlag.Home - transform.position)
            : point != null ? Flat(point.transform.position - transform.position)
            : Flat(transform.forward);
        if (toward.sqrMagnitude < 0.0001f)
            toward = Flat(transform.forward);
        toward.Normalize();
        for (int attempt = 0; attempt < 6; attempt++)
        {
            float angle = Random.Range(-60f, 60f);
            Vector3 dir = Quaternion.AngleAxis(angle, Vector3.up) * toward;
            float reach = Random.Range(7f, BlitzRange - 1f);
            if (!FloorBelow(transform.position + dir * reach, out Vector3 floor))
                continue;
            if (TryBlitz(floor, null, 1f))
            {
                // Chain a second blitz once this one lands, if the bot is still close to base.
                spawnBurstsLeft--;
                bool nearBase = Flat(floor - spawnBurstFrom).magnitude < SpawnBurstNear;
                spawnBurstArmed = spawnBurstsLeft > 0 && nearBase;
                spawnBurstUntil = Time.time + 4f;
                spawnBurstAt = Time.time + 0.1f;
                return;
            }
        }

        // Nowhere clear this frame; try again shortly.
        spawnBurstAt = Time.time + 0.25f;
    }

    // ---- Where a blitz may go ----
    // A player can only blitz where their aim arc reaches: it stops at the first floor,
    // ceiling or wall, and the body must fit at the landing. A bot picks its landing
    // directly, so every blitz (TryBlitz, and again at launch) has to find an arc to it
    // that is clear at chest height. The bot then flies that arc. The higher ones get it
    // up over a ledge's lip; the top one is about as high as a player's aim arc bends.
    static readonly float[] BlitzLifts = { 0f, 1f, 2f, 3f };
    const float FlightRadius = 0.2f;
    static readonly Collider[] landingTouch = new Collider[32];

    bool FindFlight(Vector3 landing, Hd2GrindRail rail, out float hop)
    {
        Vector3 start = transform.position;
        hop = HopFor(start, landing);
        // Walls are often a single face, so the back of a face blocks too.
        bool previous = Physics.queriesHitBackfaces;
        Physics.queriesHitBackfaces = true;
        bool clear = false;
        if (rail != null || FitsAt(landing))
        {
            float low = hop;
            for (int i = 0; i < BlitzLifts.Length && !clear; i++)
            {
                hop = low + BlitzLifts[i];
                clear = ClearFlight(start, landing, hop);
            }
        }

        Physics.queriesHitBackfaces = previous;
        return clear;
    }

    // The chest's path along the same arc TickTravel flies.
    bool ClearFlight(Vector3 start, Vector3 landing, float hop)
    {
        const int Steps = 8;
        Vector3 previous = start + Vector3.up * ChestHeight;
        for (int step = 1; step <= Steps; step++)
        {
            float t = step / (float)Steps;
            Vector3 next = Vector3.Lerp(start, landing, t) + Vector3.up * (4f * hop * t * (1f - t) + ChestHeight);
            Vector3 delta = next - previous;
            float distance = delta.magnitude;
            if (distance > 0.001f)
            {
                int count = Physics.SphereCastNonAlloc(previous, FlightRadius, delta / distance, probeHits, distance, ~0, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < count; i++)
                {
                    if (StopsFlight(probeHits[i].collider))
                        return false;
                }
            }

            previous = next;
        }

        return true;
    }

    // Room for the body from the knees up, so it never lands in a wall or under a low roof.
    bool FitsAt(Vector3 landing)
    {
        int count = Physics.OverlapCapsuleNonAlloc(landing + Vector3.up * 0.75f, landing + Vector3.up * 1.6f, FlightRadius, landingTouch, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            if (StopsFlight(landingTouch[i]))
                return false;
        }

        return true;
    }

    // Solid parts of the map. Not bodies, loose guns, rails, or carts (BlocksRoute handles
    // those), and not the spawn shields (TickTravel stops at one that is not ours).
    bool StopsFlight(Collider hit)
    {
        if (hit == null || hit.transform.IsChildOf(transform) || Hd2DropShield.PassesBody(hit))
            return false;
        if (hit.attachedRigidbody != null && !hit.attachedRigidbody.isKinematic)
            return false;
        return hit.GetComponentInParent<Hd2SpawnField>() == null
            && hit.GetComponentInParent<Hd2Health>() == null
            && hit.GetComponentInParent<Hd2Locomotion>() == null
            && hit.GetComponentInParent<Hd2TeamButton>() == null
            && hit.GetComponentInParent<Hd2GrindRail>() == null
            && hit.GetComponentInParent<Hd2Payload>() == null
            && hit.GetComponentInParent<Hd2Water>() == null;
    }

    bool PointIsOurs(Hd2TeamButton point)
    {
        return point != null && team != Hd2Team.None && point.Owner == team && point.OccupantTeam != EnemyOf(team);
    }

    // A spot on a ring around the point, spread by spawn slot, standing on floor.
    Vector3 GuardPost(Hd2TeamButton point)
    {
        if (guardRadius < 0f)
            guardRadius = Random.Range(5f, 8.5f);
        if (Time.time < guardPostAt)
            return guardPost;

        guardPostAt = Time.time + 4f;
        Vector3 center = point.transform.position;
        Vector3 enemyBase = EnemyBaseDirection(center);
        float baseAngle = Mathf.Atan2(enemyBase.x, enemyBase.z) * Mathf.Rad2Deg;
        // Five posts: the middle ones face the enemy's side, the others cover the flanks.
        float[] offsets = { 0f, -45f, 45f, -100f, 100f };
        float angle = baseAngle + offsets[Mathf.Abs(spawnSlot) % offsets.Length] + Random.Range(-12f, 12f);
        for (float radius = guardRadius; radius >= 2.5f; radius -= 1.5f)
        {
            Vector3 dir = Quaternion.AngleAxis(angle, Vector3.up) * Vector3.forward;
            if (FloorBelow(center + dir * radius, out Vector3 floor) && Mathf.Abs(floor.y - center.y) < 2.5f
                && !StandingOnWater(floor) && !OutsidePlay(floor))
            {
                guardPost = floor;
                return guardPost;
            }
        }

        guardPost = center;
        return guardPost;
    }

    Vector3 EnemyBaseDirection(Vector3 center)
    {
        Hd2Team enemy = EnemyOf(team);
        var points = FindObjectsByType<Hd2SpawnPoint>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        Vector3 sum = Vector3.zero;
        int count = 0;
        for (int i = 0; i < points.Length; i++)
        {
            if (points[i] != null && points[i].team == enemy)
            {
                sum += points[i].transform.position;
                count++;
            }
        }

        Vector3 dir = count > 0 ? Flat(sum / count - center) : Flat(center - HomePosition());
        return dir.sqrMagnitude > 0.0001f ? dir.normalized : Vector3.forward;
    }

    // Fighting near the point: keep moving to it (or to the guard post) while shooting.
    void HoldPointWhileFighting()
    {
        if (Hd2KingOfTheHill.Playing)
        {
            HoldHillWhileFighting();
            return;
        }

        if (Hd2CaptureTheFlag.Playing)
        {
            FollowFlagWhileFighting();
            return;
        }

        if (!domination || !Hd2ControlPoint.Present)
            return;
        Hd2TeamButton point = ChoosePoint();
        if (point == null)
            return;

        bool ours = PointIsOurs(point);
        Vector3 goal = ours ? GuardPost(point) : point.transform.position;
        float gap = Horizontal(goal);
        if (!ours && gap < 1.25f)
        {
            ReachButton(point);
            if (StandingOver(point, out Vector3 off))
            {
                moveDir = off;
                return;
            }
        }

        float settle = ours ? 1.5f : 0.9f;
        if (gap <= settle)
            return;

        Vector3 to = Flat(goal - transform.position).normalized;
        Vector3 blended = moveDir.sqrMagnitude > 0.0001f ? (to * 0.75f + moveDir.normalized * 0.25f) : to;
        moveDir = ClearOfWater(blended.normalized);

        // Far from a point the other team holds: close in fast.
        if (!ours && gap > 9f && !blitzPending && meter != null && meter.Charges >= 1f
            && FloorBelow(transform.position + to * Mathf.Min(gap - 2f, BlitzRange - 1f), out Vector3 floor))
            TryBlitz(floor, null, 1f);
    }

    // ---- Combat jitter ----
    // Two bots that each strafe while turning to face the other can circle forever, since
    // neither gets within its 75 degree aim reach. Every 1 to 2.5 s a fighting bot may
    // stop dead for a moment or dart in a random direction relative to its target.
    float jitterNextAt;
    float jitterPauseUntil;
    float jitterMoveUntil;
    float jitterAngle;
    static readonly float[] JitterAngles = { 0f, 180f, 35f, -35f, 145f, -145f };

    void JitterCombatMove(Vector3 toTarget)
    {
        float now = Time.time;
        if (now >= jitterNextAt)
        {
            jitterNextAt = now + Random.Range(1f, 2.5f);
            float roll = Random.value;
            if (roll < 0.35f)
                jitterPauseUntil = now + Random.Range(0.35f, 1f);
            else if (roll < 0.7f)
            {
                jitterMoveUntil = now + Random.Range(0.4f, 0.9f);
                // Toward, away, or off at an angle; anything but the circling sidestep.
                jitterAngle = JitterAngles[Random.Range(0, JitterAngles.Length)];
            }
        }

        if (now < jitterPauseUntil)
        {
            moveDir = Vector3.zero;
            return;
        }

        if (now < jitterMoveUntil)
        {
            Vector3 flat = Flat(toTarget);
            if (flat.sqrMagnitude < 0.0001f)
                flat = Flat(transform.forward);
            if (flat.sqrMagnitude < 0.0001f)
                return;
            moveDir = ClearOfWater(Quaternion.AngleAxis(jitterAngle, Vector3.up) * flat.normalized);
        }
    }

    void BeginSideStep()
    {
        strafeSign = Random.value < 0.5f ? -1 : 1;
        wallReversed = false;
        ScheduleSideStep();
    }

    void FlipSideStep(bool fromWall)
    {
        strafeSign = -strafeSign;
        wallReversed = fromWall;
        ScheduleSideStep();
    }

    void ScheduleSideStep()
    {
        float hold = combat == CombatKind.Sprint ? Random.Range(0.1f, 0.5f) : 0.35f;
        strafeFlipAt = Time.time + hold;
    }

    void Shoot(bool combatFire)
    {
        if (combatFire && (Time.time < attackAt || !aimOnTarget))
            combatFire = false;
        if (combatFire && TeammateInLine())
            combatFire = false;

        bool shocksCharging = TickShocksCharge(combatFire);

        GetComponentsInChildren(heldSmgs);
        for (int i = 0; i < heldSmgs.Count; i++)
            heldSmgs[i].botHeld = combatFire;
        GetComponentsInChildren(heldBursts);
        for (int i = 0; i < heldBursts.Count; i++)
            heldBursts[i].botHeld = combatFire;
        GetComponentsInChildren(heldLasers);
        for (int i = 0; i < heldLasers.Count; i++)
            heldLasers[i].botHeld = combatFire;
        if (!combatFire)
            return;

        if (Time.time >= nextPistolFire)
        {
            nextPistolFire = Time.time + GapAt(0.2f);
            GetComponentsInChildren(heldPistols);
            for (int i = 0; i < heldPistols.Count; i++)
                heldPistols[i].BotTap();
        }

        if (Time.time < nextPump)
            return;
        nextPump = Time.time + GapAt(0.85f);
        // Shotguns hold fire until the target is inside their reach.
        bool inShotgunReach = target == null || Horizontal(target.position) <= ShotgunReach;
        GetComponentsInChildren(heldShotguns);
        for (int i = 0; i < heldShotguns.Count && inShotgunReach; i++)
            heldShotguns[i].BotTap();
        if (!shocksCharging)
        {
            GetComponentsInChildren(heldShocks);
            for (int i = 0; i < heldShocks.Count; i++)
                heldShocks[i].BotTap();
        }
        GetComponentsInChildren(heldRockets);
        for (int i = 0; i < heldRockets.Count; i++)
            heldRockets[i].BotTap();
    }

    GunStyle Style()
    {
        if (Time.time < gunStyleAt)
            return gunStyle;
        gunStyleAt = Time.time + 0.5f;
        if (GetComponentInChildren<Hd2RocketLauncher>() != null)
            gunStyle = GunStyle.Rockets;
        else if (GetComponentInChildren<Hd2Shotgun>() != null)
            gunStyle = GunStyle.Shotgun;
        else if (GetComponentInChildren<Hd2Shocks>() != null)
            gunStyle = GunStyle.Shocks;
        else
            gunStyle = GunStyle.Standard;
        return gunStyle;
    }

    // Rockets, and charged shock orbs, go at the feet: the blast does the work and a near miss
    // still hurts. Everything else aims at the chest.
    Vector3 CombatAimPoint(Transform foe)
    {
        GunStyle style = Style();
        if (style == GunStyle.Rockets || (style == GunStyle.Shocks && ShocksCharging()))
            return foe.position + Vector3.up * 0.15f;
        return foe.position + Vector3.up * 1.1f;
    }

    bool ShocksCharging()
    {
        GetComponentsInChildren(heldShocks);
        for (int i = 0; i < heldShocks.Count; i++)
        {
            if (heldShocks[i] != null && heldShocks[i].BotCharging)
                return true;
        }

        return false;
    }

    // Now and then a shocks bot holds the trigger for a charged orb (5 to 30 m away), aims it
    // at the feet while it builds, and lets go once it is full and the shot is clear. Returns
    // true while charging, so the plain bolts hold off.
    bool TickShocksCharge(bool combatFire)
    {
        GetComponentsInChildren(heldShocks);
        if (heldShocks.Count == 0)
            return false;

        bool charging = false;
        for (int i = 0; i < heldShocks.Count; i++)
        {
            Hd2Shocks shocks = heldShocks[i];
            if (shocks == null || !shocks.BotCharging)
                continue;
            charging = true;
            if (shocks.BotChargeReady && combatFire)
                shocks.BotReleaseCharge();
            else if (shocks.BotChargeHeld > 4f)
            {
                // Held too long without a clean shot (lost the target, or it ducked away).
                if (combatFire)
                    shocks.BotReleaseCharge();
                else
                    shocks.BotCancelCharge();
            }
        }

        if (charging || !combatFire || target == null || Time.time < nextShockChargeAt)
            return charging;

        float distance = Horizontal(target.position);
        nextShockChargeAt = Time.time + Random.Range(3f, 6f);
        if (distance < 5f || distance > 30f || Random.value > 0.45f)
            return false;
        for (int i = 0; i < heldShocks.Count; i++)
        {
            if (heldShocks[i] != null)
            {
                heldShocks[i].BotStartCharge();
                return true;
            }
        }

        return false;
    }

    // Movement on top of the usual combat footwork, by weapon:
    //  shotgun - thrust in close (a blitz that lands a couple of meters from the target),
    //            then walk in and circle at point-blank range;
    //  rockets - take the high ground (platforms, base decks), hold it, and back off from
    //            anyone too close for a safe blast.
    void StyleMove(Transform foe, Vector3 flat, float distance)
    {
        if (foe == null || traveling || grinding || blitzPending)
            return;

        GunStyle style = Style();
        Vector3 forward = distance > 0.05f ? flat / distance : Flat(transform.forward).normalized;
        Vector3 side = Vector3.Cross(Vector3.up, forward) * strafeSign;
        if (style == GunStyle.Shotgun)
        {
            if (distance > 8f && Time.time >= nextRushAt && meter != null && meter.Charges >= 1f
                && body != null && body.isGrounded && !Hd2SpawnField.Locked)
            {
                nextRushAt = Time.time + Random.Range(2f, 3.5f);
                float reach = Mathf.Min(distance - 2.5f, BlitzRange - 0.5f);
                Vector3 probe = transform.position + forward * reach + side * Random.Range(-1.2f, 1.2f);
                if (FloorBelow(probe, out Vector3 floor) && TryBlitz(floor, null, 1f))
                    return;
            }

            moveDir = distance > 3f ? (forward + side * 0.25f).normalized : side;
            moveDir = ClearOfWater(moveDir);
            return;
        }

        if (style == GunStyle.Rockets)
        {
            TryMountPlatform();
            bool above = transform.position.y > foe.position.y + 1.5f;
            if (distance < 7f)
                moveDir = (-forward + side * 0.4f).normalized;
            else if (above)
                moveDir = Vector3.zero;
            moveDir = ClearOfWater(moveDir);
        }
    }

    void StopMotion()
    {
        StopBlitzTrail();
        blitzPending = false;
        traveling = false;
        grinding = false;
        grindRail = null;
        travelRail = null;
        jumpBoosting = false;
        jumpTime = 0f;
        // Stopping never cancels a fall already under way.
        if (body == null || !body.enabled || body.isGrounded || verticalVelocity > 0f)
            verticalVelocity = 0f;
        moveDir = Vector3.zero;
    }

    // ---------------------------------------------------------------- victory dance
    // When a team match ends, the winning team's living bots turn to centre court and,
    // a beat later, dance until the scene changes: raise the roof, alternating fist pumps,
    // an overhead wave, then a spin. Each bot starts on its own move, a little off the
    // others, so they don't move in lockstep. Guns stay in hand.
    void TickDance()
    {
        if (health == null || health.IsDead || body == null || !body.enabled)
        {
            dancing = false;
            return;
        }

        bool won = Hd2MatchStats.MatchOver && Hd2MatchStats.Winner != Hd2Team.None && team == Hd2MatchStats.Winner;
        if (!won)
            return;

        if (!dancing)
        {
            if (!body.isGrounded)
                return;
            if (danceAt < 0f)
            {
                danceAt = Time.time + Random.Range(0.6f, 1.4f);
                Vector3 toCenter = hasCenter ? mapCenter - transform.position : transform.forward;
                toCenter.y = 0f;
                danceYaw = toCenter.sqrMagnitude > 0.01f
                    ? Quaternion.LookRotation(toCenter).eulerAngles.y
                    : transform.eulerAngles.y;
            }

            TurnTo(danceYaw, 0f);
            if (Time.time < danceAt)
                return;
            StartDance();
        }

        float beats = DanceBeats();
        TurnTo(danceYaw, DanceSpin(beats) + 8f * Mathf.Sin(beats * Mathf.PI * 0.5f));
    }

    void TurnTo(float yaw, float extra)
    {
        Quaternion goal = Quaternion.Euler(0f, yaw + extra, 0f);
        transform.rotation = Quaternion.RotateTowards(transform.rotation, goal, 540f * Time.deltaTime);
    }

    void StartDance()
    {
        dancing = true;
        danceStart = Time.time;
        // Start on a random move (8 beats each) and a little off the beat.
        danceOffset = Random.Range(0, 3) * 8f + Random.Range(0f, 0.25f);
        danceHips = FindNamed(transform, "Hips");
        danceChest = danceHips != null ? FindNamed(danceHips, "Chest") : null;
        danceHead = danceHips != null ? FindNamed(danceHips, "Head") : null;
        danceHipsRest = Local(danceHips);
        danceChestRest = Local(danceChest);
        danceHeadRest = Local(danceHead);
    }

    float DanceBeats()
    {
        return (Time.time - danceStart) * DanceBeatsPerSecond + danceOffset;
    }

    // Moves loop every 28 beats: roof 0-8, pumps 8-16, wave 16-24, spin 24-28.
    static int DanceMove(float beats)
    {
        float at = Mathf.Repeat(beats, 28f);
        return at < 8f ? 0 : at < 16f ? 1 : at < 24f ? 2 : 3;
    }

    static float DanceSpin(float beats)
    {
        float at = Mathf.Repeat(beats, 28f);
        if (at < 24f)
            return 0f;
        return 360f * Mathf.SmoothStep(0f, 1f, (at - 24f) / 4f);
    }

    void PoseDance()
    {
        float beats = DanceBeats();
        float blend = Mathf.Clamp01((Time.time - danceStart) / 0.5f);
        int move = DanceMove(beats);
        // 1 on each beat, 0 halfway between: the bounce.
        float bounce = 0.5f + 0.5f * Mathf.Cos(beats * Mathf.PI * 2f);
        float sway = Mathf.Sin(beats * Mathf.PI);

        Vector3 up = Vector3.up;
        Vector3 forward = transform.forward;
        Vector3 right = transform.right;

        if (danceHips != null)
        {
            SetLocal(danceHips, danceHipsRest);
            danceHips.rotation = Quaternion.AngleAxis(5f * sway * blend, forward) * danceHips.rotation;
        }

        if (danceChest != null)
        {
            SetLocal(danceChest, danceChestRest);
            float twist = move == 2 ? 14f * sway : 9f * sway;
            danceChest.rotation = Quaternion.AngleAxis(twist * blend, up)
                * Quaternion.AngleAxis(7f * bounce * blend, right)
                * danceChest.rotation;
        }

        // Legs: knee-lift march on the beat, or sway together during the wave.
        gaitWeight = 0.8f * blend;
        if (move == 2)
        {
            float side = Mathf.Sin(beats * Mathf.PI * 0.5f);
            PoseWalkLeg(thighL, shinL, footL, restThighL, restShinL, restFootL, side, 0.2f, right * 0.45f);
            PoseWalkLeg(thighR, shinR, footR, restThighR, restShinR, restFootR, side, 0.2f, right * 0.45f);
        }
        else
        {
            float march = move == 3 ? 0.2f : 0.4f;
            PoseWalkLeg(thighL, shinL, footL, restThighL, restShinL, restFootL, sway, Mathf.Max(0f, sway), forward * march);
            PoseWalkLeg(thighR, shinR, footR, restThighR, restShinR, restFootR, -sway, Mathf.Max(0f, -sway), forward * march);
        }

        // Arms: reach targets around each shoulder, eased so moves flow into each other.
        DanceArm(upperL, foreL, handL, -1f, move, beats, bounce, blend);
        DanceArm(upperR, foreR, handR, 1f, move, beats, bounce, blend);

        if (danceHead != null)
        {
            SetLocal(danceHead, danceHeadRest);
            danceHead.rotation = Quaternion.AngleAxis(12f * bounce * blend, right) * danceHead.rotation;
        }
    }

    void DanceArm(Transform upper, Transform fore, Transform hand, float side, int move, float beats, float bounce, float blend)
    {
        if (upper == null || fore == null)
            return;

        Vector3 up = Vector3.up;
        Vector3 forward = transform.forward;
        Vector3 outward = transform.right * side;
        Vector3 shoulder = upper.position;
        Vector3 goal;
        switch (move)
        {
            case 0:
                // Raise the roof: both palms push up on every beat.
                goal = shoulder + up * (0.25f + 0.3f * bounce) + forward * 0.15f + outward * 0.3f;
                break;
            case 1:
            {
                // Fist pumps, one arm up while the other drops to the chest, swapping each beat.
                float mine = 0.5f + 0.5f * Mathf.Sin(beats * Mathf.PI + (side < 0f ? 0f : Mathf.PI));
                Vector3 high = shoulder + up * 0.6f + outward * 0.22f + forward * 0.1f;
                Vector3 low = shoulder + forward * 0.35f - up * 0.05f + outward * 0.1f;
                goal = Vector3.Lerp(low, high, mine);
                break;
            }
            case 2:
                // Overhead wave, both arms swaying side to side.
                // Both lean the same way, but the inner hand never passes its own shoulder.
                goal = shoulder + up * 0.55f + outward * 0.28f + transform.right * (0.18f * Mathf.Sin(beats * Mathf.PI * 0.5f));
                break;
            default:
                // Spin with arms out.
                goal = shoulder + outward * 0.6f + up * 0.15f;
                break;
        }

        // Keep every hand on its own side of the body: at least 0.1 m outside its shoulder.
        Vector3 across = transform.right * side;
        float shoulderOut = Vector3.Dot(shoulder - transform.position, across);
        float goalOut = Vector3.Dot(goal - transform.position, across);
        float minOut = Mathf.Max(0.1f, shoulderOut) + 0.1f;
        if (goalOut < minOut)
            goal += across * (minOut - goalOut);

        Vector3 from = hand != null ? hand.position : fore.position;
        float ease = 1f - Mathf.Exp(-14f * Time.deltaTime);
        Vector3 reach = Vector3.Lerp(from, goal, ease * Mathf.Max(0.2f, blend));
        // No pull toward the chest while dancing; that is what folded the arms across it.
        PoseArm(upper, fore, hand, reach, side, 0f);
    }

    // After the match ends a bot stops moving, but gravity keeps working: anyone caught
    // mid-hop, mid-blitz or on a rail drops and lands instead of hanging in the air.
    void SettleToGround()
    {
        if (body == null || !body.enabled || (health != null && health.IsDead))
            return;

        float dt = Time.deltaTime;
        if (body.isGrounded && verticalVelocity <= 0f)
            verticalVelocity = -2f;
        else
            verticalVelocity = Mathf.Max(verticalVelocity - JumpGravity * dt, -25f);

        body.Move(Vector3.up * (verticalVelocity * dt));
    }

    void ReleaseGuns()
    {
        Shoot(false);
        GetComponentsInChildren(heldShocks);
        for (int i = 0; i < heldShocks.Count; i++)
        {
            if (heldShocks[i] != null)
                heldShocks[i].BotCancelCharge();
        }
    }

    void AimAt(Vector3 point, bool shake)
    {
        Vector3 aim = point;
        Vector3 fromBody = point - transform.position;
        if (shake && fromBody.sqrMagnitude > 0.01f)
        {
            float yaw = Mathf.Sin(Time.time * 1.9f) * AimError;
            float pitch = Mathf.Sin(Time.time * 2.5f + 1.7f) * AimError * 0.55f;
            aim = transform.position + Quaternion.Euler(pitch, yaw, 0f) * fromBody;
        }

        Vector3 chest = transform.position + Vector3.up * ChestHeight;
        Vector3 desired = aim - chest;
        if (desired.sqrMagnitude < 0.0001f)
            desired = transform.forward;
        desired.Normalize();
        if (!aimReady || aimDir.sqrMagnitude < 0.0001f)
        {
            aimDir = transform.forward;
            aimReady = true;
        }

        // The guns sweep toward the target but never past the arms' reach from the facing.
        // A target outside it never counts as on target, so the bot holds fire until it
        // has turned (or backed up) enough.
        Vector3 reachable = ClampToReach(desired);
        float maxRadians = TurnBudget() * Mathf.Deg2Rad;
        aimDir = ClampToReach(Vector3.RotateTowards(aimDir.normalized, reachable, maxRadians, 0f));
        aimOnTarget = Vector3.Angle(aimDir, desired) <= AimError + 2f;

        float distance = (aim - chest).magnitude;
        if (distance < 0.5f)
            distance = 8f;
        Vector3 swept = chest + aimDir * distance;
        AimHand(rightHand, upperR, foreR, handR, swept, 0.12f);
        AimHand(leftHand, upperL, foreL, handL, swept, -0.12f);
    }

    // Limits a direction to AimReachDegrees of yaw off the body's facing and of pitch off level.
    Vector3 ClampToReach(Vector3 dir)
    {
        if (dir.sqrMagnitude < 0.0001f)
            return transform.forward;
        dir.Normalize();
        Vector3 forward = Flat(transform.forward);
        forward = forward.sqrMagnitude > 0.0001f ? forward.normalized : Vector3.forward;

        Vector3 flat = Flat(dir);
        float yaw = flat.sqrMagnitude > 0.000001f ? Vector3.SignedAngle(forward, flat, Vector3.up) : 0f;
        float pitch = Mathf.Asin(Mathf.Clamp(dir.y, -1f, 1f)) * Mathf.Rad2Deg;
        float clampedYaw = Mathf.Clamp(yaw, -AimReachDegrees, AimReachDegrees);
        float clampedPitch = Mathf.Clamp(pitch, -AimReachDegrees, AimReachDegrees);
        if (Mathf.Approximately(yaw, clampedYaw) && Mathf.Approximately(pitch, clampedPitch))
            return dir;

        Vector3 heading = Quaternion.AngleAxis(clampedYaw, Vector3.up) * forward;
        Vector3 across = Vector3.Cross(Vector3.up, heading);
        return Quaternion.AngleAxis(-clampedPitch, across) * heading;
    }

    // True when the point is too far above or below to aim at from here.
    bool TooSteep(Vector3 point)
    {
        Vector3 to = point - (transform.position + Vector3.up * ChestHeight);
        if (to.sqrMagnitude < 0.0001f)
            return false;
        return Mathf.Abs(Mathf.Asin(Mathf.Clamp(to.normalized.y, -1f, 1f)) * Mathf.Rad2Deg) > AimReachDegrees;
    }

    // Steps straight away from a target that is too steep to aim at, until it comes into reach.
    void BackUpFrom(Vector3 point)
    {
        if (traveling || grinding || !TooSteep(point))
            return;
        Vector3 away = Flat(transform.position - point);
        away = away.sqrMagnitude > 0.0001f ? away.normalized : -Flat(transform.forward).normalized;
        moveDir = ClearOfWater(away);
    }

    void AimHand(Transform hand, Transform upper, Transform fore, Transform bone, Vector3 aim, float side)
    {
        Transform gun = GunOn(hand);
        if (gun == null)
        {
            if (hand != null)
            {
                hand.localPosition = Vector3.zero;
                hand.localRotation = Quaternion.identity;
            }

            HangArm(upper, fore, bone);
            return;
        }

        bool pistol = IsPistolGrip(gun);
        if (pistol)
        {
            // Start each frame from the seated grip. The fist fit below nudges the gun,
            // and those nudges used to pile up frame after frame until the pistol sat
            // well out of the hand.
            if (hand != null)
                hand.localPosition = Vector3.zero;
            RestoreSeat(gun);
        }

        Transform muzzle = FindNamed(gun, "Muzzle");
        if (muzzle == null)
            muzzle = FindNamed(gun, "Barrel");
        // Long guns aim along the line from the shoulder. Measured from the muzzle, each
        // frame's aim moved the muzzle, which changed the next frame's aim; up close that
        // made shotguns flick between poses.
        Vector3 from = !pistol && upper != null ? upper.position : muzzle != null ? muzzle.position : gun.position;
        Vector3 dir = aim - from;
        if (dir.sqrMagnitude < 0.01f)
            dir = transform.forward;
        dir.Normalize();

        if (upper != null && fore != null)
        {
            Vector3 shoulder = upper.position;
            float extra = pistol ? (bone == handR ? tipReachR : tipReachL) : 0f;
            Vector3 wrist = aim + transform.right * side - dir * extra;
            if ((wrist - shoulder).sqrMagnitude > 0.01f)
                PoseArm(upper, fore, bone, wrist, side);
        }

        if (pistol)
            StraightenHand(fore, bone);

        if (hand == null)
            return;

        if (pistol && bone != null)
            hand.localRotation = Quaternion.identity;
        else
            hand.localPosition = Vector3.zero;

        from = !pistol && upper != null ? upper.position : muzzle != null ? muzzle.position : gun.position;
        dir = aim - from;
        if (dir.sqrMagnitude < 0.01f)
        {
            KeepFistOnArm(hand, fore, bone);
            PoseGripFingers(bone, gun);
            return;
        }
        dir.Normalize();
        Vector3 barrel = muzzle != null ? muzzle.forward : hand.forward;
        Vector3 level = Vector3.ProjectOnPlane(Vector3.up, dir);
        if (muzzle != null && level.sqrMagnitude > 0.0001f)
        {
            // Point the Muzzle at the aim with its up (the top of the gun) as close to the
            // sky as the aim allows, so the gun is held upright, not on its side.
            Quaternion want = Quaternion.LookRotation(dir, level.normalized);
            hand.rotation = want * Quaternion.Inverse(muzzle.rotation) * hand.rotation;
            KeepFistOnArm(hand, fore, bone);
            PoseGripFingers(bone, gun);
            return;
        }

        if (barrel.sqrMagnitude < 0.0001f || Vector3.Dot(barrel, dir) > 0.9995f)
        {
            KeepFistOnArm(hand, fore, bone);
            PoseGripFingers(bone, gun);
            return;
        }
        hand.rotation = Quaternion.FromToRotation(barrel, dir) * hand.rotation;
        KeepFistOnArm(hand, fore, bone);
        PoseGripFingers(bone, gun);
    }

    // Bots place the hand themselves, so only the fingers come from the gun's markers.
    void PoseGripFingers(Transform bone, Transform gun)
    {
        if (bone == null || gun == null)
            return;

        Hd2GripHand grip = bone == handR ? gripHandR : bone == handL ? gripHandL : null;
        if (grip == null)
            return;

        grip.Track(gun);
        // Every grip gun has a posed Wrist marker; only the bots' own starting pistols
        // keep their older fist fit (they look right that way). Burst, shocks and laser
        // used to share the pistols' fit and sat well off the hand.
        if (gun.GetComponent<Hd2Pistol>() == null)
            TurnHandToGrip(grip, gun);
        grip.ApplyFingers();
    }

    // Long guns: turn the robot hand to the gun's Wrist marker (how every grip was posed),
    // then slide the gun so that marker sits on the wrist. Only the hand's angle changes,
    // never its position, and the gun is placed from the hand each frame, so nothing builds
    // up. (Moving the hand bone onto the marker fed back through the gun every frame:
    // shotguns ran off into the distance and pistol forearms spun.) Pistols keep their
    // own fist fit, which already looked right.
    static void TurnHandToGrip(Hd2GripHand grip, Transform gun)
    {
        if (!grip.Baked || gun == null)
            return;

        Transform wrist = grip.Wrist;
        // The gun hangs under the hand bone, so turning the hand turns the gun with it.
        // Put the aimed gun's angle back afterwards, then slide it onto the wrist.
        Quaternion aimed = gun.rotation;
        grip.hand.rotation = wrist.rotation * grip.MirrorOffset(Hd2GripHand.HandSlot);
        gun.rotation = aimed;
        gun.position += grip.hand.position - wrist.position;
    }

    static bool IsPistolGrip(Transform gun)
    {
        return gun.GetComponent<Hd2Pistol>() != null
            || gun.GetComponent<Hd2Shocks>() != null
            || gun.GetComponent<Hd2LaserPistol>() != null
            || gun.GetComponent<Hd2BurstPistol>() != null;
    }

    static void StraightenHand(Transform fore, Transform bone)
    {
        if (fore == null || bone == null)
            return;

        Transform tip = null;
        for (int i = 0; i < bone.childCount; i++)
        {
            Transform child = bone.GetChild(i);
            if (child.name.IndexOf("Tip", System.StringComparison.Ordinal) >= 0)
                tip = child;
        }

        Vector3 along = bone.position - fore.position;
        if (along.sqrMagnitude < 0.0001f)
            return;
        Vector3 tipDir = tip != null ? tip.position - bone.position : along;
        if (tipDir.sqrMagnitude < 0.0001f)
            return;
        bone.rotation = Quaternion.FromToRotation(tipDir, along) * bone.rotation;
    }

    static void RememberHandTip(Transform bone, ref float reach, ref Vector3 local)
    {
        reach = 0.06f;
        local = new Vector3(0f, 0.06f, 0f);
        if (bone == null)
            return;

        for (int i = 0; i < bone.childCount; i++)
        {
            Transform child = bone.GetChild(i);
            if (child.name.IndexOf("Tip", System.StringComparison.Ordinal) < 0)
                continue;
            local = child.localPosition;
            reach = Mathf.Max(0.02f, local.magnitude);
            return;
        }
    }

    static Transform GunOn(Transform hand)
    {
        if (hand == null)
            return null;
        Transform gun = GunChild<Hd2Shotgun>(hand);
        if (gun != null)
            return gun;
        gun = GunChild<Hd2Smg>(hand);
        if (gun != null)
            return gun;
        gun = GunChild<Hd2RocketLauncher>(hand);
        if (gun != null)
            return gun;
        gun = GunChild<Hd2Shocks>(hand);
        if (gun != null)
            return gun;
        gun = GunChild<Hd2LaserPistol>(hand);
        if (gun != null)
            return gun;
        gun = GunChild<Hd2BurstPistol>(hand);
        if (gun != null)
            return gun;
        return GunChild<Hd2Pistol>(hand);
    }

    static Transform GunChild<T>(Transform hand) where T : Component
    {
        T gun = hand.GetComponentInChildren<T>();
        return gun != null ? gun.transform : null;
    }

    bool SeesEnemy(out Transform enemy)
    {
        return LookForEnemy(out enemy, domination ? 28f : SeeRange, domination ? 70f : SeeHalfAngle);
    }

    bool LookForEnemy(out Transform enemy, float range, float halfAngle)
    {
        enemy = null;
        if (eye == null)
            return false;

        Hd2VisionCone.CopyFighters(seen);
        float best = range;
        float minDot = Mathf.Cos(halfAngle * Mathf.Deg2Rad);
        bool skipFriends = domination || payloadRole != Hd2PayloadRole.None || Hd2PayloadRace.Present;
        for (int i = 0; i < seen.Count; i++)
        {
            Transform other = seen[i];
            if (other == null || other == transform)
                continue;
            var life = other.GetComponent<Hd2Health>();
            if (life != null && life.IsDead)
                continue;
            if (skipFriends && Friendly(other))
                continue;
            Vector3 to = other.position + Vector3.up * 1.1f - eye.position;
            float distance = to.magnitude;
            if (distance > best || distance < 0.4f)
                continue;
            Vector3 dir = to / distance;
            if (Vector3.Dot(transform.forward, dir) < minDot)
                continue;
            if (Blocked(eye.position, dir, distance, other))
                continue;
            best = distance;
            enemy = other;
        }

        return enemy != null;
    }

    void GrabNearbyWeapon()
    {
        EnsureWeaponList();
        Transform hand = rightHand != null ? rightHand : leftHand;
        if (hand == null || cachedWeapons == null)
            return;
        if (homeSpawn != null && Horizontal(homeSpawn.position) < 4f)
            return;

        const float reach = 3f;
        for (int i = 0; i < cachedWeapons.Length; i++)
        {
            Component pickup = cachedWeapons[i];
            if (pickup == null)
                continue;
            Transform sphere = pickup.transform.Find("Sphere");
            if (sphere != null && !sphere.gameObject.activeInHierarchy)
                continue;
            if (Horizontal(sphere != null ? sphere.position : pickup.transform.position) > reach)
                continue;
            if (TakeWeapon(pickup, hand))
                return;
        }
    }

    static void EnsureWeaponList()
    {
        if (weaponListReady)
            return;

        var found = new List<Component>(32);
        AddWeapons<Hd2SmgPickup>(found);
        AddWeapons<Hd2RocketPickup>(found);
        AddWeapons<Hd2ShocksPickup>(found);
        AddWeapons<Hd2LaserPickup>(found);
        AddWeapons<Hd2ShotgunPickup>(found);
        AddWeapons<Hd2BurstPickup>(found);
        AddWeapons<Hd2DropShieldPickup>(found);
        cachedWeapons = found.ToArray();
        weaponListReady = true;
    }

    static void AddWeapons<T>(List<Component> found) where T : Component
    {
        T[] all = FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i] != null)
                found.Add(all[i]);
        }
    }

    void TrackEnemies()
    {
        if (Answering())
        {
            Engage(answering);
            return;
        }

        if (BestEnemy(out Transform seenEnemy))
        {
            lostTargetAt = -1f;
            Engage(seenEnemy);
            return;
        }

        if (mode != Mode.Combat)
            return;
        if (lostTargetAt < 0f)
            lostTargetAt = Time.time;
        if (Time.time - lostTargetAt > 0.4f)
            EnterWander();
    }

    /// <summary>
    /// Picks a living enemy. People on the button this bot is fighting stay in the list
    /// even when they stand outside the look cone, and fire spreads across that group
    /// instead of every bot locking the nearest body.
    /// </summary>
    bool BestEnemy(out Transform enemy)
    {
        enemy = null;
        GatherFightChoices();
        if (fightCount == 0)
            return false;

        for (int i = 0; i < fightCount; i++)
            fightShooters[i] = Shooters(fightChoices[i]);

        int openIndex = 0;
        for (int i = 1; i < fightCount; i++)
        {
            if (BetterChoice(i, openIndex))
                openIndex = i;
        }

        Transform open = fightChoices[openIndex];
        int targetIndex = target != null ? ChoiceIndex(target) : -1;
        if (targetIndex >= 0)
        {
            int onTarget = fightShooters[targetIndex];
            int onOpen = fightShooters[openIndex];
            bool crowded = open != target && onTarget > onOpen + 1;
            bool leaveForPoint = open != target && fightOnPoint[openIndex] && !fightOnPoint[targetIndex] && onOpen <= onTarget;
            if ((!crowded && !leaveForPoint) || !ShouldPeel(target))
            {
                enemy = target;
                return true;
            }
        }

        enemy = open;
        return enemy != null;
    }

    void GatherFightChoices()
    {
        fightCount = 0;
        if (eye == null)
            return;

        float cone = Mathf.Cos(70f * Mathf.Deg2Rad);
        int count = Hd2VisionCone.FighterCount;
        for (int i = 0; i < count; i++)
        {
            Transform other = Hd2VisionCone.FighterAt(i);
            if (other == null || other == transform || Friendly(other))
                continue;
            var life = other.GetComponent<Hd2Health>();
            if (life != null && life.IsDead)
                continue;

            Vector3 to = other.position + Vector3.up * 1.1f - eye.position;
            float distance = to.magnitude;
            if (distance < 0.4f || distance > 32f)
                continue;

            bool onPoint = OnFoughtPoint(other);
            if (!onPoint && Vector3.Dot(transform.forward, to / distance) < cone)
                continue;
            if (Blocked(eye.position, to / distance, distance, other))
                continue;
            if (fightCount >= fightChoices.Length)
                break;

            fightChoices[fightCount] = other;
            fightDistance[fightCount] = distance;
            fightOnPoint[fightCount] = onPoint;
            fightCount++;
        }
    }

    bool BetterChoice(int candidate, int best)
    {
        if (fightShooters[candidate] != fightShooters[best])
            return fightShooters[candidate] < fightShooters[best];
        if (fightOnPoint[candidate] != fightOnPoint[best])
            return fightOnPoint[candidate];
        return fightDistance[candidate] < fightDistance[best];
    }

    int ChoiceIndex(Transform body)
    {
        for (int i = 0; i < fightCount; i++)
        {
            if (fightChoices[i] == body)
                return i;
        }

        return -1;
    }

    bool OnFoughtPoint(Transform other)
    {
        if (Hd2KingOfTheHill.Playing)
            return OnFoughtHill(other);
        if (Hd2CaptureTheFlag.Playing)
            return OnFoughtFlag(other);

        var points = Hd2TeamButton.All;
        float ox = other.position.x;
        float oz = other.position.z;
        for (int i = 0; i < points.Count; i++)
        {
            Hd2TeamButton point = points[i];
            if (point == null)
                continue;
            Vector3 at = point.transform.position;
            float dx = ox - at.x;
            float dz = oz - at.z;
            if (dx * dx + dz * dz > 56.25f)
                continue;

            float mine = Horizontal(at);
            if (point == objective && mine <= 26f)
                return true;
            if (mine <= 12f)
                return true;
        }

        return false;
    }

    int Shooters(Transform victim)
    {
        if (victim == null)
            return 0;

        int count = 0;
        int fighters = Hd2VisionCone.FighterCount;
        for (int i = 0; i < fighters; i++)
        {
            Transform body = Hd2VisionCone.FighterAt(i);
            if (body == null || body == transform)
                continue;
            Hd2EnemyBot bot = body.GetComponent<Hd2EnemyBot>();
            if (bot == null || bot.team != team || bot.CombatTarget != victim)
                continue;
            count++;
        }

        return count;
    }

    bool ShouldPeel(Transform victim)
    {
        int mine = spawnSlot;
        int id = GetInstanceID();
        int fighters = Hd2VisionCone.FighterCount;
        for (int i = 0; i < fighters; i++)
        {
            Transform body = Hd2VisionCone.FighterAt(i);
            if (body == null || body == transform)
                continue;
            Hd2EnemyBot bot = body.GetComponent<Hd2EnemyBot>();
            if (bot == null || bot.team != team || bot.CombatTarget != victim)
                continue;
            if (bot.spawnSlot > mine || (bot.spawnSlot == mine && bot.GetInstanceID() > id))
                return false;
        }

        return true;
    }

    bool Blocked(Vector3 origin, Vector3 dir, float distance, Transform root)
    {
        int count = Physics.RaycastNonAlloc(origin, dir, sightHits, distance, ~0, QueryTriggerInteraction.Ignore);
        float nearest = distance;
        bool wall = false;
        for (int i = 0; i < count; i++)
        {
            if (sightHits[i].collider.GetComponentInParent<Hd2TeamButton>() != null)
                continue;
            Transform hit = sightHits[i].collider.transform;
            if (hit == transform || hit.IsChildOf(transform))
                continue;
            if (root != null && (hit == root || hit.IsChildOf(root)))
                continue;
            if (FriendlyBody(hit))
                continue;
            if (sightHits[i].distance < nearest)
            {
                nearest = sightHits[i].distance;
                wall = true;
            }
        }

        return wall;
    }

    bool FriendlyBody(Transform hit)
    {
        if (team == Hd2Team.None || hit == null)
            return false;
        return Hd2SpawnField.TeamOf(hit) == team;
    }

    // A teammate stands in the line of fire (a body-wide lane from the chest to the aim
    // point, or to the first wall). Bots hold fire instead of shooting through them.
    bool TeammateInLine()
    {
        if (team == Hd2Team.None)
            return false;

        Vector3 origin = transform.position + Vector3.up * ChestHeight;
        Vector3 aimPoint = target != null ? target.position + Vector3.up * 1.1f : origin + aimDir * 30f;
        Vector3 toAim = aimPoint - origin;
        float distance = toAim.magnitude;
        if (distance < 0.3f)
            return false;
        Vector3 dir = toAim / distance;
        int count = Physics.SphereCastNonAlloc(origin, 0.25f, dir, sightHits, distance, ~0, QueryTriggerInteraction.Ignore);
        float nearest = float.MaxValue;
        bool friendly = false;
        for (int i = 0; i < count; i++)
        {
            Collider collider = sightHits[i].collider;
            if (collider == null)
                continue;
            Transform hit = collider.transform;
            if (hit == transform || hit.IsChildOf(transform))
                continue;
            if (target != null && (hit == target || hit.IsChildOf(target)))
                continue;
            if (collider.GetComponentInParent<Hd2TeamButton>() != null)
                continue;
            float d = sightHits[i].distance;
            if (d <= 0f || d >= nearest)
                continue;
            nearest = d;
            friendly = FriendlyBody(hit);
        }

        return friendly;
    }

    Vector3 WanderDirection()
    {
        Vector3 dir = Random.insideUnitSphere;
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.01f)
            dir = transform.forward;
        dir.Normalize();
        if (hasCenter)
        {
            Vector3 home = Flat(mapCenter - transform.position);
            if (home.sqrMagnitude > 0.01f)
                dir = (dir + home.normalized * 0.35f).normalized;
        }

        if (WallAhead(2f, out Vector3 away))
            dir = (dir + away).normalized;
        return ClearOfWater(dir);
    }

    void Turn()
    {
        int sign = Random.value < 0.5f ? -1 : 1;
        if (WallAlong(transform.forward, 2f, out Vector3 away))
        {
            float side = Vector3.Dot(transform.right, away);
            if (Mathf.Abs(side) > 0.2f)
                sign = side > 0f ? 1 : -1;
        }

        Face(Quaternion.Euler(0f, 45f * sign, 0f) * transform.forward);
    }

    bool TryStartRail()
    {
        if (!ClosestRail(out Hd2GrindRail rail, out float along, out float sign))
            return false;
        Vector3 landing = rail.PointAlong(along);
        if (Horizontal(landing) > BlitzRange)
            return false;
        if (!TryBlitz(landing, rail, sign))
            return false;
        grindRail = rail;
        grindDistance = along;
        grindSign = sign;
        return true;
    }

    bool ClosestRail(out Hd2GrindRail rail, out float along, out float sign)
    {
        rail = null;
        along = 0f;
        sign = 1f;
        float best = BlitzRange;
        var rails = FindObjectsByType<Hd2GrindRail>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < rails.Length; i++)
        {
            if (rails[i] == null || rails[i].length < 1f)
                continue;
            for (float d = 0f; d <= rails[i].length; d += 1.5f)
            {
                float gap = Horizontal(rails[i].PointAlong(d));
                if (gap >= best)
                    continue;
                best = gap;
                rail = rails[i];
                along = d;
            }
        }

        if (rail == null)
            return false;
        float remain = rail.length - along;
        sign = remain >= along ? 1f : -1f;
        return true;
    }

    Vector3 BlitzLanding(Vector3 direction, bool preferUp)
    {
        if (direction.sqrMagnitude < 0.0001f)
            direction = transform.forward;
        direction.Normalize();
        Vector3 best = transform.position + direction * 6f;
        float bestScore = float.NegativeInfinity;
        bool found = false;
        float[] distances = { 6f, 9f, 13f };
        for (int i = 0; i < distances.Length; i++)
        {
            Vector3 probe = transform.position + direction * distances[i];
            if (!FloorBelow(probe, out Vector3 floor))
                continue;
            if (OutsidePlay(floor) || Horizontal(floor) > BlitzRange)
                continue;
            float rise = floor.y - transform.position.y;
            float score = distances[i] + (preferUp ? rise * 0.45f : 0f);
            if (score <= bestScore)
                continue;
            bestScore = score;
            best = floor;
            found = true;
        }

        return found ? best : transform.position;
    }

    bool TryBlitzBehind()
    {
        if (target == null)
            return false;
        Vector3 back = Flat(transform.position - target.position);
        if (back.sqrMagnitude < 0.01f)
            back = -transform.forward;
        back.Normalize();
        Vector3 side = Vector3.Cross(Vector3.up, back) * (Random.value < 0.5f ? -3.5f : 3.5f);
        Vector3 probe = target.position + back * 4f + side;
        Vector3 offset = probe - transform.position;
        offset.y = 0f;
        if (offset.magnitude > BlitzRange)
            probe = transform.position + offset.normalized * (BlitzRange - 0.5f);
        if (!FloorBelow(probe, out Vector3 floor))
            return false;
        return TryBlitz(floor, null, 1f);
    }

    bool TryBlitz(Vector3 landing, Hd2GrindRail rail, float sign)
    {
        if (Hd2SpawnField.Locked || blitzPending || traveling)
            return false;
        Vector3 flat = landing - transform.position;
        flat.y = 0f;
        if (flat.magnitude < 0.8f || flat.magnitude > BlitzRange || StandingOnWater(landing) || OutsidePlay(landing))
            return false;
        if (Hd2Payload.BlocksRoute(transform.position, landing))
            return false;
        // Some callers ask every frame: after a blocked path, wait a moment before looking again.
        if (Time.time < flightBlockedUntil && Time.frameCount != flightBlockedFrame)
            return false;
        if (!FindFlight(landing, rail, out _))
        {
            flightBlockedUntil = Time.time + 0.15f;
            flightBlockedFrame = Time.frameCount;
            return false;
        }

        if (meter != null && !meter.TrySpend())
            return false;

        BeginTravel(landing, rail, sign);
        return true;
    }

    // Like a player, a bot points an arm at where it will land before it blitzes there.
    // The thrust is spent when the aim starts; the blitz launches BlitzAimSeconds later.
    const float BlitzAimSeconds = 0.4f;
    bool blitzPending;
    float blitzLaunchAt;
    float flightBlockedUntil;
    int flightBlockedFrame;
    Vector3 pendingLanding;
    Hd2GrindRail pendingRail;
    float pendingSign;

    void BeginTravel(Vector3 landing, Hd2GrindRail rail, float sign)
    {
        if (blitzPending || traveling)
            return;
        blitzPending = true;
        blitzLaunchAt = Time.time + BlitzAimSeconds;
        pendingLanding = landing;
        pendingRail = rail;
        pendingSign = sign;
    }

    void TickBlitzAim()
    {
        if (!blitzPending || Time.time < blitzLaunchAt)
            return;
        blitzPending = false;
        if (traveling || (health != null && health.IsDead))
            return;
        // The bot moved while aiming. If its way is blocked now, it keeps the thrust.
        if (!FindFlight(pendingLanding, pendingRail, out float hop))
        {
            if (meter != null)
                meter.AddCharge();
            return;
        }

        LaunchTravel(pendingLanding, pendingRail, pendingSign, hop);
    }

    // Arm out toward the landing while aiming: the arm on that side of the body.
    void PoseBlitzAim()
    {
        if (!blitzPending)
            return;
        bool right = Vector3.Dot(pendingLanding - transform.position, transform.right) >= 0f;
        Transform upper = right ? upperR : upperL;
        Transform fore = right ? foreR : foreL;
        Transform bone = right ? handR : handL;
        if (upper != null && fore != null)
            PoseArm(upper, fore, bone, pendingLanding, right ? 1f : -1f);
    }

    void LaunchTravel(Vector3 landing, Hd2GrindRail rail, float sign, float hop)
    {
        grinding = false;
        grindRail = null;
        traveling = true;
        smoothedMove = Vector3.zero;
        blitzSmokeUntil = Time.time + Hd2Locomotion.BlitzSmokeSeconds;
        if (blitzSource != null && blitzSource.clip != null)
            blitzSource.PlayOneShot(blitzSource.clip);
        travelStart = transform.position;
        travelEnd = landing;
        travelHop = hop;
        PlayBlitzTrail();
        travelElapsed = 0f;
        travelRail = rail;
        travelSign = sign;
        if (rail != null)
        {
            grindRail = rail;
            grindSign = sign;
            grindDistance = rail.DistanceAlong(landing);
        }
    }

    const float StuckSeconds = 8f;

    void EscapeIfStuck()
    {
        const float still = 0.4f;
        if (traveling || grinding)
        {
            stuckAnchor = transform.position;
            stuckSince = Time.time;
            return;
        }

        Vector3 flat = transform.position - stuckAnchor;
        flat.y = 0f;
        if (flat.sqrMagnitude > still * still)
        {
            stuckAnchor = transform.position;
            stuckSince = Time.time;
            return;
        }

        if (Time.time - stuckSince < StuckSeconds)
            return;

        stuckSince = Time.time;
        if (InsideSolid(out Vector3 top))
        {
            body.enabled = false;
            transform.position = top + Vector3.up * 0.05f;
            body.enabled = true;
            verticalVelocity = 0f;
            return;
        }

        BlitzRandom();
    }

    // Ended up inside a rock or wall, where no walk or blitz gets out. Seen from above there is
    // a surface over the head, but looking up from inside there is no ceiling (a real roof has
    // an underside).
    bool InsideSolid(out Vector3 top)
    {
        top = transform.position;
        if (body == null)
            return false;
        Vector3 chest = transform.position + Vector3.up;
        float nearest = float.MaxValue;
        int count = Probe(chest + Vector3.up * 8f, Vector3.down, 8f);
        for (int i = 0; i < count; i++)
        {
            // The lowest surface over the chest: the top of what it is in.
            float over = 8f - probeHits[i].distance;
            if (over >= nearest || !StopsFlight(probeHits[i].collider))
                continue;
            nearest = over;
            top = probeHits[i].point;
        }

        if (nearest == float.MaxValue)
            return false;
        count = Probe(chest, Vector3.up, nearest + 0.05f);
        for (int i = 0; i < count; i++)
        {
            if (StopsFlight(probeHits[i].collider))
                return false;
        }

        return FitsAt(top) && !OutsidePlay(top);
    }

    void BlitzRandom()
    {
        for (int attempt = 0; attempt < 6; attempt++)
        {
            Vector3 dir = Random.insideUnitSphere;
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.01f)
                continue;
            dir.Normalize();
            Vector3 landing = BlitzLanding(dir, false);
            Vector3 flat = landing - transform.position;
            flat.y = 0f;
            if (flat.magnitude < 0.8f)
            {
                Vector3 probe = transform.position + dir * 6f;
                if (!FloorBelow(probe, out landing))
                    continue;
            }

            flat = landing - transform.position;
            flat.y = 0f;
            if (flat.magnitude < 0.8f || flat.magnitude > BlitzRange || StandingOnWater(landing) || OutsidePlay(landing))
                continue;

            if (meter != null && meter.Charges < 1f)
                return;

            if (TryBlitz(landing, null, 1f))
            {
                moveDir = flat.normalized;
                return;
            }
        }
    }

    void TickTravel()
    {
        if (traveling)
        {
            if (blitzRibbon != null && blitzRibbon.emitting)
                Hd2Locomotion.PlaceBlitzRibbon(blitzRibbon, RibbonRobot(), travelEnd - travelStart);
            float distance = Vector3.Distance(travelStart, travelEnd);
            float duration = distance / MoveAt(BlitzSpeed);
            travelElapsed += Time.deltaTime;
            float t = duration <= 0.01f ? 1f : Mathf.Clamp01(travelElapsed / duration);
            float hop = 4f * travelHop * t * (1f - t);
            Vector3 next = Vector3.Lerp(travelStart, travelEnd, t) + Vector3.up * hop;
            if (Hd2SpawnField.Blocks(this, transform.position + Vector3.up * 0.9f, next + Vector3.up * 0.9f))
            {
                traveling = false;
                StopBlitzTrail();
                if (body != null)
                    body.enabled = true;
                return;
            }

            if (body != null)
                body.enabled = false;
            transform.position = next;
            if (t < 1f)
                return;

            transform.position = travelEnd;
            traveling = false;
            StopBlitzTrail();
            if (HitsShield(null))
                PassingFront = true;
            if (body != null)
                body.enabled = true;
            if (travelRail != null)
            {
                grinding = true;
                grindRail = travelRail;
                grindDistance = travelRail.DistanceAlong(travelEnd);
                grindSign = travelSign;
            }

            travelRail = null;
            if (mode == Mode.Combat && target != null)
                Face(Flat(target.position - transform.position));
            return;
        }

        if (!grinding || grindRail == null)
            return;

        Hd2Payload cart = Hd2Payload.OnRail(grindRail);
        if (cart != null && grindSign >= 0f && CatchCart(cart))
            return;

        float step = grindSign * MoveAt(GrindSpeed) * Time.deltaTime;
        float reach = Mathf.Clamp(grindDistance + step + grindSign * 0.4f, 0f, grindRail.length);
        if (Hd2SpawnField.Blocks(this, transform.position + Vector3.up * 0.9f, grindRail.PointAlong(reach) + Vector3.up * 0.9f))
        {
            // An enemy base shield across the rail: stop short of it, as a blitz into it is refused.
            DismountRail();
            return;
        }

        grindDistance += step;
        bool ended = grindSign > 0f ? grindDistance >= grindRail.length - 0.3f : grindDistance <= 0.3f;
        grindDistance = Mathf.Clamp(grindDistance, 0f, grindRail.length);
        if (body != null)
            body.enabled = false;
        transform.position = grindRail.PointAlong(grindDistance);
        Vector3 ahead = grindRail.PointAlong(Mathf.Clamp(grindDistance + grindSign, 0f, grindRail.length));
        if (payloadRole == Hd2PayloadRole.None)
            Face(Flat(ahead - transform.position));
        if (!ended)
            return;

        grinding = false;
        Hd2GrindRail finished = grindRail;
        float sign = grindSign;
        grindRail = null;
        if (body != null)
            body.enabled = true;
        if (payloadRole != Hd2PayloadRole.None)
        {
            payloadRailRide = false;
            return;
        }
        Vector3 exit = Flat(finished.PointAlong(Mathf.Clamp(grindDistance + sign * 2f, 0f, finished.length)) - transform.position);
        if (exit.sqrMagnitude < 0.01f)
            exit = transform.forward;
        Vector3 probe = transform.position + exit.normalized * 8f;
        if (!FloorBelow(probe, out Vector3 floor) || !TryBlitz(floor, null, 1f))
            wander = WanderKind.Walk;
    }

    void UseShield()
    {
        if (shelter != null && !shelter.IsHeld && !shelter.IsPlanted)
            shelter = null;

        if (mode != Mode.Combat)
            return;

        Hd2DropShield held = GetComponentInChildren<Hd2DropShield>(false);
        if (held == null || !held.IsHeld)
            return;

        held.BotDrop();
        shelter = held;
    }

    Vector3 StayInShelter(Vector3 dir)
    {
        if (shelter == null || !shelter.IsLive)
            return dir;

        Vector3 flat = transform.position - shelter.ShelterCenter;
        flat.y = 0f;
        float dist = flat.magnitude;
        if (dist < 0.05f)
            return dir;

        float radius = shelter.ShelterReach;
        float edge = radius * 0.7f;
        if (dist <= edge)
            return dir;

        Vector3 back = -flat / dist;
        if (dist > radius * 0.9f)
            return back;
        if (Vector3.Dot(dir, flat) <= 0f)
            return dir;
        Vector3 blended = Vector3.Slerp(dir.sqrMagnitude > 0.0001f ? dir.normalized : back, back, 0.75f);
        return blended.sqrMagnitude > 0.0001f ? blended.normalized : back;
    }

    void TickWalk()
    {
        if (body == null || !body.enabled)
            return;

        float speed = WalkSpeed;
        if ((Hd2Shootout.Present || FlagUrgent) && mode == Mode.Combat)
            speed = ObjectiveSpeed;
        else if ((domination || payloadRole != Hd2PayloadRole.None || Hd2PayloadRace.Present) && mode == Mode.Wander)
            speed = retreating ? SidestepSpeed : ObjectiveSpeed;
        else if (mode == Mode.Combat && combat == CombatKind.Sprint)
            speed = SidestepSpeed;
        else if (mode == Mode.Combat && combat == CombatKind.Strafe)
            speed = WalkSpeed * 0.85f;
        speed = MoveAt(speed);
        if (!OnBakedRoute)
        {
            if (moveDir.sqrMagnitude > 0.0001f && WaterAlong(moveDir, 0.9f))
                moveDir = Vector3.zero;
            moveDir = StayOnMap(moveDir);
        }

        moveDir = StayInShelter(moveDir);
        // Payload modes plan their own routes around carts; everywhere else, slide along a wall met head-on.
        if (payloadRole == Hd2PayloadRole.None && !Hd2PayloadRace.Present && !OnBakedRoute)
            moveDir = AroundWall(moveDir);
        moveDir = Hd2Payload.SteerBot(transform.position, moveDir);
        // Before the gates open the spawn shields stop everyone. A bot that kept walking
        // pressed into the shield and ended up standing on its bottom edge out over the
        // drop, then fell when the gates opened. Hold still until then, like a player would.
        Vector3 wish = Reaching || (Hd2SpawnField.Locked && !boardingBeforeGo) ? Vector3.zero : moveDir;
        if (wish.sqrMagnitude > 1f)
            wish.Normalize();
        float blend = 1f - Mathf.Exp(-6f * Time.deltaTime);
        smoothedMove = Vector3.Lerp(smoothedMove, wish, blend);
        if (wish.sqrMagnitude < 0.0001f && smoothedMove.sqrMagnitude < 0.04f)
            smoothedMove = Vector3.zero;
        moveDir = smoothedMove;
        Vector3 step = moveDir * speed;
        if (fallTime >= 5f && health != null)
        {
            health.MarkHit(transform.position + Vector3.up * 1.1f);
            health.ApplyHit(health.Health, false);
            fallTime = 0f;
            return;
        }

        ClearSmallLedge();
        if (!jumpBoosting && !OnBakedRoute && (!Hd2SpawnField.Locked || boardingBeforeGo))
            ConsiderHop();

        float dt = Time.deltaTime;
        float burn = BurnJump(dt);
        float coast = dt - burn;
        if (burn > 0f)
            verticalVelocity += JumpGravity * JumpAccelGs * burn;
        if (body.isGrounded && verticalVelocity <= 0f && burn <= 0f)
        {
            verticalVelocity = -2f;
            fallTime = 0f;
        }
        else if (coast > 0f)
        {
            verticalVelocity -= JumpGravity * coast;
            verticalVelocity = Mathf.Max(verticalVelocity, -25f);
            if (!body.isGrounded)
                fallTime += dt;
        }
        else if (!body.isGrounded)
            fallTime += dt;
        Vector3 before = transform.position;
        body.Move((step + Vector3.up * verticalVelocity) * Time.deltaTime);
        if ((transform.position - before).sqrMagnitude > 0.0004f)
        {
            lastMovedAt = Time.time;
        }
        else if (Time.time - lastMovedAt > 1.5f && moveDir.sqrMagnitude > 0.01f)
        {
            moveDir = WanderDirection();
            lastMovedAt = Time.time;
        }
    }

    void ClearSmallLedge()
    {
        if (body == null || !body.isGrounded || moveDir.sqrMagnitude < 0.01f)
            return;

        Vector3 dir = moveDir;
        Vector3 origin = transform.position + Vector3.up * 0.03f;
        int count = Physics.RaycastNonAlloc(origin, dir, stepHits, 0.4f, ~0, QueryTriggerInteraction.Ignore);
        float nearest = float.MaxValue;
        bool blocked = false;
        for (int i = 0; i < count; i++)
        {
            Collider collider = stepHits[i].collider;
            if (collider == null || collider.transform.IsChildOf(transform))
                continue;
            if (Hd2DropShield.PassesBody(collider))
                continue;
            if (stepHits[i].distance >= nearest)
                continue;
            nearest = stepHits[i].distance;
            blocked = true;
        }

        if (!blocked)
            return;

        Vector3 over = origin + dir * (nearest + 0.12f) + Vector3.up * 0.55f;
        count = Physics.RaycastNonAlloc(over, Vector3.down, stepHits, 0.7f, ~0, QueryTriggerInteraction.Ignore);
        float best = float.MaxValue;
        float floorY = transform.position.y;
        bool found = false;
        for (int i = 0; i < count; i++)
        {
            Collider collider = stepHits[i].collider;
            if (collider == null || collider.transform.IsChildOf(transform))
                continue;
            if (Hd2DropShield.PassesBody(collider))
                continue;
            if (stepHits[i].distance >= best)
                continue;
            best = stepHits[i].distance;
            floorY = stepHits[i].point.y;
            found = true;
        }

        if (!found)
            return;

        float rise = floorY - transform.position.y;
        if (rise < 0.004f || rise > 0.45f)
            return;

        body.enabled = false;
        transform.position += Vector3.up * (rise + 0.02f);
        body.enabled = true;
    }

    void ConsiderHop()
    {
        if (traveling || grinding || body == null || !body.enabled || !body.isGrounded)
            return;
        if (moveDir.sqrMagnitude < 0.01f || Time.time < nextHopAt)
            return;

        bool ledge = RouteAhead(out float rise, out float span);
        bool wanderHop = !ledge && Random.value < 0.012f;
        if (!ledge && !wanderHop)
            return;

        bool blitz = ledge && meter != null && meter.Charges >= 1f && (rise > 0.4f || span > 1.3f);
        if (blitz)
        {
            Vector3 landing = transform.position + moveDir * Mathf.Clamp(span + 1.4f, 2f, 8f);
            if (FloorBelow(landing, out Vector3 floor) && TryBlitz(floor, null, 1f))
            {
                nextHopAt = Time.time + 2.2f;
                return;
            }
        }

        if (meter == null || meter.Charges <= 0.001f)
            return;

        nextHopAt = Time.time + (ledge ? 2.2f : Random.Range(6f, 12f));
        jumpBoosting = true;
        jumpTime = 0f;
    }

    float BurnJump(float dt)
    {
        if (!jumpBoosting)
            return 0f;
        if (jumpTime >= JumpMaxTime || meter == null || meter.Charges <= 0.001f)
        {
            jumpBoosting = false;
            return 0f;
        }

        float timeLeft = Mathf.Max(0f, JumpMaxTime) - jumpTime;
        float burn = Mathf.Min(dt, timeLeft);
        float rate = Mathf.Max(0.01f, JumpThrustPerSecond);
        float spent = meter.SpendUpTo(burn * rate);
        burn = spent / rate;
        if (burn <= 0.0001f)
        {
            jumpBoosting = false;
            return 0f;
        }

        jumpTime += burn;
        if (jumpTime >= JumpMaxTime - 0.0001f || meter.Charges <= 0.001f)
            jumpBoosting = false;
        return burn;
    }

    public bool IsSprinting
    {
        get
        {
            if (moveDir.sqrMagnitude < 0.01f || traveling || grinding)
                return false;
            if (mode == Mode.Combat && combat == CombatKind.Sprint)
                return true;
            return domination && mode == Mode.Wander && !retreating;
        }
    }

    bool RouteAhead(out float rise, out float span)
    {
        rise = 0f;
        span = 0f;
        Vector3 dir = moveDir;
        Vector3 feet = transform.position + Vector3.up * 0.08f;
        int count = Physics.RaycastNonAlloc(feet, dir, stepHits, 1.3f, ~0, QueryTriggerInteraction.Ignore);
        float nearest = float.MaxValue;
        Vector3 hitPoint = feet + dir;
        bool wall = false;
        for (int i = 0; i < count; i++)
        {
            Collider collider = stepHits[i].collider;
            if (collider == null || collider.transform.IsChildOf(transform))
                continue;
            if (Hd2DropShield.PassesBody(collider))
                continue;
            if (stepHits[i].distance >= nearest)
                continue;
            nearest = stepHits[i].distance;
            hitPoint = stepHits[i].point;
            wall = true;
        }

        if (wall)
        {
            Vector3 over = hitPoint + dir * 0.2f + Vector3.up * 1.1f;
            count = Physics.RaycastNonAlloc(over, Vector3.down, stepHits, 1.6f, ~0, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue;
            bool found = false;
            float topY = transform.position.y;
            for (int i = 0; i < count; i++)
            {
                Collider collider = stepHits[i].collider;
                if (collider == null || collider.transform.IsChildOf(transform))
                    continue;
                if (Hd2DropShield.PassesBody(collider))
                    continue;
                if (stepHits[i].distance >= best)
                    continue;
                best = stepHits[i].distance;
                topY = stepHits[i].point.y;
                found = true;
            }

            rise = found ? topY - transform.position.y : 0.8f;
            span = nearest;
            return rise > 0.12f && rise < 1.6f;
        }

        Vector3 probe = transform.position + dir * 1.2f + Vector3.up * 0.3f;
        count = Physics.RaycastNonAlloc(probe, Vector3.down, stepHits, 2.4f, ~0, QueryTriggerInteraction.Ignore);
        float ground = float.MaxValue;
        bool floor = false;
        float groundY = transform.position.y;
        for (int i = 0; i < count; i++)
        {
            Collider collider = stepHits[i].collider;
            if (collider == null || collider.transform.IsChildOf(transform))
                continue;
            if (Hd2DropShield.PassesBody(collider))
                continue;
            if (stepHits[i].distance >= ground)
                continue;
            ground = stepHits[i].distance;
            groundY = stepHits[i].point.y;
            floor = true;
        }

        if (floor && groundY >= transform.position.y - 0.3f)
            return false;

        // A lower floor ahead is a drop, not a gap: walk off and fall like a player.
        // Treating every drop as a gap fired a thruster hop at each ledge, and the bot
        // floated level off the base platform almost to the ramp, legs still walking.
        if (floor)
            return false;

        // Nothing close below. A gap only if there is floor again just past it, at about
        // this height; then hop it. Otherwise it is a long drop (or open pit).
        Vector3 across = transform.position + dir * 2.6f + Vector3.up * 0.6f;
        count = Physics.RaycastNonAlloc(across, Vector3.down, stepHits, 1.3f, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            Collider collider = stepHits[i].collider;
            if (collider == null || collider.transform.IsChildOf(transform) || Hd2DropShield.PassesBody(collider))
                continue;
            rise = 0.35f;
            span = 1.6f;
            return true;
        }

        // Floor somewhere below: just a high drop. No floor at all: a pit, so hop.
        count = Physics.RaycastNonAlloc(probe, Vector3.down, stepHits, 20f, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            Collider collider = stepHits[i].collider;
            if (collider == null || collider.transform.IsChildOf(transform) || Hd2DropShield.PassesBody(collider))
                continue;
            return false;
        }

        rise = 0.35f;
        span = 1.6f;
        return true;
    }

    static int Probe(Vector3 origin, Vector3 direction, float distance)
    {
        return Physics.RaycastNonAlloc(origin, direction, probeHits, distance, ~0, QueryTriggerInteraction.Ignore);
    }

    bool FloorBelow(Vector3 around, out Vector3 point)
    {
        point = around;
        int count = Probe(around + Vector3.up * 4f, Vector3.down, 12f);
        float best = float.MaxValue;
        bool found = false;
        for (int i = 0; i < count; i++)
        {
            if (probeHits[i].collider.transform.root == transform)
                continue;
            if (Hd2DropShield.PassesBody(probeHits[i].collider))
                continue;
            if (probeHits[i].collider.GetComponentInParent<Hd2Water>() != null)
                continue;
            if (probeHits[i].normal.y < 0.55f || probeHits[i].distance >= best)
                continue;
            best = probeHits[i].distance;
            point = probeHits[i].point;
            found = true;
        }

        return found;
    }

    Vector3 ClearOfWater(Vector3 dir)
    {
        if (dir.sqrMagnitude < 0.0001f || !WaterAlong(dir, 2.4f))
            return dir;

        Vector3 right = Vector3.Cross(Vector3.up, dir.normalized);
        if (!WaterAlong(right, 2.4f))
            return right;
        if (!WaterAlong(-right, 2.4f))
            return -right;
        if (!WaterAlong(-dir, 2.4f))
            return -dir.normalized;
        return Vector3.zero;
    }

    bool WaterAlong(Vector3 dir, float distance)
    {
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.0001f)
            return false;
        dir.Normalize();
        Vector3 side = Vector3.Cross(Vector3.up, dir) * 0.45f;
        Vector3 ahead = transform.position + dir * distance;
        return DropsToWater(ahead) || DropsToWater(ahead + side) || DropsToWater(ahead - side);
    }

    bool DropsToWater(Vector3 feet)
    {
        Vector3 origin = feet + Vector3.up * 2.5f;
        int count = Probe(origin, Vector3.down, 16f);
        float nearest = float.MaxValue;
        bool water = false;
        bool found = false;
        for (int i = 0; i < count; i++)
        {
            if (probeHits[i].collider == null || probeHits[i].collider.transform.root == transform)
                continue;
            if (probeHits[i].normal.y < 0.45f || probeHits[i].distance >= nearest)
                continue;
            nearest = probeHits[i].distance;
            found = true;
            water = probeHits[i].collider.GetComponentInParent<Hd2Water>() != null;
        }

        return !found || water;
    }

    bool OutsidePlay(Vector3 point)
    {
        if (!hasCenter || playRadius < 4f)
            return false;
        return Flat(point - mapCenter).magnitude > playRadius + 1.5f;
    }

    Vector3 StayOnMap(Vector3 dir)
    {
        dir = ClearOfWater(dir);
        if (!hasCenter || playRadius < 4f || dir.sqrMagnitude < 0.0001f)
            return dir;

        Vector3 fromCenter = Flat(transform.position - mapCenter);
        float dist = fromCenter.magnitude;
        if (dist <= playRadius + 1.5f)
            return dir;

        Vector3 outward = fromCenter / dist;
        if (Vector3.Dot(dir.normalized, outward) <= 0f)
            return dir;

        Vector3 tangent = Vector3.Cross(Vector3.up, outward);
        if (Vector3.Dot(tangent, dir) < 0f)
            tangent = -tangent;
        Vector3 back = (-outward + tangent * 0.45f).normalized;
        Vector3 turned = ClearOfWater(back);
        return turned.sqrMagnitude > 0.0001f ? turned : -outward;
    }

    bool StandingOnWater(Vector3 point)
    {
        Vector3 origin = point + Vector3.up * 0.35f;
        int count = Probe(origin, Vector3.down, 0.8f);
        float nearest = float.MaxValue;
        bool water = false;
        for (int i = 0; i < count; i++)
        {
            if (probeHits[i].collider == null || probeHits[i].collider.transform.root == transform)
                continue;
            if (probeHits[i].distance >= nearest)
                continue;
            nearest = probeHits[i].distance;
            water = probeHits[i].collider.GetComponentInParent<Hd2Water>() != null;
        }

        return water;
    }

    bool WallAhead(float distance, out Vector3 away)
    {
        Vector3 dir = moveDir.sqrMagnitude > 0.01f ? moveDir : transform.forward;
        return WallAlong(dir, distance, out away);
    }

    bool WallAlong(Vector3 dir, float distance, out Vector3 away)
    {
        away = Vector3.zero;
        Vector3 origin = transform.position + Vector3.up * 0.9f;
        int count = Probe(origin, dir, distance);
        float best = distance;
        bool found = false;
        for (int i = 0; i < count; i++)
        {
            if (probeHits[i].collider.transform.root == transform)
                continue;
            if (probeHits[i].normal.y > 0.45f || probeHits[i].distance >= best)
                continue;
            best = probeHits[i].distance;
            away = probeHits[i].normal;
            away.y = 0f;
            found = away.sqrMagnitude > 0.0001f;
        }

        if (found)
            away.Normalize();
        return found;
    }

    bool FindWeapon(float range, out Component found)
    {
        found = null;
        if (PistolHand() == null)
            return false;
        float best = range;
        Scan<Hd2SmgPickup>(ref found, ref best);
        Scan<Hd2RocketPickup>(ref found, ref best);
        Scan<Hd2ShocksPickup>(ref found, ref best);
        Scan<Hd2LaserPickup>(ref found, ref best);
        Scan<Hd2ShotgunPickup>(ref found, ref best);
        Scan<Hd2BurstPickup>(ref found, ref best);
        Scan<Hd2DropShieldPickup>(ref found, ref best);
        return found != null;
    }

    void Scan<T>(ref Component found, ref float best) where T : Component
    {
        T[] all = FindObjectsByType<T>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i] == null)
                continue;
            Transform sphere = all[i].transform.Find("Sphere");
            if (sphere != null && !sphere.gameObject.activeInHierarchy)
                continue;
            float gap = Horizontal(PickupPoint(all[i]));
            if (gap >= best)
                continue;
            best = gap;
            found = all[i];
        }
    }

    // A player has to reach into a pickup's sphere with a hand. A bot gets the same
    // reach: the sphere has to be within an arm's length of that hand's shoulder.
    const float BotArmReach = 0.75f;

    bool CanReach(Component source, Transform hand)
    {
        if (Hd2Flag.InHand(hand))
            return false;
        Transform sphere = source.transform.Find("Sphere");
        Vector3 center = sphere != null ? sphere.position : PickupPoint(source);
        float radius = sphere != null ? Mathf.Abs(sphere.lossyScale.x) * 0.5f : 0.35f;
        Transform shoulder = hand == rightHand ? upperR : hand == leftHand ? upperL : null;
        Vector3 from = shoulder != null ? shoulder.position : transform.position + Vector3.up * 1.4f;
        return Vector3.Distance(from, center) <= radius + BotArmReach;
    }

    // Reaching for a pickup: the arm swings out to the sphere over ReachSeconds, the bot
    // stands still, and the weapon is only taken once the hand gets there.
    const float ReachSeconds = 0.35f;
    Component reachSource;
    Transform reachHolder;
    float reachStarted;

    bool TakeWeapon(Component source, Transform hand)
    {
        if (source == null || hand == null || reachSource != null || !CanReach(source, hand))
            return false;
        reachSource = source;
        reachHolder = hand;
        reachStarted = Time.time;
        return true;
    }

    bool Reaching => reachSource != null;

    void TickReach()
    {
        if (reachSource == null)
            return;

        Component source = reachSource;
        Transform holder = reachHolder;
        Transform sphere = source != null ? source.transform.Find("Sphere") : null;
        bool gone = source == null || holder == null || (sphere != null && !sphere.gameObject.activeInHierarchy);
        if (gone || !CanReach(source, holder) || (health != null && health.IsDead))
        {
            reachSource = null;
            reachHolder = null;
            return;
        }

        bool right = holder == rightHand;
        Transform upper = right ? upperR : upperL;
        Transform fore = right ? foreR : foreL;
        Transform bone = right ? handR : handL;
        Vector3 center = sphere != null ? sphere.position : PickupPoint(source);
        float t = Mathf.Clamp01((Time.time - reachStarted) / ReachSeconds);
        float eased = t * t * (3f - 2f * t);
        if (bone != null)
            PoseArm(upper, fore, bone, Vector3.Lerp(bone.position, center, eased), right ? 1f : -1f);
        if (t < 1f)
            return;

        reachSource = null;
        reachHolder = null;
        DoTakeWeapon(source, holder);
    }

    bool DoTakeWeapon(Component source, Transform hand)
    {
        bool took = false;
        if (source is Hd2SmgPickup smg)
            took = smg.BotTake(hand);
        else if (source is Hd2RocketPickup rocket)
            took = rocket.BotTake(hand);
        else if (source is Hd2ShocksPickup shocks)
            took = shocks.BotTake(hand);
        else if (source is Hd2LaserPickup laser)
            took = laser.BotTake(hand);
        else if (source is Hd2ShotgunPickup shotgun)
            took = shotgun.BotTake(hand);
        else if (source is Hd2BurstPickup burst)
            took = burst.BotTake(hand);
        else if (source is Hd2DropShieldPickup dropShield)
            took = dropShield.BotTake(hand);
        if (took)
            SeatOneHand(hand);
        return took;
    }

    Transform PistolHand()
    {
        if (rightHand != null && rightHand.GetComponentInChildren<Hd2Pistol>(true) != null)
            return rightHand;
        if (leftHand != null && leftHand.GetComponentInChildren<Hd2Pistol>(true) != null)
            return leftHand;
        return null;
    }

    static Vector3 PickupPoint(Component pickup)
    {
        return pickup.transform.position + Vector3.up * 1.05f;
    }

    void CacheCenter()
    {
        var points = FindObjectsByType<Hd2SpawnPoint>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        if (points == null || points.Length == 0)
            return;
        Vector3 sum = Vector3.zero;
        int count = 0;
        for (int i = 0; i < points.Length; i++)
        {
            if (points[i] == null)
                continue;
            sum += points[i].transform.position;
            count++;
        }

        if (count == 0)
            return;
        mapCenter = sum / count;
        hasCenter = true;
        playRadius = 0f;
        for (int i = 0; i < points.Length; i++)
        {
            if (points[i] == null)
                continue;
            playRadius = Mathf.Max(playRadius, Flat(points[i].transform.position - mapCenter).magnitude);
        }

        var buttons = FindObjectsByType<Hd2TeamButton>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < buttons.Length; i++)
        {
            if (buttons[i] == null)
                continue;
            playRadius = Mathf.Max(playRadius, Flat(buttons[i].transform.position - mapCenter).magnitude);
        }

        var rails = FindObjectsByType<Hd2GrindRail>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < rails.Length; i++)
        {
            if (rails[i] == null)
                continue;
            for (float distance = 0f; distance <= rails[i].length; distance += 4f)
                playRadius = Mathf.Max(playRadius, Flat(rails[i].PointAlong(distance) - mapCenter).magnitude);
        }
    }

    void Face(Vector3 flat)
    {
        flat.y = 0f;
        if (flat.sqrMagnitude < 0.0001f)
            return;

        Vector3 forward = transform.forward;
        forward.y = 0f;
        if (forward.sqrMagnitude < 0.0001f)
            forward = Vector3.forward;

        float delta = Vector3.SignedAngle(forward.normalized, flat.normalized, Vector3.up);
        float maxStep = TurnBudget();
        if (Mathf.Abs(delta) > 135f && turnSign != 0 && Mathf.Sign(delta) != turnSign)
            delta = -delta;

        float step = Mathf.Clamp(delta, -maxStep, maxStep);
        if (Mathf.Abs(step) < 0.05f)
        {
            turnSign = 0;
            return;
        }

        turnSign = step > 0f ? 1 : -1;
        transform.Rotate(0f, step, 0f, Space.World);
    }

    float Horizontal(Vector3 world)
    {
        Vector3 gap = world - transform.position;
        gap.y = 0f;
        return gap.magnitude;
    }

    static Vector3 Flat(Vector3 value)
    {
        value.y = 0f;
        return value.sqrMagnitude > 0.0001f ? value.normalized : Vector3.zero;
    }

    void StandBody(Transform robot)
    {
        Transform head = FindNamed(robot, "Head");
        Transform hips = FindNamed(robot, "Hips");
        if (head == null || hips == null)
            return;
        if (head.position.y > hips.position.y + 0.25f)
            return;

        robot.localRotation = Quaternion.Euler(-90f, 0f, 0f);
        if (head.position.y > hips.position.y + 0.25f)
            return;
        robot.localRotation = Quaternion.Euler(90f, 0f, 0f);
    }

    void FitHeight(Transform robot)
    {
        Transform head = FindNamed(robot, "Head");
        if (head == null)
            return;
        float height = head.position.y - transform.position.y;
        if (height < 0.2f)
            return;

        // Halfway between the player's 1.7 m and 1.9 m standing limits.
        const float target = 1.8f;
        robot.localScale = Vector3.one * (target / height);
        if (eye != null)
            eye.localPosition = new Vector3(0f, target - 0.08f, 0.1f);
    }

    void IgnoreOwnColliders(GameObject robot)
    {
        if (body == null)
            return;
        Collider[] cols = robot.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < cols.Length; i++)
        {
            if (cols[i] != null && cols[i] != body)
                Physics.IgnoreCollision(body, cols[i], true);
        }
    }

    void BindLimbs(Transform robot)
    {
        upperL = FindBone(robot, "Arm.L", "UpperArm_L");
        foreL = FindBone(robot, "Arm.L.002", "Forearm_L");
        handL = FindBone(robot, "Hand.L", "Hand_L");
        upperR = FindBone(robot, "Arm.R", "UpperArm_R");
        foreR = FindBone(robot, "Arm.R.002", "Forearm_R");
        handR = FindBone(robot, "Hand.R", "Hand_R");
        RememberHandTip(handL, ref tipReachL, ref tipLocalL);
        RememberHandTip(handR, ref tipReachR, ref tipLocalR);
        if (handL != null && handR != null)
        {
            gripHandL = new Hd2GripHand(handL, false);
            gripHandR = new Hd2GripHand(handR, true);
            Hd2GripHand.BuildMirror(robot, gripHandL, gripHandR);
        }
        thighL = FindBone(robot, "Thigh.L", "Thigh_L");
        shinL = FindBone(robot, "Shin.L", "Shin_L");
        footL = FindBone(robot, "Foot.L", "Foot_L");
        toeL = footL != null ? FindNamed(footL, "Foot.L.Tip") : null;
        if (toeL == null && footL != null)
            toeL = FindNamed(footL, "Foot_L.Tip");
        thighR = FindBone(robot, "Thigh.R", "Thigh_R");
        shinR = FindBone(robot, "Shin.R", "Shin_R");
        footR = FindBone(robot, "Foot.R", "Foot_R");
        toeR = footR != null ? FindNamed(footR, "Foot.R.Tip") : null;
        if (toeR == null && footR != null)
            toeR = FindNamed(footR, "Foot_R.Tip");
        restThighL = Local(thighL);
        restThighR = Local(thighR);
        restShinL = Local(shinL);
        restShinR = Local(shinR);
        restFootL = Local(footL);
        restFootR = Local(footR);
    }

    /// <summary>Puts the hand holders on the hand bones and lines the held guns up with them.</summary>
    public void SeatHands()
    {
        PlaceHolder(rightHand, handR);
        PlaceHolder(leftHand, handL);
        SeatOneHand(rightHand);
        SeatOneHand(leftHand);
    }

    void SeatOneHand(Transform holder)
    {
        if (holder == rightHand)
            AimGripAlongArm(holder, foreR, handR, -1f);
        else if (holder == leftHand)
            AimGripAlongArm(holder, foreL, handL, 1f);
    }

    static void PlaceHolder(Transform holder, Transform bone)
    {
        if (holder == null || bone == null)
            return;

        holder.SetParent(bone, false);
        holder.localPosition = Vector3.zero;
        holder.localRotation = Quaternion.identity;
    }

    void AimGripAlongArm(Transform holder, Transform fore, Transform bone, float side)
    {
        if (holder == null || fore == null || bone == null)
            return;

        Transform gun = GunOn(holder);
        if (gun == null && holder.childCount > 0)
            gun = holder.GetChild(0);
        if (gun == null)
            return;

        ShowGripHand(gun);

        Transform muzzle = FindNamed(gun, "Muzzle");
        Vector3 outDir = bone.position - fore.position;
        if (outDir.sqrMagnitude < 0.0001f)
            outDir = holder.forward;
        if (outDir.sqrMagnitude < 0.0001f)
            return;
        outDir.Normalize();

        if (muzzle != null)
        {
            Vector3 muzzleLocal = gun.InverseTransformDirection(muzzle.forward);
            if (muzzleLocal.sqrMagnitude > 0.0001f)
                gun.rotation = Quaternion.FromToRotation(muzzleLocal.normalized, outDir);

            Vector3 palm = Vector3.ProjectOnPlane(gun.forward, outDir);
            Vector3 wantPalm = Vector3.ProjectOnPlane(transform.up, outDir);
            if (palm.sqrMagnitude > 0.0001f && wantPalm.sqrMagnitude > 0.0001f)
                gun.rotation = Quaternion.FromToRotation(palm.normalized, wantPalm.normalized) * gun.rotation;
        }

        Transform wristMarker = FindNamed(gun, "Wrist");
        if (wristMarker != null)
            gun.position += bone.position - wristMarker.position;
        else
        {
            float scale = Mathf.Abs(gun.lossyScale.x);
            if (scale < 0.0001f)
                scale = 1f;
            Vector3 wristLocal = new Vector3(0.014f * side, 0.101f, 0.048f);
            gun.position = bone.position - gun.rotation * (wristLocal * scale);
        }

        // The robot mesh has no hand. The grip fist was left inside the sleeve
        // because the wrist marker is not the center of that mesh.
        CacheFist(holder, gun);
        ShowGripHand(gun);
        KeepFistOnArm(holder, fore, bone);
        if (seatPoses.Count > 12)
        {
            seatGone.Clear();
            foreach (var key in seatPoses.Keys)
            {
                if (key == null)
                    seatGone.Add(key);
            }
            for (int i = 0; i < seatGone.Count; i++)
                seatPoses.Remove(seatGone[i]);
        }

        seatPoses[gun] = new Pose(gun.localPosition, gun.localRotation);
    }

    readonly List<Transform> seatGone = new List<Transform>();

    readonly Dictionary<Transform, Pose> seatPoses = new Dictionary<Transform, Pose>();

    void RestoreSeat(Transform gun)
    {
        if (gun == null || !seatPoses.TryGetValue(gun, out Pose seat))
            return;
        gun.localPosition = seat.position;
        gun.localRotation = seat.rotation;
    }

    void CacheFist(Transform holder, Transform gun)
    {
        SkinnedMeshRenderer skin = null;
        SkinnedMeshRenderer[] skins = gun.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        for (int i = 0; i < skins.Length; i++)
        {
            if (skins[i] != null && skins[i].name == "HandSkin")
                skin = skins[i];
        }

        bool right = holder == rightHand;
        if (right)
        {
            fistSkinR = skin;
            fistReadyR = false;
        }
        else
        {
            fistSkinL = skin;
            fistReadyL = false;
        }

        RememberFist(holder, gun, skin);
    }

    static Mesh bakedFist;

    void RememberFist(Transform holder, Transform gun, SkinnedMeshRenderer skin)
    {
        if (holder == null || gun == null || skin == null)
            return;

        // Measure the fist from its posed mesh. skin.bounds is only refreshed when the
        // renderer draws, so on a gun just switched on it could be stale, and the fist fit
        // then shoved the pistol up out of the hand.
        if (bakedFist == null)
            bakedFist = new Mesh();
        skin.BakeMesh(bakedFist, true);
        Bounds local = bakedFist.bounds;
        Vector3 center = skin.transform.position + skin.transform.rotation * local.center;
        Bounds box = new Bounds(center, local.size);
        float size = box.size.magnitude;
        if (size < 0.02f || size > 0.5f)
            return;

        bool right = holder == rightHand;
        float reach = Mathf.Max(box.extents.x, Mathf.Max(box.extents.y, box.extents.z));
        if (right)
        {
            fistLocalR = gun.InverseTransformPoint(box.center);
            fistAlongR = 0.05f + reach;
            fistReadyR = true;
        }
        else
        {
            fistLocalL = gun.InverseTransformPoint(box.center);
            fistAlongL = 0.05f + reach;
            fistReadyL = true;
        }
    }

    void KeepFistOnArm(Transform holder, Transform fore, Transform bone)
    {
        if (holder == null || fore == null || bone == null)
            return;

        bool right = holder == rightHand;
        SkinnedMeshRenderer skin = right ? fistSkinR : fistSkinL;
        Transform gun = GunOn(holder);
        if (gun == null)
            return;
        if (right ? !fistReadyR : !fistReadyL)
            RememberFist(holder, gun, skin);
        if (right ? !fistReadyR : !fistReadyL)
            return;

        Vector3 outDir = bone.position - fore.position;
        if (outDir.sqrMagnitude < 0.0001f)
            return;
        outDir.Normalize();

        Vector3 center = gun.TransformPoint(right ? fistLocalR : fistLocalL);
        Vector3 delta = center - bone.position;
        float along = Vector3.Dot(delta, outDir);
        Vector3 lateral = delta - outDir * along;
        // The forearm mesh ends about 5 cm past the wrist bone. Keep the fist center just beyond that.
        float push = (right ? fistAlongR : fistAlongL) - along;
        if (push > 0.25f)
            push = 0.25f;
        if (push < -0.25f)
            push = -0.25f;
        if (lateral.sqrMagnitude < 0.0000001f && Mathf.Abs(push) < 0.0001f)
            return;

        gun.position += -lateral + outDir * push;
    }

    static void ShowGripHand(Transform gun)
    {
        Transform hand = FindNamed(gun, "Hand");
        if (hand != null)
            hand.gameObject.SetActive(true);
        SkinnedMeshRenderer[] skins = gun.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        for (int i = 0; i < skins.Length; i++)
        {
            if (skins[i] == null)
                continue;
            skins[i].enabled = true;
            skins[i].updateWhenOffscreen = true;
            skins[i].gameObject.SetActive(true);
        }
    }

    float toeWeight;

    // In the air the toes (front of the foot) point down, like a diver. Eases in and out.
    void PointToesInAir(bool inAir)
    {
        toeWeight = Mathf.MoveTowards(toeWeight, inAir ? 1f : 0f, Time.deltaTime * 7f);
        if (toeWeight <= 0.001f)
            return;
        PointToe(footL, toeL);
        PointToe(footR, toeR);
    }

    void PointToe(Transform foot, Transform toe)
    {
        if (foot == null || toe == null)
            return;
        Vector3 along = toe.position - foot.position;
        Vector3 ahead = new Vector3(along.x, 0f, along.z);
        if (along.sqrMagnitude < 0.000001f || ahead.sqrMagnitude < 0.000001f)
            return;
        Vector3 pointed = Vector3.down * 0.85f + ahead.normalized * 0.35f;
        AimBone(foot, along, Vector3.Slerp(along.normalized, pointed.normalized, toeWeight));
    }

    void PoseLegs()
    {
        if (thighL == null || thighR == null)
            return;

        if (traveling)
        {
            gaitWeight = 0f;
            SetLocal(thighL, restThighL);
            SetLocal(thighR, restThighR);
            SetLocal(shinL, restShinL);
            SetLocal(shinR, restShinR);
            SetLocal(footL, restFootL);
            SetLocal(footR, restFootR);
            return;
        }

        if (grinding && grindRail != null)
        {
            Vector3 along = grindRail.PlanarTangent(grindDistance) * grindSign;
            along.y = 0f;
            gaitWeight = 0f;
            if (along.sqrMagnitude > 0.0001f)
                PoseSkate(along.normalized);
            else
            {
                SetLocal(thighL, restThighL);
                SetLocal(thighR, restThighR);
                SetLocal(shinL, restShinL);
                SetLocal(shinR, restShinR);
                SetLocal(footL, restFootL);
                SetLocal(footR, restFootR);
            }
            return;
        }

        Vector3 velocity = Vector3.zero;
        if (traveling)
            velocity = travelEnd - travelStart;
        else if (body != null && body.enabled)
            velocity = body.velocity;
        velocity.y = 0f;
        float speed = velocity.magnitude;
        // No stride in the air: legs hang still while falling or hopping.
        bool airborne = body != null && body.enabled && !body.isGrounded;
        float target = speed > 0.25f && !airborne ? 1f : 0f;
        gaitWeight = Mathf.MoveTowards(gaitWeight, target, Time.deltaTime * 6f);
        if (gaitWeight <= 0.001f)
        {
            SetLocal(thighL, restThighL);
            SetLocal(thighR, restThighR);
            SetLocal(shinL, restShinL);
            SetLocal(shinR, restShinR);
            SetLocal(footL, restFootL);
            SetLocal(footR, restFootR);
            return;
        }

        Vector3 stride = speed > 0.01f ? velocity / speed : transform.forward;
        float side = 0f;
        float sideStep = 0f;
        Vector3 right = transform.right;
        right.y = 0f;
        if (speed > 0.01f && right.sqrMagnitude > 0.0001f)
        {
            sideStep = Mathf.Clamp(Vector3.Dot(stride, right.normalized), -1f, 1f);
            side = Mathf.Abs(sideStep);
        }
        stride *= Mathf.Lerp(1f, 1.85f, side);
        gait += speed * 1.6f * Time.deltaTime;

        // Side steps swing the legs across each other; keep the trailing leg in front and the
        // leading one behind so they cross instead of passing through.
        Vector3 ahead = transform.forward;
        ahead.y = 0f;
        ahead = ahead.sqrMagnitude > 0.0001f ? ahead.normalized : Vector3.forward;
        Vector3 cross = ahead * (0.22f * sideStep * gaitWeight);
        PoseWalkLeg(thighL, shinL, footL, restThighL, restShinL, restFootL, Mathf.Sin(gait), Mathf.Max(0f, Mathf.Cos(gait)), stride, cross);
        PoseWalkLeg(thighR, shinR, footR, restThighR, restShinR, restFootR, Mathf.Sin(gait + Mathf.PI), Mathf.Max(0f, Mathf.Cos(gait + Mathf.PI)), stride, -cross);
    }

    void PoseWalkLeg(
        Transform thigh,
        Transform shin,
        Transform foot,
        Quaternion thighRest,
        Quaternion shinRest,
        Quaternion footRest,
        float cycle,
        float lift,
        Vector3 stride,
        Vector3 cross = default)
    {
        SetLocal(thigh, thighRest);
        SetLocal(shin, shinRest);
        SetLocal(foot, footRest);
        if (thigh == null || shin == null)
            return;

        float amount = 0.55f * gaitWeight;
        Vector3 thighDir = shin.position - thigh.position;
        AimBone(thigh, thighDir, Vector3.down + stride * cycle * amount + cross);
        if (foot == null)
            return;

        Vector3 shinDir = foot.position - shin.position;
        Vector3 shinAim = Vector3.down + stride * cycle * amount * 0.35f + Vector3.up * lift * amount * 0.25f;
        if (shinAim.y > -0.15f)
            shinAim.y = -0.15f;
        AimBone(shin, shinDir, shinAim);
        SetLocal(foot, footRest);
    }

    void PoseSkate(Vector3 along)
    {
        Vector3 across = Vector3.Cross(Vector3.up, along);
        if (across.sqrMagnitude < 0.0001f)
            return;
        across.Normalize();
        PoseSkateLeg(thighL, shinL, footL, toeL, restThighL, restShinL, restFootL, across, along * 0.18f);
        PoseSkateLeg(thighR, shinR, footR, toeR, restThighR, restShinR, restFootR, across, -along * 0.1f);
    }

    void PoseSkateLeg(
        Transform thigh,
        Transform shin,
        Transform foot,
        Transform toe,
        Quaternion thighRest,
        Quaternion shinRest,
        Quaternion footRest,
        Vector3 across,
        Vector3 lead)
    {
        SetLocal(thigh, thighRest);
        SetLocal(shin, shinRest);
        SetLocal(foot, footRest);
        if (thigh == null || shin == null || foot == null)
            return;

        Vector3 thighDir = shin.position - thigh.position;
        AimBone(thigh, thighDir, Vector3.down + across * 0.55f + lead);

        Vector3 shinDir = foot.position - shin.position;
        AimBone(shin, shinDir, Vector3.down - across * 0.28f);

        if (toe == null)
            return;

        Vector3 toeDir = toe.position - foot.position;
        AimBone(foot, toeDir, across);
    }

    void HangArm(Transform upper, Transform fore, Transform hand)
    {
        if (upper == null || fore == null)
            return;
        Vector3 from = fore.position - upper.position;
        AimBone(upper, from, Vector3.down + transform.forward * 0.2f);
        if (hand == null)
            return;
        Vector3 along = hand.position - fore.position;
        AimBone(fore, along, Vector3.down + transform.forward * 0.08f);
    }

    void PoseArm(Transform upper, Transform fore, Transform hand, Vector3 reach, float side, float inwardBias = 0.18f)
    {
        if (upper == null || fore == null)
            return;

        float upperLength = Vector3.Distance(upper.position, fore.position);
        float foreLength = hand != null ? Vector3.Distance(fore.position, hand.position) : upperLength * 0.9f;
        if (upperLength < 0.02f)
            upperLength = 0.25f;
        if (foreLength < 0.02f)
            foreLength = 0.22f;

        Vector3 shoulder = upper.position;
        Vector3 to = reach - shoulder;
        if (to.sqrMagnitude < 0.0001f)
            to = transform.forward;
        // A little short of a straight arm, and a few centimeters toward the chest.
        float full = upperLength + foreLength;
        Vector3 direction = to.normalized;
        Vector3 inward = transform.position - shoulder;
        inward.y = 0f;
        if (inward.sqrMagnitude > 0.0001f)
            direction = (direction + inward.normalized * inwardBias).normalized;
        Vector3 wrist = shoulder + direction * (full * 0.88f);

        float sideSign = side < 0f ? -1f : 1f;
        Vector3 pole = shoulder + transform.right * sideSign * 0.35f - transform.up * 0.12f;
        Vector3 bend = Vector3.Cross(direction, pole - shoulder);
        if (bend.sqrMagnitude < 0.0001f)
            bend = Vector3.Cross(direction, transform.up);
        Vector3 poleDirection = Vector3.Cross(bend, direction).normalized;
        float distance = Vector3.Distance(shoulder, wrist);
        float cosShoulder = Mathf.Clamp(
            (upperLength * upperLength + distance * distance - foreLength * foreLength)
            / (2f * upperLength * Mathf.Max(0.01f, distance)),
            -1f,
            1f);
        float sinShoulder = Mathf.Sqrt(Mathf.Max(0f, 1f - cosShoulder * cosShoulder));
        Vector3 elbow = shoulder + direction * (upperLength * cosShoulder) + poleDirection * (upperLength * sinShoulder);
        if (Vector3.Dot(elbow - shoulder, pole - shoulder) < 0f)
            elbow = shoulder + direction * (upperLength * cosShoulder) - poleDirection * (upperLength * sinShoulder);

        AimBone(upper, fore.position - upper.position, elbow - shoulder);
        if (hand == null)
            return;
        AimBone(fore, hand.position - fore.position, wrist - fore.position);
    }

    void DrownIfOnWater()
    {
        if (health == null || health.IsDead)
            return;
        Vector3 origin = transform.position + Vector3.up * 0.35f;
        int count = Probe(origin, Vector3.down, 0.7f);
        float nearest = float.MaxValue;
        bool water = false;
        Vector3 surface = transform.position;
        for (int i = 0; i < count; i++)
        {
            if (probeHits[i].collider == null || probeHits[i].collider.transform.root == transform)
                continue;
            if (probeHits[i].distance >= nearest)
                continue;
            nearest = probeHits[i].distance;
            surface = probeHits[i].point;
            water = probeHits[i].collider.GetComponentInParent<Hd2Water>() != null;
        }

        if (!water)
            return;
        Hd2Water.Splash(surface, true);
        health.MarkHit(surface + Vector3.up * 0.4f);
        health.ApplyHit(health.Health, false);
    }

    void SilenceBodyAudio()
    {
        AudioSource[] sources = GetComponentsInChildren<AudioSource>(true);
        for (int i = 0; i < sources.Length; i++)
        {
            if (sources[i] != null && sources[i].isPlaying)
                sources[i].Stop();
        }
    }

    static Transform FindBone(Transform root, string dotted, string underscored)
    {
        Transform found = FindNamed(root, dotted);
        return found != null ? found : FindNamed(root, underscored);
    }

    static Quaternion Local(Transform bone)
    {
        return bone != null ? bone.localRotation : Quaternion.identity;
    }

    static void SetLocal(Transform bone, Quaternion rest)
    {
        if (bone != null)
            bone.localRotation = rest;
    }

    static void AimBone(Transform bone, Vector3 from, Vector3 to)
    {
        if (bone == null)
            return;
        if (from.sqrMagnitude < 0.0001f || to.sqrMagnitude < 0.0001f)
            return;
        from.Normalize();
        to.Normalize();
        float dot = Vector3.Dot(from, to);
        if (dot > 0.9999f)
            return;
        if (dot < -0.9999f)
        {
            Vector3 axis = Vector3.Cross(from, Vector3.up);
            if (axis.sqrMagnitude < 0.0001f)
                axis = Vector3.Cross(from, Vector3.forward);
            bone.rotation = Quaternion.AngleAxis(180f, axis.normalized) * bone.rotation;
            return;
        }

        bone.rotation = Quaternion.FromToRotation(from, to) * bone.rotation;
    }

    public void ApplyBodyColor()
    {
        if (!useBodyColor)
            return;
        Transform suit = transform.Find("Body");
        if (suit != null)
            TintRenderers(suit, bodyColor);
    }

    static void TintRenderers(Transform root, Color color)
    {
        Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (Hd2Body.SkipArmorTint(renderer))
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

    static Transform FindNamed(Transform root, string childName)
    {
        if (root.name == childName)
            return root;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform found = FindNamed(root.GetChild(i), childName);
            if (found != null)
                return found;
        }

        return null;
    }

    IEnumerator Die(Transform killer, Vector3 hitPoint)
    {
        ragdolling = true;
        ReleaseGuns();
        SilenceBodyAudio();
        ShowKillMark(killer, hitPoint);
        CachePose();
        SilenceGunColliders();
        if (body != null)
            body.enabled = false;
        EnableRagdoll();
        DropGuns();
        Hd2Health.RegisterRagdoll(ragdollBodies, transform);
        Hd2DeathTwitch.Begin(ragdollBodies, transform);
        if (health != null && health.KilledByHeadshot)
            Hd2HeadPop.Pop(transform, health);
        if (health != null && health.KilledByBlast)
            Hd2Health.ThrowFromBlast(ragdollBodies, health.BlastOrigin, transform.position, health.BlastScale);
        yield return new WaitForSeconds(Mathf.Max(0f, RagdollSeconds - Hd2Dissolve.Seconds));
        if (this == null)
            yield break;

        FreezeRagdoll();
        // Elimination: one life per round. The body stays down until the next round
        // starts, which brings everyone back through ReturnToBase.
        while (Hd2Elimination.HoldsDead)
            yield return null;

        // The body dissolves away (edge glowing in its color) instead of vanishing.
        Hd2Dissolve.Restore(dissolved);
        yield return Hd2Dissolve.Run(transform, useBodyColor ? bodyColor : Hd2Locomotion.ArmorOf(team), dissolved);
        if (this == null)
            yield break;

        for (int i = ragdollJoints.Count - 1; i >= 0; i--)
        {
            if (ragdollJoints[i] != null)
                Destroy(ragdollJoints[i]);
        }

        ragdollJoints.Clear();
        yield return null;
        if (this == null)
            yield break;

        // The pose snaps back to standing a frame before the respawn moves the bot, so the
        // body stood up where it fell for one frame. Keep it hidden until it has moved.
        HideForRespawn(true);
        RestorePose();
        for (int i = ragdollBodies.Count - 1; i >= 0; i--)
        {
            if (ragdollBodies[i] != null)
                Destroy(ragdollBodies[i]);
        }

        ragdollBodies.Clear();
        yield return null;
        if (this == null)
            yield break;

        RestoreGunColliders();
        if (Hd2Deathmatch.Over || health == null)
        {
            Hd2Dissolve.Restore(dissolved);
            HideForRespawn(false);
            ragdolling = false;
            yield break;
        }

        bool pickedPoint = health.Respawn(true);
        ArmSpawnBurst();
        Hd2Dissolve.Restore(dissolved);
        HideForRespawn(false);
        Hd2HeadPop.Restore(transform);
        RestorePistols();
        ApplyBodyColor();
        if (!pickedPoint && domination && homeSpawn != null)
            transform.SetPositionAndRotation(homeSpawn.position, homeSpawn.rotation);
        if (body != null)
        {
            Vector3 pos = transform.position;
            Quaternion rot = transform.rotation;
            body.enabled = false;
            transform.SetPositionAndRotation(pos, rot);
            body.enabled = true;
        }

        ragdolling = false;
    }

    readonly List<Renderer> hiddenForRespawn = new List<Renderer>();
    readonly Hd2Dissolve.Saved dissolved = new Hd2Dissolve.Saved();

    void HideForRespawn(bool hide)
    {
        if (hide)
        {
            hiddenForRespawn.Clear();
            Renderer[] renderers = GetComponentsInChildren<Renderer>(false);
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] != null && renderers[i].enabled)
                {
                    renderers[i].enabled = false;
                    hiddenForRespawn.Add(renderers[i]);
                }
            }

            return;
        }

        for (int i = 0; i < hiddenForRespawn.Count; i++)
        {
            if (hiddenForRespawn[i] != null)
                hiddenForRespawn[i].enabled = true;
        }

        hiddenForRespawn.Clear();
    }

    void FreezeRagdoll()
    {
        for (int i = 0; i < ragdollBodies.Count; i++)
        {
            Rigidbody rigidbody = ragdollBodies[i];
            if (rigidbody == null)
                continue;
            rigidbody.isKinematic = true;
            rigidbody.linearVelocity = Vector3.zero;
            rigidbody.angularVelocity = Vector3.zero;
            rigidbody.interpolation = RigidbodyInterpolation.None;
        }
    }

    void ShowKillMark(Transform killer, Vector3 point)
    {
        Hd2Locomotion player = killer != null ? killer.GetComponentInParent<Hd2Locomotion>() : null;
        if (player == null || killer.GetComponentInParent<Hd2EnemyBot>() != null)
            return;
        if (Friendly(player.transform))
            return;

        if (killMark != null)
            Destroy(killMark.gameObject);

        Vector3 chest = transform.position + Vector3.up * 1.1f;
        if (point.sqrMagnitude < 0.01f)
            point = chest;
        Vector3 outward = point - chest;
        if (outward.sqrMagnitude > 0.0001f)
            point += outward.normalized * 0.12f;

        var mark = new GameObject("KillMark");
        mark.transform.position = point;
        killMark = mark.transform;
        killMarkUntil = Time.time + RagdollSeconds;
        CreateKillBar(mark.transform, 42f);
        CreateKillBar(mark.transform, -42f);
    }

    static void CreateKillBar(Transform parent, float roll)
    {
        var bar = GameObject.CreatePrimitive(PrimitiveType.Cube);
        bar.name = "Bar";
        Collider box = bar.GetComponent<Collider>();
        if (box != null)
            Destroy(box);
        bar.transform.SetParent(parent, false);
        bar.transform.localRotation = Quaternion.Euler(0f, 0f, roll);
        bar.transform.localScale = new Vector3(0.5f, 0.08f, 0.03f);
        var renderer = bar.GetComponent<Renderer>();
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null)
            shader = Shader.Find("Unlit/Color");
        if (shader == null)
            return;
        var material = new Material(shader);
        Color red = new Color(0.92f, 0.04f, 0.04f, 1f);
        if (material.HasProperty("_BaseColor"))
            material.SetColor("_BaseColor", red);
        if (material.HasProperty("_Color"))
            material.SetColor("_Color", red);
        renderer.sharedMaterial = material;
    }

    void FaceKillMark()
    {
        if (killMark == null)
            return;
        if (Time.time >= killMarkUntil)
        {
            Destroy(killMark.gameObject);
            killMark = null;
            return;
        }

        Camera cam = Camera.main;
        if (cam == null)
            return;
        Vector3 to = cam.transform.position - killMark.position;
        if (to.sqrMagnitude < 0.0001f)
            return;
        killMark.rotation = Quaternion.LookRotation(to);
    }

    void CachePose()
    {
        poseBones.Clear();
        posePositions.Clear();
        poseRotations.Clear();
        Transform visual = transform.Find("Body");
        if (visual == null)
            return;
        Transform[] bones = visual.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < bones.Length; i++)
        {
            poseBones.Add(bones[i]);
            posePositions.Add(bones[i].localPosition);
            poseRotations.Add(bones[i].localRotation);
        }
    }

    void RestorePose()
    {
        for (int i = 0; i < poseBones.Count; i++)
        {
            if (poseBones[i] == null)
                continue;
            poseBones[i].localPosition = posePositions[i];
            poseBones[i].localRotation = poseRotations[i];
        }
    }

    void SilenceGunColliders()
    {
        silencedGunColliders.Clear();
        Collider[] colliders = GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < colliders.Length; i++)
        {
            Collider collider = colliders[i];
            if (collider == null || !collider.enabled || !UnderGun(collider.transform))
                continue;
            collider.enabled = false;
            silencedGunColliders.Add(collider);
        }
    }

    void RestoreGunColliders()
    {
        for (int i = 0; i < silencedGunColliders.Count; i++)
        {
            if (silencedGunColliders[i] != null)
                silencedGunColliders[i].enabled = true;
        }

        silencedGunColliders.Clear();
    }

    static bool UnderGun(Transform bone)
    {
        return bone.GetComponentInParent<Hd2Pistol>(true) != null
            || bone.GetComponentInParent<Hd2Smg>(true) != null
            || bone.GetComponentInParent<Hd2Shotgun>(true) != null
            || bone.GetComponentInParent<Hd2Shocks>(true) != null
            || bone.GetComponentInParent<Hd2LaserPistol>(true) != null
            || bone.GetComponentInParent<Hd2RocketLauncher>(true) != null
            || bone.GetComponentInParent<Hd2BurstPistol>(true) != null;
    }

    void EnableRagdoll()
    {
        Transform visual = transform.Find("Body");
        if (visual == null)
            return;

        Transform[] bones = visual.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < bones.Length; i++)
        {
            Transform bone = bones[i];
            if (bone.GetComponent<Collider>() == null || bone.GetComponent<Rigidbody>() != null)
                continue;
            if (UnderGun(bone))
                continue;
            var rigidbody = bone.gameObject.AddComponent<Rigidbody>();
            rigidbody.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            rigidbody.interpolation = RigidbodyInterpolation.Interpolate;
            ragdollBodies.Add(rigidbody);
        }

        var colliders = new List<Collider>(ragdollBodies.Count);
        for (int i = 0; i < ragdollBodies.Count; i++)
        {
            Collider collider = ragdollBodies[i].GetComponent<Collider>();
            if (collider != null)
                colliders.Add(collider);
        }

        for (int i = 0; i < colliders.Count; i++)
        {
            for (int j = i + 1; j < colliders.Count; j++)
                Physics.IgnoreCollision(colliders[i], colliders[j], true);
        }

        for (int i = 0; i < ragdollBodies.Count; i++)
        {
            Rigidbody rigidbody = ragdollBodies[i];
            Rigidbody parentBody = null;
            Transform ancestor = rigidbody.transform.parent;
            while (ancestor != null && ancestor != transform)
            {
                parentBody = ancestor.GetComponent<Rigidbody>();
                if (parentBody != null)
                    break;
                ancestor = ancestor.parent;
            }

            if (parentBody == null)
                continue;

            var joint = rigidbody.gameObject.AddComponent<CharacterJoint>();
            joint.connectedBody = parentBody;
            joint.enableProjection = true;
            ragdollJoints.Add(joint);
        }
    }

}
