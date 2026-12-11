using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.XR;

/// <summary>
/// Moves the VR player root (the tracking origin). Never writes the camera local pose.
/// CameraOffset local Y stays 0.
///
/// Quest controls:
/// - Left stick: walk, head-yaw relative (stick up = head forward on the floor plane).
/// - Right stick left/right: snap turn around the headset. One snap per deflection; the stick
///   must return near center and stay there briefly before the next snap. Holding the stick does not spin.
/// - Sprint: left stick click held, and only while there is move input. Stick magnitude does not sprint.
/// - Thrust: hold left primary (X) or right primary (A). An arc is drawn from that hand
///   and stays parented to it while the body moves. If the
///   arc ends in the air or on a wall, a straight line drops to the surface below and the marker
///   sits there. If a floor at least 2 m higher is found by going up 0.4 m from that drop and
///   then 0.2 m farther from the player, the marker sits on that floor and the drop line is hidden.
///   A second drop 0.2 m closer to the player cancels that upper floor when it lands at the
///   same height, which is a floor seen from underneath rather than a cliff lip.
///   The arc stops
///   at the first solid hit. A hand inside a wall hides the pointer, so the release
///   cannot start a thrust from inside that wall. Release moves the root toward that point at
///   thrustSpeed, phasing through geometry. No hit, a hit past thrustMaxDistance, a hit on
///   Hd2NoLanding, or a hit on water does nothing. The pointer stays red on water.
///   The aim arc passes a spawn shield only when this body is on that shield's team.
///   The shield still stops shots from outside.
///   Arc color: yellow on a grind rail (whatever the rail's color), green on other legal landings, red when the landing
///   is illegal or there is no valid hit. A 0.5 m tube around the arc and the drop line is not drawn.
///   If that tube touches a grind rail, the marker and the line end on that rail instead of the ground.
///   The arc stops at thrustMaxDistance instead of turning red
///   for being too far. With less than one thrust charge the lines keep that color,
///   and the robot preview is hidden.
///   The arc, landing wireframe, and charge marks render only for this player's camera.
/// - Grind: only by thrusting onto an Hd2GrindRail. Stay on until the rail ends (then gravity)
///   or until the next thrust starts. Walking onto a rail steps up onto it or over it.
///   Grip is not grind. A sprint press while grinding raises speed by 20% for 2 seconds.
///   Another press during that burst does nothing. It does not stack.
/// - Jump: hold B. Smoke vents from the two backpack nozzles. While the button is
///   held, thrust remains, and 0.3 seconds have not passed, vertical speed accelerates
///   upward at 3 times gravity. That change is added to the current vertical speed, so
///   a jump while falling slows the drop before it climbs. Thrust is spent at 1 bar per
///   second of burn. Releasing B, running out of thrust, or reaching 0.3 seconds ends
///   the burn, and gravity then acts on whatever vertical speed is left. Touching the
///   ground clears the jump so it can be used again. It can start in the air, while
///   falling, or while grinding. Grinding ends and the rail's horizontal speed is
///   dropped. A second jump in the air does not start.
///   Walk, sprint, and a blitz still work in the air and on a rail. There is no double jump.
/// - Crouch: right stick click. The view eases down until the avatar's butt is just
///   above its feet, and the knees bend with it. Walk speed is halved.
///   Jump does not start while crouched. Standing back up waits if the ceiling is too low.
///   A player shorter than 1.7 m, including someone seated, is lifted so the floor stays
///   1.7 m below the headset. A player taller than 1.9 m is lowered so the floor stays
///   1.9 m below. The avatar is 1.9 m with straight legs and only bends its knees
///   below that. It does not grow or shrink.
///
/// Editor fallback when no headset is running: WASD / arrows walk, Left Shift sprint,
/// Q snap left, E snap right (one snap per key press),
/// hold Space or left mouse to aim an arc along the view, release to thrust.
/// C is the jump. Left Ctrl toggles crouch.
/// Mouse look turns the player root so the view can aim. It does not run while a headset is active.
/// </summary>
[DefaultExecutionOrder(100)]
public class Hd2Locomotion : MonoBehaviour
{
    enum AimSource
    {
        None,
        Left,
        Right,
        View
    }

    enum AimKind
    {
        None,
        Rail,
        Legal,
        Illegal
    }

    [Header("References")]
    [Tooltip("Head used for yaw. Locomotion reads this. It does not write the camera local pose.")]
    public Transform head;
    [Tooltip("Left controller pose. X aims the thrust arc from here.")]
    public Transform leftHand;
    [Tooltip("Right controller pose. A aims the thrust arc from here.")]
    public Transform rightHand;

    [Header("Walk / Sprint")]
    public float walkSpeed = 2.5f;
    public float sprintSpeed = 5.5f;
    public float stickDeadzone = 0.15f;

    [Header("Snap Turn")]
    [Tooltip("Yaw in degrees for one right-stick snap. Positive is right.")]
    public float snapAngle = 45f;

    [Header("Thrust")]
    [Tooltip("Straight-line travel speed in meters per second. Time is distance divided by this speed.")]
    public float thrustSpeed = 30f;
    public float thrustMaxDistance = 13f;
    [Tooltip("Extra height at the middle of a thrust. A level jump rises by this much, then comes back down.")]
    public float thrustHopHeight = 0.5f;
    [Tooltip("Initial speed of the aim arc, meters per second.")]
    public float arcSpeed = 16f;
    [Tooltip("Downward acceleration of the aim arc. The arc stops at the first solid hit.")]
    public float arcGravity = 37.1f;
    [Tooltip("Offset of the thrust arc from the gun aim. -64.5 lifts the arc slightly above the barrel.")]
    public float arcLaunchAngle = -64.5f;

    [Header("Grind")]
    public float grindSpeed = 8f;
    const float GrindBoostScale = 1.2f;
    const float GrindBoostSeconds = 2f;

    [Header("Jump")]
    [Tooltip("Upward acceleration while the jump burn is held, in multiples of gravity.")]
    public float jumpAccelGs = 3f;
    [Tooltip("Longest the jump burn can run, in seconds. Thrust is spent at jumpThrustPerSecond for this whole burn.")]
    public float jumpMaxTime = 0.3f;
    [Tooltip("Thrust bars spent per second while rising.")]
    public float jumpThrustPerSecond = 1f;

    [Header("Team")]
    [Tooltip("Blitz sparkle color. Use red or blue for a team. Gold is the demo default.")]
    public Color teamColor = new Color(1f, 0.76f, 0.22f, 1f);
    [Tooltip("Spawn shields of this team let this player through. None is stopped by red and blue shields.")]
    public Hd2Team team;

    [Header("Body")]
    public float bodyRadius = 0.25f;
    [Tooltip("Capsule height. Play mode sets this from the headset above the floor.")]
    public float bodyHeight = 1.7f;
    public float gravity = 15f;
    public float terminalVelocity = 25f;
    [Tooltip("Seconds of uninterrupted falling before the player dies.")]
    public float fallDeathSeconds = 5f;
    public float skinWidth = 0.05f;
    public float groundProbe = 0.3f;
    [Tooltip("Floor changes this tall or shorter are walked over. Taller faces still stop the player.")]
    public float stepHeight = 0.5f;

    const int ArcPointCapacity = 64;
    const float SnapEngage = 0.6f;
    const float SnapRearm = 0.3f;
    const float SnapRearmDelay = 0.1f;

    static readonly List<XRDisplaySubsystem> displays = new List<XRDisplaySubsystem>();

    InputAction moveAction;
    InputAction turnAction;
    InputAction sprintAction;
    InputAction leftThrustAction;
    InputAction rightThrustAction;
    InputAction viewThrustAction;
    InputAction jumpAction;

    float verticalVelocity;
    float fallTime;
    bool snapArmed = true;
    float snapCenterHeld;
    float editorYaw;
    // A spawn faced before the headset's first pose arrived (a map's first frame): faced
    // again once it does, or the view ends up turned by however the player faces their room.
    bool faceWhenTracked;
    Quaternion faceWhenTrackedRotation;
    float faceWhenTrackedUntil;
    float editorPitch = -18f;
    bool editorTiltApplied;
    bool editorCursorReady;

    bool thrusting;
    float thrustElapsed;
    Vector3 thrustStart;
    Vector3 thrustEnd;
    Hd2GrindRail thrustRail;
    float thrustGrindSign = 1f;

    bool grinding;
    Hd2GrindRail grindRail;

    bool jumpBoosting;
    bool jumpSpent;
    float jumpOriginY;
    float jumpTime;
    ParticleSystem[] jumpExhaust;
    // Blitz smoke: the same two back vents aimed straight back, a short burst when a
    // blitz starts; momentum carries the rest of the way.
    public const float BlitzSmokeSeconds = 0.4f;
    ParticleSystem[] blitzExhaust;
    float blitzSmokeUntil;
    bool blitzSmokeOn;
    AudioSource jumpThrustSource;
    float jumpThrustFade;
    const float JumpThrustFadeTime = 0.75f;

    public bool MovementLocked { get; set; }

    static readonly List<Hd2Locomotion> active = new List<Hd2Locomotion>();

    public static int ActiveCount => active.Count;

    public static Hd2Locomotion ActiveAt(int index)
    {
        return active[index];
    }

    Transform rightHandFound;
    Transform leftHandFound;

    /// <summary>The player's "RightHand" or "LeftHand" object, looked up once.</summary>
    public Transform Hand(bool left)
    {
        if (left)
            return leftHandFound != null ? leftHandFound : leftHandFound = FindChild("LeftHand");
        return rightHandFound != null ? rightHandFound : rightHandFound = FindChild("RightHand");
    }

    Transform FindChild(string childName)
    {
        var all = GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i].name == childName)
                return all[i];
        }

        return null;
    }

    static Hd2Locomotion found;

    /// <summary>
    /// The player in this scene, or null. Searches the scene only until one is found, for code
    /// that asks every frame (each pickup used to search every frame).
    /// </summary>
    public static Hd2Locomotion InScene
    {
        get
        {
            if (found == null || !found.gameObject.activeInHierarchy)
                found = FindFirstObjectByType<Hd2Locomotion>();
            return found;
        }
    }

    public bool OnRail(Hd2GrindRail rail)
    {
        return grinding && grindRail == rail;
    }

    public float RailDistance => grindDistance;

    public float RailDirection => grindSign;

    /// <summary>
    /// Leaves the rail and stands at a deck point, as if the rider stepped off the back.
    /// </summary>
    public void StepOffRail(Vector3 feet)
    {
        grinding = false;
        grindRail = null;
        grindBoostUntil = -1f;
        thrusting = false;
        thrustRail = null;
        verticalVelocity = 0f;
        fallTime = 0f;
        wasOffGround = false;
        transform.position = feet;
        UpdateGrindAudio();
    }

    public void HaltTravel()
    {
        thrusting = false;
        grinding = false;
        grindRail = null;
        grindBoostUntil = -1f;
        thrustRail = null;
        verticalVelocity = 0f;
        fallTime = 0f;
        wasOffGround = false;
        EndJumpBoost();
        StopBlitzTrail();
        // Cut the jump thrust sound now instead of letting it fade out (death, respawn).
        jumpThrustFade = 0f;
        if (jumpThrustSource != null && jumpThrustSource.isPlaying)
            jumpThrustSource.Stop();
        blitzSmokeUntil = 0f;
        UpdateBlitzSmoke();
        jumpSpent = false;
        UpdateGrindAudio();
    }
    /// <summary>
    /// Stops any thrust, grind or jump and drops the thrust pointer, so a stick still held
    /// at a round reset can't launch the player back to where they were aiming.
    /// </summary>
    public void CancelTravelAndAim()
    {
        HaltTravel();
        aimSource = AimSource.None;
        aimValid = false;
        HidePreview();
    }

    float grindSign = 1f;
    float grindDistance;
    float grindBoostUntil = -1f;

    AimSource aimSource = AimSource.None;
    AimKind aimKind = AimKind.None;
    bool aimValid;
    bool aimShowOutline;
    Vector3 aimLanding;
    Hd2GrindRail aimRail;
    float aimGrindSign = 1f;
    readonly Vector3[] arcPoints = new Vector3[ArcPointCapacity];
    int arcPointCount;
    static readonly Collider[] railOverlap = new Collider[16];
    static readonly Collider[] railGrab = new Collider[32];
    static readonly RaycastHit[] bodyHits = new RaycastHit[24];

    LineRenderer arcLine;
    LineRenderer[] wireLines;
    MeshFilter[] wireParts;
    readonly Vector3[] wireCorners = new Vector3[8];
    GameObject thrustGhost;
    Renderer[] ghostRenderers = System.Array.Empty<Renderer>();
    Camera ownerCamera;
    Material wireMaterial;
    GameObject heldGhostRoot;
    Renderer[] heldSources = System.Array.Empty<Renderer>();
    Transform[] heldClones = System.Array.Empty<Transform>();
    Mesh[] heldBakes = System.Array.Empty<Mesh>();
    int[][] heldRemaps = System.Array.Empty<int[]>();
    Vector3[][] heldWireVerts = System.Array.Empty<Vector3[]>();
    readonly List<Renderer> heldScan = new List<Renderer>();
    readonly List<MeshRenderer> heldScratch = new List<MeshRenderer>();
    readonly List<SkinnedMeshRenderer> skinScratch = new List<SkinnedMeshRenderer>();
    readonly List<Vector3> bakeScratch = new List<Vector3>();
    AudioSource grindLoopSource;
    /// <summary>Footsteps, walking and sprinting, for players and bots.</summary>
    public const float WalkVolume = 0.256f;
    AudioSource walkLoopSource;
    AudioSource landSource;
    AudioSource blitzSource;
    ParticleSystem blitzTrail;
    bool wasOffGround;
    Material previewMaterial;

    static readonly int[] boxEdges =
    {
        0, 1, 1, 2, 2, 3, 3, 0,
        4, 5, 5, 6, 6, 7, 7, 4,
        0, 4, 1, 5, 2, 6, 3, 7
    };

    static readonly Color legalArcColor = new Color(0.2f, 0.92f, 0.28f, 1f);
    static readonly Color illegalArcColor = new Color(0.95f, 0.12f, 0.1f, 1f);
    // Always yellow on a rail (the usual rail colour): a red rail's own colour looked like a
    // landing that isn't allowed.
    static readonly Color railArcColor = Color.yellow;

    public bool IsGrinding => grinding;
    public Vector3 PlanarVelocity { get; private set; }

    public Vector3 GrindDirection
    {
        get
        {
            if (!grinding || grindRail == null)
                return Vector3.zero;
            Vector3 tangent = grindRail.PlanarTangent(grindDistance) * grindSign;
            tangent.y = 0f;
            return tangent.sqrMagnitude > 0.0001f ? tangent.normalized : Vector3.zero;
        }
    }
    public bool IsThrusting => thrusting;
    /// <summary>The thrusters are burning for a jump (not the fall after it).</summary>
    public bool IsJumpThrusting => jumpBoosting;
    public bool PassingFront { get; set; }

    /// <summary>
    /// Guns stay quiet until the GO of each round and match (while the spawn gates are
    /// locked), through a payload shield, while an arm or the gun is touching a shield, or
    /// while the shooter is inside a wall. Charging still works before GO: a pistol or
    /// shocks charge held through GO fires when released after it.
    /// </summary>
    public static bool ShotBlocked(Component gun, Vector3 muzzle)
    {
        if (Hd2SpawnField.Locked)
            return true;
        // And from the moment a round or the match is decided.
        if ((Hd2Shootout.Present && Hd2Shootout.Decided)
            || (Hd2ControlPoint.Present && Hd2ControlPoint.Decided)
            || (Hd2Domination.Present && Hd2Domination.Decided))
            return true;
        if (Hd2PayloadShield.BlocksShot(gun, muzzle))
            return true;
        if (TouchesShield(gun, muzzle))
            return true;

        Transform owner = Hd2SpawnField.FighterBody(gun);
        if (owner == null)
            return false;
        Hd2Locomotion locomotion = owner.GetComponent<Hd2Locomotion>();
        if (locomotion == null)
            return false;
        return locomotion.EmbeddedInWall() || locomotion.PointPastWall(muzzle);
    }

    const float ShieldTouchRadius = 0.05f;
    static readonly Vector3[] shieldPoints = new Vector3[64];
    static readonly List<Renderer> shieldGunRenderers = new List<Renderer>(12);

    static bool TouchesShield(Component gun, Vector3 muzzle)
    {
        int count = AddShieldPoint(shieldPoints, 0, muzzle);
        if (gun != null)
        {
            count = AddShieldPoint(shieldPoints, count, gun.transform.position);
            shieldGunRenderers.Clear();
            gun.GetComponentsInChildren(false, shieldGunRenderers);
            for (int i = 0; i < shieldGunRenderers.Count; i++)
            {
                Renderer renderer = shieldGunRenderers[i];
                if (renderer == null || renderer is LineRenderer || renderer is ParticleSystemRenderer || !renderer.enabled)
                    continue;
                // The rocket aim dot sits on the shield. It is not the gun.
                if (renderer.gameObject.name == "LaserDot")
                    continue;
                count = AddBounds(renderer.bounds, shieldPoints, count);
            }

            Transform owner = Hd2SpawnField.FighterBody(gun);
            if (owner != null)
            {
                Hd2Body avatar = owner.GetComponent<Hd2Body>();
                if (avatar != null)
                {
                    count = AddArm(avatar.upperArmL, avatar.forearmL, shieldPoints, count);
                    count = AddArm(avatar.forearmL, avatar.handL, shieldPoints, count);
                    count = AddArm(avatar.upperArmR, avatar.forearmR, shieldPoints, count);
                    count = AddArm(avatar.forearmR, avatar.handR, shieldPoints, count);
                }

                Hd2EnemyBot bot = owner.GetComponent<Hd2EnemyBot>();
                if (bot != null)
                    count = bot.CopyArmPoints(shieldPoints, count);

                Hd2Locomotion locomotion = owner.GetComponent<Hd2Locomotion>();
                if (locomotion != null)
                {
                    if (locomotion.leftHand != null)
                        count = AddShieldPoint(shieldPoints, count, locomotion.leftHand.position);
                    if (locomotion.rightHand != null)
                        count = AddShieldPoint(shieldPoints, count, locomotion.rightHand.position);
                }
            }
        }

        for (int i = 0; i < count; i++)
        {
            if (Hd2SpawnField.Touches(shieldPoints[i], ShieldTouchRadius))
                return true;
            if (Hd2PayloadShield.Touches(shieldPoints[i], ShieldTouchRadius))
                return true;
        }

        return false;
    }

    static int AddArm(Transform from, Transform to, Vector3[] points, int count)
    {
        if (from == null || to == null || count >= points.Length - 2)
            return count;
        points[count++] = from.position;
        points[count++] = Vector3.Lerp(from.position, to.position, 0.5f);
        if (count < points.Length)
            points[count++] = to.position;
        return count;
    }

    static int AddBounds(Bounds bounds, Vector3[] points, int count)
    {
        count = AddShieldPoint(points, count, bounds.center);
        Vector3 c = bounds.center;
        Vector3 e = bounds.extents;
        for (int x = -1; x <= 1; x += 2)
        {
            for (int y = -1; y <= 1; y += 2)
            {
                for (int z = -1; z <= 1; z += 2)
                    count = AddShieldPoint(points, count, c + Vector3.Scale(e, new Vector3(x, y, z)));
            }
        }

        return count;
    }

    static int AddShieldPoint(Vector3[] points, int count, Vector3 point)
    {
        if (count >= points.Length)
            return count;
        points[count] = point;
        return count + 1;
    }
    public const float MinStandHeight = 1.7f;
    public const float MaxStandHeight = 1.9f;
    // Deepest squat. Robot at scale 1: head bone 1.580, hips 0.920, butt 0.080 below
    // the hips, foot mesh top 0.156. Standing scale puts the head bone on a 1.9 m
    // headset. The butt then sits 2 cm above the foot top.
    // 1.9 * (0.156 + 0.02 + 0.08 + 1.580 - 0.920) / 1.580 = 1.10
    public const float MinCrouchEye = 1.10f;

    bool crouched;
    float crouchBlend;
    float standingEye = 1.7f;
    bool stanceReady;
    Transform crouchRig;
    Transform roomRig;
    public bool IsAirborne => jumpBoosting || jumpSpent;

    /// <summary>Off the ground at all: a jump, a blitz, or falling (not just a step down).</summary>
    public bool IsInAir => IsAirborne || thrusting || fallTime > 0.15f;

    public bool IsCrouching => crouched;
    public float CrouchAmount => crouchBlend;
    public float StandingEye => standingEye;

    public bool IsSprinting
    {
        get
        {
            if (crouched || !SprintHeld())
                return false;
            return ApplyDeadzone(ReadMove(), stickDeadzone).sqrMagnitude > 0.0001f;
        }
    }

    void Awake()
    {
        if (head == null)
        {
            var camera = GetComponentInChildren<Camera>();
            if (camera != null)
                head = camera.transform;
        }

        if (leftHand == null)
            leftHand = transform.Find("LeftHand");
        if (rightHand == null)
            rightHand = transform.Find("RightHand");

        CreatePreview();
        if (GetComponent<Hd2Hud>() == null)
            gameObject.AddComponent<Hd2Hud>();
        if (GetComponent<Hd2ComfortVignette>() == null)
            gameObject.AddComponent<Hd2ComfortVignette>();
        CreateGrindLoop();
        CreateWalkLoop();
        CreateLandSound();
        CreateBlitzSound();
        CreateJumpThrust();
    }

    void Start()
    {
        if (GetComponent<Hd2HipHands>() == null)
            gameObject.AddComponent<Hd2HipHands>();
        if (FindFirstObjectByType<Hd2Deathmatch>() != null)
            return;

        // A map with Game Modes has already dealt the sides and bots (Hd2Shootout.SetUpTeams),
        // Control Point and King of the Hill included. Moving to Blue here left Red a bot short.
        if (!Hd2GameMode.InUse && !Hd2Shootout.Present && !Hd2PayloadRace.Present)
        {
            team = Hd2Team.Blue;
            teamColor = BlueArmor;
            PaintTeamRoster();
        }

        PlantOnFloor();
        var health = GetComponent<Hd2Health>();
        if (health != null)
            health.RememberSpawn();
        Hd2TeleportArrive.Play(transform.position);
    }

    public static readonly Color BlueArmor = new Color(0.16f, 0.38f, 0.95f, 1f);
    public static readonly Color RedArmor = new Color(0.82f, 0.1f, 0.08f, 1f);

    static readonly Color[] BlueShades =
    {
        new Color(0.16f, 0.38f, 0.95f, 1f),
        new Color(0.25f, 0.88f, 1.00f, 1f),
        new Color(0.05f, 0.12f, 0.42f, 1f),
        new Color(0.42f, 0.28f, 0.98f, 1f),
        new Color(0.62f, 0.84f, 1.00f, 1f),
        new Color(0.05f, 0.55f, 0.68f, 1f)
    };

    static readonly Color[] RedShades =
    {
        new Color(0.92f, 0.08f, 0.06f, 1f),
        new Color(1.00f, 0.48f, 0.05f, 1f),
        new Color(0.38f, 0.02f, 0.04f, 1f),
        new Color(1.00f, 0.36f, 0.55f, 1f),
        new Color(0.70f, 0.28f, 0.08f, 1f),
        new Color(1.00f, 0.42f, 0.38f, 1f)
    };

    public static Color ArmorOf(Hd2Team side)
    {
        return side == Hd2Team.Red ? RedArmor : BlueArmor;
    }

    public static Color BlueShade(int index)
    {
        return Shade(BlueShades, index);
    }

    public static Color RedShade(int index)
    {
        return Shade(RedShades, index);
    }

    static Color Shade(Color[] shades, int index)
    {
        int slot = index % shades.Length;
        if (slot < 0)
            slot += shades.Length;
        return shades[slot];
    }

    /// <summary>
    /// Gives each teammate their own shade of the team color. A shade already chosen
    /// is left alone, so a respawn keeps the color from the start of the match.
    /// </summary>
    public static void PaintTeamRoster()
    {
        if (FindFirstObjectByType<Hd2Deathmatch>() != null)
            return;

        PaintSide(Hd2Team.Blue);
        PaintSide(Hd2Team.Red);
    }

    static void PaintSide(Hd2Team side)
    {
        Color armor = ArmorOf(side);
        int next = 0;
        var players = FindObjectsByType<Hd2Locomotion>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        System.Array.Sort(players, (a, b) => string.CompareOrdinal(a.name, b.name));
        for (int i = 0; i < players.Length; i++)
        {
            Hd2Locomotion player = players[i];
            if (player == null || player.team != side)
                continue;
            if (IsBaseColor(player.teamColor, armor))
                player.teamColor = TeamShade(side, next);
            var avatar = player.GetComponent<Hd2Body>();
            if (avatar != null)
                avatar.SetArmorColor(player.teamColor);
            next++;
        }

        var bots = FindObjectsByType<Hd2EnemyBot>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        System.Array.Sort(bots, (a, b) =>
        {
            int slot = a.spawnSlot.CompareTo(b.spawnSlot);
            if (slot != 0)
                return slot;
            return string.CompareOrdinal(a.name, b.name);
        });
        for (int i = 0; i < bots.Length; i++)
        {
            Hd2EnemyBot bot = bots[i];
            if (bot == null || bot.team != side)
                continue;
            if (IsBaseColor(bot.bodyColor, armor))
            {
                bot.bodyColor = TeamShade(side, next);
                bot.useBodyColor = true;
            }

            bot.ApplyBodyColor();
            next++;
        }
    }

    static Color TeamShade(Hd2Team side, int index)
    {
        return side == Hd2Team.Red ? RedShade(index) : BlueShade(index);
    }

    static bool IsBaseColor(Color color, Color armor)
    {
        return Mathf.Abs(color.r - armor.r) < 0.02f
            && Mathf.Abs(color.g - armor.g) < 0.02f
            && Mathf.Abs(color.b - armor.b) < 0.02f;
    }

    public bool CanSwitchTeam()
    {
        if (FindFirstObjectByType<Hd2Deathmatch>() != null)
            return false;

        Hd2Team next = OtherTeam(team);
        if (Hd2Shootout.Present && HumanCount(next) >= Hd2Shootout.RosterSize)
            return false;
        return BotOn(next) != null;
    }

    public static int HumanCount(Hd2Team side)
    {
        var players = FindObjectsByType<Hd2Locomotion>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        int count = 0;
        for (int i = 0; i < players.Length; i++)
        {
            if (players[i] != null && players[i].team == side)
                count++;
        }

        return count;
    }

    public void SwitchTeam()
    {
        if (!CanSwitchTeam())
            return;

        Hd2Team next = OtherTeam(team);
        Hd2EnemyBot bot = BotOn(next);
        if (bot == null)
            return;

        Hd2Team previous = team;
        Transform mySpawn = HomeSpawn(previous);
        int mySlot = SpawnSlot(mySpawn, previous);
        Transform theirSpawn = bot.Home;
        if (theirSpawn == null)
            theirSpawn = bot.transform;

        Color botColor = TeamShade(previous, bot.spawnSlot + 1);
        bot.TakePlace(previous, botColor, mySlot, mySpawn);

        team = next;
        teamColor = TeamShade(next, 0);
        var avatar = GetComponent<Hd2Body>();
        if (avatar != null)
            avatar.SetArmorColor(teamColor);

        var life = GetComponent<Hd2Health>();
        if (life != null)
            life.PinSpawn(theirSpawn.position, theirSpawn.rotation);

        var death = GetComponent<Hd2PlayerDeath>();
        if (death != null)
            death.DieImmediately();
        else if (life != null)
            life.Respawn();
    }

    /// <summary>
    /// Leave the match. A bot respawns on the vacated base. The last human ends the match.
    /// </summary>
    public void LeaveMatch()
    {
        var humans = FindObjectsByType<Hd2Locomotion>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        if (humans != null && humans.Length > 1)
        {
            SpawnReplacement();
            Hd2VisionCone.Unregister(transform);
            Destroy(gameObject);
            return;
        }

        EndMatch();
    }

    public static void EndMatch()
    {
        var shootout = FindFirstObjectByType<Hd2Shootout>();
        if (shootout != null)
            shootout.StopMatch();

        Hd2Session.CloseRoom();
    }

    void SpawnReplacement()
    {
        Hd2EnemyBot template = FindFirstObjectByType<Hd2EnemyBot>();
        Transform spot = HomeSpawn(team);
        var go = new GameObject(team == Hd2Team.Red ? "Red bot" : team == Hd2Team.Blue ? "Blue bot" : "Bot");
        if (template != null && template.transform.parent != null)
            go.transform.SetParent(template.transform.parent, false);
        if (spot != null)
            go.transform.SetPositionAndRotation(spot.position, spot.rotation);

        var bot = go.AddComponent<Hd2EnemyBot>();
        if (template != null)
        {
            bot.robotPrefab = template.robotPrefab;
            bot.pistolModel = template.pistolModel;
            bot.domination = template.domination;
            bot.objectiveWeight = template.objectiveWeight;
            bot.retreatFraction = template.retreatFraction;
            bot.retreatHealPerSecond = template.retreatHealPerSecond;
        }
        else if (FindFirstObjectByType<Hd2Domination>() != null || FindFirstObjectByType<Hd2ControlPoint>() != null)
            bot.domination = true;

        bot.team = team;
        bot.bodyColor = teamColor;
        bot.useBodyColor = true;
        bot.spawnSlot = SpawnSlot(spot, team);
        if (spot != null)
            bot.TakePlace(team, teamColor, bot.spawnSlot, spot);
    }

    Transform HomeSpawn(Hd2Team side)
    {
        var life = GetComponent<Hd2Health>();
        if (life != null && life.TryPinnedSpawn(out Vector3 pinned, out _))
        {
            Transform home = NearestSpawn(side, pinned);
            if (home != null)
                return home;
        }

        return NearestSpawn(side, transform.position);
    }

    /// <summary>
    /// Stand this player at their team's base spawn with full health.
    /// </summary>
    public void ReturnToBase()
    {
        // Back to this player's own seat from the match start, not the base point nearest
        // to where the round ended (players who ended near each other all got the same one).
        var life = GetComponent<Hd2Health>();
        Transform spawn = life != null && life.TryPinnedSpawn(out Vector3 seat, out _)
            ? NearestSpawn(team, seat)
            : NearestSpawn(team, transform.position);
        if (spawn != null && life != null)
            life.PinSpawn(spawn.position, spawn.rotation);

        var death = GetComponent<Hd2PlayerDeath>();
        if (death != null)
            death.RecoverAtSpawn();
        else if (life != null)
            life.Respawn();
    }

    static Hd2Team OtherTeam(Hd2Team side)
    {
        return side == Hd2Team.Red ? Hd2Team.Blue : Hd2Team.Red;
    }

    // The bot that trades places with a player switching to this side: the easiest one, as at
    // the match start (Hd2Shootout), so both teams keep the same mix of levels. Between equals,
    // a living one.
    static Hd2EnemyBot BotOn(Hd2Team side)
    {
        if (side != Hd2Team.Red && side != Hd2Team.Blue)
            return null;

        var bots = FindObjectsByType<Hd2EnemyBot>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        Hd2EnemyBot best = null;
        bool bestAlive = false;
        for (int i = 0; i < bots.Length; i++)
        {
            Hd2EnemyBot bot = bots[i];
            if (bot == null || bot.team != side)
                continue;
            var life = bot.GetComponent<Hd2Health>();
            bool alive = life == null || !life.IsDead;
            if (best != null && (bot.ReplaceRank > best.ReplaceRank
                || (bot.ReplaceRank == best.ReplaceRank && (bestAlive || !alive))))
                continue;
            best = bot;
            bestAlive = alive;
        }

        return best;
    }

    static Transform NearestSpawn(Hd2Team side, Vector3 from)
    {
        var points = FindObjectsByType<Hd2SpawnPoint>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        Transform best = null;
        float bestSqr = float.MaxValue;
        for (int i = 0; i < points.Length; i++)
        {
            Hd2SpawnPoint point = points[i];
            if (point == null || point.team != side)
                continue;
            float sqr = (point.transform.position - from).sqrMagnitude;
            if (sqr >= bestSqr)
                continue;
            bestSqr = sqr;
            best = point.transform;
        }

        return best;
    }

    static int SpawnSlot(Transform spawn, Hd2Team side)
    {
        if (spawn == null)
            return 0;

        var points = FindObjectsByType<Hd2SpawnPoint>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        int slot = 0;
        int index = int.MaxValue;
        for (int i = 0; i < points.Length; i++)
        {
            if (points[i] != null && points[i].transform == spawn)
            {
                index = points[i].index;
                break;
            }
        }

        for (int i = 0; i < points.Length; i++)
        {
            Hd2SpawnPoint point = points[i];
            if (point == null || point.transform == spawn || point.team != side)
                continue;
            if (point.index < index || (point.index == index && point.transform.GetSiblingIndex() < spawn.GetSiblingIndex()))
                slot++;
        }

        return slot;
    }

    void PlantOnFloor()
    {
        Vector3 origin = transform.position + Vector3.up * 0.2f;
        RaycastHit[] hits = Physics.RaycastAll(origin, Vector3.down, 80f, ~0, QueryTriggerInteraction.Ignore);
        float nearest = float.MaxValue;
        float floorY = transform.position.y;
        bool found = false;
        for (int i = 0; i < hits.Length; i++)
        {
            Collider collider = hits[i].collider;
            if (collider == null || collider.transform == transform || collider.transform.IsChildOf(transform))
                continue;
            if (Hd2DropShield.PassesBody(collider))
                continue;
            if (hits[i].normal.y < 0.5f || hits[i].distance >= nearest)
                continue;
            if (collider.GetComponentInParent<Hd2Water>() != null)
                continue;
            nearest = hits[i].distance;
            floorY = hits[i].point.y;
            found = true;
        }

        if (!found || transform.position.y - floorY < 0.2f)
            return;

        Vector3 planted = transform.position;
        planted.y = floorY;
        transform.position = planted;
    }

    AudioSource grindStartSource;

    // One shot when a jump lands on a rail; the loop then runs for the whole grind.
    void CreateGrindStart()
    {
        var clip = Resources.Load<AudioClip>("Audio/RailGrindStart");
        if (clip == null)
            return;

        grindStartSource = gameObject.AddComponent<AudioSource>();
        grindStartSource.clip = clip;
        grindStartSource.loop = false;
        grindStartSource.playOnAwake = false;
        grindStartSource.spatialBlend = 1f;
        grindStartSource.dopplerLevel = 0f;
        grindStartSource.volume = 0.8f;
        grindStartSource.minDistance = 2f;
        grindStartSource.maxDistance = 14f;
        grindStartSource.rolloffMode = AudioRolloffMode.Linear;
    }

    void CreateGrindLoop()
    {
        CreateGrindStart();
        var clip = Resources.Load<AudioClip>("Audio/RailGrindLoop");
        if (clip == null)
            return;

        grindLoopSource = gameObject.AddComponent<AudioSource>();
        grindLoopSource.clip = clip;
        grindLoopSource.loop = true;
        grindLoopSource.playOnAwake = false;
        grindLoopSource.spatialBlend = 1f;
        grindLoopSource.dopplerLevel = 0f;
        grindLoopSource.volume = 0.5f;
        grindLoopSource.minDistance = 2f;
        grindLoopSource.maxDistance = 14f;
        grindLoopSource.rolloffMode = AudioRolloffMode.Linear;
    }

    void CreateWalkLoop()
    {
        var clip = Resources.Load<AudioClip>("Audio/RobotWalk");
        if (clip == null)
            return;

        walkLoopSource = gameObject.AddComponent<AudioSource>();
        walkLoopSource.clip = clip;
        walkLoopSource.loop = true;
        walkLoopSource.playOnAwake = false;
        walkLoopSource.volume = WalkVolume;
        walkLoopSource.spatialBlend = 1f;
        walkLoopSource.dopplerLevel = 0f;
        walkLoopSource.minDistance = 2f;
        walkLoopSource.maxDistance = 14f;
        walkLoopSource.rolloffMode = AudioRolloffMode.Linear;
    }

    void CreateLandSound()
    {
        var clip = Resources.Load<AudioClip>("Audio/RobotLand");
        if (clip == null)
            return;

        landSource = gameObject.AddComponent<AudioSource>();
        landSource.clip = clip;
        landSource.loop = false;
        landSource.playOnAwake = false;
        landSource.spatialBlend = 1f;
        landSource.dopplerLevel = 0f;
        landSource.minDistance = 2f;
        landSource.maxDistance = 14f;
        landSource.rolloffMode = AudioRolloffMode.Linear;
    }

    void CreateBlitzSound()
    {
        var clip = Resources.Load<AudioClip>("Audio/RobotBlitz");
        if (clip == null)
            return;

        blitzSource = gameObject.AddComponent<AudioSource>();
        blitzSource.clip = clip;
        blitzSource.loop = false;
        blitzSource.playOnAwake = false;
        blitzSource.spatialBlend = 1f;
        blitzSource.dopplerLevel = 0f;
        blitzSource.minDistance = 2f;
        blitzSource.maxDistance = 14f;
        blitzSource.rolloffMode = AudioRolloffMode.Linear;
    }

    void NoteLanding()
    {
        if (thrusting)
            return;

        bool planted = FeetPlanted();
        if (!planted)
        {
            wasOffGround = true;
            return;
        }

        if (!wasOffGround)
            return;

        wasOffGround = false;
        if (landSource != null && landSource.clip != null)
            landSource.PlayOneShot(landSource.clip, 0.85f);
    }

    void UpdateWalkAudio()
    {
        if (walkLoopSource == null)
            return;

        bool stepping = !thrusting && !grinding && !IsAirborne && FeetPlanted() && PlanarVelocity.sqrMagnitude > 0.04f;
        if (!stepping)
        {
            if (walkLoopSource.isPlaying)
                walkLoopSource.Stop();
            return;
        }

        walkLoopSource.pitch = IsSprinting ? 1.55f : 1f;
        walkLoopSource.volume = WalkVolume;
        if (!walkLoopSource.isPlaying)
            walkLoopSource.Play();
    }

    void CreateJumpThrust()
    {
        var clip = Resources.Load<AudioClip>("Audio/JumpThrust");
        if (clip == null)
            return;

        jumpThrustSource = gameObject.AddComponent<AudioSource>();
        jumpThrustSource.clip = clip;
        jumpThrustSource.loop = true;
        jumpThrustSource.playOnAwake = false;
        jumpThrustSource.spatialBlend = 1f;
        jumpThrustSource.dopplerLevel = 0f;
        jumpThrustSource.minDistance = 2f;
        jumpThrustSource.maxDistance = 14f;
        jumpThrustSource.rolloffMode = AudioRolloffMode.Linear;
    }

    void UpdateJumpThrustAudio(float dt)
    {
        if (jumpThrustSource == null)
            return;

        // The same thrust sound plays while a jump boosts and while a blitz puffs its smoke.
        bool blitzPuff = Time.time < blitzSmokeUntil;
        if (jumpBoosting || blitzPuff)
        {
            jumpThrustFade = 0f;
            jumpThrustSource.volume = 1f;
            if (!jumpThrustSource.isPlaying)
                jumpThrustSource.Play();
            blitzThrustSounding = blitzPuff && !jumpBoosting;
            return;
        }

        // A blitz's thrust lasts exactly as long as its smoke.
        if (blitzThrustSounding)
        {
            blitzThrustSounding = false;
            jumpThrustSource.Stop();
            return;
        }

        if (jumpThrustFade <= 0f)
            return;

        jumpThrustFade -= dt;
        jumpThrustSource.volume = Mathf.Clamp01(jumpThrustFade / JumpThrustFadeTime);
        if (jumpThrustFade > 0f)
            return;

        jumpThrustSource.Stop();
        jumpThrustSource.volume = 1f;
    }

    void UpdateGrindAudio()
    {
        if (grindLoopSource != null)
        {
            bool onRail = grinding && grindRail != null;
            if (onRail)
            {
                if (!grindLoopSource.isPlaying)
                    grindLoopSource.Play();
            }
            else if (grindLoopSource.isPlaying)
            {
                grindLoopSource.Stop();
            }
        }

        UpdateWalkAudio();
    }

    void OnEnable()
    {
        if (!active.Contains(this))
            active.Add(this);

        moveAction = new InputAction("Hd2Move", InputActionType.Value, expectedControlType: "Vector2");
        moveAction.AddBinding("<XRController>{LeftHand}/thumbstick");
        moveAction.AddCompositeBinding("2DVector")
            .With("Up", "<Keyboard>/w")
            .With("Down", "<Keyboard>/s")
            .With("Left", "<Keyboard>/a")
            .With("Right", "<Keyboard>/d");
        moveAction.AddCompositeBinding("2DVector")
            .With("Up", "<Keyboard>/upArrow")
            .With("Down", "<Keyboard>/downArrow")
            .With("Left", "<Keyboard>/leftArrow")
            .With("Right", "<Keyboard>/rightArrow");
        moveAction.Enable();

        turnAction = new InputAction("Hd2Turn", InputActionType.Value, expectedControlType: "Vector2");
        turnAction.AddBinding("<XRController>{RightHand}/thumbstick");
        turnAction.Enable();

        sprintAction = new InputAction("Hd2Sprint", InputActionType.Button);
        sprintAction.AddBinding("<Keyboard>/leftShift");
        sprintAction.Enable();

        leftThrustAction = new InputAction("Hd2ThrustLeft", InputActionType.Button);
        leftThrustAction.Enable();

        rightThrustAction = new InputAction("Hd2ThrustRight", InputActionType.Button);
        rightThrustAction.Enable();

        viewThrustAction = new InputAction("Hd2ThrustView", InputActionType.Button);
        viewThrustAction.AddBinding("<Keyboard>/space");
        viewThrustAction.AddBinding("<Mouse>/leftButton");
        viewThrustAction.Enable();

        jumpAction = new InputAction("Hd2Jump", InputActionType.Button);
        jumpAction.AddBinding("<Keyboard>/c");
        jumpAction.Enable();

        Vector3 euler = transform.eulerAngles;
        editorYaw = euler.y;
        editorPitch = -18f;

        RenderPipelineManager.beginCameraRendering += CullPreviewToOwner;
        RenderPipelineManager.endCameraRendering += RestorePreviewAfterCamera;
    }

    void OnDisable()
    {
        active.Remove(this);
        if (editorTiltApplied)
        {
            transform.rotation = Quaternion.Euler(0f, editorYaw, 0f);
            editorTiltApplied = false;
        }

        editorCursorReady = false;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        HidePreview();
        if (grindLoopSource != null && grindLoopSource.isPlaying)
            grindLoopSource.Stop();
        if (walkLoopSource != null && walkLoopSource.isPlaying)
            walkLoopSource.Stop();
        if (jumpThrustSource != null)
        {
            jumpThrustSource.Stop();
            jumpThrustSource.volume = 1f;
        }
        jumpThrustFade = 0f;
        Dispose(ref moveAction);
        Dispose(ref turnAction);
        Dispose(ref sprintAction);
        Dispose(ref leftThrustAction);
        Dispose(ref rightThrustAction);
        Dispose(ref viewThrustAction);
        Dispose(ref jumpAction);
        EndJumpBoost();
        RenderPipelineManager.beginCameraRendering -= CullPreviewToOwner;
        RenderPipelineManager.endCameraRendering -= RestorePreviewAfterCamera;
        SetPreviewForcedOff(false);
    }

    void OnDestroy()
    {
        if (previewMaterial != null)
            Destroy(previewMaterial);
        if (wireMaterial != null)
            Destroy(wireMaterial);
        if (thrustGhost != null)
            Destroy(thrustGhost);
        ClearHeldGhost();
    }

    static void Dispose(ref InputAction action)
    {
        if (action == null)
            return;
        action.Disable();
        action.Dispose();
        action = null;
    }

    void LateUpdate()
    {
        FaceSpawnOnceTracked();
        float dt = Time.deltaTime;
        PlanarVelocity = Vector3.zero;
        if (dt <= 0f)
            return;

        UpdateCrouch(dt);

        if (MovementLocked)
        {
            aimSource = AimSource.None;
            aimValid = false;
            HidePreview();
            if (EditorFallback)
                EditorLook();
            PlaceCrouchRig();
            if (Spectating)
                Spectate(dt);
            return;
        }

        UpdateJumpThrustAudio(dt);
        UpdateBlitzSmoke();
        Vector3 frameStart = transform.position;

        float snap = ReadSnapDegrees();
        if (EditorFallback)
            editorYaw += snap;

        EditorLook();

        if (!EditorFallback && Mathf.Abs(snap) > 0.01f)
            YawAroundHead(snap);
        PlaceCrouchRig();
        AlignRoom();

        // Elimination: everyone stays put until GO, when shots are allowed. Turning still works.
        if (Hd2Elimination.HoldingForGo && !thrusting)
        {
            aimSource = AimSource.None;
            aimValid = false;
            HidePreview();
            ApplyGravity(dt, 0f);
            return;
        }

        if (thrusting)
        {
            HidePreview();
            AdvanceThrust(dt);
            UpdateGrindAudio();
            DrownIfTouchingWater();
            return;
        }

        AimSource sample = UpdateAimSource(out bool released);
        if (released && aimSource == AimSource.None && aimValid)
        {
            HidePreview();
            if (!TrackedAimInsideWall(sample) && BeginThrust())
            {
                AdvanceThrust(dt);
                UpdateGrindAudio();
                DrownIfTouchingWater();
                return;
            }
        }

        bool planted = FeetPlanted();
        if (planted && !jumpBoosting)
            jumpSpent = false;

        if (CrouchPressed() && (!crouched || RoomToStand()))
            crouched = !crouched;

        if (!crouched && !jumpSpent && !jumpBoosting && JumpPressed())
            BeginJump();

        if (grinding && grindRail != null && !jumpBoosting)
        {
            if (SprintPressed() && Time.time >= grindBoostUntil)
                grindBoostUntil = Time.time + GrindBoostSeconds;
            if (TickGrind(dt))
            {
                UpdateGrindAudio();
                DrownIfTouchingWater();
                ShowHeldAim(sample);
                return;
            }
        }

        if (thrusting)
        {
            UpdateGrindAudio();
            return;
        }

        PlanarVelocity = PlanarStick() * CurrentSpeed();
        MoveHorizontal(PlanarVelocity * dt);
        float burn = jumpBoosting ? BurnJump(dt) : 0f;
        ApplyGravity(dt, burn);
        PopOutOfWalls();
        GuardWallCrossing(frameStart);
        KeepOutOfSolids(frameStart);
        EscapeSolids();
        RiseFromSolid();
        NoteLanding();
        UpdateGrindAudio();
        DrownIfTouchingWater();
        ShowHeldAim(sample);
    }

    /// <summary>
    /// Dead in Elimination: a free camera. Left stick moves along the view's flat
    /// forward and sideways, right stick forward/back rises and sinks, right stick
    /// left/right turns as usual. It passes through everything and nobody sees it.
    /// </summary>
    public bool Spectating { get; set; }
    const float SpectateSpeed = 4f;

    void Spectate(float dt)
    {
        float snap = ReadSnapDegrees();
        if (EditorFallback)
            editorYaw += snap;
        else if (Mathf.Abs(snap) > 0.01f)
            YawAroundHead(snap);

        Vector2 stick = ApplyDeadzone(ReadMove(), stickDeadzone);
        float rise = 0f;
        if (turnAction != null)
        {
            float y = turnAction.ReadValue<Vector2>().y;
            if (Mathf.Abs(y) > 0.3f)
                rise = Mathf.Sign(y) * Mathf.InverseLerp(0.3f, 1f, Mathf.Abs(y));
        }

        if (EditorFallback && Keyboard.current != null)
        {
            if (Keyboard.current.spaceKey.isPressed)
                rise = 1f;
            else if (Keyboard.current.leftCtrlKey.isPressed)
                rise = -1f;
        }

        Vector3 move = HeadRight() * stick.x + HeadForward() * stick.y + Vector3.up * rise;
        transform.position += move * (SpectateSpeed * dt);
    }

    void ShowHeldAim(AimSource sample)
    {
        if (sample == AimSource.None || thrusting)
        {
            if (!thrusting)
                HidePreview();
            return;
        }

        AimSource held = aimSource;
        aimSource = sample;
        UpdateAimArc();
        aimSource = held;
    }

    static bool HeadsetPresent()
    {
        displays.Clear();
        SubsystemManager.GetSubsystems(displays);
        for (int i = 0; i < displays.Count; i++)
        {
            if (displays[i].running)
                return true;
        }

        return false;
    }

    bool EditorFallback => Application.isEditor && !HeadsetPresent();

    void EditorLook()
    {
        if (!EditorFallback)
        {
            if (editorTiltApplied)
            {
                transform.rotation = Quaternion.Euler(0f, editorYaw, 0f);
                editorTiltApplied = false;
            }

            return;
        }

        if (!editorCursorReady)
        {
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
            editorCursorReady = true;
        }

        if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }
        else if (Cursor.lockState != CursorLockMode.Locked && Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame)
        {
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }

        if (Mouse.current != null && Cursor.lockState == CursorLockMode.Locked)
        {
            Vector2 delta = Mouse.current.delta.ReadValue();
            editorYaw += delta.x * 0.12f;
            editorPitch = Mathf.Clamp(editorPitch - delta.y * 0.08f, -75f, 75f);
        }

        transform.rotation = Quaternion.Euler(editorPitch, editorYaw, 0f);
        editorTiltApplied = true;
    }

    // While the player menu is open the pointers are off, and a pointer button still held
    // when it closes (the press that picked a menu item) does nothing until let go.
    bool pointersSuppressed;

    bool PointersBlocked()
    {
        var map = Controls();
        if (map != null && map.MenuOpen)
        {
            pointersSuppressed = true;
            return true;
        }

        if (!pointersSuppressed)
            return false;

        bool anyHeld = PointerHeld(true) || PointerHeld(false)
            || (viewThrustAction != null && viewThrustAction.IsPressed());
        if (!anyHeld)
            pointersSuppressed = false;
        return pointersSuppressed;
    }

    AimSource UpdateAimSource(out bool released)
    {
        if (PointersBlocked())
        {
            aimSource = AimSource.None;
            released = false;
            return AimSource.None;
        }

        AimSource releasedSource = AimSource.None;
        if (PointerReleased(true))
            releasedSource = AimSource.Right;
        else if (PointerReleased(false))
            releasedSource = AimSource.Left;
        else if (viewThrustAction != null && viewThrustAction.WasReleasedThisFrame())
            releasedSource = AimSource.View;

        if (PointerPressed(true))
            aimSource = AimSource.Right;
        else if (PointerPressed(false))
            aimSource = AimSource.Left;
        else if (viewThrustAction != null && viewThrustAction.WasPressedThisFrame())
            aimSource = AimSource.View;

        if (!SourceHeld(aimSource))
        {
            if (PointerHeld(true))
                aimSource = AimSource.Right;
            else if (PointerHeld(false))
                aimSource = AimSource.Left;
            else if (viewThrustAction != null && viewThrustAction.IsPressed())
                aimSource = AimSource.View;
            else
                aimSource = AimSource.None;
        }

        released = releasedSource != AimSource.None && aimSource == AimSource.None;
        if (aimSource != AimSource.None)
            return aimSource;
        return released ? releasedSource : AimSource.None;
    }

    Hd2ControlMap Controls()
    {
        return GetComponent<Hd2ControlMap>();
    }

    bool SprintHeld()
    {
        if (sprintAction != null && sprintAction.IsPressed())
            return true;
        var map = Controls();
        return map != null && map.Held(Hd2ControlMap.Action.Sprint);
    }

    bool SprintPressed()
    {
        if (sprintAction != null && sprintAction.WasPressedThisFrame())
            return true;
        var map = Controls();
        return map != null && map.Pressed(Hd2ControlMap.Action.Sprint);
    }

    bool CrouchPressed()
    {
        if (Controls() != null && Controls().Pressed(Hd2ControlMap.Action.Crouch))
            return true;
        return EditorFallback && Keyboard.current != null && Keyboard.current.leftCtrlKey.wasPressedThisFrame;
    }

    bool JumpPressed()
    {
        if (jumpAction != null && jumpAction.WasPressedThisFrame())
            return true;
        var map = Controls();
        return map != null && map.Pressed(Hd2ControlMap.Action.Jump);
    }

    bool JumpHeld()
    {
        if (crouched)
            return false;
        if (jumpAction != null && jumpAction.IsPressed())
            return true;
        var map = Controls();
        return map != null && map.Held(Hd2ControlMap.Action.Jump);
    }

    bool PointerPressed(bool right)
    {
        var map = Controls();
        if (map == null)
            return false;
        return map.Pressed(right ? Hd2ControlMap.Action.RightPointer : Hd2ControlMap.Action.LeftPointer);
    }

    bool PointerReleased(bool right)
    {
        var map = Controls();
        if (map == null)
            return false;
        return map.Released(right ? Hd2ControlMap.Action.RightPointer : Hd2ControlMap.Action.LeftPointer);
    }

    bool PointerHeld(bool right)
    {
        var map = Controls();
        if (map == null)
            return false;
        return map.Held(right ? Hd2ControlMap.Action.RightPointer : Hd2ControlMap.Action.LeftPointer);
    }

    bool SourceHeld(AimSource source)
    {
        switch (source)
        {
            case AimSource.Right:
                return PointerHeld(true);
            case AimSource.Left:
                return PointerHeld(false);
            case AimSource.View:
                return viewThrustAction != null && viewThrustAction.IsPressed();
            default:
                return false;
        }
    }

    void UpdateAimArc()
    {
        aimValid = false;
        aimKind = AimKind.None;
        aimShowOutline = false;
        aimRail = null;
        arcPointCount = 0;
        if (!TryGetAim(out Vector3 origin, out Vector3 direction, out Vector3 bend))
        {
            HidePreview();
            return;
        }

        if (TrackedAimInsideWall(aimSource))
        {
            HidePreview();
            return;
        }

        SimulateArc(origin, direction, bend);
        float reach = Mathf.Max(0.5f, thrustMaxDistance);
        PreferRailAlongArc(transform.position, reach * reach);
        TrimArcToRange(transform.position, reach);
        PoseArcOnHand();

        var meter = GetComponent<Hd2ThrustMeter>();
        bool noThrust = meter != null && meter.Charges < 1;
        Color color = illegalArcColor;
        if (aimKind == AimKind.Rail && aimRail != null)
            color = railArcColor;
        else if (aimKind == AimKind.Legal)
            color = legalArcColor;
        if (aimShowOutline && !noThrust)
            ShowAvatarWire(aimLanding);
        else
            HideAvatarWire();

        ApplyPreviewColor(color);
        if (aimShowOutline)
        {
            if (meter != null)
                meter.ShowUnderTarget(aimLanding, head);
        }
        else if (meter != null)
            meter.Hide();
    }

    bool TryGetAim(out Vector3 origin, out Vector3 direction, out Vector3 bend)
    {
        origin = transform.position + Vector3.up;
        direction = Vector3.forward;
        bend = Vector3.down;
        Transform aim = null;
        if (aimSource == AimSource.Right)
            aim = rightHand;
        else if (aimSource == AimSource.Left)
            aim = leftHand;
        else
            aim = head;

        if (aim != null)
        {
            origin = aim.position;
            direction = aim.forward;
        }
        else if (head != null)
        {
            origin = head.position;
            direction = head.forward;
        }

        if (direction.sqrMagnitude < 0.0001f)
            direction = Vector3.forward;
        direction.Normalize();

        bool handAim = aim != null && (aimSource == AimSource.Left || aimSource == AimSource.Right);
        if (handAim)
        {
            bend = -aim.up;
            if (bend.sqrMagnitude < 0.0001f)
                bend = Vector3.down;
            bend.Normalize();

            if (Mathf.Abs(arcLaunchAngle) > 0.01f)
            {
                // -64.5 on this axis lifts the arc slightly above where the gun is aiming.
                direction = Quaternion.AngleAxis(-arcLaunchAngle, aim.right) * direction;
                if (direction.sqrMagnitude < 0.0001f)
                    direction = aim.forward;
                direction.Normalize();
            }
        }

        origin += direction * 0.08f;
        return true;
    }

    static readonly Collider[] handOverlap = new Collider[16];
    static readonly RaycastHit[] handHits = new RaycastHit[16];

    bool TrackedAimInsideWall(AimSource source)
    {
        Transform aim = source == AimSource.Right ? rightHand
            : source == AimSource.Left ? leftHand
            : head;
        Vector3 point = aim != null ? aim.position : transform.position + Vector3.up;
        return PointPastWall(point);
    }

    bool PointPastWall(Vector3 point)
    {
        if (InsideSolidVolume(point))
            return true;

        // A shell the hand has crossed is between the hand and the chest. The near
        // side of that shell faces away from the hand, so the pointer stays off.
        Vector3 chest = transform.position + Vector3.up * 0.9f;
        Vector3 delta = chest - point;
        float dist = delta.magnitude;
        if (dist < 0.12f)
            return false;

        Vector3 dir = delta / dist;
        bool previous = Physics.queriesHitBackfaces;
        Physics.queriesHitBackfaces = true;
        int count = Physics.RaycastNonAlloc(point, dir, handHits, dist, ~0, QueryTriggerInteraction.Ignore);
        Physics.queriesHitBackfaces = previous;

        float best = dist;
        bool backface = false;
        bool found = false;
        for (int i = 0; i < count; i++)
        {
            if (!CountsAsWall(handHits[i].collider) || handHits[i].distance >= best)
                continue;
            best = handHits[i].distance;
            backface = Vector3.Dot(handHits[i].normal, dir) > 0.05f;
            found = true;
        }

        return (found && backface) || ReachBlocked(point, chest);
    }

    // Something with an outside and an inside (a hull, a thick wall) shows a front face to a
    // hand that went right through it. So: can an arm get there at all? Straight from the
    // chest or the eyes, or up, down or out to the side first and then across. Any clear way
    // will do, so guns still reach over and around cover.
    bool ReachBlocked(Vector3 point, Vector3 chest)
    {
        if (!WallBetween(chest, point))
            return false;
        Vector3 eyes = head != null ? head.position : transform.position + Vector3.up * bodyHeight;
        if (!WallBetween(eyes, point))
            return false;
        Vector3 level = new Vector3(eyes.x, point.y, eyes.z);
        if (!WallBetween(eyes, level) && !WallBetween(level, point))
            return false;
        Vector3 over = new Vector3(point.x, eyes.y, point.z);
        if (!WallBetween(eyes, over) && !WallBetween(over, point))
            return false;
        Vector3 right = HeadRight();
        Vector3 aside = chest + right * Vector3.Dot(point - chest, right);
        aside.y = point.y;
        return WallBetween(chest, aside) || WallBetween(aside, point);
    }

    bool WallBetween(Vector3 from, Vector3 to)
    {
        Vector3 delta = to - from;
        float distance = delta.magnitude;
        if (distance < 0.001f)
            return false;
        bool previous = Physics.queriesHitBackfaces;
        Physics.queriesHitBackfaces = true;
        int count = Physics.RaycastNonAlloc(from, delta / distance, handHits, distance, ~0, QueryTriggerInteraction.Ignore);
        Physics.queriesHitBackfaces = previous;
        for (int i = 0; i < count; i++)
        {
            Collider collider = handHits[i].collider;
            // Invisible walls stop bodies, not shots.
            if (CountsAsWall(collider) && !Hd2NoJump.Passes(collider) && !IsButton(collider)
                && collider.GetComponentInParent<Hd2GrindRail>() == null)
                return true;
        }

        return false;
    }

    bool InsideSolidVolume(Vector3 point)
    {
        int count = Physics.OverlapSphereNonAlloc(point, 0.02f, handOverlap, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            Collider collider = handOverlap[i];
            if (!CountsAsWall(collider))
                continue;
            if (collider is MeshCollider mesh && !mesh.convex)
                continue;
            if ((collider.ClosestPoint(point) - point).sqrMagnitude < 0.000001f)
                return true;
        }

        return false;
    }

    bool CountsAsWall(Collider collider)
    {
        if (collider == null || IsSelf(collider) || Hd2DropShield.PassesBody(collider))
            return false;
        if (collider.GetComponentInParent<Hd2Health>() != null)
            return false;
        if (collider.GetComponentInParent<Hd2Water>() != null)
            return false;
        Hd2NoJump invisible = collider.GetComponentInParent<Hd2NoJump>();
        if (invisible != null && invisible.handsPass)
            return false;
        Hd2SpawnField field = collider.GetComponentInParent<Hd2SpawnField>();
        return field == null || !field.Allows(this);
    }

    void PoseArcOnHand()
    {
        if (arcLine == null)
            return;

        Transform aim = AimTransform();
        bool showLine = arcPointCount >= 2 && aim != null;
        arcLine.enabled = showLine;
        if (!showLine)
            return;

        if (arcLine.transform.parent != aim)
            arcLine.transform.SetParent(aim, false);
        arcLine.useWorldSpace = false;
        arcLine.positionCount = arcPointCount;
        for (int i = 0; i < arcPointCount; i++)
            arcLine.SetPosition(i, aim.InverseTransformPoint(arcPoints[i]));
    }

    Transform AimTransform()
    {
        if (aimSource == AimSource.Right && rightHand != null)
            return rightHand;
        if (aimSource == AimSource.Left && leftHand != null)
            return leftHand;
        if (head != null)
            return head;
        return transform;
    }

    void SimulateArc(Vector3 origin, Vector3 direction, Vector3 bend)
    {
        float step = 0.025f;
        float speed = Mathf.Max(0.5f, arcSpeed);
        float gravityScale = Mathf.Max(0f, arcGravity);
        float maxDistance = Mathf.Max(0.5f, thrustMaxDistance);
        float maxSqr = maxDistance * maxDistance;
        Vector3 player = transform.position;

        Vector3 pos = origin;
        Vector3 velocity = direction * speed;
        arcPoints[arcPointCount++] = pos;

        for (int i = 0; i < ArcPointCapacity - 2; i++)
        {
            Vector3 next = pos + velocity * step;
            velocity += bend * gravityScale * step;

            if (TryArcHit(pos, next, out RaycastHit hit))
            {
                Hd2SpawnField field = hit.collider != null
                    ? hit.collider.GetComponentInParent<Hd2SpawnField>()
                    : null;
                if (field != null && field.Allows(this))
                {
                    Vector3 travel = next - pos;
                    if (travel.sqrMagnitude < 0.0000001f)
                        travel = velocity;
                    if (travel.sqrMagnitude < 0.0000001f)
                        travel = field.Outward;
                    travel.Normalize();
                    pos = hit.point + travel * 1.25f;
                    if (arcPointCount < ArcPointCapacity)
                        arcPoints[arcPointCount++] = pos;
                    continue;
                }

                if ((hit.point - player).sqrMagnitude > maxSqr)
                {
                    KeepSurfaceWithinRange(pos, hit, player, maxSqr);
                    return;
                }

                if (arcPointCount < ArcPointCapacity)
                    arcPoints[arcPointCount++] = hit.point;

                Hd2GrindRail rail = RailFromHit(hit);
                if (rail != null || hit.normal.y > 0.55f)
                {
                    AcceptSurfaceHit(hit, player, maxSqr);
                    return;
                }

                DropToSurfaceBelow(hit.point + hit.normal * 0.04f, player, maxSqr);
                return;
            }

            if ((next - player).sqrMagnitude > maxSqr)
            {
                if (arcPointCount < ArcPointCapacity)
                    arcPoints[arcPointCount++] = ClipToRange(pos, next, player, maxSqr);
                DropToSurfaceBelow(arcPoints[arcPointCount - 1], player, maxSqr);
                return;
            }

            pos = next;
            if (arcPointCount < ArcPointCapacity)
                arcPoints[arcPointCount++] = pos;
        }

        if (arcPointCount > 0)
            DropToSurfaceBelow(arcPoints[arcPointCount - 1], player, maxSqr);
    }

    void KeepSurfaceWithinRange(Vector3 from, RaycastHit hit, Vector3 player, float maxSqr)
    {
        if (hit.normal.y <= 0.55f)
        {
            // Pointing at a wall drops the landing a step back from its face, not right against it.
            Vector3 away = hit.normal;
            away.y = 0f;
            Vector3 backed = hit.point;
            if (away.sqrMagnitude > 0.0001f)
                backed += away.normalized * WallLandingBackoff;
            Vector3 clipped = ClipToRange(from, backed, player, maxSqr);
            if (arcPointCount < ArcPointCapacity)
                arcPoints[arcPointCount++] = clipped;
            DropToSurfaceBelow(clipped, player, maxSqr);
            return;
        }

        // The lowest floor is past the jump limit. Walk back along the arc and
        // stay on that same floor, instead of dropping onto a deck or into the air.
        Vector3 landing = hit.point;
        bool found = false;
        for (int i = 0; i <= 16; i++)
        {
            Vector3 sample = Vector3.Lerp(hit.point, from, i / 16f);
            if ((sample - player).sqrMagnitude > maxSqr)
                continue;

            Vector3 origin = new Vector3(sample.x, hit.point.y + 0.4f, sample.z);
            if (!RaycastBody(origin, Vector3.down, 1.2f, out RaycastHit down))
                continue;
            if (down.collider != hit.collider || down.normal.y <= 0.55f)
                continue;

            landing = down.point;
            found = true;
            break;
        }

        if (!found)
        {
            landing = ClampToRange(player, hit.point, Mathf.Sqrt(maxSqr));
            landing.y = hit.point.y;
        }

        if (arcPointCount < ArcPointCapacity)
            arcPoints[arcPointCount++] = landing;

        var grounded = hit;
        grounded.point = landing;
        AcceptSurfaceHit(grounded, player, maxSqr);
    }

    void AcceptSurfaceHit(RaycastHit hit, Vector3 player, float maxSqr)
    {
        Vector3 landing = LandingFromHit(hit, out Hd2GrindRail rail, out float railSign);
        bool blocked = IsNoLanding(hit.collider);
        if (!blocked && rail == null && !BodyFitsAt(ref landing))
            blocked = true;
        bool onFloor = rail == null && hit.normal.y > 0.55f;
        if (!onFloor && (landing - player).sqrMagnitude > maxSqr)
            landing = ClampToRange(player, landing, Mathf.Sqrt(maxSqr));

        aimLanding = landing;
        aimShowOutline = true;
        if (rail != null && !blocked)
        {
            aimKind = AimKind.Rail;
            aimValid = true;
            aimRail = rail;
            aimGrindSign = railSign;
        }
        else if (!blocked)
        {
            aimKind = AimKind.Legal;
            aimValid = true;
            aimRail = null;
        }
        else
        {
            aimKind = AimKind.Illegal;
            aimValid = false;
            aimRail = null;
        }
    }

    bool TryArcHit(Vector3 from, Vector3 to, out RaycastHit hit)
    {
        if (!CastArcSegment(from, to, out hit))
            return false;
        if (!PassThroughCurrentRail(hit))
            return true;

        Collider railCollider = grindRail != null ? grindRail.GetComponent<Collider>() : null;
        if (railCollider == null || !railCollider.enabled)
            return false;

        // The beam under the player was the first hit, and stepping along it
        // skipped the floor. Cast the same step again with that beam hidden.
        railCollider.enabled = false;
        bool found = CastArcSegment(from, to, out hit);
        railCollider.enabled = true;
        return found;
    }

    bool CastArcSegment(Vector3 from, Vector3 to, out RaycastHit hit)
    {
        hit = default;
        Vector3 delta = to - from;
        float distance = delta.magnitude;
        if (distance < 0.0001f)
            return false;

        // A ray along a nearly flat arc misses the big floor or returns a point
        // far off the step. A small sphere stays on the step and still hits.
        const float radius = 0.05f;
        Vector3 direction = delta / distance;
        float traveled = 0f;
        while (traveled < distance - 0.001f)
        {
            Vector3 origin = from + direction * traveled;
            float remain = distance - traveled;
            if (!Physics.SphereCast(origin, radius, direction, out hit, remain, ~0, QueryTriggerInteraction.Ignore))
                return false;
            if (hit.distance <= 0.0001f || IsSelf(hit.collider))
            {
                traveled += Mathf.Max(0.05f, hit.distance + 0.02f);
                continue;
            }

            if (Hd2DropShield.PassesBody(hit.collider))
            {
                float exit = Hd2DropShield.ExitDistance(origin, direction, remain);
                traveled += Mathf.Max(hit.distance + 0.08f, exit);
                continue;
            }

            if (hit.collider != null && hit.collider.GetComponentInParent<Hd2SpawnField>() != null)
                return true;

            Vector3 center = origin + direction * hit.distance;
            float slack = radius + 0.08f;
            if ((hit.point - center).sqrMagnitude <= slack * slack)
                return true;

            traveled += Mathf.Max(0.02f, hit.distance + 0.05f);
        }

        return false;
    }

    bool PassThroughCurrentRail(RaycastHit hit)
    {
        if (!grinding || grindRail == null || hit.collider == null)
            return false;
        if (hit.collider.GetComponentInParent<Hd2GrindRail>() != grindRail)
            return false;

        // A low aim skims the beam and was coming back red. Only a hit on the
        // top of the rail, clearly ahead and still in range, is another grind.
        bool onTop = hit.normal.y > 0.55f;
        float ahead = (hit.point - transform.position).sqrMagnitude;
        float maxSqr = Mathf.Max(0.5f, thrustMaxDistance);
        maxSqr *= maxSqr;
        return !(onTop && ahead > 1.5f * 1.5f && ahead <= maxSqr);
    }

    bool TryFindSurfaceAtOrBelow(Vector3 from, out RaycastHit hit)
    {
        if (TryRayDown(from + Vector3.up * 0.05f, from.y + 0.08f, out hit))
            return true;

        // A shallow arc from the rail can end inside the floor. Start the
        // search again from above that surface.
        if (from.y < 0.5f)
        {
            Vector3 raised = from;
            raised.y = 0.5f;
            if (TryRayDown(raised, raised.y + 0.08f, out hit))
                return true;
        }

        // The arc step can end inside the floor after a shallow miss. Search back
        // up the arc until a downward ray starts above the surface.
        for (int i = arcPointCount - 1; i >= 0; i--)
        {
            Vector3 sample = arcPoints[i];
            if (sample.y <= from.y + 0.01f)
                continue;
            if (TryRayDown(sample + Vector3.up * 0.05f, sample.y + 0.08f, out hit))
                return true;
        }

        return false;
    }

    bool TryRayDown(Vector3 origin, float maxPointY, out RaycastHit hit)
    {
        Collider railCollider = null;
        bool hidden = false;
        if (grinding && grindRail != null)
        {
            railCollider = grindRail.GetComponent<Collider>();
            if (railCollider != null && railCollider.enabled)
            {
                railCollider.enabled = false;
                hidden = true;
            }
        }

        bool found = RayDown(origin, maxPointY, out hit);
        if (hidden)
            railCollider.enabled = true;
        return found;
    }

    bool RayDown(Vector3 origin, float maxPointY, out RaycastHit hit)
    {
        hit = default;
        float remaining = 40f;
        for (int attempt = 0; attempt < 8 && remaining > 0.01f; attempt++)
        {
            int count = Physics.RaycastNonAlloc(origin, Vector3.down, bodyHits, remaining, ~0, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue;
            int bestIndex = -1;
            for (int i = 0; i < count; i++)
            {
                if (bodyHits[i].collider != null && bodyHits[i].collider.GetComponentInParent<Hd2SpawnField>() != null)
                    continue;
                if (Hd2DropShield.PassesBody(bodyHits[i].collider))
                    continue;
                if (IsSelf(bodyHits[i].collider))
                    continue;
                if (bodyHits[i].distance >= best)
                    continue;
                best = bodyHits[i].distance;
                bestIndex = i;
            }

            if (bestIndex < 0)
                return false;

            RaycastHit nearest = bodyHits[bestIndex];
            if (nearest.point.y <= maxPointY)
            {
                hit = nearest;
                return true;
            }

            float advance = nearest.distance + 0.05f;
            origin += Vector3.down * advance;
            remaining -= advance;
        }

        return false;
    }

    void DropToSurfaceBelow(Vector3 from, Vector3 player, float maxSqr)
    {
        // Cast from the arc end itself. Starting meters above it makes the closest
        // hit the block the player is standing on, and that hit gets thrown away,
        // so any drop shorter than that offset never finds the floor.
        if (!TryFindSurfaceAtOrBelow(from, out RaycastHit hit))
        {
            aimKind = AimKind.Illegal;
            aimValid = false;
            aimShowOutline = false;
            aimRail = null;
            return;
        }

        if (TryUpperFloor(from, player, hit.point.y, maxSqr, out RaycastHit upper))
        {
            AcceptSurfaceHit(upper, player, maxSqr);
            return;
        }

        while (arcPointCount > 1 && arcPoints[arcPointCount - 1].y < hit.point.y - 0.02f)
            arcPointCount--;
        if (arcPointCount > 0 && arcPointCount < ArcPointCapacity
            && arcPoints[arcPointCount - 1].y - hit.point.y > 0.015f)
            arcPoints[arcPointCount++] = hit.point;

        Hd2SpawnField field = hit.collider != null ? hit.collider.GetComponentInParent<Hd2SpawnField>() : null;
        if (field != null && field.Allows(this))
        {
            Vector3 passLanding = field.PassThroughPoint(hit.point, Vector3.down, bodyRadius, out Collider ground);
            if (arcPointCount < ArcPointCapacity)
                arcPoints[arcPointCount++] = passLanding;
            aimLanding = passLanding;
            aimShowOutline = true;
            aimRail = null;
            if ((passLanding - player).sqrMagnitude > maxSqr)
            {
                passLanding = ClampToRange(player, passLanding, Mathf.Sqrt(maxSqr));
                aimLanding = passLanding;
            }

            if (!IsNoLanding(ground))
            {
                aimKind = AimKind.Legal;
                aimValid = true;
            }
            else
            {
                aimKind = AimKind.Illegal;
                aimValid = false;
            }

            return;
        }

        AcceptSurfaceHit(hit, player, maxSqr);
    }

    // Pointing at a wall just under a floor's edge lands on that floor: a line goes up from the
    // wall, then away from the player, then down onto the floor. The lines up and away stop at
    // anything solid, or they reach through a ceiling to the floor above it.
    bool TryUpperFloor(Vector3 dropStart, Vector3 player, float primaryY, float maxSqr, out RaycastHit landing)
    {
        landing = default;
        if (RaycastBody(dropStart, Vector3.up, 0.4f, out _))
            return false;
        Vector3 raised = dropStart + Vector3.up * 0.4f;
        Vector3 away = raised - player;
        away.y = 0f;
        if (away.sqrMagnitude < 0.0001f)
            return false;

        away.Normalize();
        if (RaycastBody(raised, away, 0.2f, out _))
            return false;
        Vector3 farOrigin = raised + away * 0.2f;
        if (!TryRayDown(farOrigin, farOrigin.y + 0.02f, out RaycastHit far))
            return false;
        if (far.normal.y <= 0.55f || IsNoLanding(far.collider))
            return false;
        if (far.point.y < primaryY + 2f)
            return false;
        if ((far.point - player).sqrMagnitude > maxSqr)
            return false;

        // The far sample is on top of a floor we are aiming through when a drop
        // back toward the player lands on that same floor. Keep the low target.
        Vector3 nearOrigin = raised - away * 0.2f;
        if (TryRayDown(nearOrigin, nearOrigin.y + 0.02f, out RaycastHit near)
            && near.normal.y > 0.55f
            && !IsNoLanding(near.collider)
            && Mathf.Abs(near.point.y - far.point.y) <= 0.35f)
            return false;

        landing = far;
        return true;
    }

    Vector3 LandingFromHit(RaycastHit hit, out Hd2GrindRail rail, out float railSign)
    {
        railSign = 1f;
        rail = RailFromHit(hit);
        if (rail != null)
        {
            Vector3 point = rail.PointAlong(rail.DistanceAlong(hit.point));
            railSign = rail.EntrySign(transform.position, point);
            return point;
        }

        if (hit.normal.y > 0.55f)
            return hit.point;

        return hit.point + hit.normal * (Mathf.Max(0.05f, bodyRadius) + 0.02f);
    }

    static bool IsNoLanding(Collider collider)
    {
        if (collider == null)
            return false;
        return collider.GetComponentInParent<Hd2NoLanding>() != null
            || collider.GetComponentInParent<Hd2Water>() != null;
    }

    // The spawn field stays solid so outside shots hit it. This body walks through
    // a shield only when that shield allows this team. Other walls are often a
    // single face, so the cast must hit the back of that face too.
    bool CastBody(Vector3 bottom, Vector3 top, float radius, Vector3 direction, float distance, out RaycastHit hit)
    {
        bool previous = Physics.queriesHitBackfaces;
        Physics.queriesHitBackfaces = true;
        int count = Physics.CapsuleCastNonAlloc(bottom, top, radius, direction, bodyHits, distance, ~0, QueryTriggerInteraction.Ignore);
        Physics.queriesHitBackfaces = previous;
        return NearestBodyHit(count, out hit);
    }

    bool RaycastBody(Vector3 origin, Vector3 direction, float distance, out RaycastHit hit)
    {
        bool previous = Physics.queriesHitBackfaces;
        Physics.queriesHitBackfaces = true;
        int count = Physics.RaycastNonAlloc(origin, direction, bodyHits, distance, ~0, QueryTriggerInteraction.Ignore);
        Physics.queriesHitBackfaces = previous;
        return NearestBodyHit(count, out hit);
    }

    bool IsSelf(Collider collider)
    {
        return collider != null && (collider.transform == transform || collider.transform.IsChildOf(transform));
    }

    // The button is narrower than the body. A blitz lands inside it, and the mesh
    // then blocks every step. Hands still press it. The body walks through.
    static bool IsButton(Collider collider)
    {
        return collider != null && collider.GetComponentInParent<Hd2TeamButton>() != null;
    }

    bool NearestBodyHit(int count, out RaycastHit hit)
    {
        hit = default;
        float best = float.MaxValue;
        bool found = false;
        for (int i = 0; i < count; i++)
        {
            Collider collider = bodyHits[i].collider;
            if (IsSelf(collider) || IsButton(collider) || Hd2DropShield.PassesBody(collider))
                continue;
            Hd2SpawnField field = collider != null ? collider.GetComponentInParent<Hd2SpawnField>() : null;
            if (field != null && field.Allows(this))
                continue;
            if (bodyHits[i].distance >= best)
                continue;

            best = bodyHits[i].distance;
            hit = bodyHits[i];
            found = true;
        }

        return found;
    }

    Hd2GrindRail RailFromHit(RaycastHit hit)
    {
        Hd2GrindRail rail = hit.collider != null ? hit.collider.GetComponentInParent<Hd2GrindRail>() : null;
        if (rail == null)
            rail = RailAtPoint(hit.point);
        if (rail == null || !grinding || rail != grindRail)
            return rail;

        Vector3 point = rail.PointAlong(rail.DistanceAlong(hit.point));
        if ((point - transform.position).sqrMagnitude < 2.25f)
            return null;
        return rail;
    }

    static Hd2GrindRail RailAtPoint(Vector3 point)
    {
        const float reach = 0.3f;
        int count = Physics.OverlapSphereNonAlloc(point, reach, railOverlap, ~0, QueryTriggerInteraction.Ignore);
        Hd2GrindRail best = null;
        float bestSqr = reach * reach;
        for (int i = 0; i < count; i++)
        {
            Collider collider = railOverlap[i];
            if (collider == null)
                continue;
            Hd2GrindRail rail = collider.GetComponentInParent<Hd2GrindRail>();
            if (rail == null)
                continue;

            Vector3 closest = rail.PointAlong(rail.DistanceAlong(point));
            float vertical = Mathf.Abs(point.y - closest.y);
            if (vertical > 0.6f)
                continue;

            Vector3 flat = point - closest;
            flat.y = 0f;
            float sqr = flat.sqrMagnitude;
            if (sqr >= bestSqr)
                continue;

            bestSqr = sqr;
            best = rail;
        }

        return best;
    }

    static Vector3 ClipToRange(Vector3 from, Vector3 to, Vector3 player, float maxSqr)
    {
        float lo = 0f;
        float hi = 1f;
        for (int i = 0; i < 8; i++)
        {
            float mid = (lo + hi) * 0.5f;
            Vector3 point = Vector3.Lerp(from, to, mid);
            if ((point - player).sqrMagnitude > maxSqr)
                hi = mid;
            else
                lo = mid;
        }

        return Vector3.Lerp(from, to, lo);
    }

    static Vector3 ClampToRange(Vector3 player, Vector3 point, float maxDistance)
    {
        Vector3 offset = point - player;
        float distance = offset.magnitude;
        if (distance <= maxDistance || distance < 0.0001f)
            return point;
        return player + offset * (maxDistance / distance);
    }

    const float RailGrabRadius = 0.5f;

    /// <summary>
    /// The drawn arc and drop stay thin. A 0.5 m tube around that same path grabs a rail
    /// the thin line missed, and the landing moves onto that rail.
    /// </summary>
    void PreferRailAlongArc(Vector3 player, float maxSqr)
    {
        if (aimRail != null || arcPointCount < 2)
            return;

        // Short pieces keep the tube on the drawn line. One capsule from mid-arc
        // to the ground would cut across and miss the drop.
        const float chunk = 0.8f;
        float traveled = 0f;
        for (int i = 1; i < arcPointCount; i++)
        {
            Vector3 from = arcPoints[i - 1];
            Vector3 to = arcPoints[i];
            float seg = Vector3.Distance(from, to);
            if (seg < 0.0001f)
                continue;

            float covered = 0f;
            while (covered < seg - 0.0001f)
            {
                float piece = Mathf.Min(chunk, seg - covered);
                float t0 = covered / seg;
                float t1 = (covered + piece) / seg;
                Vector3 a = Vector3.Lerp(from, to, t0);
                Vector3 b = Vector3.Lerp(from, to, t1);
                if (RailInTube(a, b, player, maxSqr, out Hd2GrindRail rail, out Vector3 onRail))
                {
                    float along = ClosestAlong(a, b, traveled + covered, onRail);
                    CutArcAt(along);
                    if (arcPointCount > 0 && (arcPoints[arcPointCount - 1] - onRail).sqrMagnitude > 0.01f)
                    {
                        if (arcPointCount < ArcPointCapacity)
                            arcPoints[arcPointCount++] = onRail;
                        else
                            arcPoints[arcPointCount - 1] = onRail;
                    }

                    aimLanding = onRail;
                    aimShowOutline = true;
                    aimKind = AimKind.Rail;
                    aimValid = true;
                    aimRail = rail;
                    aimGrindSign = rail.EntrySign(player, onRail);
                    return;
                }

                covered += piece;
            }

            traveled += seg;
        }
    }

    bool RailInTube(Vector3 from, Vector3 to, Vector3 player, float maxSqr, out Hd2GrindRail rail, out Vector3 onRail)
    {
        rail = null;
        onRail = to;
        Vector3 span = to - from;
        float length = span.magnitude;
        if (length < 0.0001f)
            return false;

        int count = Physics.OverlapCapsuleNonAlloc(from, to, RailGrabRadius, railGrab, ~0, QueryTriggerInteraction.Ignore);
        // The beam is about 0.18 m thick, so a centerline just outside the 0.5 m tube still counts.
        float limit = (RailGrabRadius + 0.2f) * (RailGrabRadius + 0.2f);
        float bestT = float.MaxValue;
        float bestSqr = limit;
        bool found = false;
        int samples = Mathf.Max(1, Mathf.CeilToInt(length / 0.25f));
        for (int i = 0; i < count; i++)
        {
            Collider collider = railGrab[i];
            if (collider == null || IsSelf(collider))
                continue;

            Hd2GrindRail candidate = collider.GetComponentInParent<Hd2GrindRail>();
            if (candidate == null)
                continue;

            float candidateT = 1f;
            float candidateSqr = limit;
            Vector3 candidatePoint = to;
            bool near = false;
            for (int s = 0; s <= samples; s++)
            {
                Vector3 sample = from + span * (s / (float)samples);
                Vector3 closest = candidate.PointAlong(candidate.DistanceAlong(sample));
                float sqr = (NearestOnSegment(from, to, closest) - closest).sqrMagnitude;
                if (sqr >= candidateSqr)
                    continue;

                candidateSqr = sqr;
                candidatePoint = closest;
                candidateT = ClosestAlong(from, to, 0f, closest) / length;
                near = true;
            }

            if (!near || candidateSqr >= limit)
                continue;
            if ((candidatePoint - player).sqrMagnitude > maxSqr)
                continue;
            // The beam under the rider is not a new landing. A point farther
            // along this rail, or on another rail, still is.
            if (grinding && candidate == grindRail && (candidatePoint - player).sqrMagnitude < 2.25f)
                continue;
            if (candidateT > bestT + 0.02f)
                continue;
            if (candidateT >= bestT - 0.02f && candidateSqr >= bestSqr)
                continue;

            bestT = candidateT;
            bestSqr = candidateSqr;
            rail = candidate;
            onRail = candidatePoint;
            found = true;
        }

        return found;
    }

    static Vector3 NearestOnSegment(Vector3 from, Vector3 to, Vector3 point)
    {
        Vector3 end = to - from;
        float length = end.magnitude;
        if (length < 0.0001f)
            return from;

        float t = Mathf.Clamp01(Vector3.Dot(point - from, end) / (length * length));
        return Vector3.Lerp(from, to, t);
    }

    static float ClosestAlong(Vector3 from, Vector3 to, float startAlong, Vector3 point)
    {
        Vector3 end = to - from;
        float length = end.magnitude;
        if (length < 0.0001f)
            return startAlong;

        float t = Mathf.Clamp01(Vector3.Dot(point - from, end) / (length * length));
        return startAlong + t * length;
    }

    void CutArcAt(float along)
    {
        float traveled = 0f;
        for (int i = 1; i < arcPointCount; i++)
        {
            float seg = Vector3.Distance(arcPoints[i - 1], arcPoints[i]);
            if (traveled + seg < along && i < arcPointCount - 1)
            {
                traveled += seg;
                continue;
            }

            float t = seg > 0.0001f ? Mathf.Clamp01((along - traveled) / seg) : 1f;
            arcPoints[i] = Vector3.Lerp(arcPoints[i - 1], arcPoints[i], t);
            arcPointCount = i + 1;
            return;
        }
    }

    void TrimArcToRange(Vector3 player, float maxDistance)
    {
        float maxSqr = maxDistance * maxDistance;
        int last = arcPointCount - 1;
        for (int i = 1; i < arcPointCount; i++)
        {
            if ((arcPoints[i] - player).sqrMagnitude <= maxSqr)
                continue;

            // The floor under a high player can sit just past the limit. Keep that
            // landing on the ground instead of pulling the marker up into the air.
            if (i == last && aimShowOutline && (arcPoints[i] - aimLanding).sqrMagnitude < 0.05f)
                return;

            arcPoints[i] = ClipToRange(arcPoints[i - 1], arcPoints[i], player, maxSqr);
            arcPointCount = i + 1;
            return;
        }
    }

    bool BeginThrust()
    {
        if (Hd2SpawnField.Blocks(this, transform.position + Vector3.up * 0.9f, aimLanding + Vector3.up * 0.9f))
            return false;

        var meter = GetComponent<Hd2ThrustMeter>();
        if (meter != null && !meter.TrySpend())
            return false;

        EndJumpBoost();
        grinding = false;
        grindRail = null;
        grindBoostUntil = -1f;
        thrusting = true;
        wasOffGround = false;
        thrustElapsed = 0f;
        thrustStart = transform.position;
        thrustEnd = aimLanding;
        thrustRail = aimRail;
        thrustGrindSign = aimGrindSign;
        verticalVelocity = 0f;
        aimValid = false;
        if (blitzSource != null && blitzSource.clip != null)
            blitzSource.PlayOneShot(blitzSource.clip);
        PlayBlitzTrail();
        blitzSmokeUntil = Time.time + BlitzSmokeSeconds;
        UpdateBlitzSmoke();
        return true;
    }

    void UpdateBlitzSmoke()
    {
        bool on = Time.time < blitzSmokeUntil;
        if (on == blitzSmokeOn)
            return;
        if (on && blitzExhaust == null)
        {
            var avatar = GetComponent<Hd2Body>();
            blitzExhaust = BuildBlitzExhaust(avatar != null && avatar.body != null ? avatar.body : transform);
        }

        DriveJumpExhaust(blitzExhaust, on);
        blitzSmokeOn = on;
    }

    void AdvanceThrust(float dt)
    {
        if (blitzRibbon != null && blitzRibbon.emitting)
            PlaceBlitzRibbon(blitzRibbon, RibbonRobot(), thrustEnd - thrustStart);
        float distance = Vector3.Distance(thrustStart, thrustEnd);
        float speed = Mathf.Max(0.01f, thrustSpeed);
        float duration = distance / speed;
        thrustElapsed += dt;
        float t = duration <= 0f ? 1f : Mathf.Clamp01(thrustElapsed / duration);
        float hop = 4f * thrustHopHeight * t * (1f - t);
        transform.position = Vector3.Lerp(thrustStart, thrustEnd, t) + Vector3.up * hop;
        if (t < 1f)
            return;

        transform.position = thrustEnd;
        thrusting = false;
        if (thrustRail != null)
        {
            float along = thrustRail.DistanceAlong(thrustEnd);
            transform.position = thrustRail.PointAlong(along);
            grindRail = thrustRail;
            grindSign = thrustGrindSign;
            grindDistance = along;
            grinding = true;
            verticalVelocity = 0f;
            if (grindStartSource != null)
                grindStartSource.Play();
        }

        if (HitsShield(null))
            PassingFront = true;

        thrustRail = null;
        StopBlitzTrail();
        thrustLanded = true;
        PopOutOfWalls();
        thrustLanded = false;
        EscapeSolids();
    }

    TrailRenderer blitzRibbon;
    bool blitzThrustSounding;

    Transform RibbonRobot()
    {
        var avatar = GetComponent<Hd2Body>();
        return avatar != null && avatar.body != null ? avatar.body : transform;
    }

    void PlayBlitzTrail()
    {
        if (blitzRibbon == null)
            blitzRibbon = CreateBlitzRibbon(transform);
        StartBlitzRibbon(blitzRibbon, RibbonRobot(), thrustEnd - thrustStart, teamColor);
    }

    void StopBlitzTrail()
    {
        if (blitzRibbon != null)
            blitzRibbon.emitting = false;
    }

    // ---- Blitz ribbon (players and bots) ----
    // A flat light ribbon the height of the robot's torso, standing upright along the blitz
    // path: solid at the robot, fading to clear behind it, gone a few seconds after the blitz.
    // One TrailRenderer instead of hundreds of particles, which is much cheaper on Quest.
    public const float BlitzRibbonSeconds = 1f;

    public static TrailRenderer CreateBlitzRibbon(Transform owner)
    {
        var holder = new GameObject("BlitzRibbon");
        holder.hideFlags = HideFlags.DontSave;
        holder.transform.SetParent(owner, false);
        var ribbon = holder.AddComponent<TrailRenderer>();
        ribbon.emitting = false;
        ribbon.alignment = LineAlignment.TransformZ;
        ribbon.time = BlitzRibbonSeconds;
        ribbon.minVertexDistance = 0.2f;
        ribbon.numCapVertices = 0;
        ribbon.numCornerVertices = 0;
        ribbon.autodestruct = false;
        // Across its height the texture is a bright core fading to clear edges: a soft glow.
        ribbon.textureMode = LineTextureMode.Stretch;
        ribbon.widthCurve = AnimationCurve.Constant(0f, 1f, 1f);
        ribbon.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        ribbon.receiveShadows = false;
        Material material = RibbonMaterial();
        if (material != null)
            ribbon.sharedMaterial = material;
        return ribbon;
    }

    static Material ribbonMaterial;

    // Soft glow across the ribbon's height (texture V): white, opaque in a narrow core and
    // falling off smoothly to clear at the top and bottom edges. Quest has no bloom, so the
    // glow is painted in.
    static Texture2D RibbonGlowTexture()
    {
        const int size = 64;
        var texture = new Texture2D(4, size, TextureFormat.RGBA32, false)
        {
            name = "BlitzRibbonGlow",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.DontSave
        };
        var pixels = new Color[4 * size];
        for (int y = 0; y < size; y++)
        {
            float v = (y + 0.5f) / size * 2f - 1f;
            float core = Mathf.Exp(-v * v * 18f);
            float halo = Mathf.Exp(-v * v * 3.5f) * 0.45f;
            float a = Mathf.Clamp01(core + halo) * (1f - Mathf.Pow(Mathf.Abs(v), 6f));
            for (int x = 0; x < 4; x++)
                pixels[y * 4 + x] = new Color(1f, 1f, 1f, a);
        }

        texture.SetPixels(pixels);
        texture.Apply(false, true);
        return texture;
    }

    // Glowing strip: unlit, additive, drawn from both sides.
    static Material RibbonMaterial()
    {
        if (ribbonMaterial != null)
            return ribbonMaterial;

        // HD2/BlitzRibbon: team color across the band, a white core down the middle,
        // soft outer edges. The runtime-configured URP particle material drew mostly black on Quest.
        ribbonMaterial = Resources.Load<Material>("BlitzRibbon");
        if (ribbonMaterial != null)
            return ribbonMaterial;

        Shader shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
        if (shader == null)
            return Hd2Shot.ParticleMaterial();

        ribbonMaterial = new Material(shader) { name = "BlitzRibbon" };
        if (ribbonMaterial.HasProperty("_BaseColor"))
            ribbonMaterial.SetColor("_BaseColor", Color.white);
        Texture2D glow = RibbonGlowTexture();
        if (ribbonMaterial.HasProperty("_BaseMap"))
            ribbonMaterial.SetTexture("_BaseMap", glow);
        ribbonMaterial.mainTexture = glow;
        ribbonMaterial.SetFloat("_Surface", 1f);
        ribbonMaterial.SetFloat("_Blend", 2f);
        ribbonMaterial.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
        ribbonMaterial.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.One);
        ribbonMaterial.SetFloat("_ZWrite", 0f);
        ribbonMaterial.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Off);
        ribbonMaterial.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        ribbonMaterial.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
        return ribbonMaterial;
    }

    public static void StartBlitzRibbon(TrailRenderer ribbon, Transform robot, Vector3 travel, Color color)
    {
        if (ribbon == null)
            return;

        var gradient = new Gradient();
        // Plain team color; the ribbon shader paints the white core itself.
        color.a = 1f;
        gradient.SetKeys(
            new[] { new GradientColorKey(color, 0f), new GradientColorKey(color, 1f) },
            new[] { new GradientAlphaKey(0.9f, 0f), new GradientAlphaKey(0.6f, 0.4f), new GradientAlphaKey(0f, 1f) });
        ribbon.colorGradient = gradient;

        // Move it to the torso before it starts drawing, so no streak from where it was.
        ribbon.emitting = false;
        PlaceBlitzRibbon(ribbon, robot, travel);
        ribbon.emitting = true;
    }

    /// <summary>Keep the ribbon on the torso and standing upright along the path. Call every frame of a blitz.</summary>
    public static void PlaceBlitzRibbon(TrailRenderer ribbon, Transform robot, Vector3 travel)
    {
        if (ribbon == null || robot == null)
            return;

        Transform hips = FindNamed(robot, "Hips");
        Transform neck = FindNamed(robot, "Neck");
        Vector3 bottom = hips != null ? hips.position : robot.position + Vector3.up * 0.9f;
        Vector3 top = neck != null ? neck.position : bottom + Vector3.up * 0.6f;
        ribbon.transform.position = (bottom + top) * 0.5f;
        ribbon.widthMultiplier = Mathf.Max(0.1f, Vector3.Distance(bottom, top));

        Vector3 flat = Vector3.ProjectOnPlane(travel, Vector3.up);
        if (flat.sqrMagnitude < 0.0001f)
            flat = Vector3.ProjectOnPlane(robot.forward, Vector3.up);
        if (flat.sqrMagnitude < 0.0001f)
            return;
        // Facing sideways to the path makes the ribbon's width run straight up.
        ribbon.transform.rotation = Quaternion.LookRotation(Vector3.Cross(Vector3.up, flat.normalized), Vector3.up);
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
        // World-space particles stay on the path for about four to five seconds.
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
        Material trailMaterial = BlitzTrailMaterial();
        if (trailMaterial != null)
            renderer.sharedMaterial = trailMaterial;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
    }

    static Material blitzTrailMaterial;

    static Material BlitzTrailMaterial()
    {
        if (blitzTrailMaterial != null)
            return blitzTrailMaterial;

        blitzTrailMaterial = Hd2Shot.ParticleMaterial();
        return blitzTrailMaterial;
    }

    bool TickGrind(float dt)
    {
        if (grindRail == null)
        {
            grinding = false;
            grindBoostUntil = -1f;
            return false;
        }

        float speed = Time.time < grindBoostUntil ? grindSpeed * GrindBoostScale : grindSpeed;
        float next = grindDistance + grindSign * speed * dt;
        if (next < 0f || next > grindRail.length)
        {
            float end = Mathf.Clamp(grindDistance, 0f, grindRail.length);
            float clearance = Mathf.Max(0.05f, bodyRadius) + 0.2f;
            transform.position = grindRail.PointAlong(end) + grindRail.PlanarTangent(end) * grindSign * clearance;
            grinding = false;
            grindRail = null;
            grindBoostUntil = -1f;
            verticalVelocity = 0f;
            return false;
        }

        if (GrindHitsShield(next))
        {
            // An enemy base shield across the rail: stop short of it, standing on the rail,
            // free to walk off (as thrusting into the base is refused).
            grinding = false;
            grindRail = null;
            grindBoostUntil = -1f;
            verticalVelocity = 0f;
            return false;
        }

        grindDistance = next;
        transform.position = grindRail.PointAlong(next);
        verticalVelocity = 0f;
        return true;
    }

    // True when this grind step, plus the body's reach ahead, would cross a spawn shield
    // that does not let this body through. Checked at chest height, like a thrust.
    bool GrindHitsShield(float next)
    {
        Vector3 from = grindRail.PointAlong(grindDistance) + Vector3.up * 0.9f;
        Vector3 ahead = grindRail.PointAlong(next)
            + grindRail.PlanarTangent(next) * grindSign * (Mathf.Max(0.05f, bodyRadius) + 0.1f)
            + Vector3.up * 0.9f;
        return Hd2SpawnField.Blocks(this, from, ahead);
    }

    float CurrentSpeed()
    {
        if (crouched)
            return walkSpeed * 0.5f;

        bool sprinting = SprintHeld();
        if (!sprinting)
            return walkSpeed;

        Vector2 stick = ApplyDeadzone(ReadMove(), stickDeadzone);
        return stick.sqrMagnitude > 0.0001f ? sprintSpeed : walkSpeed;
    }

    Vector3 PlanarStick()
    {
        Vector2 stick = ApplyDeadzone(ReadMove(), stickDeadzone);
        Vector3 planar = HeadRight() * stick.x + HeadForward() * stick.y;
        planar.y = 0f;
        return planar;
    }

    float ReadSnapDegrees()
    {
        if (EditorFallback)
        {
            if (Keyboard.current == null)
                return 0f;
            if (Keyboard.current.qKey.wasPressedThisFrame)
                return -SnapDegrees;
            if (Keyboard.current.eKey.wasPressedThisFrame)
                return SnapDegrees;
            return 0f;
        }

        float x = 0f;
        if (turnAction != null)
            x = turnAction.ReadValue<Vector2>().x;

        // Smooth turning (Options): the stick turns continuously, faster the further it's pushed.
        if (Hd2Settings.SmoothTurn)
        {
            snapArmed = true;
            snapCenterHeld = 0f;
            float push = Mathf.InverseLerp(SmoothTurnDeadzone, 1f, Mathf.Abs(x));
            return Mathf.Sign(x) * push * Hd2Settings.SmoothTurnSpeed * Time.deltaTime;
        }

        // A one-frame dropout below SnapRearm while the stick is held must not rearm.
        // The stick has to stay near center for SnapRearmDelay before the next snap.
        // One sample cannot finish that dwell, even if the frame itself is long.
        if (Mathf.Abs(x) < SnapRearm)
        {
            if (!snapArmed)
            {
                snapCenterHeld += Mathf.Min(Time.deltaTime, SnapRearmDelay * 0.5f);
                if (snapCenterHeld >= SnapRearmDelay)
                    snapArmed = true;
            }
        }
        else
        {
            snapCenterHeld = 0f;
        }

        if (!snapArmed)
            return 0f;

        float direction = 0f;
        if (x <= -SnapEngage)
            direction = -1f;
        else if (x >= SnapEngage)
            direction = 1f;

        if (direction == 0f)
            return 0f;

        snapArmed = false;
        snapCenterHeld = 0f;
        return direction * SnapDegrees;
    }

    const float SmoothTurnDeadzone = 0.15f;

    // Snap turn size from Options (Hd2Settings), 45 degrees unless changed.
    float SnapDegrees => Hd2Settings.SnapAngle;

    /// <summary>
    /// Respawn: turn the rig so the headset looks the way the spawn faces, however the
    /// player turned in the room or with the stick, and put the head over the spawn spot.
    /// </summary>
    public void FaceSpawn(Quaternion spawnRotation)
    {
        Vector3 want = spawnRotation * Vector3.forward;
        want.y = 0f;
        if (want.sqrMagnitude < 0.0001f)
            return;

        if (EditorFallback)
        {
            editorYaw = Quaternion.LookRotation(want).eulerAngles.y;
            transform.rotation = Quaternion.Euler(0f, editorYaw, 0f);
            return;
        }

        if (head == null)
            return;

        // Until the headset's pose arrives the head sits at its default spot, looking straight
        // ahead of the rig: turn now and again once the real pose is in.
        bool untracked = head.localRotation == Quaternion.identity && head.localPosition == Vector3.zero;
        faceWhenTracked = untracked;
        if (untracked)
        {
            faceWhenTrackedRotation = spawnRotation;
            faceWhenTrackedUntil = Time.unscaledTime + 5f;
        }

        Vector3 look = head.forward;
        look.y = 0f;
        if (look.sqrMagnitude < 0.0001f)
        {
            // Looking straight up or down: the top of the head points the way they face.
            look = head.up;
            look.y = 0f;
        }

        if (look.sqrMagnitude >= 0.0001f)
        {
            float turn = Vector3.SignedAngle(look, want, Vector3.up);
            transform.rotation = Quaternion.AngleAxis(turn, Vector3.up) * transform.rotation;
        }

        // The head may stand away from the body (a step in the room); slide the room
        // so it is over the spawn spot rather than off to one side, maybe in a wall.
        EnsureRoomRig();
        if (roomRig != null)
        {
            Vector3 offset = head.position - transform.position;
            offset.y = 0f;
            roomRig.position -= offset;
        }
    }

    void FaceSpawnOnceTracked()
    {
        if (!faceWhenTracked || head == null)
            return;
        if (Time.unscaledTime > faceWhenTrackedUntil)
        {
            faceWhenTracked = false;
            return;
        }

        if (head.localRotation == Quaternion.identity && head.localPosition == Vector3.zero)
            return;
        FaceSpawn(faceWhenTrackedRotation);
    }

    void YawAroundHead(float degrees)
    {
        Quaternion yaw = Quaternion.AngleAxis(degrees, Vector3.up);
        Vector3 pivot = head != null ? head.position : transform.position;
        transform.position = pivot + yaw * (transform.position - pivot);
        transform.rotation = yaw * transform.rotation;
    }

    Vector2 ReadMove()
    {
        if (moveAction == null)
            return Vector2.zero;

        Vector2 raw = moveAction.ReadValue<Vector2>();
        if (raw.sqrMagnitude > 1f)
            raw.Normalize();
        return raw;
    }

    static Vector2 ApplyDeadzone(Vector2 value, float deadzone)
    {
        float magnitude = value.magnitude;
        if (magnitude < deadzone || magnitude < 0.0001f)
            return Vector2.zero;

        float remapped = Mathf.Clamp01((magnitude - deadzone) / (1f - deadzone));
        return value / magnitude * remapped;
    }

    Vector3 HeadForward()
    {
        if (head == null)
            return FlattenForward(transform.forward);

        return FlattenForward(head.forward);
    }

    static Vector3 FlattenForward(Vector3 forward)
    {
        forward.y = 0f;
        if (forward.sqrMagnitude < 0.0001f)
            return Vector3.forward;
        return forward.normalized;
    }

    Vector3 HeadRight()
    {
        return Vector3.Cross(Vector3.up, HeadForward());
    }

    static readonly Collider[] stuckOverlap = new Collider[16];
    static readonly RaycastHit[] exitHits = new RaycastHit[8];
    static readonly Vector3[] exitDirs =
    {
        Vector3.forward, Vector3.back, Vector3.left, Vector3.right,
        new Vector3(1f, 0f, 1f), new Vector3(-1f, 0f, 1f),
        new Vector3(1f, 0f, -1f), new Vector3(-1f, 0f, -1f)
    };
    bool thrustLanded;

    void PopOutOfWalls()
    {
        if (TryPopOntoPayload())
            return;

        for (int pass = 0; pass < 4; pass++)
        {
            CapsuleEnds(out Vector3 bottom, out Vector3 top);
            float radius = Mathf.Max(0.05f, bodyRadius) * 0.9f;
            int count = Physics.OverlapCapsuleNonAlloc(bottom, top, radius, stuckOverlap, ~0, QueryTriggerInteraction.Ignore);
            bool moved = false;
            for (int i = 0; i < count; i++)
            {
                Collider collider = stuckOverlap[i];
                if (!TryWallPush(collider, bottom, top, radius, out Vector3 push))
                    continue;
                // Walls push sideways. Another fighter's body or a ragdoll leaning over this
                // one used to push it down through the floor.
                push.y = Mathf.Max(0f, push.y);
                if (push.sqrMagnitude < 0.0000001f)
                    continue;
                transform.position += push;
                moved = true;
            }

            if (!moved)
                break;
        }

        if (thrustLanded && EmbeddedInWall())
            StepBackFromBlitz();
    }

    void StepBackFromBlitz()
    {
        Vector3 back = thrustStart - transform.position;
        back.y = 0f;
        if (back.sqrMagnitude < 0.04f)
            return;
        back.Normalize();
        for (int i = 0; i < 8 && EmbeddedInWall(); i++)
            transform.position += back * 0.2f;
    }

    bool EmbeddedInWall()
    {
        CapsuleEnds(out Vector3 bottom, out Vector3 top);
        float radius = Mathf.Max(0.05f, bodyRadius) * 0.9f;
        int count = Physics.OverlapCapsuleNonAlloc(bottom, top, radius, stuckOverlap, ~0, QueryTriggerInteraction.Ignore);
        Vector3 mid = (bottom + top) * 0.5f;
        for (int i = 0; i < count; i++)
        {
            Collider collider = stuckOverlap[i];
            if (!BlocksBody(collider))
                continue;
            if (SidePenetration(collider, mid, radius))
                return true;
        }

        return false;
    }

    bool BlocksBody(Collider collider)
    {
        if (collider == null || collider.isTrigger || IsSelf(collider) || IsButton(collider))
            return false;
        if (Hd2DropShield.PassesBody(collider))
            return false;
        if (collider.GetComponentInParent<Hd2GrindRail>() != null)
            return false;
        if (collider.GetComponentInParent<Hd2Water>() != null)
            return false;
        Hd2SpawnField field = collider.GetComponentInParent<Hd2SpawnField>();
        return field == null || !field.Allows(this);
    }

    bool SidePenetration(Collider collider, Vector3 sample, float radius)
    {
        bool previous = Physics.queriesHitBackfaces;
        Physics.queriesHitBackfaces = true;
        bool inside = false;
        float reach = radius + 0.6f;
        for (int d = 0; d < exitDirs.Length && !inside; d++)
        {
            Vector3 dir = exitDirs[d];
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.0001f)
                continue;
            dir.Normalize();
            int count = Physics.RaycastNonAlloc(sample, dir, exitHits, reach, ~0, QueryTriggerInteraction.Ignore);
            int nearest = -1;
            for (int i = 0; i < count; i++)
            {
                if (exitHits[i].collider != collider)
                    continue;
                if (nearest < 0 || exitHits[i].distance < exitHits[nearest].distance)
                    nearest = i;
            }

            if (nearest < 0)
                continue;
            // Only the nearest face: the far side of a thin wall seen through its near
            // face is not "inside".
            bool back = Vector3.Dot(exitHits[nearest].normal, dir) > 0.05f;
            if (back && exitHits[nearest].distance < radius + 0.35f)
                inside = true;
            else if (!back && exitHits[nearest].distance < radius * 0.65f)
                inside = true;
        }

        Physics.queriesHitBackfaces = previous;
        return inside;
    }

    bool TryWallPush(Collider collider, Vector3 bottom, Vector3 top, float radius, out Vector3 push)
    {
        push = Vector3.zero;
        if (collider == null || collider.isTrigger)
            return false;
        if (collider.transform == transform || collider.transform.IsChildOf(transform))
            return false;
        if (Hd2DropShield.PassesBody(collider))
            return false;
        Hd2SpawnField field = collider.GetComponentInParent<Hd2SpawnField>();
        if (field != null && field.Allows(this))
            return false;
        if (collider.GetComponentInParent<Hd2GrindRail>() != null || IsButton(collider))
            return false;

        Vector3 mid = (bottom + top) * 0.5f;
        Vector3[] samples = { bottom, mid, top };
        Vector3 meshExit = Vector3.zero;
        float meshBest = float.MaxValue;
        for (int i = 0; i < samples.Length; i++)
        {
            Vector3 sample = samples[i];
            if (collider is BoxCollider box && TryBoxExit(box, sample, radius, out Vector3 boxExit))
            {
                if (Vector3.Dot(boxExit, Vector3.up) > 0.45f * boxExit.magnitude)
                    continue;
                push += boxExit;
                continue;
            }

            Vector3 closest = collider.ClosestPoint(sample);
            float distance = (sample - closest).magnitude;
            if (distance < 0.0001f)
            {
                if (MeshExit(collider, sample, radius, out Vector3 buried) && buried.sqrMagnitude < meshBest)
                {
                    meshBest = buried.sqrMagnitude;
                    meshExit = buried;
                }

                continue;
            }

            if (distance >= radius)
                continue;
            Vector3 away = (sample - closest) / distance;
            Vector3 step = away * (radius - distance + skinWidth);
            if (Vector3.Dot(step, Vector3.up) > 0.45f * step.magnitude)
                continue;
            push += step;
        }

        if (meshExit.sqrMagnitude > 0.0000001f)
            push += meshExit;
        return push.sqrMagnitude > 0.0000001f;
    }

    // A sample point touching or inside a mesh collider (ClosestPoint can't tell for
    // non-convex meshes). Along each direction only this collider's nearest face counts:
    // a back face means the point is inside, so leave through it; a front face closer
    // than the radius means the body is pressed against the outside, so back away from it.
    // (Pushing toward that front face, and trusting the far face of a thin wall seen
    // through the near one, pushed a player walking into a wall straight into it.)
    bool MeshExit(Collider collider, Vector3 sample, float radius, out Vector3 exit)
    {
        exit = Vector3.zero;
        float best = float.MaxValue;
        bool previous = Physics.queriesHitBackfaces;
        Physics.queriesHitBackfaces = true;
        float reach = radius + 1.5f;
        for (int d = 0; d < exitDirs.Length; d++)
        {
            Vector3 dir = exitDirs[d];
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.0001f)
                continue;
            dir.Normalize();
            int count = Physics.RaycastNonAlloc(sample, dir, exitHits, reach, ~0, QueryTriggerInteraction.Ignore);
            int nearest = -1;
            for (int i = 0; i < count; i++)
            {
                if (exitHits[i].collider != collider)
                    continue;
                if (nearest < 0 || exitHits[i].distance < exitHits[nearest].distance)
                    nearest = i;
            }

            if (nearest < 0)
                continue;
            RaycastHit hit = exitHits[nearest];
            bool back = Vector3.Dot(hit.normal, dir) > 0.05f;
            if (!back && hit.distance >= radius)
                continue;
            float travel = back
                ? hit.distance + radius + skinWidth
                : radius - hit.distance + skinWidth;
            if (travel < best)
            {
                best = travel;
                exit = back ? dir * travel : -dir * travel;
            }
        }

        Physics.queriesHitBackfaces = previous;
        return best < 20f;
    }

    // A blitz onto the ground under the cart leaves the deck in the player's
    // legs. Put them on the Floor instead of leaving them stuck inside it.
    bool TryPopOntoPayload()
    {
        CapsuleEnds(out Vector3 bottom, out Vector3 top);
        float radius = Mathf.Max(0.05f, bodyRadius) * 0.9f;
        int count = Physics.OverlapCapsuleNonAlloc(bottom, top, radius, stuckOverlap, ~0, QueryTriggerInteraction.Ignore);
        Hd2Payload payload = null;
        bool shield = false;
        for (int i = 0; i < count; i++)
        {
            Collider collider = stuckOverlap[i];
            if (collider == null || collider.isTrigger)
                continue;
            if (collider.transform == transform || collider.transform.IsChildOf(transform))
                continue;
            if (collider.GetComponentInParent<Hd2PayloadShield>() != null)
                shield = true;
            if (payload == null)
                payload = collider.GetComponentInParent<Hd2Payload>();
        }

        if (payload == null)
            return false;

        Vector3 feet = transform.position;
        if (shield && !payload.DeckUnder(feet, feet.y, 1.75f, out _))
            return false;
        // Only with the feet right under the deck. Searching around the feet for deck lifted a
        // body walking off the cart's side straight back on: as it starts to fall past the edge
        // it brushes the deck's side. A body beside the cart is pushed out like any wall instead.
        if (!payload.DeckUnder(feet, feet.y, 1.75f, out Vector3 stand))
            return false;

        float rise = stand.y - feet.y;
        if (rise < 0.12f || rise > 1.75f)
            return false;

        Vector3 landed = stand + Vector3.up * 0.04f;
        if (!CapsuleFitsAbove(landed))
            return false;

        transform.position = landed;
        grinding = false;
        grindRail = null;
        grindBoostUntil = -1f;
        verticalVelocity = 0f;
        fallTime = 0f;
        return true;
    }

    public bool HitsShield(Hd2Payload cart)
    {
        CapsuleEnds(out Vector3 bottom, out Vector3 top);
        float radius = Mathf.Max(0.05f, bodyRadius) + skinWidth;
        int count = Physics.OverlapCapsuleNonAlloc(bottom, top, radius, shieldTouch, ~0, QueryTriggerInteraction.Collide);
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

    static readonly Collider[] shieldTouch = new Collider[16];

    static bool TryBoxExit(BoxCollider box, Vector3 worldPoint, float radius, out Vector3 exit)
    {
        exit = Vector3.zero;
        Vector3 local = box.transform.InverseTransformPoint(worldPoint) - box.center;
        Vector3 half = box.size * 0.5f;
        if (Mathf.Abs(local.x) > half.x || Mathf.Abs(local.y) > half.y || Mathf.Abs(local.z) > half.z)
            return false;

        Vector3 scale = box.transform.lossyScale;
        float penX = (half.x - Mathf.Abs(local.x)) * Mathf.Abs(scale.x) + radius;
        float penY = (half.y - Mathf.Abs(local.y)) * Mathf.Abs(scale.y) + radius;
        float penZ = (half.z - Mathf.Abs(local.z)) * Mathf.Abs(scale.z) + radius;
        Vector3 localDir;
        float penetration;
        if (penX <= penY && penX <= penZ)
        {
            localDir = new Vector3(Mathf.Sign(local.x == 0f ? 1f : local.x), 0f, 0f);
            penetration = penX;
        }
        else if (penY <= penZ)
        {
            localDir = new Vector3(0f, Mathf.Sign(local.y == 0f ? 1f : local.y), 0f);
            penetration = penY;
        }
        else
        {
            localDir = new Vector3(0f, 0f, Mathf.Sign(local.z == 0f ? 1f : local.z));
            penetration = penZ;
        }

        Vector3 worldDir = box.transform.TransformDirection(localDir);
        if (worldDir.sqrMagnitude < 0.0001f)
            return false;
        exit = worldDir.normalized * (penetration + 0.02f);
        return true;
    }

    void MoveHorizontal(Vector3 delta)
    {
        if (thrusting)
            return;

        delta.y = 0f;
        for (int slide = 0; slide < 2; slide++)
        {
            if (delta.sqrMagnitude < 0.0000001f)
                return;

            float distance = delta.magnitude;
            Vector3 direction = delta / distance;
            CapsuleEnds(out Vector3 bottom, out Vector3 top);
            if (CastBody(bottom, top, bodyRadius * 0.9f, direction, distance + skinWidth, out RaycastHit hit))
            {
                float travel = Mathf.Max(0f, hit.distance - skinWidth);
                Hd2GrindRail rail = hit.collider != null ? hit.collider.GetComponentInParent<Hd2GrindRail>() : null;
                if (rail != null && TryWalkOnRail(rail, direction, distance))
                    return;

                var payload = hit.collider != null ? hit.collider.GetComponentInParent<Hd2Payload>() : null;
                bool shield = hit.collider != null && hit.collider.GetComponentInParent<Hd2PayloadShield>() != null;
                if (!shield && payload != null && TryStepOntoPayload(payload, direction, distance, travel))
                    return;

                if (TryStep(direction, distance, travel, hit))
                    return;

                transform.position += direction * travel;
                delta = Vector3.ProjectOnPlane(direction * (distance - travel), hit.normal);
                delta.y = 0f;
            }
            else
            {
                transform.position += delta;
                StickToLowerFloor();
                return;
            }
        }
    }

    // A rail is a floor you can step onto and walk along. It only becomes a grind
    // when a blitz lands on it. A face taller than a step still stops the player.
    bool TryWalkOnRail(Hd2GrindRail rail, Vector3 direction, float distance)
    {
        const float railStep = 0.4f;
        const float beamReach = 0.22f;

        Vector3 feet = transform.position;
        Vector3 probe = feet + direction * Mathf.Min(distance, 0.45f);
        Vector3 aheadDeck = rail.PointAlong(rail.DistanceAlong(probe));
        float aheadRise = aheadDeck.y - feet.y;
        if (aheadRise > railStep)
            return false;

        Collider beam = rail.GetComponent<Collider>();
        bool hidden = beam != null && beam.enabled;
        if (hidden)
            beam.enabled = false;
        transform.position += direction * distance;
        if (hidden)
            beam.enabled = true;

        Vector3 stand = rail.PointAlong(rail.DistanceAlong(transform.position));
        Vector3 off = transform.position - stand;
        off.y = 0f;
        if (off.sqrMagnitude <= beamReach * beamReach && stand.y <= feet.y + railStep && stand.y >= feet.y - railStep)
        {
            Vector3 planted = transform.position;
            planted.y = stand.y;
            transform.position = planted;
        }

        return true;
    }

    // The payload deck is taller than a normal step. Walking into it plants the
    // player on the Floor instead of stopping at the side.
    bool TryStepOntoPayload(Hd2Payload payload, Vector3 direction, float distance, float blockedTravel)
    {
        const float maxRise = 1.75f;
        float feetY = transform.position.y;
        float reach = Mathf.Max(distance, blockedTravel + Mathf.Max(0.2f, bodyRadius));
        Vector3 ahead = transform.position + direction * Mathf.Min(reach, 0.55f);
        Vector3 further = transform.position + direction * 0.9f;
        if (!payload.DeckUnder(ahead, feetY, maxRise, out Vector3 stand)
            && !payload.DeckUnder(further, feetY, maxRise, out stand))
            return false;

        float rise = stand.y - feetY;
        if (rise < 0.08f || rise > maxRise)
            return false;

        Vector3 flat = stand - transform.position;
        flat.y = 0f;
        if (flat.sqrMagnitude > 1.4f * 1.4f)
            return false;
        if (flat.sqrMagnitude > 0.04f && Vector3.Dot(flat.normalized, direction) < 0.15f)
            return false;

        Vector3 landed = stand + direction * 0.12f;
        landed.y = stand.y + 0.03f;
        if (payload.DeckUnder(landed, stand.y, 0.4f, out Vector3 planted))
        {
            landed.x = planted.x;
            landed.z = planted.z;
            landed.y = planted.y + 0.03f;
        }

        if (!CapsuleFitsAbove(landed))
            return false;

        transform.position = landed;
        verticalVelocity = 0f;
        fallTime = 0f;
        return true;
    }

    // A lip up to half a meter is floor, not a wall. The capsule sphere hits the
    // face early, so the walkable surface is sampled past that contact.
    bool TryStep(Vector3 direction, float distance, float blockedTravel, RaycastHit block)
    {
        float maxStep = Mathf.Max(0.5f, stepHeight);
        // Only something low enough to step over counts as a step. If the body above step
        // height is blocked too, it is a wall: no stepping up onto a ramp behind it, or
        // down to a lower floor on its far side. Both let the player walk through walls.
        if (WallAboveStep(direction, blockedTravel + Mathf.Max(distance, 0.08f), maxStep))
            return false;
        float reach = blockedTravel + Mathf.Max(0.12f, bodyRadius) + 0.08f;
        Vector3 past = transform.position + direction * reach;
        Vector3 contact = block.point + direction * 0.12f;
        if (!FloorBeside(past, maxStep, out float floorY) && !FloorBeside(contact, maxStep, out floorY))
            return false;

        float change = floorY - transform.position.y;
        if (change > maxStep || change < -maxStep)
            return false;
        if (change > -0.004f && change < 0.004f)
            return false;

        if (change < 0f)
        {
            transform.position += direction * distance;
            return true;
        }

        float forward = Mathf.Max(distance, blockedTravel + 0.08f);
        if (!HeadroomForStep(direction, forward, change))
            return false;

        Vector3 landed = transform.position + direction * forward;
        landed.y = floorY;
        if (!CapsuleFitsAbove(landed))
            return false;

        transform.position = landed;
        return true;
    }

    bool FloorBeside(Vector3 point, float maxStep, out float floorY)
    {
        floorY = point.y;
        Vector3 origin = new Vector3(point.x, transform.position.y + maxStep + 0.08f, point.z);
        int count = Physics.RaycastNonAlloc(origin, Vector3.down, bodyHits, maxStep * 2f + 0.2f, ~0, QueryTriggerInteraction.Ignore);
        float best = float.MaxValue;
        bool found = false;
        for (int i = 0; i < count; i++)
        {
            Collider collider = bodyHits[i].collider;
            if (IsSelf(collider) || IsButton(collider) || Hd2DropShield.PassesBody(collider))
                continue;
            Hd2SpawnField field = collider != null ? collider.GetComponentInParent<Hd2SpawnField>() : null;
            if (field != null && field.Allows(this))
                continue;
            if (bodyHits[i].normal.y < 0.45f || bodyHits[i].distance >= best)
                continue;
            best = bodyHits[i].distance;
            floorY = bodyHits[i].point.y;
            found = true;
        }

        return found;
    }

    bool HeadroomForStep(Vector3 direction, float forward, float change)
    {
        CapsuleEnds(out Vector3 bottom, out Vector3 top);
        Vector3 raised = Vector3.up * (change + 0.03f);
        float radius = Mathf.Max(0.05f, bodyRadius) * 0.85f;
        if (!CastBody(bottom + raised, top + raised, radius, direction, forward + skinWidth, out RaycastHit wall))
            return true;
        // Clear only if nothing stands inside the step itself. (It used to pass anything
        // more than 4 cm ahead, which let a step carry the body into a wall.)
        return wall.distance >= forward;
    }

    bool WallAboveStep(Vector3 direction, float reach, float maxStep)
    {
        CapsuleEnds(out Vector3 bottom, out Vector3 top);
        float radius = Mathf.Max(0.05f, bodyRadius) * 0.9f;
        Vector3 upper = bottom + Vector3.up * (maxStep + 0.05f);
        if (upper.y > top.y)
            upper = top;
        return CastBody(upper, top, radius, direction, reach + skinWidth, out _);
    }

    void StickToLowerFloor()
    {
        if (jumpBoosting || jumpSpent)
            return;

        float maxStep = Mathf.Max(0.5f, stepHeight);
        Vector3 origin = transform.position + Vector3.up * 0.12f;
        int count = Physics.RaycastNonAlloc(origin, Vector3.down, bodyHits, 0.12f + maxStep, ~0, QueryTriggerInteraction.Ignore);
        float best = float.MaxValue;
        float floorY = transform.position.y;
        bool found = false;
        for (int i = 0; i < count; i++)
        {
            Collider collider = bodyHits[i].collider;
            if (IsSelf(collider) || IsButton(collider) || Hd2DropShield.PassesBody(collider))
                continue;
            if (bodyHits[i].normal.y < 0.45f || bodyHits[i].distance >= best)
                continue;
            best = bodyHits[i].distance;
            floorY = bodyHits[i].point.y;
            found = true;
        }

        if (!found)
            return;

        float drop = transform.position.y - floorY;
        if (drop < 0.004f || drop > maxStep)
            return;

        Vector3 planted = transform.position;
        planted.y = floorY;
        transform.position = planted;
    }

    const float WallLandingBackoff = 0.5f;

    static readonly RaycastHit[] guardHits = new RaycastHit[16];

    /// <summary>
    /// Last line of defense: however this frame's walking, real-life steps, step-ups or
    /// wall pops moved the body, the upper body (above step height) may not have passed
    /// through anything solid. If it did, the body stops at that wall instead.
    /// Big jumps (respawns, teleports) are not walking and are left alone.
    /// </summary>
    void GuardWallCrossing(Vector3 from)
    {
        Vector3 move = transform.position - from;
        float distance = move.magnitude;
        if (distance < 0.002f || distance > 1.5f)
            return;

        Vector3 direction = move / distance;
        float radius = Mathf.Max(0.05f, bodyRadius) * 0.8f;
        float height = Mathf.Max(bodyHeight, radius * 2f + 0.01f);
        float maxStep = Mathf.Max(0.5f, stepHeight);
        Vector3 bottom = from + Vector3.up * (maxStep + 0.05f + radius);
        Vector3 top = from + Vector3.up * (height - radius);
        if (top.y < bottom.y)
            top = bottom;

        bool previous = Physics.queriesHitBackfaces;
        Physics.queriesHitBackfaces = true;
        int count = Physics.CapsuleCastNonAlloc(bottom, top, radius, direction, guardHits, distance, ~0, QueryTriggerInteraction.Ignore);
        Physics.queriesHitBackfaces = previous;

        float nearest = float.MaxValue;
        for (int i = 0; i < count; i++)
        {
            // distance 0 = already touching at the start; that alone is not a crossing.
            if (guardHits[i].distance <= 0f || !BlocksBody(guardHits[i].collider))
                continue;
            if (guardHits[i].distance < nearest)
                nearest = guardHits[i].distance;
        }

        if (nearest == float.MaxValue)
            return;

        transform.position = from + direction * Mathf.Max(0f, nearest - skinWidth);
    }

    // Last line of defense for walls: the middle of the body may never end a frame inside
    // a solid it was not inside when the frame started. Whatever moved it there (a step,
    // a slide, a push, a real-life step), it goes back to where the frame started, so
    // the wall acts like a wall. Mesh walls are checked by casting rays out of the body:
    // inside a solid, the nearest face of it in nearly every direction is its back face.
    static readonly RaycastHit[] solidHits = new RaycastHit[24];
    static readonly List<Collider> solidsNow = new List<Collider>();
    static readonly List<Collider> solidsBefore = new List<Collider>();
    static readonly Dictionary<Collider, int> solidVotes = new Dictionary<Collider, int>();
    static readonly Dictionary<Collider, float> solidNearest = new Dictionary<Collider, float>();
    static readonly Dictionary<Collider, bool> solidBack = new Dictionary<Collider, bool>();
    static readonly float[] solidHeights = { 0.9f, 1.4f };

    void KeepOutOfSolids(Vector3 frameStart)
    {
        Vector3 moved = transform.position - frameStart;
        moved.y = 0f;
        if (moved.sqrMagnitude < 0.000001f)
            return;

        // A wall with no thickness (the arena's outer walls are single faces) has no inside
        // to detect, so also refuse any move whose middle crosses a wall surface this frame.
        if (CrossesWall(frameStart, transform.position))
        {
            // Unless the move is leaving a solid the body was already stuck in.
            SolidsAround(frameStart, solidsBefore);
            if (solidsBefore.Count == 0)
            {
                transform.position = new Vector3(frameStart.x, transform.position.y, frameStart.z);
                return;
            }
        }

        SolidsAround(transform.position, solidsNow);
        if (solidsNow.Count == 0)
            return;
        SolidsAround(frameStart, solidsBefore);
        for (int i = 0; i < solidsNow.Count; i++)
        {
            if (solidsBefore.Contains(solidsNow[i]))
                continue;
            transform.position = new Vector3(frameStart.x, transform.position.y, frameStart.z);
            return;
        }
    }

    static readonly float[] crossHeights = { 0.7f, 1.4f };

    bool CrossesWall(Vector3 fromFeet, Vector3 toFeet)
    {
        bool previous = Physics.queriesHitBackfaces;
        Physics.queriesHitBackfaces = true;
        bool crossed = false;
        for (int h = 0; h < crossHeights.Length && !crossed; h++)
        {
            Vector3 from = fromFeet + Vector3.up * crossHeights[h];
            Vector3 to = new Vector3(toFeet.x, from.y + (toFeet.y - fromFeet.y), toFeet.z);
            Vector3 delta = to - from;
            float distance = delta.magnitude;
            if (distance < 0.0005f)
                continue;
            int count = Physics.RaycastNonAlloc(from, delta / distance, solidHits, distance, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                if (BlocksBody(solidHits[i].collider))
                {
                    crossed = true;
                    break;
                }
            }
        }

        Physics.queriesHitBackfaces = previous;
        return crossed;
    }

    void SolidsAround(Vector3 feet, List<Collider> inside)
    {
        inside.Clear();
        bool previous = Physics.queriesHitBackfaces;
        Physics.queriesHitBackfaces = true;
        for (int h = 0; h < solidHeights.Length; h++)
        {
            Vector3 origin = feet + Vector3.up * solidHeights[h];
            solidVotes.Clear();
            for (int d = 0; d < exitDirs.Length; d++)
            {
                Vector3 dir = exitDirs[d].normalized;
                int count = Physics.RaycastNonAlloc(origin, dir, solidHits, 6f, ~0, QueryTriggerInteraction.Ignore);
                solidNearest.Clear();
                solidBack.Clear();
                for (int i = 0; i < count; i++)
                {
                    Collider collider = solidHits[i].collider;
                    if (collider == null)
                        continue;
                    if (solidNearest.TryGetValue(collider, out float best) && best <= solidHits[i].distance)
                        continue;
                    solidNearest[collider] = solidHits[i].distance;
                    solidBack[collider] = Vector3.Dot(solidHits[i].normal, dir) > 0.05f;
                }

                foreach (var pair in solidBack)
                {
                    if (!pair.Value)
                        continue;
                    solidVotes.TryGetValue(pair.Key, out int votes);
                    solidVotes[pair.Key] = votes + 1;
                }
            }

            foreach (var pair in solidVotes)
            {
                // 6 of 8 directions: the back face is nearest nearly all the way round, and
                // the face below is its underside too. (Standing in the arena, its outer walls
                // can face away all round, but the floor below faces up.)
                if (pair.Value >= 6 && !inside.Contains(pair.Key) && BlocksBody(pair.Key)
                    && UndersideBelow(origin, pair.Key))
                    inside.Add(pair.Key);
            }
        }

        Physics.queriesHitBackfaces = previous;
    }

    bool UndersideBelow(Vector3 origin, Collider collider)
    {
        int count = Physics.RaycastNonAlloc(origin, Vector3.down, solidHits, 6f, ~0, QueryTriggerInteraction.Ignore);
        float best = float.MaxValue;
        bool underside = false;
        for (int i = 0; i < count; i++)
        {
            if (solidHits[i].collider != collider || solidHits[i].distance >= best)
                continue;
            best = solidHits[i].distance;
            underside = solidHits[i].normal.y < -0.05f;
        }

        return underside;
    }

    // Inside a solid wall every way out is a back face, and the walls block those too, so a
    // body that got in (a blitz landing, a spawn, a push) was stuck there. Step straight out
    // through the nearest side instead.
    void EscapeSolids()
    {
        SolidsAround(transform.position, solidsNow);
        if (solidsNow.Count == 0)
            return;

        bool previous = Physics.queriesHitBackfaces;
        Physics.queriesHitBackfaces = true;
        Vector3 origin = transform.position + Vector3.up * solidHeights[0];
        float radius = Mathf.Max(0.05f, bodyRadius);
        float bestTravel = float.MaxValue;
        Vector3 bestDir = Vector3.zero;
        for (int d = 0; d < exitDirs.Length; d++)
        {
            Vector3 dir = exitDirs[d].normalized;
            int count = Physics.RaycastNonAlloc(origin, dir, solidHits, 6f, ~0, QueryTriggerInteraction.Ignore);
            float exit = -1f;
            for (int c = 0; c < solidsNow.Count; c++)
            {
                // Leave every solid we are in along this direction: the farthest of their
                // nearest back faces.
                float nearest = float.MaxValue;
                bool back = false;
                for (int i = 0; i < count; i++)
                {
                    if (solidHits[i].collider != solidsNow[c] || solidHits[i].distance >= nearest)
                        continue;
                    nearest = solidHits[i].distance;
                    back = Vector3.Dot(solidHits[i].normal, dir) > 0.05f;
                }

                if (!back)
                {
                    exit = -1f;
                    break;
                }

                exit = Mathf.Max(exit, nearest);
            }

            if (exit < 0f)
                continue;
            float travel = exit + radius + skinWidth;
            if (travel < bestTravel)
            {
                bestTravel = travel;
                bestDir = dir;
            }
        }

        Physics.queriesHitBackfaces = previous;
        if (bestDir == Vector3.zero || bestTravel > 4f)
            return;
        transform.position += bestDir * bestTravel;
    }

    // Under the top face of something solid, with nothing but its underside below: inside it,
    // like the ground a map stands on. That can be far too wide to step out of sideways, and
    // shots don't reach in there, so stand on top of it.
    void RiseFromSolid()
    {
        bool previous = Physics.queriesHitBackfaces;
        Physics.queriesHitBackfaces = true;
        Vector3 origin = transform.position + Vector3.up * 0.3f;
        int count = Physics.RaycastNonAlloc(origin, Vector3.up, solidHits, 6f, ~0, QueryTriggerInteraction.Ignore);
        int nearest = -1;
        for (int i = 0; i < count; i++)
        {
            if (!BlocksBody(solidHits[i].collider))
                continue;
            // A house standing on this has its underside level with the top: the top counts.
            float gap = nearest < 0 ? -1f : solidHits[i].distance - solidHits[nearest].distance;
            if (gap < -0.01f || (gap < 0.01f && solidHits[i].normal.y > 0.5f))
                nearest = i;
        }

        RaycastHit top = nearest >= 0 ? solidHits[nearest] : default;
        bool inside = nearest >= 0 && top.normal.y > 0.5f && UndersideBelow(origin, top.collider);
        Physics.queriesHitBackfaces = previous;
        if (!inside)
            return;

        Vector3 feet = transform.position;
        feet.y = top.point.y;
        // Something may stand right above: take the nearest free spot beside it.
        Vector3 spot = feet;
        bool free = FreeSpot(spot, top.collider);
        for (float reach = 1f; reach <= 6f && !free; reach += 1f)
        {
            for (int d = 0; d < exitDirs.Length && !free; d++)
            {
                spot = feet + exitDirs[d].normalized * reach;
                free = FreeSpot(spot, top.collider);
            }
        }

        // None: go up into whatever stands there, and through its top next frame.
        transform.position = free ? spot : feet;
        verticalVelocity = 0f;
        fallTime = 0f;
    }

    bool FreeSpot(Vector3 feet, Collider floor)
    {
        if (!RaycastBody(feet + Vector3.up * 0.5f, Vector3.down, 0.6f, out RaycastHit hit) || hit.collider != floor)
            return false;
        if (!CapsuleFitsAbove(feet) || !HeadClearAt(feet))
            return false;
        SolidsAround(feet, solidsNow);
        return solidsNow.Count == 0;
    }

    /// <summary>
    /// Stands the body on the floor surface nearest its feet, up to 1.2 m above or 2 m
    /// below. For spawns whose marker sits a little inside or above the floor.
    /// </summary>
    public void SettleOnFloor()
    {
        Vector3 feet = transform.position;
        Vector3 origin = feet + Vector3.up * 1.2f;
        bool previous = Physics.queriesHitBackfaces;
        Physics.queriesHitBackfaces = false;
        int count = Physics.RaycastNonAlloc(origin, Vector3.down, guardHits, 3.2f, ~0, QueryTriggerInteraction.Ignore);
        Physics.queriesHitBackfaces = previous;

        float best = float.MaxValue;
        float floorY = feet.y;
        for (int i = 0; i < count; i++)
        {
            RaycastHit hit = guardHits[i];
            if (hit.normal.y < 0.5f || !BlocksBody(hit.collider))
                continue;
            float gap = Mathf.Abs(hit.point.y - feet.y);
            if (gap >= best)
                continue;
            best = gap;
            floorY = hit.point.y;
        }

        if (best == float.MaxValue)
            return;
        feet.y = floorY;
        transform.position = feet;
    }
    const float LandingWallMargin = 0.2f;

    /// <summary>
    /// Can the whole standing body stand at these feet? A wall beside it nudges the spot
    /// out of the wall (a few tries); anything over the head, like the underside of a
    /// ramp, or a spot still inside something after the nudges, is not a landing.
    /// </summary>
    bool BodyFitsAt(ref Vector3 feet)
    {
        // A little wider than the body, so a landing never puts your face against a wall.
        float radius = Mathf.Max(0.05f, bodyRadius) + LandingWallMargin;
        float height = Mathf.Max(bodyHeight, radius * 2f + 0.01f);
        float limit = skinWidth * skinWidth;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            Vector3 bottom = feet + Vector3.up * (radius + skinWidth);
            Vector3 top = feet + Vector3.up * (height - radius);
            int count = Physics.OverlapCapsuleNonAlloc(bottom, top, radius, stuckOverlap, ~0, QueryTriggerInteraction.Ignore);
            Vector3 sample = feet + Vector3.up * (radius + 0.05f);
            Vector3 total = Vector3.zero;
            for (int i = 0; i < count; i++)
            {
                Collider collider = stuckOverlap[i];
                if (!BlocksBody(collider))
                    continue;
                // The floor under the feet.
                if (collider.ClosestPoint(sample).y < feet.y + 0.03f)
                    continue;
                if (!TryWallPush(collider, bottom, top, radius, out Vector3 push) || push.sqrMagnitude <= limit)
                    continue;
                // Pushed down: something is over the head.
                if (push.y < -0.3f * push.magnitude)
                    return false;
                push.y = 0f;
                total += push;
            }

            if (total.sqrMagnitude <= limit)
                return HeadClearAt(feet);
            feet += total;
        }

        return false;
    }

    // Space around the head, centred on the eyes: covers the face and the top of the skull.
    const float HeadClearRadius = 0.2f;

    /// <summary>
    /// Is the head clear at these feet? The body test above ends at eye height and its rounded
    /// top narrows there, so a ledge or roof edge level with the head could still slip in.
    /// </summary>
    bool HeadClearAt(Vector3 feet)
    {
        Vector3 eyes = feet + Vector3.up * Mathf.Max(bodyHeight, 0.8f);
        int count = Physics.OverlapSphereNonAlloc(eyes, HeadClearRadius, stuckOverlap, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            if (BlocksBody(stuckOverlap[i]))
                return false;
        }

        return true;
    }

    bool CapsuleFitsAbove(Vector3 feet)
    {
        float radius = Mathf.Max(0.05f, bodyRadius);
        float height = Mathf.Max(bodyHeight, radius * 2f + 0.01f);
        float castRadius = radius * 0.9f;
        Vector3 bottom = feet + Vector3.up * (radius + skinWidth);
        Vector3 top = feet + Vector3.up * (height - radius);
        int count = Physics.OverlapCapsuleNonAlloc(bottom, top, castRadius, stuckOverlap, ~0, QueryTriggerInteraction.Ignore);
        float limit = skinWidth * skinWidth;
        Vector3 sample = feet + Vector3.up * (radius + 0.05f);
        for (int i = 0; i < count; i++)
        {
            Collider collider = stuckOverlap[i];
            if (collider == null || collider.isTrigger)
                continue;
            if (collider.ClosestPoint(sample).y < feet.y + 0.03f)
                continue;
            if (TryWallPush(collider, bottom, top, castRadius, out Vector3 push) && push.sqrMagnitude > limit)
                return false;
        }

        return true;
    }

    bool FeetPlanted()
    {
        if (!TryGround(out float groundY))
            return false;

        return Mathf.Abs(transform.position.y - groundY) <= 0.04f;
    }

    void BeginJump()
    {
        var meter = GetComponent<Hd2ThrustMeter>();
        if (meter == null || meter.Charges <= 0.001f)
            return;

        jumpBoosting = true;
        jumpSpent = true;
        grinding = false;
        grindRail = null;
        grindBoostUntil = -1f;
        jumpOriginY = transform.position.y;
        jumpTime = 0f;
        fallTime = 0f;
        SetJumpExhaust(true);
        if (jumpThrustSource != null)
        {
            jumpThrustFade = 0f;
            jumpThrustSource.volume = 1f;
            if (!jumpThrustSource.isPlaying)
                jumpThrustSource.Play();
        }
    }

    float BurnJump(float dt)
    {
        var meter = GetComponent<Hd2ThrustMeter>();
        if (!JumpHeld() || jumpTime >= jumpMaxTime || meter == null || meter.Charges <= 0.001f)
        {
            EndJumpBoost();
            return 0f;
        }

        float timeLeft = Mathf.Max(0f, jumpMaxTime) - jumpTime;
        float burn = Mathf.Min(dt, timeLeft);
        float rate = Mathf.Max(0.01f, jumpThrustPerSecond);
        float spent = meter.SpendUpTo(burn * rate);
        burn = spent / rate;
        if (burn <= 0.0001f)
        {
            EndJumpBoost();
            return 0f;
        }

        jumpTime += burn;
        if (jumpTime >= jumpMaxTime - 0.0001f || meter.Charges <= 0.001f)
            EndJumpBoost();
        return burn;
    }

    void EndJumpBoost()
    {
        bool wasBoosting = jumpBoosting;
        if (!wasBoosting)
            return;

        jumpBoosting = false;
        SetJumpExhaust(false);
        if (wasBoosting && jumpThrustSource != null && jumpThrustSource.isPlaying)
            jumpThrustFade = JumpThrustFadeTime;
    }

    void SetJumpExhaust(bool playing)
    {
        EnsureJumpExhaust();
        DriveJumpExhaust(jumpExhaust, playing);
    }

    public static void DriveJumpExhaust(ParticleSystem[] exhaust, bool playing)
    {
        if (exhaust == null)
            return;

        for (int i = 0; i < exhaust.Length; i++)
        {
            ParticleSystem particles = exhaust[i];
            if (particles == null)
                continue;

            var emission = particles.emission;
            emission.enabled = playing;
            if (!playing)
                continue;
            if (!particles.isPlaying)
                particles.Play();
            particles.Emit(56);
        }
    }

    void EnsureJumpExhaust()
    {
        if (jumpExhaust != null)
            return;

        var avatar = GetComponent<Hd2Body>();
        Transform root = avatar != null && avatar.body != null ? avatar.body : transform;
        jumpExhaust = BuildJumpExhaust(root);
    }

    /// <summary>The jump vents again, aimed straight out of the robot's back for a blitz.</summary>
    public static ParticleSystem[] BuildBlitzExhaust(Transform root)
    {
        ParticleSystem[] exhaust = BuildJumpExhaust(root);
        if (root == null)
            return exhaust;
        Vector3 back = -RobotForward(root);
        for (int i = 0; i < exhaust.Length; i++)
        {
            if (exhaust[i] == null)
                continue;
            exhaust[i].gameObject.name = i == 0 ? "BlitzExhaustL" : "BlitzExhaustR";
            exhaust[i].transform.rotation = Quaternion.LookRotation(back, root.up);
        }

        return exhaust;
    }

    // The way the robot faces: along its toes, else the root's forward.
    public static Vector3 RobotForward(Transform root)
    {
        Vector3 forward = Vector3.zero;
        foreach (string side in new[] { "L", "R" })
        {
            Transform foot = FindNamed(root, "Foot." + side);
            Transform toe = foot != null ? FindNamed(foot, "Foot." + side + ".Tip") : null;
            if (foot != null && toe != null)
                forward += toe.position - foot.position;
        }

        forward = Vector3.ProjectOnPlane(forward, root.up);
        return forward.sqrMagnitude > 0.000001f ? forward.normalized : root.forward;
    }

    public static ParticleSystem[] BuildJumpExhaust(Transform root)
    {
        if (root == null)
            return new ParticleSystem[0];

        Transform leftNozzle = FindNamed(root, "JumpNozzleL");
        Transform rightNozzle = FindNamed(root, "JumpNozzleR");
        if (leftNozzle != null && rightNozzle != null)
        {
            return new[]
            {
                CreateJumpExhaust(AttachVent(leftNozzle, "JumpExhaustL")),
                CreateJumpExhaust(AttachVent(rightNozzle, "JumpExhaustR"))
            };
        }

        if (TryMeasuredNozzles(root, out Transform chest, out Vector3 leftAt, out Vector3 rightAt))
        {
            return new[]
            {
                CreateJumpExhaust(AttachVentAt(chest, leftAt, "JumpExhaustL")),
                CreateJumpExhaust(AttachVentAt(chest, rightAt, "JumpExhaustR"))
            };
        }

        Vector3[] nozzles = FindJumpNozzles(root);
        var exhaust = new ParticleSystem[nozzles.Length];
        for (int i = 0; i < nozzles.Length; i++)
        {
            var vent = new GameObject(i == 0 ? "JumpExhaustL" : "JumpExhaustR");
            vent.hideFlags = HideFlags.DontSave;
            vent.transform.SetParent(root, false);
            vent.transform.localPosition = nozzles[i];
            vent.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            exhaust[i] = CreateJumpExhaust(vent);
        }

        return exhaust;
    }

    // Where the two back thrusters' nozzles are on the Tripo robot, measured from its
    // segmented export (the "left thruster" / "right thruster" parts), as fractions of the
    // robot's height: the Chest bone sits at 0.697, the nozzle bottoms at 0.733, 0.0485 to
    // each side of center and 0.1225 behind the Chest bone.
    const float ChestHeightFraction = 0.697f;
    const float NozzleHeightFraction = 0.733f;
    const float NozzleSideFraction = 0.0485f;
    const float NozzleBackFraction = 0.1225f;

    static bool TryMeasuredNozzles(Transform root, out Transform chest, out Vector3 left, out Vector3 right)
    {
        left = right = Vector3.zero;
        chest = FindNamed(root, "Chest");
        if (chest == null)
            return false;

        // Front is the way the toes point; the robot's height follows from the Chest bone.
        Vector3 forward = Vector3.zero;
        foreach (string side in new[] { "L", "R" })
        {
            Transform foot = FindNamed(root, "Foot." + side);
            Transform toe = foot != null ? FindNamed(foot, "Foot." + side + ".Tip") : null;
            if (foot != null && toe != null)
                forward += root.InverseTransformDirection(toe.position - foot.position);
        }

        forward.y = 0f;
        float facing = forward.sqrMagnitude > 0.000001f && forward.z < 0f ? -1f : 1f;
        Vector3 chestLocal = root.InverseTransformPoint(chest.position);
        float height = chestLocal.y / ChestHeightFraction;
        if (height < 0.3f)
            return false;

        float y = NozzleHeightFraction * height;
        float z = chestLocal.z - facing * NozzleBackFraction * height;
        float x = NozzleSideFraction * height * facing;
        left = root.TransformPoint(new Vector3(-x, y, z));
        right = root.TransformPoint(new Vector3(x, y, z));
        return true;
    }

    // A vent at a world point that rides on the given bone, pointing straight down.
    static GameObject AttachVentAt(Transform bone, Vector3 world, string name)
    {
        var vent = new GameObject(name);
        vent.hideFlags = HideFlags.DontSave;
        vent.transform.SetParent(bone, false);
        vent.transform.position = world;
        vent.transform.rotation = Quaternion.LookRotation(Vector3.down, Vector3.forward);
        return vent;
    }

    static GameObject AttachVent(Transform nozzle, string name)
    {
        var vent = new GameObject(name);
        vent.hideFlags = HideFlags.DontSave;
        vent.transform.SetParent(nozzle, false);
        vent.transform.localPosition = Vector3.zero;
        vent.transform.rotation = Quaternion.LookRotation(Vector3.down, Vector3.forward);
        return vent;
    }

    static Transform FindNamed(Transform root, string name)
    {
        if (root.name == name)
            return root;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform found = FindNamed(root.GetChild(i), name);
            if (found != null)
                return found;
        }

        return null;
    }

    static Vector3[] FindJumpNozzles(Transform root)
    {
        var fallback = new[]
        {
            new Vector3(-0.14f, 1.03f, 0.3f),
            new Vector3(0.14f, 1.03f, 0.3f)
        };
        var skin = root.GetComponentInChildren<SkinnedMeshRenderer>();
        if (skin == null || skin.sharedMesh == null || !skin.sharedMesh.isReadable)
            return fallback;

        Vector3[] verts = skin.sharedMesh.vertices;
        var upper = new List<Vector3>(256);
        for (int i = 0; i < verts.Length; i++)
        {
            Vector3 local = root.InverseTransformPoint(skin.transform.TransformPoint(verts[i]));
            if (local.y < 0.95f || local.y > 1.55f || Mathf.Abs(local.x) > 0.55f)
                continue;
            upper.Add(local);
        }

        if (upper.Count < 24)
            return fallback;

        Vector3 center = Vector3.zero;
        for (int i = 0; i < upper.Count; i++)
            center += upper[i];
        center /= upper.Count;

        Vector3 tip = upper[0];
        float best = 0f;
        for (int i = 0; i < upper.Count; i++)
        {
            Vector3 flat = upper[i] - center;
            flat.y = 0f;
            float distance = flat.sqrMagnitude;
            if (distance <= best)
                continue;
            best = distance;
            tip = upper[i];
        }

        Vector3 back = tip - center;
        back.y = 0f;
        if (back.sqrMagnitude < 0.0001f)
            return fallback;
        back.Normalize();
        Vector3 side = Vector3.Cross(Vector3.up, back);

        Vector3 left = Vector3.zero;
        Vector3 right = Vector3.zero;
        float leftY = float.PositiveInfinity;
        float rightY = float.PositiveInfinity;
        int leftCount = 0;
        int rightCount = 0;
        for (int i = 0; i < upper.Count; i++)
        {
            Vector3 point = upper[i];
            if (Vector3.Dot(point - center, back) < 0.1f)
                continue;
            float lateral = Vector3.Dot(point - center, side);
            if (lateral < -0.04f && point.y < leftY)
            {
                leftY = point.y;
                left = point;
                leftCount++;
            }
            else if (lateral > 0.04f && point.y < rightY)
            {
                rightY = point.y;
                right = point;
                rightCount++;
            }
        }

        if (leftCount == 0 || rightCount == 0)
            return fallback;

        left.y -= 0.02f;
        right.y -= 0.02f;
        return new[] { left, right };
    }

    static ParticleSystem CreateJumpExhaust(GameObject vent)
    {
        var particles = vent.AddComponent<ParticleSystem>();
        particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = particles.main;
        main.playOnAwake = false;
        main.loop = true;
        main.duration = 1f;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.55f, 1f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(1.8f, 3.4f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.1f, 0.22f);
        main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.startColor = new ParticleSystem.MinMaxGradient(
            new Color(0.62f, 0.64f, 0.66f, 1f),
            new Color(0.86f, 0.88f, 0.9f, 1f));
        main.gravityModifier = 0.08f;
        main.maxParticles = 150;
        main.simulationSpace = ParticleSystemSimulationSpace.World;

        var emission = particles.emission;
        emission.rateOverTime = 240f;

        var shape = particles.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 36f;
        shape.radius = 0.035f;

        var size = particles.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
            new Keyframe(0f, 0.7f),
            new Keyframe(0.35f, 1.6f),
            new Keyframe(1f, 2.4f)));

        var color = particles.colorOverLifetime;
        color.enabled = true;
        var gradient = new Gradient();
        gradient.SetKeys(
            new[]
            {
                new GradientColorKey(new Color(0.88f, 0.9f, 0.92f), 0f),
                new GradientColorKey(new Color(0.55f, 0.58f, 0.6f), 1f)
            },
            new[]
            {
                new GradientAlphaKey(0.7f, 0f),
                new GradientAlphaKey(0.5f, 0.25f),
                new GradientAlphaKey(0.16f, 0.7f),
                new GradientAlphaKey(0f, 1f)
            });
        color.color = gradient;

        var renderer = vent.GetComponent<ParticleSystemRenderer>();
        renderer.renderMode = ParticleSystemRenderMode.Billboard;
        renderer.enableGPUInstancing = false;
        Material exhaustMaterial = JumpExhaustMaterial();
        if (exhaustMaterial != null)
            renderer.sharedMaterial = exhaustMaterial;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        return particles;
    }

    static Material jumpExhaustMaterial;

    static Material JumpExhaustMaterial()
    {
        if (jumpExhaustMaterial != null)
            return jumpExhaustMaterial;

        jumpExhaustMaterial = Resources.Load<Material>("SoftSmoke");
        if (jumpExhaustMaterial != null)
            return jumpExhaustMaterial;

        Shader shader = Shader.Find("HD2/SoftSmoke");
        if (shader != null)
        {
            jumpExhaustMaterial = new Material(shader);
            jumpExhaustMaterial.SetColor("_Color", Color.white);
            return jumpExhaustMaterial;
        }

        jumpExhaustMaterial = Hd2Shot.ParticleMaterial();
        return jumpExhaustMaterial;
    }

    void ApplyGravity(float dt, float burn = 0f)
    {
        burn = Mathf.Clamp(burn, 0f, dt);
        float coast = dt - burn;
        if (burn > 0f)
            verticalVelocity += gravity * Mathf.Max(0f, jumpAccelGs) * burn;
        if (coast > 0f)
        {
            verticalVelocity -= gravity * coast;
            if (verticalVelocity < -terminalVelocity)
                verticalVelocity = -terminalVelocity;
        }

        bool fallingBack = jumpSpent && transform.position.y > jumpOriginY + 0.02f;
        if (burn <= 0f && !fallingBack && verticalVelocity <= 0f && TryGround(out float groundY))
        {
            verticalVelocity = 0f;
            fallTime = 0f;
            Vector3 grounded = transform.position;
            grounded.y = groundY;
            transform.position = grounded;
            return;
        }

        float dy = verticalVelocity * dt;
        float distance = Mathf.Abs(dy);
        if (distance < 0.0000001f)
            return;

        Vector3 direction = dy < 0f ? Vector3.down : Vector3.up;
        CapsuleEnds(out Vector3 bottom, out Vector3 top);
        if (CastBody(bottom, top, bodyRadius * 0.9f, direction, distance + skinWidth, out RaycastHit hit))
        {
            float travel = Mathf.Max(0f, hit.distance - skinWidth);
            transform.position += direction * travel;
            verticalVelocity = 0f;
            fallTime = 0f;
            return;
        }

        transform.position += Vector3.up * dy;
        if (dy < 0f && burn <= 0f)
            CountFall(dt);
    }

    void CountFall(float dt)
    {
        if (thrusting || grinding)
        {
            fallTime = 0f;
            return;
        }

        fallTime += dt;
        if (fallTime < fallDeathSeconds)
            return;

        fallTime = 0f;
        var health = GetComponent<Hd2Health>();
        if (health != null && !health.IsDead)
        {
            health.MarkHit(transform.position + Vector3.up * 1.1f);
            health.ApplyHit(health.Health, false);
        }
    }

    static readonly Collider[] waterHits = new Collider[8];

    void DrownIfTouchingWater()
    {
        var health = GetComponent<Hd2Health>();
        if (health == null || health.IsDead || !TouchingWater(out Vector3 surface))
            return;

        Hd2Water.Splash(surface, true);
        health.MarkHit(surface + Vector3.up * 0.4f);
        health.ApplyHit(health.Health, false);
    }

    bool TouchingWater(out Vector3 surface)
    {
        surface = transform.position;
        Vector3 origin = transform.position + Vector3.up * 0.15f;
        if (RaycastBody(origin, Vector3.down, 0.15f + groundProbe, out RaycastHit hit)
            && hit.collider.GetComponentInParent<Hd2Water>() != null)
        {
            float feetGap = transform.position.y - hit.point.y;
            if (feetGap <= groundProbe && feetGap >= -0.05f)
            {
                surface = hit.point;
                return true;
            }
        }

        int count = Physics.OverlapSphereNonAlloc(transform.position, 0.2f, waterHits, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            if (waterHits[i] == null || waterHits[i].GetComponentInParent<Hd2Water>() == null)
                continue;

            surface = new Vector3(transform.position.x, waterHits[i].bounds.max.y, transform.position.z);
            return true;
        }

        return false;
    }

    bool TryGround(out float groundY)
    {
        groundY = transform.position.y;
        // Look from step height down. Sprinting up a ramp can leave the feet a few
        // centimeters inside its surface for a frame; looking from only 0.2 m up and
        // refusing ground more than 5 cm above the feet let gravity pull the body down
        // through the ramp. A floor face up to step height above the feet still counts.
        float lookUp = Mathf.Max(0.5f, stepHeight) + 0.05f;
        Vector3 origin = transform.position + Vector3.up * lookUp;
        if (!FloorUnder(origin, lookUp + groundProbe, out RaycastHit hit))
            return false;
        if (hit.normal.y < 0.5f)
            return false;

        float feetGap = transform.position.y - hit.point.y;
        if (feetGap > groundProbe || feetGap < -(lookUp - 0.05f))
            return false;

        groundY = hit.point.y;
        return true;
    }

    // Undersides don't count. The look-down can start inside something standing on the floor
    // (the Fortress wells): its underside lies level with that floor, and taking it for the
    // nearest surface meant "no floor", so the body sank through into the ledge below.
    bool FloorUnder(Vector3 origin, float distance, out RaycastHit hit)
    {
        bool previous = Physics.queriesHitBackfaces;
        Physics.queriesHitBackfaces = true;
        int count = Physics.RaycastNonAlloc(origin, Vector3.down, bodyHits, distance, ~0, QueryTriggerInteraction.Ignore);
        Physics.queriesHitBackfaces = previous;
        int kept = 0;
        for (int i = 0; i < count; i++)
        {
            if (bodyHits[i].normal.y > -0.01f)
                bodyHits[kept++] = bodyHits[i];
        }

        return NearestBodyHit(kept, out hit);
    }

    // Drops a parent of the headset and both hands. CameraOffset local Y stays 0,
    // and the camera local pose is never written. The player root stays on the floor.
    void UpdateCrouch(float dt)
    {
        EnsureCrouchRig();
        float eye = EyeAboveRig();
        if (eye > 0.75f)
        {
            if (!stanceReady)
            {
                standingEye = eye;
                stanceReady = true;
            }
            else if (eye >= standingEye - 0.06f)
                standingEye = Mathf.Lerp(standingEye, eye, 1f - Mathf.Exp(-8f * dt));
        }

        crouchBlend = Mathf.MoveTowards(crouchBlend, crouched ? 1f : 0f, dt / 0.16f);
        PlaceCrouchRig();
        float live = head != null ? head.position.y - transform.position.y : VirtualStand();
        bodyHeight = Mathf.Clamp(live, 0.8f, MaxStandHeight);
    }

    float VirtualStand()
    {
        if (!stanceReady)
            return MinStandHeight;
        return Mathf.Clamp(standingEye, MinStandHeight, MaxStandHeight);
    }

    void PlaceCrouchRig()
    {
        if (crouchRig == null)
            return;

        float lift = 0f;
        float squatDrop = 0f;
        float real = EyeAboveRig();
        if (real > 0.75f && stanceReady)
        {
            float stand = VirtualStand();
            lift = stand - standingEye;
            float sink = Mathf.Max(0f, stand - MinCrouchEye);
            squatDrop = sink * crouchBlend;
        }

        crouchRig.position = transform.position + Vector3.up * (lift - squatDrop);
        crouchRig.localRotation = Quaternion.identity;
        crouchRig.localScale = Vector3.one;
    }

    // The headset walks around the tracking origin. Pull the root under the
    // headset so the capsule, water, and avatar stay with the player.
    // Camera local pose is never written, and CameraOffset local Y stays 0.
    // While grinding, room steps are stored and the view stays on the rail.
    // Leaving the rail keeps that pose, so the next step starts from the rail.
    void AlignRoom()
    {
        EnsureRoomRig();
        if (head == null || roomRig == null)
            return;

        Vector3 delta = head.position - transform.position;
        delta.y = 0f;
        if (delta.sqrMagnitude < 0.00000004f)
            return;

        if (grinding)
        {
            roomRig.position -= delta;
            return;
        }

        if (thrusting)
        {
            transform.position += delta;
            roomRig.position -= delta;
            return;
        }

        // Real-life steps move the body like the stick does, walls included. The rig
        // then takes back the whole step (the body carried the head along by what it
        // moved), so a blocked step leaves the head over the body, not inside the wall.
        // Taking back only the part that moved let the head stay past the wall and the
        // gap grow until a later move slipped the body through.
        MoveHorizontal(delta);
        roomRig.position -= delta;
    }

    void EnsureRoomRig()
    {
        if (roomRig != null || crouchRig == null)
            return;

        var rigObject = new GameObject("RoomRig");
        roomRig = rigObject.transform;
        roomRig.SetParent(crouchRig, false);
        roomRig.localPosition = Vector3.zero;
        roomRig.localRotation = Quaternion.identity;
        roomRig.localScale = Vector3.one;

        var children = new List<Transform>(crouchRig.childCount);
        for (int i = 0; i < crouchRig.childCount; i++)
        {
            Transform child = crouchRig.GetChild(i);
            if (child != roomRig)
                children.Add(child);
        }

        for (int i = 0; i < children.Count; i++)
            children[i].SetParent(roomRig, true);
    }

    float EyeAboveRig()
    {
        if (head == null)
            return 0f;
        Transform origin = crouchRig != null ? crouchRig : transform;
        return head.position.y - origin.position.y;
    }

    void EnsureCrouchRig()
    {
        if (crouchRig != null || head == null)
            return;

        var rigObject = new GameObject("CrouchRig");
        crouchRig = rigObject.transform;
        crouchRig.SetParent(transform, false);
        crouchRig.localPosition = Vector3.zero;
        crouchRig.localRotation = Quaternion.identity;
        crouchRig.localScale = Vector3.one;

        Transform view = head.parent != null && head.parent != transform ? head.parent : head;
        if (view.parent == transform)
            view.SetParent(crouchRig, true);
        if (leftHand != null && leftHand.parent == transform)
            leftHand.SetParent(crouchRig, true);
        if (rightHand != null && rightHand.parent == transform)
            rightHand.SetParent(crouchRig, true);
        EnsureRoomRig();
    }

    bool RoomToStand()
    {
        float radius = Mathf.Max(0.05f, bodyRadius);
        float stand = VirtualStand();
        float low = MinCrouchEye;
        float extra = stand - low;
        if (extra <= 0.02f)
            return true;

        Vector3 bottom = transform.position + Vector3.up * (radius + skinWidth);
        float topHeight = Mathf.Max(low - radius, radius + skinWidth);
        Vector3 top = transform.position + Vector3.up * topHeight;
        return !CastBody(bottom, top, radius * 0.9f, Vector3.up, extra + skinWidth, out _);
    }

    void CapsuleEnds(out Vector3 bottom, out Vector3 top)
    {
        float radius = Mathf.Max(0.05f, bodyRadius);
        float height = Mathf.Max(bodyHeight, radius * 2f + 0.01f);
        bottom = transform.position + Vector3.up * (radius + skinWidth);
        top = transform.position + Vector3.up * (height - radius);
    }

    void CreatePreview()
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null)
            shader = Shader.Find("Sprites/Default");
        if (shader == null)
            shader = Shader.Find("Universal Render Pipeline/Lit");
        previewMaterial = shader != null ? new Material(shader) : null;
        if (previewMaterial != null)
            previewMaterial.hideFlags = HideFlags.DontSave;

        arcLine = CreateLine("ThrustArc", 0.035f);
        HidePreview();
    }

    LineRenderer CreateLine(string name, float width)
    {
        var go = new GameObject(name);
        go.hideFlags = HideFlags.DontSave;
        go.transform.SetParent(transform, false);
        var line = go.AddComponent<LineRenderer>();
        line.useWorldSpace = true;
        line.loop = false;
        line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        line.receiveShadows = false;
        line.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
        line.numCapVertices = 4;
        line.numCornerVertices = 2;
        line.widthMultiplier = width;
        line.positionCount = 0;
        if (previewMaterial != null)
            line.sharedMaterial = previewMaterial;
        line.enabled = false;
        return line;
    }

    void ApplyPreviewColor(Color color)
    {
        bool unlit = previewMaterial != null && previewMaterial.shader != null
            && previewMaterial.shader.name.IndexOf("Unlit", System.StringComparison.Ordinal) >= 0;
        Color vertex = unlit ? Color.white : color;
        if (previewMaterial != null)
        {
            if (previewMaterial.HasProperty("_BaseColor"))
                previewMaterial.SetColor("_BaseColor", color);
            if (previewMaterial.HasProperty("_Color"))
                previewMaterial.SetColor("_Color", color);
        }

        if (arcLine != null)
        {
            arcLine.startColor = vertex;
            arcLine.endColor = vertex;
        }

        if (wireMaterial != null)
        {
            Color wire = color;
            wire.a = 0.2f;
            if (wireMaterial.HasProperty("_BaseColor"))
                wireMaterial.SetColor("_BaseColor", wire);
            if (wireMaterial.HasProperty("_Color"))
                wireMaterial.SetColor("_Color", wire);
        }

        if (wireLines == null)
            return;

        for (int i = 0; i < wireLines.Length; i++)
        {
            if (wireLines[i] == null)
                continue;
            wireLines[i].startColor = vertex;
            wireLines[i].endColor = vertex;
        }
    }

    void ShowAvatarWire(Vector3 landing)
    {
        var avatar = GetComponent<Hd2Body>();
        if (avatar == null || avatar.body == null)
        {
            HideAvatarWire();
            return;
        }

        var skin = avatar.body.GetComponentInChildren<SkinnedMeshRenderer>(true);
        var shaped = avatar.body.GetComponentInChildren<MeshRenderer>(true);
        if ((skin != null && skin.sharedMesh != null) || (shaped != null && shaped.enabled))
        {
            ShowSkinnedGhost(avatar.body, landing);
            return;
        }

        if (wireParts == null || wireParts.Length == 0)
            wireParts = avatar.body.GetComponentsInChildren<MeshFilter>(true);

        int needed = 0;
        for (int i = 0; i < wireParts.Length; i++)
        {
            MeshFilter part = wireParts[i];
            if (part != null && part.sharedMesh != null && part.gameObject.activeInHierarchy)
                needed += 12;
        }

        EnsureWireLines(needed);
        Vector3 delta = landing - transform.position;
        int line = 0;
        for (int i = 0; i < wireParts.Length; i++)
        {
            MeshFilter part = wireParts[i];
            if (part == null || part.sharedMesh == null || !part.gameObject.activeInHierarchy)
                continue;

            WriteBoxCorners(part.sharedMesh.bounds);
            Matrix4x4 toWorld = part.transform.localToWorldMatrix;
            for (int c = 0; c < wireCorners.Length; c++)
                wireCorners[c] = toWorld.MultiplyPoint3x4(wireCorners[c]) + delta;

            for (int e = 0; e < boxEdges.Length; e += 2)
            {
                LineRenderer edge = wireLines[line++];
                edge.enabled = true;
                edge.positionCount = 2;
                edge.SetPosition(0, wireCorners[boxEdges[e]]);
                edge.SetPosition(1, wireCorners[boxEdges[e + 1]]);
            }
        }

        for (int i = line; i < wireLines.Length; i++)
            wireLines[i].enabled = false;
    }

    void ShowSkinnedGhost(Transform source, Vector3 landing)
    {
        if (!EnsureGhost(source))
        {
            HideAvatarWire();
            return;
        }

        if (wireLines != null)
        {
            for (int i = 0; i < wireLines.Length; i++)
            {
                if (wireLines[i] != null)
                    wireLines[i].enabled = false;
            }
        }

        // Crouching keeps the head on the headset and drops the body root under the floor.
        // Shift from the planted feet so the preview stands on the landing.
        var avatar = source.GetComponentInParent<Hd2Body>();
        float sole = avatar != null ? avatar.SoleHeight() : source.position.y;
        Vector3 delta = landing - source.position;
        delta.y = landing.y - sole;
        thrustGhost.SetActive(true);
        CopyPose(source, thrustGhost.transform, delta);
        if (avatar != null)
            ShowHeldGhost(avatar, delta);
    }

    void ShowHeldGhost(Hd2Body avatar, Vector3 delta)
    {
        if (wireMaterial == null)
            return;

        heldScan.Clear();
        AppendHeldRenderers(avatar.leftHand);
        AppendHeldRenderers(avatar.rightHand);
        if (!HeldSetMatches())
            RebuildHeldGhost();

        if (heldGhostRoot != null)
            heldGhostRoot.SetActive(true);

        for (int i = 0; i < heldSources.Length; i++)
        {
            Renderer source = heldSources[i];
            Transform clone = heldClones[i];
            if (source == null || clone == null)
                continue;
            if (source is SkinnedMeshRenderer skin)
                PoseSkinnedWire(skin, clone, i);
            clone.SetPositionAndRotation(source.transform.position + delta, source.transform.rotation);
            // BakeMesh already writes the transform scale into the vertices. Applying it
            // again shrinks the launcher toward its pivot and pulls it off the hand.
            clone.localScale = source is SkinnedMeshRenderer ? Vector3.one : source.transform.lossyScale;
        }
    }

    void AppendHeldRenderers(Transform hand)
    {
        if (hand == null)
            return;

        heldScratch.Clear();
        hand.GetComponentsInChildren(false, heldScratch);
        for (int i = 0; i < heldScratch.Count; i++)
        {
            MeshRenderer renderer = heldScratch[i];
            if (renderer == null || !renderer.enabled || renderer.name == "MuzzleFlash")
                continue;
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable)
                continue;
            heldScan.Add(renderer);
        }

        skinScratch.Clear();
        hand.GetComponentsInChildren(false, skinScratch);
        for (int i = 0; i < skinScratch.Count; i++)
        {
            SkinnedMeshRenderer skin = skinScratch[i];
            if (skin == null || !skin.enabled || skin.sharedMesh == null || !skin.sharedMesh.isReadable)
                continue;
            heldScan.Add(skin);
        }
    }

    bool HeldSetMatches()
    {
        if (heldScan.Count != heldSources.Length)
            return false;
        for (int i = 0; i < heldScan.Count; i++)
        {
            if (heldScan[i] != heldSources[i])
                return false;
        }

        return true;
    }

    void RebuildHeldGhost()
    {
        ClearHeldGhost();
        if (heldScan.Count == 0 || wireMaterial == null)
            return;

        heldGhostRoot = new GameObject("ThrustHeldGhost");
        heldGhostRoot.hideFlags = HideFlags.DontSave;
        heldSources = heldScan.ToArray();
        heldClones = new Transform[heldSources.Length];
        heldBakes = new Mesh[heldSources.Length];
        heldRemaps = new int[heldSources.Length][];
        heldWireVerts = new Vector3[heldSources.Length][];
        for (int i = 0; i < heldSources.Length; i++)
        {
            Renderer source = heldSources[i];
            Mesh sourceMesh = source is SkinnedMeshRenderer skin
                ? skin.sharedMesh
                : source.GetComponent<MeshFilter>().sharedMesh;
            var copy = new GameObject(source.name + " Wire");
            copy.hideFlags = HideFlags.DontSave;
            copy.transform.SetParent(heldGhostRoot.transform, false);
            var filter = copy.AddComponent<MeshFilter>();
            filter.sharedMesh = MakeWireMesh(sourceMesh);
            var renderer = copy.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = wireMaterial;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            heldClones[i] = copy.transform;
            if (source is SkinnedMeshRenderer)
            {
                var bake = new Mesh();
                bake.hideFlags = HideFlags.DontSave;
                heldBakes[i] = bake;
                heldRemaps[i] = sourceMesh.triangles;
                heldWireVerts[i] = new Vector3[heldRemaps[i].Length];
            }
        }
    }

    void ClearHeldGhost()
    {
        if (heldGhostRoot != null)
        {
            var filters = heldGhostRoot.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < filters.Length; i++)
            {
                Mesh mesh = filters[i].sharedMesh;
                if (mesh != null && (mesh.hideFlags & HideFlags.DontSave) != 0)
                    Destroy(mesh);
            }

            Destroy(heldGhostRoot);
        }

        for (int i = 0; i < heldBakes.Length; i++)
        {
            if (heldBakes[i] != null)
                Destroy(heldBakes[i]);
        }

        heldGhostRoot = null;
        heldSources = System.Array.Empty<Renderer>();
        heldClones = System.Array.Empty<Transform>();
        heldBakes = System.Array.Empty<Mesh>();
        heldRemaps = System.Array.Empty<int[]>();
        heldWireVerts = System.Array.Empty<Vector3[]>();
    }

    void PoseSkinnedWire(SkinnedMeshRenderer skin, Transform clone, int index)
    {
        Mesh bake = index < heldBakes.Length ? heldBakes[index] : null;
        MeshFilter filter = clone.GetComponent<MeshFilter>();
        if (bake == null || filter == null || filter.sharedMesh == null || skin.sharedMesh == null)
            return;

        skin.BakeMesh(bake, false);
        bake.GetVertices(bakeScratch);
        int[] remap = heldRemaps[index];
        Vector3[] wireVerts = heldWireVerts[index];
        int posed = bakeScratch.Count;
        for (int i = 0; i < wireVerts.Length; i++)
        {
            int src = remap[i];
            wireVerts[i] = src >= 0 && src < posed ? bakeScratch[src] : Vector3.zero;
        }

        filter.sharedMesh.vertices = wireVerts;
        filter.sharedMesh.RecalculateBounds();
    }

    bool EnsureGhost(Transform source)
    {
        if (thrustGhost != null)
            return wireMaterial != null;

        Material sourceMaterial = Resources.Load<Material>("WireAvatar");
        Shader shader = sourceMaterial != null ? sourceMaterial.shader : Shader.Find("HD2/WireAvatar");
        bool hasSkin = source.GetComponentInChildren<SkinnedMeshRenderer>(true) != null;
        bool hasMesh = source.GetComponentInChildren<MeshRenderer>(true) != null;
        if (shader == null || (!hasSkin && !hasMesh))
            return false;

        thrustGhost = Instantiate(source.gameObject);
        thrustGhost.name = "ThrustAvatarGhost";
        thrustGhost.hideFlags = HideFlags.DontSave;
        thrustGhost.transform.SetParent(null, true);
        Hd2RobotCleanup.StripImportedDevices(thrustGhost);

        var cones = thrustGhost.GetComponentsInChildren<Hd2VisionCone>(true);
        for (int i = 0; i < cones.Length; i++)
        {
            if (cones[i] != null)
                Destroy(cones[i].gameObject);
        }
        var colliders = thrustGhost.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < colliders.Length; i++)
            Destroy(colliders[i]);
        var bodies = thrustGhost.GetComponentsInChildren<Rigidbody>(true);
        for (int i = 0; i < bodies.Length; i++)
            Destroy(bodies[i]);
        var animators = thrustGhost.GetComponentsInChildren<Animator>(true);
        for (int i = 0; i < animators.Length; i++)
            animators[i].enabled = false;

        wireMaterial = sourceMaterial != null ? new Material(sourceMaterial) : new Material(shader);
        wireMaterial.hideFlags = HideFlags.DontSave;

        var skins = thrustGhost.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        for (int i = 0; i < skins.Length; i++)
        {
            SkinnedMeshRenderer skin = skins[i];
            if (skin.sharedMesh != null && skin.sharedMesh.isReadable)
                skin.sharedMesh = MakeWireMesh(skin.sharedMesh);
            skin.sharedMaterials = new Material[] { wireMaterial };
            skin.updateWhenOffscreen = true;
            skin.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            skin.receiveShadows = false;
        }

        var filters = thrustGhost.GetComponentsInChildren<MeshFilter>(true);
        for (int i = 0; i < filters.Length; i++)
        {
            MeshFilter filter = filters[i];
            var renderer = filter.GetComponent<MeshRenderer>();
            if (renderer == null)
                continue;
            if (filter.sharedMesh != null && filter.sharedMesh.isReadable)
                filter.sharedMesh = MakeWireMesh(filter.sharedMesh);
            renderer.sharedMaterials = new Material[] { wireMaterial };
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        thrustGhost.SetActive(false);
        ghostRenderers = thrustGhost.GetComponentsInChildren<Renderer>(true);
        return true;
    }

    void CullPreviewToOwner(ScriptableRenderContext context, Camera camera)
    {
        SetPreviewForcedOff(camera != OwnerCamera());
    }

    void RestorePreviewAfterCamera(ScriptableRenderContext context, Camera camera)
    {
        SetPreviewForcedOff(false);
    }

    Camera OwnerCamera()
    {
        if (ownerCamera == null)
            ownerCamera = GetComponentInChildren<Camera>();
        return ownerCamera;
    }

    void SetPreviewForcedOff(bool off)
    {
        if (arcLine != null)
            arcLine.forceRenderingOff = off;
        if (wireLines != null)
        {
            for (int i = 0; i < wireLines.Length; i++)
            {
                if (wireLines[i] != null)
                    wireLines[i].forceRenderingOff = off;
            }
        }

        for (int i = 0; i < ghostRenderers.Length; i++)
        {
            if (ghostRenderers[i] != null)
                ghostRenderers[i].forceRenderingOff = off;
        }

        for (int i = 0; i < heldClones.Length; i++)
        {
            if (heldClones[i] == null)
                continue;
            var renderer = heldClones[i].GetComponent<Renderer>();
            if (renderer != null)
                renderer.forceRenderingOff = off;
        }

        var meter = GetComponent<Hd2ThrustMeter>();
        if (meter != null)
            meter.SetOwnerOnly(!off);
    }

    static Mesh MakeWireMesh(Mesh source)
    {
        Vector3[] srcVerts = source.vertices;
        Vector3[] srcNormals = source.normals;
        BoneWeight[] srcWeights = source.boneWeights;
        int[] tris = source.triangles;
        int count = tris.Length;
        var verts = new Vector3[count];
        var normals = new Vector3[count];
        var uvs = new Vector2[count];
        var weights = new BoneWeight[count];
        var indices = new int[count];
        bool hasNormals = srcNormals != null && srcNormals.Length == srcVerts.Length;
        bool hasWeights = srcWeights != null && srcWeights.Length == srcVerts.Length;
        for (int i = 0; i < count; i++)
        {
            int sourceIndex = tris[i];
            verts[i] = srcVerts[sourceIndex];
            if (hasNormals)
                normals[i] = srcNormals[sourceIndex];
            if (hasWeights)
                weights[i] = srcWeights[sourceIndex];
            int corner = i % 3;
            uvs[i] = corner == 0 ? new Vector2(1f, 0f) : corner == 1 ? new Vector2(0f, 1f) : Vector2.zero;
            indices[i] = i;
        }

        var mesh = new Mesh();
        mesh.name = source.name + " Wire";
        mesh.hideFlags = HideFlags.DontSave;
        if (count > 65535)
            mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        mesh.vertices = verts;
        if (hasNormals)
            mesh.normals = normals;
        mesh.uv = uvs;
        if (hasWeights)
            mesh.boneWeights = weights;
        if (source.bindposes != null && source.bindposes.Length > 0)
            mesh.bindposes = source.bindposes;
        mesh.triangles = indices;
        return mesh;
    }

    static void CopyPose(Transform source, Transform dest, Vector3 delta)
    {
        dest.SetPositionAndRotation(source.position + delta, source.rotation);
        dest.localScale = source.lossyScale;
        int count = Mathf.Min(source.childCount, dest.childCount);
        for (int i = 0; i < count; i++)
            CopyLocal(source.GetChild(i), dest.GetChild(i));
    }

    static void CopyLocal(Transform source, Transform dest)
    {
        dest.localPosition = source.localPosition;
        dest.localRotation = source.localRotation;
        dest.localScale = source.localScale;
        int count = Mathf.Min(source.childCount, dest.childCount);
        for (int i = 0; i < count; i++)
            CopyLocal(source.GetChild(i), dest.GetChild(i));
    }

    void ShowBoneWire(Transform[] bones, Vector3 landing)
    {
        int needed = 0;
        for (int i = 0; i < bones.Length; i++)
        {
            Transform bone = bones[i];
            if (bone != null && bone.parent != null && System.Array.IndexOf(bones, bone.parent) >= 0)
                needed++;
        }

        EnsureWireLines(needed);
        Vector3 delta = landing - transform.position;
        int line = 0;
        for (int i = 0; i < bones.Length; i++)
        {
            Transform bone = bones[i];
            if (bone == null || bone.parent == null || System.Array.IndexOf(bones, bone.parent) < 0)
                continue;

            LineRenderer edge = wireLines[line++];
            edge.enabled = true;
            edge.positionCount = 2;
            edge.SetPosition(0, bone.parent.position + delta);
            edge.SetPosition(1, bone.position + delta);
        }

        for (int i = line; i < wireLines.Length; i++)
            wireLines[i].enabled = false;
    }

    void WriteBoxCorners(Bounds bounds)
    {
        Vector3 min = bounds.min;
        Vector3 max = bounds.max;
        wireCorners[0] = new Vector3(min.x, min.y, min.z);
        wireCorners[1] = new Vector3(max.x, min.y, min.z);
        wireCorners[2] = new Vector3(max.x, max.y, min.z);
        wireCorners[3] = new Vector3(min.x, max.y, min.z);
        wireCorners[4] = new Vector3(min.x, min.y, max.z);
        wireCorners[5] = new Vector3(max.x, min.y, max.z);
        wireCorners[6] = new Vector3(max.x, max.y, max.z);
        wireCorners[7] = new Vector3(min.x, max.y, max.z);
    }

    void EnsureWireLines(int count)
    {
        if (wireLines != null && wireLines.Length >= count)
            return;

        int previous = wireLines != null ? wireLines.Length : 0;
        var next = new LineRenderer[Mathf.Max(count, 12)];
        for (int i = 0; i < previous; i++)
            next[i] = wireLines[i];
        for (int i = previous; i < next.Length; i++)
        {
            LineRenderer edge = CreateLine("ThrustAvatarWire" + i, 0.007f);
            edge.numCapVertices = 0;
            edge.numCornerVertices = 0;
            next[i] = edge;
        }

        wireLines = next;
    }

    void HideAvatarWire()
    {
        if (thrustGhost != null)
            thrustGhost.SetActive(false);
        if (heldGhostRoot != null)
            heldGhostRoot.SetActive(false);
        if (wireLines == null)
            return;
        for (int i = 0; i < wireLines.Length; i++)
        {
            if (wireLines[i] != null)
                wireLines[i].enabled = false;
        }
    }

    void HidePreview()
    {
        if (arcLine != null)
            arcLine.enabled = false;
        HideAvatarWire();
        var meter = GetComponent<Hd2ThrustMeter>();
        if (meter != null)
            meter.Hide();
    }
}
