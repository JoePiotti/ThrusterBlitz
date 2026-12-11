using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;

/// <summary>
/// The head follows the headset. The body yaw stays put until the head is more
/// than bodyFollowAngle degrees off, then it turns to stay at that limit.
/// Legs walk along the stick direction and stand sideways on a rail.
/// The avatar stands 1.9 m with straight legs and never changes scale.
/// Knees bend so the head meets the headset, down to 1.7 m for a shorter player,
/// and farther while the squat button is held, until the butt is just above the feet.
/// </summary>
[DefaultExecutionOrder(200)]
public class Hd2Body : MonoBehaviour
{
    public Transform head;
    public Transform body;
    public Transform leftHand;
    public Transform rightHand;

    public Transform upperArmL;
    public Transform forearmL;
    public Transform handL;
    public Transform upperArmR;
    public Transform forearmR;
    public Transform handR;
    [Tooltip("Meters to shift the body behind the headset so the chest does not block looking down.")]
    public float bodyBackOffset = 0.2f;
    [Tooltip("Extra rotation applied before the body yaws with the headset. The blockout robot needs -90 on X.")]
    public Vector3 bodyRestEuler = new Vector3(-90f, 0f, 0f);
    [Tooltip("Scale the whole skinned body so the head stays with the headset. Blockout legs scale on their own.")]
    public bool scaleWholeBody;
    [Tooltip("Bend of a finger, in degrees, when the trigger or grip is fully pulled and the hand is empty.")]
    public float fingerCurlDegrees = 65f;
    [Tooltip("Index curl while a gun is held. The finger stays on the trigger instead of following the pull.")]
    public float armedIndexCurl = 0.4f;
    [Tooltip("Index curl on the pistol. Lower keeps that finger extended onto the trigger.")]
    public float pistolIndexCurl = 0.45f;
    [Tooltip("Curl of the other three fingers around the pistol grip.")]
    public float pistolGripCurl = 1.25f;
    [Tooltip("Degrees the gun trigger swings at a full pull.")]
    public float gunTriggerDegrees = 25f;
    [Tooltip("The body starts turning once the head is this far off to either side.")]
    public float bodyFollowAngle = 30f;
    [Tooltip("How fast the walk cycle plays, in steps per meter.")]
    public float walkStepRate = 1.6f;
    [Tooltip("No longer shortens the forearm. Forearms rest at the model's full length.")]
    public float armReachScale = 0.6f;
    [Tooltip("Longest the forearm may grow, as a multiple of the model length, after the arm is fully straight and the hand is still farther out.")]
    public float forearmMaxStretch = 2.5f;
    [Tooltip("Drag these in the prefab. They are not skinned, so the arm mesh stays put. Play mode swings the arm around them.")]
    public Transform shoulderPivotL;
    [Tooltip("Drag these in the prefab. They are not skinned, so the arm mesh stays put. Play mode swings the arm around them.")]
    public Transform shoulderPivotR;
    [Tooltip("Where the end of the left forearm should meet the gun. Drag this while the game is stopped.")]
    public Transform gripPivotL;
    [Tooltip("Where the end of the right forearm should meet the gun. Drag this while the game is stopped.")]
    public Transform gripPivotR;
    [Tooltip("Decimated left-hand mesh spawned on Hand.L.")]
    public GameObject handMeshLeftPrefab;
    [Tooltip("Decimated right-hand mesh spawned on Hand.R.")]
    public GameObject handMeshRightPrefab;
    [Tooltip("The Muzzle's angle relative to the controller on every held gun: its forward is where shots go, its up is the top of the gun. " +
             "Taken from the SMG as it was held correctly. Rotate a gun's Muzzle about its forward to fix that gun's roll.")]
    public Vector3 muzzleInController = new Vector3(90f, 0f, 0f);
    [Tooltip("Meters to raise every held gun along the controller's up, after its fist is centered on the controller. " +
             "The controller's tracked point sits above the middle of a real fist; raise this if guns look low.")]
    public float gripRaise = 0.04f;
    [Tooltip("Extra euler rotation applied after the grip Wrist aim on the left hand mesh.")]
    public Vector3 handMeshEulerOffsetL;
    [Tooltip("Extra euler rotation applied after the grip Wrist aim on the right hand mesh.")]
    public Vector3 handMeshEulerOffsetR;

    Transform hips;
    Transform neck;
    Transform thighL;
    Transform thighR;
    Transform footL;
    Transform footR;
    ParticleSystem sparkL;
    ParticleSystem sparkR;
    Transform[] chainL;
    Transform[] chainR;
    Vector3 restHipsLocal;
    float restNeckAboveHip;
    float restFootOffset;
    int thighAxisL = 1;
    int thighAxisR = 1;
    bool posed;
    bool fingersCached;
    bool poseReady;
    bool bodyYawReady;
    float bodyYawOffset;
    float gait;
    float gaitWeight;
    Hd2Locomotion locomotion;
    Transform neckBone;
    Transform headBone;
    Transform shinL;
    Transform shinR;
    Transform toeL;
    Transform toeR;
    Quaternion restNeck = Quaternion.identity;
    Quaternion restHead = Quaternion.identity;
    Quaternion restThighL = Quaternion.identity;
    Quaternion restThighR = Quaternion.identity;
    Quaternion restShinL = Quaternion.identity;
    Quaternion restShinR = Quaternion.identity;
    Quaternion restFootL = Quaternion.identity;
    Quaternion restFootR = Quaternion.identity;
    Quaternion restToeL = Quaternion.identity;
    Quaternion restToeR = Quaternion.identity;
    float standingBodyScale = 1f;
    readonly List<Finger> fingers = new List<Finger>();
    readonly Dictionary<Transform, Quaternion> fingerRest = new Dictionary<Transform, Quaternion>();
    readonly Dictionary<Transform, Vector3> fingerHinge = new Dictionary<Transform, Vector3>();
    readonly Dictionary<Transform, Quaternion> triggerRest = new Dictionary<Transform, Quaternion>();
    readonly Dictionary<Transform, Vector3> triggerRestPos = new Dictionary<Transform, Vector3>();
    readonly Dictionary<Transform, Vector3> triggerHinge = new Dictionary<Transform, Vector3>();
    readonly Dictionary<Transform, Vector3> fingerAxis = new Dictionary<Transform, Vector3>();
    readonly Dictionary<Transform, Vector3> palmAxis = new Dictionary<Transform, Vector3>();
    readonly Dictionary<Transform, Vector3> lengthAxis = new Dictionary<Transform, Vector3>();
    readonly Dictionary<Transform, Vector3> indexSpread = new Dictionary<Transform, Vector3>();
    Hd2GripHand gripHandL;
    Hd2GripHand gripHandR;
    // Empty children of the forearms where the hand bones used to sit. The hand bones
    // themselves are moved under the body so forearm stretch can never skew them.
    Transform armEndL;
    Transform armEndR;
    bool handsDetached;
    InputAction leftTrigger;
    InputAction leftGrip;
    InputAction rightTrigger;
    InputAction rightGrip;
    static readonly List<XRDisplaySubsystem> displays = new List<XRDisplaySubsystem>();
    Transform handVisualL;
    Transform handVisualR;
    Transform cachedGunL;
    Transform cachedGunR;
    Transform cachedWristL;
    Transform cachedWristR;
    bool handVisualsReady;

    void Awake()
    {
        if (GetComponent<Hd2Health>() == null)
            gameObject.AddComponent<Hd2Health>();
        if (GetComponent<Hd2ThrustMeter>() == null)
            gameObject.AddComponent<Hd2ThrustMeter>();
        if (GetComponent<Hd2ControlMap>() == null)
            gameObject.AddComponent<Hd2ControlMap>();
        gripControls = GetComponent<Hd2ControlMap>();
        gripControls.Changed += OnControlsChanged;
        if (GetComponent<Hd2UserMenu>() == null)
            gameObject.AddComponent<Hd2UserMenu>();
        if (GetComponent<Hd2PlayerDeath>() == null)
            gameObject.AddComponent<Hd2PlayerDeath>();
        if (body != null)
        {
            var animators = body.GetComponentsInChildren<Animator>(true);
            for (int i = 0; i < animators.Length; i++)
                animators[i].enabled = false;
            Hd2RobotCleanup.StripImportedDevices(body.gameObject);
            Hd2PracticeBot.FitHitboxes(body);
        }

        leftTrigger = FingerAxis("LeftHand", "trigger");
        leftGrip = FingerAxis("LeftHand", "grip");
        rightTrigger = FingerAxis("RightHand", "trigger");
        rightGrip = FingerAxis("RightHand", "grip");
    }

    Hd2ControlMap gripControls;
    float appliedGripAngle;

    // A new grip angle re-seats the guns already in hand on the next frame.
    void OnControlsChanged()
    {
        if (gripControls == null || Mathf.Approximately(gripControls.GripAngle, appliedGripAngle))
            return;
        appliedGripAngle = gripControls.GripAngle;
        centeredGunL = null;
        centeredGunR = null;
    }

    void OnDestroy()
    {
        if (gripControls != null)
            gripControls.Changed -= OnControlsChanged;
        Dispose(ref leftTrigger);
        Dispose(ref leftGrip);
        Dispose(ref rightTrigger);
        Dispose(ref rightGrip);
        DestroySpark(sparkL);
        DestroySpark(sparkR);
    }

    static InputAction FingerAxis(string node, string control)
    {
        var action = new InputAction("Hd2Finger" + node + control, InputActionType.Value, expectedControlType: "Axis");
        action.AddBinding("<XRController>{" + node + "}/" + control);
        action.Enable();
        return action;
    }

    bool shoulderPivotApplied;

    void ApplyShoulderPivots()
    {
        if (shoulderPivotApplied)
            return;
        if (shoulderPivotL == null && shoulderPivotR == null)
        {
            shoulderPivotApplied = true;
            return;
        }

        var skin = body.GetComponentInChildren<SkinnedMeshRenderer>();
        if (skin == null || skin.sharedMesh == null || upperArmL == null || upperArmR == null)
            return;

        Vector3 scale = body.localScale;
        body.localScale = Vector3.one;
        Vector3 leftPivot = shoulderPivotL != null ? shoulderPivotL.position : upperArmL.position;
        Vector3 rightPivot = shoulderPivotR != null ? shoulderPivotR.position : upperArmR.position;
        var mesh = Instantiate(skin.sharedMesh);
        mesh.name = skin.sharedMesh.name + " Pivot";
        var poses = mesh.bindposes;
        var bones = skin.bones;
        ShiftPivot(upperArmL, leftPivot, bones, poses);
        ShiftPivot(upperArmR, rightPivot, bones, poses);
        mesh.bindposes = poses;
        skin.sharedMesh = mesh;
        body.localScale = scale;
        shoulderPivotApplied = true;
    }

    static void ShiftPivot(Transform bone, Vector3 worldPivot, Transform[] bones, Matrix4x4[] poses)
    {
        if (bone == null || bone.parent == null)
            return;

        Vector3 worldDelta = worldPivot - bone.position;
        if (worldDelta.sqrMagnitude < 0.0000001f)
            return;

        int index = -1;
        for (int i = 0; i < bones.Length; i++)
        {
            if (bones[i] == bone)
            {
                index = i;
                break;
            }
        }

        if (index < 0)
            return;

        int childCount = bone.childCount;
        var childPositions = new Vector3[childCount];
        var childRotations = new Quaternion[childCount];
        for (int i = 0; i < childCount; i++)
        {
            Transform child = bone.GetChild(i);
            childPositions[i] = child.position;
            childRotations[i] = child.rotation;
        }

        Matrix4x4 oldWorld = bone.localToWorldMatrix;
        bone.localPosition += bone.parent.InverseTransformVector(worldDelta);
        Matrix4x4 newWorld = bone.localToWorldMatrix;
        poses[index] = newWorld.inverse * oldWorld * poses[index];
        for (int i = 0; i < childCount; i++)
            bone.GetChild(i).SetPositionAndRotation(childPositions[i], childRotations[i]);
    }

    void LateUpdate()
    {
        if (head == null || body == null)
            return;

        Vector3 look = Vector3.ProjectOnPlane(head.forward, Vector3.up);
        Vector3 feet = new Vector3(head.position.x, transform.position.y, head.position.z);
        if (look.sqrMagnitude > 0.0001f)
            feet -= look.normalized * bodyBackOffset;
        body.position = feet;

        UpdateBodyYaw(look);

        EnsureBones();
        ApplyShoulderPivots();
        if (!fingersCached)
            CacheFingers();
        if (!poseReady)
            CachePoseRest();
        var skins = body.GetComponentsInChildren<SkinnedMeshRenderer>();
        for (int i = 0; i < skins.Length; i++)
            skins[i].updateWhenOffscreen = true;
        if (CrouchAmount() > 0.001f || HeadDrop() > 0.02f)
            FitCrouchBody();
        else if (scaleWholeBody)
        {
            FitWholeBodyToHead();
            standingBodyScale = body.localScale.y;
        }
        else
            FitLegsToHead();
        SolveArmChain(chainL, upperArmL, forearmL, handL, leftHand, -1f);
        SolveArmChain(chainR, upperArmR, forearmR, handR, rightHand, 1f);
        PoseHead(look);
        PoseLegs();
        PointToesInAir(locomotion != null && locomotion.IsInAir && !locomotion.IsGrinding);
        UpdateGrindSparks();
    }

    void UpdateBodyYaw(Vector3 look)
    {
        Vector3 rootForward = Vector3.ProjectOnPlane(transform.forward, Vector3.up);
        if (look.sqrMagnitude < 0.0001f || rootForward.sqrMagnitude < 0.0001f)
            return;

        float headOffset = Vector3.SignedAngle(rootForward, look, Vector3.up);
        if (!bodyYawReady)
        {
            bodyYawOffset = headOffset;
            bodyYawReady = true;
        }

        float gap = Mathf.DeltaAngle(bodyYawOffset, headOffset);
        if (Mathf.Abs(gap) > bodyFollowAngle)
            bodyYawOffset = headOffset - Mathf.Sign(gap) * bodyFollowAngle;

        body.localRotation = Quaternion.Euler(0f, bodyYawOffset, 0f) * Quaternion.Euler(bodyRestEuler);
    }

    void CachePoseRest()
    {
        if (headBone == null || thighL == null || thighR == null || shinL == null || shinR == null)
            return;

        restHead = headBone.localRotation;
        if (neckBone != null)
            restNeck = neckBone.localRotation;
        restThighL = thighL.localRotation;
        restThighR = thighR.localRotation;
        restShinL = shinL.localRotation;
        restShinR = shinR.localRotation;
        if (footL != null)
            restFootL = footL.localRotation;
        if (footR != null)
            restFootR = footR.localRotation;
        if (toeL != null)
            restToeL = toeL.localRotation;
        if (toeR != null)
            restToeR = toeR.localRotation;
        poseReady = true;
    }

    void PoseHead(Vector3 look)
    {
        if (!poseReady || headBone == null)
            return;

        Vector3 rootForward = Vector3.ProjectOnPlane(transform.forward, Vector3.up);
        if (look.sqrMagnitude < 0.0001f || rootForward.sqrMagnitude < 0.0001f)
            return;

        float headOffset = Vector3.SignedAngle(rootForward, look, Vector3.up);
        float yaw = Mathf.DeltaAngle(bodyYawOffset, headOffset);
        float pitch = -Mathf.Asin(Mathf.Clamp(head.forward.y, -1f, 1f)) * Mathf.Rad2Deg;
        ApplyLook(neckBone, restNeck, yaw * 0.35f, pitch * 0.35f);
        ApplyLook(headBone, restHead, yaw * 0.65f, pitch * 0.65f);
    }

    void ApplyLook(Transform bone, Quaternion rest, float yaw, float pitch)
    {
        if (bone == null)
            return;

        bone.localRotation = rest;
        Quaternion offset = Quaternion.AngleAxis(yaw, Vector3.up) * Quaternion.AngleAxis(pitch, body.right);
        bone.rotation = offset * bone.rotation;
    }

    void PoseLegs()
    {
        if (!poseReady)
            return;
        if (locomotion == null)
            locomotion = GetComponent<Hd2Locomotion>();
        if (locomotion == null)
            return;

        if (locomotion.CrouchAmount > 0.001f || HeadDrop() > 0.02f)
        {
            ClearHangStretch();
            if (locomotion.IsAirborne || locomotion.IsGrinding)
                gaitWeight = 0f;
            else
                AdvanceWalkGait(out stepStride);
            PoseSquat();
            return;
        }

        Vector3 rail = locomotion.GrindDirection;
        if (locomotion.IsGrinding && rail.sqrMagnitude > 0.0001f)
        {
            ClearHangStretch();
            gaitWeight = 0f;
            PoseSkate(rail);
            return;
        }

        if (locomotion.IsInAir)
        {
            gaitWeight = 0f;
            PoseHang();
            return;
        }

        ClearHangStretch();

        if (!AdvanceWalkGait(out Vector3 stride))
        {
            ResetLegs();
            return;
        }

        // Side steps swing the legs across each other; keep the trailing leg in front and the
        // leading one behind so they cross instead of passing through.
        Vector3 cross = walkForward * (StrafeCrossDepth * walkSideStep * gaitWeight);
        PoseWalkLeg(thighL, shinL, footL, toeL, restThighL, restShinL, restFootL, Mathf.Sin(gait), Mathf.Max(0f, Mathf.Cos(gait)), stride, cross);
        PoseWalkLeg(thighR, shinR, footR, toeR, restThighR, restShinR, restFootR, Mathf.Sin(gait + Mathf.PI), Mathf.Max(0f, Mathf.Cos(gait + Mathf.PI)), stride, -cross);
    }

    const float StrafeCrossDepth = 0.22f;
    Vector3 stepStride;
    Vector3 walkForward = Vector3.forward;
    float walkSideStep;

    bool AdvanceWalkGait(out Vector3 stride)
    {
        stride = Vector3.forward;
        stepStride = Vector3.zero;
        Vector3 move = locomotion.PlanarVelocity;
        move.y = 0f;
        float speed = move.magnitude;
        float target = speed > 0.25f ? 1f : 0f;
        gaitWeight = Mathf.MoveTowards(gaitWeight, target, Time.deltaTime * 5f);
        if (gaitWeight <= 0.001f)
            return false;

        Vector3 bodyForward = Vector3.ProjectOnPlane(body.forward, Vector3.up);
        if (bodyForward.sqrMagnitude < 0.0001f)
            bodyForward = Vector3.forward;
        bodyForward.Normalize();
        Vector3 bodyRight = Vector3.Cross(Vector3.up, bodyForward);
        float forward = Vector3.Dot(move, bodyForward);
        float strafe = Vector3.Dot(move, bodyRight);
        walkForward = bodyForward;
        walkSideStep = speed > 0.01f ? Mathf.Clamp(strafe / speed, -1f, 1f) : 0f;
        // Backing up plays the forward step in reverse. Feet stay pointed forward.
        bool backward = forward < 0f;
        stride = bodyForward * Mathf.Abs(forward) + bodyRight * strafe;
        if (stride.sqrMagnitude < 0.0001f)
            stride = bodyForward;
        else
            stride.Normalize();

        float sideShare = speed > 0.01f ? Mathf.Clamp01(Mathf.Abs(strafe) / speed) : 0f;
        stride *= Mathf.Lerp(1f, 1.85f, sideShare);

        gait += (backward ? -speed : speed) * walkStepRate * Time.deltaTime;
        stepStride = stride;
        return true;
    }

    bool legsHung;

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

    void PoseHang()
    {
        PoseHangLeg(thighL, shinL, footL, restThighL, restShinL, restFootL);
        PoseHangLeg(thighR, shinR, footR, restThighR, restShinR, restFootR);
        legsHung = true;
    }

    void PoseHangLeg(
        Transform thigh,
        Transform shin,
        Transform foot,
        Quaternion thighRest,
        Quaternion shinRest,
        Quaternion footRest)
    {
        SetLocal(thigh, thighRest);
        SetLocal(shin, shinRest);
        SetLocal(foot, footRest);
        if (thigh == null || shin == null)
            return;

        Vector3 thighDir = shin.position - thigh.position;
        AimBone(thigh, thighDir, Vector3.down);
        if (foot == null)
            return;

        Vector3 shinDir = foot.position - shin.position;
        AimBone(shin, shinDir, Vector3.down);
        SetLocal(foot, footRest);
        SetAxisScale(thigh, LengthAxis(thigh, shin), 1.15f);
        SetAxisScale(shin, LengthAxis(shin, foot), 1.15f);
    }

    void ClearHangStretch()
    {
        if (!legsHung)
            return;

        if (thighL != null)
            thighL.localScale = Vector3.one;
        if (thighR != null)
            thighR.localScale = Vector3.one;
        if (shinL != null)
            shinL.localScale = Vector3.one;
        if (shinR != null)
            shinR.localScale = Vector3.one;
        legsHung = false;
    }

    void ResetLegs()
    {
        SetLocal(thighL, restThighL);
        SetLocal(thighR, restThighR);
        SetLocal(shinL, restShinL);
        SetLocal(shinR, restShinR);
        SetLocal(footL, restFootL);
        SetLocal(footR, restFootR);
    }

    static void SetLocal(Transform bone, Quaternion rest)
    {
        if (bone != null)
            bone.localRotation = rest;
    }

    void PoseWalkLeg(
        Transform thigh,
        Transform shin,
        Transform foot,
        Transform toe,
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

        float amount = 0.5f * gaitWeight;
        Vector3 thighDir = shin.position - thigh.position;
        Vector3 thighAim = Vector3.down + stride * cycle * amount + cross;
        AimBone(thigh, thighDir, thighAim);

        if (foot == null)
            return;

        Vector3 shinDir = foot.position - shin.position;
        Vector3 shinAim = Vector3.down + stride * cycle * amount * 0.35f + Vector3.up * lift * amount * 0.25f;
        if (shinAim.y > -0.15f)
            shinAim.y = -0.15f;
        AimBone(shin, shinDir, shinAim);

        // Leave the foot on its rest pose relative to the shin so it cannot
        // flip sole-up while the step blends out.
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

    void UpdateGrindSparks()
    {
        bool grinding = locomotion != null && locomotion.IsGrinding;
        Vector3 along = grinding ? locomotion.GrindDirection : Vector3.zero;
        if (!grinding || along.sqrMagnitude < 0.0001f || footL == null || footR == null)
        {
            StopSpark(sparkL);
            StopSpark(sparkR);
            return;
        }

        Vector3 side = Vector3.Cross(Vector3.up, along);
        PlaceSpark(ref sparkL, footL.position, (-along + side * 0.45f + Vector3.down * 0.2f).normalized);
        PlaceSpark(ref sparkR, footR.position, (-along - side * 0.45f + Vector3.down * 0.2f).normalized);
    }

    void PlaceSpark(ref ParticleSystem spark, Vector3 foot, Vector3 spray)
    {
        if (spark == null)
            spark = CreateGrindSpark();
        spark.transform.SetPositionAndRotation(foot + Vector3.down * 0.05f, Quaternion.LookRotation(spray));
        if (!spark.isPlaying)
            spark.Play();
    }

    static void StopSpark(ParticleSystem spark)
    {
        if (spark != null && spark.isPlaying)
            spark.Stop(false, ParticleSystemStopBehavior.StopEmitting);
    }

    static void DestroySpark(ParticleSystem spark)
    {
        if (spark != null)
            Destroy(spark.gameObject);
    }

    static ParticleSystem CreateGrindSpark()
    {
        var sparkObject = new GameObject("GrindSparks");
        sparkObject.hideFlags = HideFlags.DontSave;
        var spark = sparkObject.AddComponent<ParticleSystem>();
        spark.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = spark.main;
        main.playOnAwake = false;
        main.loop = true;
        main.duration = 1f;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.12f, 0.28f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(2.4f, 5.5f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.008f, 0.016f);
        main.startColor = new ParticleSystem.MinMaxGradient(
            new Color(1f, 0.97f, 0.85f),
            new Color(1f, 0.62f, 0.12f));
        main.gravityModifier = 1.4f;
        main.maxParticles = 48;
        main.simulationSpace = ParticleSystemSimulationSpace.World;

        var emission = spark.emission;
        emission.rateOverTime = 46f;

        var shape = spark.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 22f;
        shape.radius = 0.02f;

        var color = spark.colorOverLifetime;
        color.enabled = true;
        var gradient = new Gradient();
        gradient.SetKeys(
            new[]
            {
                new GradientColorKey(new Color(1f, 0.98f, 0.9f), 0f),
                new GradientColorKey(new Color(1f, 0.45f, 0.05f), 1f)
            },
            new[]
            {
                new GradientAlphaKey(1f, 0f),
                new GradientAlphaKey(0f, 1f)
            });
        color.color = gradient;

        var size = spark.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
            new Keyframe(0f, 1f),
            new Keyframe(1f, 0.2f)));

        var renderer = sparkObject.GetComponent<ParticleSystemRenderer>();
        renderer.renderMode = ParticleSystemRenderMode.Stretch;
        renderer.lengthScale = 4f;
        renderer.velocityScale = 0.04f;
        Material sparkMaterial = GrindSparkMaterial();
        if (sparkMaterial != null)
            renderer.material = sparkMaterial;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        return spark;
    }

    static Material grindSparkMaterial;

    static Material GrindSparkMaterial()
    {
        if (grindSparkMaterial != null)
            return grindSparkMaterial;

        grindSparkMaterial = Hd2Shot.ParticleMaterial();
        return grindSparkMaterial;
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

        // FromToRotation logs an error when the two directions are opposite.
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

    void EnsureBones()
    {
        if (body == null)
            return;

        if (upperArmL == null)
            upperArmL = Find(body, "Arm.L");
        if (upperArmL == null)
            upperArmL = Find(body, "UpperArm_L");
        if (forearmL == null)
            forearmL = Find(body, "Arm.L.002");
        if (forearmL == null)
            forearmL = Find(body, "Forearm_L");
        if (handL == null)
            handL = Find(body, "Hand.L");
        if (upperArmR == null)
            upperArmR = Find(body, "Arm.R");
        if (upperArmR == null)
            upperArmR = Find(body, "UpperArm_R");
        if (forearmR == null)
            forearmR = Find(body, "Arm.R.002");
        if (forearmR == null)
            forearmR = Find(body, "Forearm_R");
        if (handR == null)
            handR = Find(body, "Hand.R");
        if (neckBone == null)
            neckBone = Find(body, "Neck");
        if (headBone == null)
            headBone = Find(body, "Head");
        if (thighL == null)
            thighL = Find(body, "Thigh.L");
        if (shinL == null)
            shinL = Find(body, "Shin.L");
        if (footL == null)
            footL = Find(body, "Foot.L");
        if (toeL == null && footL != null)
            toeL = Find(footL, "Foot.L.Tip");
        if (thighR == null)
            thighR = Find(body, "Thigh.R");
        if (shinR == null)
            shinR = Find(body, "Shin.R");
        if (footR == null)
            footR = Find(body, "Foot.R");
        if (toeR == null && footR != null)
            toeR = Find(footR, "Foot.R.Tip");
        if (Find(body, "Arm.L") != null)
            scaleWholeBody = true;
        if (chainL == null)
            chainL = BuildChain(upperArmL, handL);
        if (chainR == null)
            chainR = BuildChain(upperArmR, handR);
        DetachHands();
        EnsureHandVisuals();
    }

    // Runs once, while the robot is still in its imported rest pose.
    void DetachHands()
    {
        if (handsDetached || body == null || handL == null || handR == null)
            return;

        gripHandL = new Hd2GripHand(handL, false);
        gripHandR = new Hd2GripHand(handR, true);
        Hd2GripHand.BuildMirror(body, gripHandL, gripHandR);
        if (forearmL != null && forearmR != null)
        {
            armEndL = DetachHand(handL);
            armEndR = DetachHand(handR);
        }

        handsDetached = true;
    }

    // Skinning reads each bone's world matrix, not its parent, so the mesh still follows.
    Transform DetachHand(Transform hand)
    {
        var end = new GameObject(hand.name + " ArmEnd").transform;
        end.SetParent(hand.parent, false);
        end.localPosition = hand.localPosition;
        end.localRotation = hand.localRotation;
        end.localScale = Vector3.one;
        hand.SetParent(body, true);
        return end;
    }

    Transform ArmEnd(Transform hand)
    {
        if (hand == handL && armEndL != null)
            return armEndL;
        if (hand == handR && armEndR != null)
            return armEndR;
        return hand;
    }

    /// <summary>The grip state of one hand. Used by the Grip Baker editor window.</summary>
    public Hd2GripHand GripHand(bool right)
    {
        return right ? gripHandR : gripHandL;
    }

    Hd2GripHand GripFor(Transform hand)
    {
        if (hand == null)
            return null;
        if (hand == handL)
            return gripHandL;
        if (hand == handR)
            return gripHandR;
        return null;
    }

    static Transform[] BuildChain(Transform upper, Transform hand)
    {
        if (upper == null || hand == null)
            return null;

        var links = new System.Collections.Generic.List<Transform>();
        Transform bone = hand;
        while (bone != null)
        {
            links.Add(bone);
            if (bone == upper)
                break;
            bone = bone.parent;
        }

        if (links.Count < 2 || links[links.Count - 1] != upper)
            return null;

        links.Reverse();
        return links.ToArray();
    }

    void SolveArmChain(Transform[] chain, Transform upper, Transform forearm, Transform hand, Transform target, float side)
    {
        if (upper != null && forearm != null && hand != null)
        {
            SolveArm(upper, forearm, hand, target, side);
            return;
        }

        if (chain == null || chain.Length < 2)
        {
            SolveArm(upper, forearm, hand, target, side);
            return;
        }

        if (target == null || hand == null)
            return;

        Vector3 wrist = WristPoint(target);
        StretchArm(upper, forearm, hand, wrist);
        for (int iteration = 0; iteration < 8; iteration++)
        {
            for (int i = chain.Length - 2; i >= 0; i--)
                PointAt(chain[i], hand, wrist);
        }

        PlaceHandOnGun(hand, target);
        PoseHandMesh(hand, target);
    }

    void EnsureHandVisuals()
    {
        if (handVisualsReady)
            return;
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

        handVisualsReady = (handMeshLeftPrefab == null || handVisualL != null)
            && (handMeshRightPrefab == null || handVisualR != null);
    }

    void PoseHandMesh(Transform handBone, Transform controller)
    {
        if (handBone == null)
            return;

        bool right = handBone == handR;
        Transform visual = right ? handVisualR : handVisualL;
        if (visual == null)
            return;

        RefreshWristCache(controller, right);
        Transform wrist = right ? cachedWristR : cachedWristL;
        if (wrist != null)
        {
            Vector3 offset = right ? handMeshEulerOffsetR : handMeshEulerOffsetL;
            visual.SetPositionAndRotation(wrist.position, wrist.rotation * Quaternion.Euler(offset));
            return;
        }

        visual.localPosition = Vector3.zero;
        visual.localRotation = Quaternion.identity;
    }

    void RefreshWristCache(Transform controller, bool right)
    {
        Transform gun = GunInHand(controller);
        if (right)
        {
            if (gun == cachedGunR)
                return;
            cachedGunR = gun;
            cachedWristR = gun != null ? FindWristChild(gun) : null;
            return;
        }

        if (gun == cachedGunL)
            return;
        cachedGunL = gun;
        cachedWristL = gun != null ? FindWristChild(gun) : null;
    }

    static Transform FindWristChild(Transform gun)
    {
        for (int i = 0; i < gun.childCount; i++)
        {
            Transform child = gun.GetChild(i);
            if (child.name == "Wrist")
                return child;
            Transform nested = FindWristChild(child);
            if (nested != null)
                return nested;
        }

        return null;
    }

    /// <summary>
    /// World height of the lower foot. Crouching drops the body root under the floor
    /// so the head stays with the headset, and the feet stay up here.
    /// </summary>
    public float SoleHeight()
    {
        float y = body != null ? body.position.y : transform.position.y;
        bool any = false;
        ConsiderSole(footL, ref y, ref any);
        ConsiderSole(footR, ref y, ref any);
        ConsiderSole(toeL, ref y, ref any);
        ConsiderSole(toeR, ref y, ref any);
        return y;
    }

    static void ConsiderSole(Transform bone, ref float y, ref bool any)
    {
        if (bone == null)
            return;
        y = any ? Mathf.Min(y, bone.position.y) : bone.position.y;
        any = true;
    }

    float CrouchAmount()
    {
        if (locomotion == null)
            locomotion = GetComponent<Hd2Locomotion>();
        return locomotion != null ? locomotion.CrouchAmount : 0f;
    }

    // How far the headset is below a straight-leg 1.9 m stand.
    float HeadDrop()
    {
        if (head == null)
            return 0f;

        float live = head.position.y - transform.position.y;
        return Mathf.Max(0f, Hd2Locomotion.MaxStandHeight - live);
    }

    float StandingAvatarHeight()
    {
        return Hd2Locomotion.MaxStandHeight;
    }

    // Standing scale, then drop the chest onto the lowered headset and fold the legs.
    void FitCrouchBody()
    {
        if (!scaleWholeBody)
        {
            FitLegsToHead();
            if (thighL != null)
                SetAxisScale(thighL, thighAxisL, 1f);
            if (thighR != null)
                SetAxisScale(thighR, thighAxisR, 1f);
            return;
        }

        if (neck == null)
            neck = Find(body, "Head");
        if (neck == null || head == null)
            return;

        ApplyStandingScale();

        Vector3 look = Vector3.ProjectOnPlane(head.forward, Vector3.up);
        Vector3 desired = head.position;
        if (look.sqrMagnitude > 0.0001f)
            desired -= look.normalized * bodyBackOffset;
        float floorY = transform.position.y;
        float live = head.position.y - floorY;
        desired.y = floorY + Mathf.Clamp(live, Hd2Locomotion.MinCrouchEye, Hd2Locomotion.MaxStandHeight);
        body.position += desired - neck.position;

        if (thighL != null)
        {
            float scale = body.localScale.y;
            float minHip = floorY + (0.156f + 0.02f + 0.08f) * scale;
            if (thighL.position.y < minHip)
                body.position += Vector3.up * (minHip - thighL.position.y);
        }
    }

    void PoseSquat()
    {
        Vector3 forward = Vector3.ProjectOnPlane(body.forward, Vector3.up);
        if (forward.sqrMagnitude < 0.0001f)
            forward = Vector3.forward;
        forward.Normalize();
        PoseSquatLeg(thighL, shinL, footL, toeL, restThighL, restShinL, restFootL, restToeL, forward, Mathf.Sin(gait));
        PoseSquatLeg(thighR, shinR, footR, toeR, restThighR, restShinR, restFootR, restToeR, forward, Mathf.Sin(gait + Mathf.PI));
    }

    void PoseSquatLeg(
        Transform thigh,
        Transform shin,
        Transform foot,
        Transform toe,
        Quaternion thighRest,
        Quaternion shinRest,
        Quaternion footRest,
        Quaternion toeRest,
        Vector3 forward,
        float step)
    {
        if (thigh != null)
            thigh.localScale = Vector3.one;
        if (shin != null)
            shin.localScale = Vector3.one;
        SetLocal(thigh, thighRest);
        SetLocal(shin, shinRest);
        SetLocal(foot, footRest);
        SetLocal(toe, toeRest);
        if (thigh == null || shin == null || foot == null)
            return;

        Quaternion levelFoot = foot.rotation;
        float upper = Vector3.Distance(thigh.position, shin.position);
        float lower = Vector3.Distance(shin.position, foot.position);
        if (upper < 0.02f || lower < 0.02f)
            return;

        float minReach = Mathf.Abs(upper - lower) + 0.02f;
        float maxReach = Mathf.Max(minReach + 0.01f, upper + lower - 0.02f);
        Vector3 hip = thigh.position;
        float ankle = foot.position.y - body.position.y;
        float stepWeight = gaitWeight * Mathf.Clamp(step, -1f, 1f);
        Vector3 plant = new Vector3(foot.position.x, transform.position.y + ankle, foot.position.z);
        plant += stepStride * (0.16f * stepWeight);
        if (stepWeight > 0f)
            plant.y += 0.04f * stepWeight;
        Vector3 toPlant = plant - hip;
        float distance = toPlant.magnitude;
        if (distance > maxReach && distance > 0.0001f)
            plant = hip + toPlant / distance * maxReach;
        else if (distance < minReach)
        {
            float vertical = plant.y - hip.y;
            float horizontal = Mathf.Sqrt(Mathf.Max(0f, minReach * minReach - vertical * vertical));
            Vector3 flat = Vector3.ProjectOnPlane(toPlant, Vector3.up);
            if (flat.sqrMagnitude < 0.0001f)
                flat = forward;
            plant = new Vector3(hip.x, plant.y, hip.z) + flat.normalized * horizontal;
        }

        Vector3 aim = plant - hip;
        distance = aim.magnitude;
        if (distance < 0.001f)
            return;

        Vector3 direction = aim / distance;
        Vector3 bend = Vector3.Cross(direction, forward);
        if (bend.sqrMagnitude < 0.0001f)
            bend = Vector3.Cross(direction, Vector3.right);
        Vector3 pole = Vector3.Cross(bend.normalized, direction);
        if (Vector3.Dot(pole, forward) < 0f)
            pole = -pole;

        float cosine = Mathf.Clamp((upper * upper + distance * distance - lower * lower) / (2f * upper * distance), -1f, 1f);
        float sine = Mathf.Sqrt(Mathf.Max(0f, 1f - cosine * cosine));
        Vector3 knee = hip + direction * (upper * cosine) + pole.normalized * (upper * sine);
        PointAt(thigh, shin, knee);
        PointAt(shin, foot, plant);
        foot.rotation = levelFoot;
    }

    void FitWholeBodyToHead()
    {
        if (neck == null)
            neck = Find(body, "Head");
        if (neck == null || head == null)
            return;

        ApplyStandingScale();

        Vector3 look = Vector3.ProjectOnPlane(head.forward, Vector3.up);
        Vector3 desired = head.position;
        if (look.sqrMagnitude > 0.0001f)
            desired -= look.normalized * bodyBackOffset;
        Vector3 shift = desired - neck.position;
        shift.y = 0f;
        body.position += shift;
    }

    void ApplyStandingScale()
    {
        if (neck == null || body == null)
            return;

        body.localScale = Vector3.one;
        float current = neck.position.y - body.position.y;
        float target = StandingAvatarHeight();
        float scale = current > 0.05f ? Mathf.Clamp(target / current, 0.4f, 2f) : 1f;
        body.localScale = Vector3.one * scale;
        standingBodyScale = scale;
    }

    void FitLegsToHead()
    {
        if (hips == null)
            BindLegs();
        if (hips == null || neck == null || thighL == null || thighR == null)
            return;

        hips.localPosition = restHipsLocal;
        SetAxisScale(thighL, thighAxisL, 1f);
        SetAxisScale(thighR, thighAxisR, 1f);

        if (!posed)
        {
            restNeckAboveHip = neck.position.y - hips.position.y;
            restFootOffset = (footL != null ? footL.position.y : hips.position.y - 0.8f) - hips.position.y;
            thighAxisL = LengthAxis(thighL, footL != null ? footL : thighL);
            thighAxisR = LengthAxis(thighR, footR != null ? footR : thighR);
            posed = Mathf.Abs(restNeckAboveHip) > 0.05f && restFootOffset < -0.05f;
            if (!posed)
                return;
        }

        float groundY = body.position.y;
        float targetHipY = head.position.y - restNeckAboveHip;
        targetHipY = Mathf.Clamp(targetHipY, groundY + 0.25f, groundY + 2.1f);

        Vector3 hip = hips.position;
        hip.y = targetHipY;
        hips.position = hip;

        float scale = (groundY - targetHipY) / restFootOffset;
        scale = Mathf.Clamp(scale, 0.35f, 1.75f);
        SetAxisScale(thighL, thighAxisL, scale);
        SetAxisScale(thighR, thighAxisR, scale);
    }

    void BindLegs()
    {
        if (body == null)
            return;

        hips = Find(body, "Hips");
        neck = Find(body, "Head");
        if (neck == null)
            neck = Find(body, "Neck");
        if (neck == null)
            neck = Find(body, "Chest");
        HideHeadFromInside();
        thighL = Find(body, "Thigh_L");
        thighR = Find(body, "Thigh_R");
        footL = Find(body, "Foot_L");
        footR = Find(body, "Foot_R");
        if (hips != null)
            restHipsLocal = hips.localPosition;
    }

    static int LengthAxis(Transform bone, Transform end)
    {
        Vector3 along = bone.InverseTransformVector(end.position - bone.position);
        float ax = Mathf.Abs(along.x);
        float ay = Mathf.Abs(along.y);
        float az = Mathf.Abs(along.z);
        if (ay >= ax && ay >= az)
            return 1;
        if (az >= ax)
            return 2;
        return 0;
    }

    static void SetAxisScale(Transform bone, int axis, float scale)
    {
        Vector3 size = Vector3.one;
        if (axis == 0)
            size.x = scale;
        else if (axis == 1)
            size.y = scale;
        else
            size.z = scale;
        bone.localScale = size;
    }

    /// Temporary armor tint for the Look menu. Team assignment will replace this.
    public void SetArmorColor(Color color)
    {
        if (body == null)
            return;

        var renderers = body.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (SkipArmorTint(renderer))
                continue;
            if (renderer.gameObject.name == "Head" || renderer.gameObject.name == "Neck")
                continue;

            Material[] materials = renderer.materials;
            for (int m = 0; m < materials.Length; m++)
            {
                Material material = materials[m];
                if (material == null || material.shader == null)
                    continue;
                if (material.shader.name == "HD2/AvatarHead")
                    continue;
                if (material.HasProperty("_BaseColor"))
                    material.SetColor("_BaseColor", color);
                if (material.HasProperty("_Color"))
                    material.SetColor("_Color", color);
            }
        }
    }

    /// Guns and beams keep their own colors. Armor tint was turning the laser pointer brown.
    public static bool SkipArmorTint(Renderer renderer)
    {
        if (renderer == null || renderer is ParticleSystemRenderer || renderer is LineRenderer)
            return true;

        Transform node = renderer.transform;
        while (node != null)
        {
            if (node.GetComponent<Hd2Pistol>() != null
                || node.GetComponent<Hd2LaserPistol>() != null
                || node.GetComponent<Hd2Smg>() != null
                || node.GetComponent<Hd2Shotgun>() != null
                || node.GetComponent<Hd2Shocks>() != null
                || node.GetComponent<Hd2RocketLauncher>() != null
                || node.GetComponent<Hd2BurstPistol>() != null
                || node.GetComponent<Hd2DropShield>() != null
                || node.GetComponent<Hd2MuzzleFlash>() != null)
                return true;
            node = node.parent;
        }

        return false;
    }

    void HideHeadFromInside()
    {
        Shader shader = Shader.Find("HD2/AvatarHead");
        if (shader == null || body == null)
            return;

        var material = new Material(shader);
        ApplyHeadShader(body, material);
    }

    static void ApplyHeadShader(Transform root, Material material)
    {
        if (root.name == "Head" || root.name == "Neck")
        {
            var renderer = root.GetComponent<Renderer>();
            if (renderer != null)
                renderer.sharedMaterial = material;
        }

        for (int i = 0; i < root.childCount; i++)
            ApplyHeadShader(root.GetChild(i), material);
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

    void SolveArm(Transform upper, Transform forearm, Transform hand, Transform target, float side)
    {
        if (upper == null || forearm == null || hand == null || target == null || body == null)
            return;

        // A baked gun owns the hand: pin it to the Wrist marker first, then reach the arm to it.
        Transform end = ArmEnd(hand);
        Hd2GripHand grip = GripFor(hand);
        if (grip != null)
            grip.Track(GunInHand(target));
        if (grip != null)
            CenterGripOnController(grip, target);
        bool pinned = end != hand && grip != null && grip.PinHand();
        Vector3 wrist = pinned ? hand.position : GripAtForearmEnd(forearm, end, hand, GripPoint(target));
        StretchArm(upper, forearm, end, wrist);
        float upperLength = Vector3.Distance(upper.position, forearm.position);
        float foreLength = Vector3.Distance(forearm.position, end.position);
        if (upperLength < 0.02f || foreLength < 0.02f)
            return;

        EnsureMedial();

        Vector3 shoulder = upper.position;
        Vector3 toTarget = wrist - shoulder;
        float reach = upperLength + foreLength - 0.01f;
        float distance = Mathf.Clamp(toTarget.magnitude, 0.05f, reach);
        Vector3 direction = toTarget.sqrMagnitude > 0.0001f ? toTarget.normalized : body.forward;
        Vector3 aim = direction * distance;

        // Closer hands fold the elbow out to the side. Past 45 degrees of gun
        // yaw, the elbow swings further out so the forearm comes in from the side.
        Vector3 pole = ElbowHint(shoulder, side, target, pinned ? hand : null);
        Vector3 bend = Vector3.Cross(aim, pole - shoulder);
        if (bend.sqrMagnitude < 0.0001f)
            bend = Vector3.Cross(aim, Vector3.up);
        Vector3 poleDirection = Vector3.Cross(bend, aim).normalized;

        float cosShoulder = Mathf.Clamp(
            (upperLength * upperLength + distance * distance - foreLength * foreLength) / (2f * upperLength * distance),
            -1f,
            1f);
        float sinShoulder = Mathf.Sqrt(Mathf.Max(0f, 1f - cosShoulder * cosShoulder));
        Vector3 elbow = shoulder + direction * (upperLength * cosShoulder) + poleDirection * (upperLength * sinShoulder);
        if (Vector3.Dot(elbow - shoulder, pole - shoulder) < 0f)
            elbow = shoulder + direction * (upperLength * cosShoulder) - poleDirection * (upperLength * sinShoulder);
        elbow = KeepElbowOnOwnSide(shoulder, elbow, upperLength, side);
        float stopped = Vector3.Distance(shoulder, elbow);
        if (stopped < upperLength - 0.001f)
        {
            int upperAxis = LengthAxis(upper, forearm);
            SetAxisScale(upper, upperAxis, Mathf.Clamp(stopped / upperLength, 0.3f, 1f));
            int foreAxis = LengthAxis(forearm, end);
            Vector3 foreScaleNow = forearm.localScale;
            float foreScale = foreAxis == 0 ? foreScaleNow.x : foreAxis == 1 ? foreScaleNow.y : foreScaleNow.z;
            float restFore = foreScale > 0.01f ? foreLength / foreScale : foreLength;
            float needed = Vector3.Distance(elbow, wrist);
            float maxScale = Mathf.Max(1f, forearmMaxStretch);
            SetAxisScale(forearm, foreAxis, Mathf.Clamp(needed / Mathf.Max(restFore, 0.02f), 1f, maxScale));
        }

        PointAt(upper, forearm, elbow);
        SeatAgainstBody(upper, forearm, upper == upperArmL);
        PointAt(forearm, end, wrist);
        if (pinned)
        {
            TwistForearmToHand(forearm, end, hand);
            PlaceHandOnGun(hand, target);
            PoseHandMesh(hand, target);
            return;
        }

        FollowArmEnd(hand, end);
        MatchHandPlane(hand, forearm, WristMarker(target));
        PlaceHandOnGun(hand, target);
        KeepHandSize(hand);
        PoseHandMesh(hand, target);
    }

    Transform centeredGunL;
    Transform centeredGunR;

    // Once per gun picked up, the gun is lined up with the controller:
    // 1. Turned so its Muzzle sits at muzzleInController relative to the controller: shots go
    //    the same way on every gun, and a level controller holds a level gun. The robot hand,
    //    fixed to the gun, shows whatever angle that leaves.
    // 2. Slid so the middle of the closed fist sits exactly on the controller, where your real hand is.
    void CenterGripOnController(Hd2GripHand grip, Transform controller)
    {
        Transform gun = grip.Gun;
        if (gun == null || controller == null || !grip.Baked || gun.parent != controller)
            return;
        if (grip.right ? centeredGunR == gun : centeredGunL == gun)
            return;

        // Grip prefabs are built for the left hand. Some pickups mirror them for the right
        // hand and some don't (they only did when the gun carried its own old hand mesh),
        // so make sure every right-hand copy is mirrored before lining it up.
        var pose = gun.GetComponent<Hd2GripPose>();
        if (grip.right && pose != null && !pose.mirrored)
        {
            Hd2ShotgunPickup.MirrorGrip(gun);
            grip.Rebind();
            grip.Track(gun);
        }

        TurnGunToController(gun, controller);
        // Guns with recoil keep their own rest angle; give them the turned one.
        gun.SendMessage("RebaseRestRotation", SendMessageOptions.DontRequireReceiver);
        if (grip.PinHand())
        {
            grip.ApplyFingers();
            if (grip.TryGripCenter(out Vector3 center))
                gun.position += controller.position - center + controller.up * gripRaise;
        }

        if (grip.right)
            centeredGunR = gun;
        else
            centeredGunL = gun;
    }

    void TurnGunToController(Transform gun, Transform controller)
    {
        Transform muzzle = Find(gun, "Muzzle");
        if (muzzle == null)
            return;

        // The grip angle setting tips the barrel up (positive) or down about the controller's
        // side axis. The Muzzle points along the controller's -Y, with +Z up the grip.
        float tilt = gripControls != null ? gripControls.GripAngle : 0f;
        Quaternion want = controller.rotation * Quaternion.Euler(-tilt, 0f, 0f) * Quaternion.Euler(muzzleInController);
        gun.rotation = want * Quaternion.Inverse(muzzle.rotation) * gun.rotation;
    }

    // Unpinned hands ride on the end of the forearm, at their rest angle to it.
    void FollowArmEnd(Transform hand, Transform end)
    {
        if (end == hand)
        {
            KeepForearmStraight(hand);
            return;
        }

        hand.SetPositionAndRotation(end.position, end.rotation);
    }

    // Rolls the forearm about its own length so its end faces the way the pinned hand does.
    // The end stays put because it sits on the roll axis.
    static void TwistForearmToHand(Transform forearm, Transform end, Transform hand)
    {
        Vector3 axis = end.position - forearm.position;
        if (axis.sqrMagnitude < 0.000001f)
            return;
        axis.Normalize();

        Quaternion delta = hand.rotation * Quaternion.Inverse(end.rotation);
        Vector3 along = Vector3.Dot(new Vector3(delta.x, delta.y, delta.z), axis) * axis;
        var twist = new Quaternion(along.x, along.y, along.z, delta.w);
        float length = Mathf.Sqrt(twist.x * twist.x + twist.y * twist.y + twist.z * twist.z + twist.w * twist.w);
        if (length < 0.0001f)
            return;
        twist = new Quaternion(twist.x / length, twist.y / length, twist.z / length, twist.w / length);
        forearm.rotation = twist * forearm.rotation;
    }

    // Upper arms may meet in front of the chest, but neither elbow may cross
    // the center line. The forearm bends in to cover whatever is left.
    Vector3 KeepElbowOnOwnSide(Vector3 shoulder, Vector3 elbow, float upperLength, float side)
    {
        Vector3 across = body.right;
        float pastCenter = Vector3.Dot(elbow - body.position, across);
        bool crossed = side < 0f ? pastCenter > 0f : pastCenter < 0f;
        if (!crossed)
            return elbow;

        Vector3 parked = elbow - across * pastCenter;
        Vector3 dir = parked - shoulder;
        if (dir.sqrMagnitude < 0.0001f)
            dir = Vector3.ProjectOnPlane(body.forward, across);
        if (dir.sqrMagnitude < 0.0001f)
            return elbow;
        // The bone is a fixed length, so aiming at the plane still swings the
        // elbow through it. Stop the elbow on the plane instead.
        float stop = Mathf.Min(upperLength, dir.magnitude);
        return shoulder + dir.normalized * stop;
    }

    Vector3 medialUpperL;
    Vector3 medialUpperR;
    bool medialReady;

    void EnsureMedial()
    {
        if (medialReady || upperArmL == null || forearmL == null)
            return;
        if (upperArmR == null || forearmR == null)
            return;

        CaptureMedial(upperArmL, forearmL, ShoulderInward(true), ref medialUpperL);
        CaptureMedial(upperArmR, forearmR, ShoulderInward(false), ref medialUpperR);
        medialReady = true;
    }

    // Horizontal, toward the chest. The player root is at the feet, so a
    // direction to body.position points down and rolls the shoulder cap.
    Vector3 ShoulderInward(bool left)
    {
        float side = left ? -1f : 1f;
        Vector3 inward = body.right * -side;
        inward.y = 0f;
        if (inward.sqrMagnitude < 0.0001f)
            return Vector3.right;
        return inward.normalized;
    }

    void CaptureMedial(Transform bone, Transform child, Vector3 inward, ref Vector3 local)
    {
        Vector3 axis = child.position - bone.position;
        Vector3 toward = Vector3.ProjectOnPlane(inward, axis);
        if (axis.sqrMagnitude < 0.0001f || toward.sqrMagnitude < 0.0001f)
            return;
        local = Quaternion.Inverse(bone.rotation) * toward.normalized;
    }

    void SeatAgainstBody(Transform bone, Transform child, bool left)
    {
        Vector3 local = left ? medialUpperL : medialUpperR;
        if (local.sqrMagnitude < 0.0001f)
            return;

        Vector3 axis = child.position - bone.position;
        Vector3 desired = Vector3.ProjectOnPlane(ShoulderInward(left), axis);
        Vector3 current = Vector3.ProjectOnPlane(bone.rotation * local, axis);
        if (desired.sqrMagnitude < 0.0001f || current.sqrMagnitude < 0.0001f)
            return;

        bone.rotation = Quaternion.FromToRotation(current.normalized, desired.normalized) * bone.rotation;
    }

    void StretchArm(Transform upper, Transform forearm, Transform hand, Vector3 wrist)
    {
        if (upper == null || forearm == null || hand == null)
            return;

        upper.localScale = Vector3.one;
        forearm.localScale = Vector3.one;
        float upperLength = Vector3.Distance(upper.position, forearm.position);
        float foreLength = Vector3.Distance(forearm.position, hand.position);
        if (upperLength < 0.02f || foreLength < 0.02f)
            return;

        float gap = Vector3.Distance(upper.position, wrist);
        float straight = upperLength + foreLength;
        // Stay at the model's forearm length, and fold at the elbow, until the
        // arm is straight and the hand is still farther out than that.
        float foreScale = 1f;
        if (gap > straight)
        {
            float maxScale = Mathf.Max(1f, forearmMaxStretch);
            foreScale = Mathf.Min(maxScale, (gap - upperLength) / foreLength);
        }

        SetAxisScale(forearm, LengthAxis(forearm, hand), foreScale);
    }

    Quaternion restHandL = Quaternion.identity;
    Quaternion restHandR = Quaternion.identity;
    bool handRestReady;

    Vector3 GripPoint(Transform target)
    {
        Transform gun = GunInHand(target);
        if (gun != null && (gun.GetComponent<Hd2RocketLauncher>() != null || gun.GetComponent<Hd2Shotgun>() != null || UsesWristMarker(gun)))
        {
            Transform gunWrist = Find(gun, "Wrist");
            if (gunWrist != null)
                return gunWrist.position;
        }

        Transform pivot = target == rightHand ? gripPivotR : gripPivotL;
        if (pivot != null)
            return pivot.position;
        return WristPoint(target);
    }

    public Vector3 ForearmEndPosition(bool left)
    {
        Transform hand = left ? handL : handR;
        if (hand == null)
            return Vector3.zero;
        for (int i = 0; i < hand.childCount; i++)
        {
            Transform child = hand.GetChild(i);
            if (child.name.Contains("Tip"))
                return child.position;
        }
        return hand.position;
    }

    // Hand.L/R is the end of the forearm. The grip should meet that tip,
    // not the bone origin in the middle of the piece.
    Vector3 GripAtForearmEnd(Transform forearm, Transform end, Transform hand, Vector3 grip)
    {
        Transform tip = null;
        for (int i = 0; i < hand.childCount; i++)
        {
            Transform child = hand.GetChild(i);
            if (child.name.Contains("Tip"))
                tip = child;
        }

        float extra = tip != null ? Vector3.Distance(hand.position, tip.position) : 0.06f;
        Vector3 along = end.position - forearm.position;
        if (along.sqrMagnitude < 0.0001f)
            along = grip - forearm.position;
        if (along.sqrMagnitude < 0.0001f)
            return grip;
        return grip - along.normalized * extra;
    }

    void KeepForearmStraight(Transform hand)
    {
        if (hand == null)
            return;

        if (!handRestReady)
        {
            if (handL != null)
                restHandL = handL.localRotation;
            if (handR != null)
                restHandR = handR.localRotation;
            handRestReady = true;
        }

        hand.localRotation = hand == handR ? restHandR : restHandL;
    }

    // Hands holding a gun with GripFingers take their finger pose from its markers.
    // Baked guns already pinned the hand in SolveArm. Unbaked ones aim the hand at the
    // Wrist marker first, so the legacy finger aim starts from the right place.
    bool PoseGripFingers(Transform hand, Transform gun)
    {
        Hd2GripHand grip = GripFor(hand);
        if (grip == null)
            return false;

        grip.Track(gun);
        if (gun == null || (!grip.HasFingers && !grip.Baked))
            return false;

        if (!grip.Baked && grip.Wrist != null)
            AimHandAtWrist(hand, grip.Wrist, grip.right);
        grip.ApplyFingers();
        return true;
    }

    void PlaceHandOnGun(Transform hand, Transform target)
    {
        Transform gun = GunInHand(target);
        bool right = hand == handR;
        float indexPull = ReadFinger(right ? rightTrigger : leftTrigger, true, right);
        if (PoseGripFingers(hand, gun))
        {
            if (gun != null)
                PullGunTrigger(gun, indexPull);
            return;
        }

        if (hand != null)
            hand.localScale = Vector3.one;

        bool pistol = gun != null && (gun.GetComponent<Hd2Pistol>() != null || gun.GetComponent<Hd2Shocks>() != null || gun.GetComponent<Hd2LaserPistol>() != null);
        if (fingers.Count == 0)
        {
            if (pistol)
                PullGunTrigger(gun, ReadFinger(hand == handR ? rightTrigger : leftTrigger, true, hand == handR));
            else if (gun != null)
                PullGunTrigger(gun, ReadFinger(hand == handR ? rightTrigger : leftTrigger, true, hand == handR));
            return;
        }
        Transform wristMarker = gun != null ? Find(gun, "Wrist") : null;
        if (gun != null && UsesWristMarker(gun) && wristMarker != null)
            AimHandAtWrist(hand, wristMarker);
        else if (pistol)
            AimPistolGrip(hand, gun);
        else if (gun != null)
            AimHandAtGun(hand, target, gun);
        else
            HoldEmpty(hand, target);

        float index = indexPull;
        float others = ReadFinger(right ? rightGrip : leftGrip, false, right);
        if (pistol)
        {
            PullGunTrigger(gun, index);
            index = pistolIndexCurl;
            others = pistolGripCurl;
        }
        else if (gun != null)
        {
            PullGunTrigger(gun, index);
            index = armedIndexCurl;
            others = Mathf.Max(others, 1f);
        }

        CurlFingers(hand, index, others);
    }

    Vector3 WristPoint(Transform target)
    {
        Transform gun = GunInHand(target);
        if (gun == null)
            return target.position - target.forward * 0.08f;

        if (UsesWristMarker(gun))
        {
            Transform pistolWrist = Find(gun, "Wrist");
            if (pistolWrist != null)
                return pistolWrist.position;
            return PistolWrist(target, gun);
        }

        if (gun.GetComponent<Hd2Smg>() != null)
            return SmgWrist(target, gun);

        if (gun.GetComponent<Hd2RocketLauncher>() != null || gun.GetComponent<Hd2Shotgun>() != null)
        {
            Transform rocketWrist = Find(gun, "Wrist");
            if (rocketWrist != null)
                return rocketWrist.position;
            return SmgWrist(target, gun);
        }

        // The wrist bone is the root of the hand mesh. Sit it just behind the grip
        // so the fingers land on the gun instead of stopping short of it.
        Vector3 barrel = GunBarrel(gun);
        return gun.position - barrel * 0.07f;
    }

    Vector3 PistolWrist(Transform target, Transform gun)
    {
        // The hand on the gun ends in a flat cut. That face sits at this local
        // point, with its normal straight out the back of the hand. The right
        // gun is the left one mirrored on X. Local Z is up across that face.
        float side = target == rightHand ? -1f : 1f;
        Vector3 wrist = gun.TransformPoint(new Vector3(0.014f * side, 0.101f, 0.048f));
        Vector3 up = gun.TransformDirection(new Vector3(0f, 0f, 1f));
        return wrist + up * 0.04f;
    }

    Vector3 SmgWrist(Transform target, Transform gun)
    {
        // The flat cut is the low end of this model. The barrel is the other way.
        float side = target == rightHand ? -1f : 1f;
        Vector3 wrist = gun.TransformPoint(new Vector3(-0.012f * side, -0.166f, 0.053f));
        Vector3 up = gun.TransformDirection(new Vector3(0f, 0f, 1f));
        return wrist + up * 0.04f;
    }

    Vector3 ElbowHint(Vector3 shoulder, float side, Transform target, Transform pinnedHand)
    {
        Vector3 outward = body.right * side + Vector3.down * 0.35f;
        if (outward.sqrMagnitude < 0.0001f)
            outward = body.right * side;
        outward.Normalize();

        // Unbaked Wrist markers point forward along the hand. A baked Wrist is the hand
        // bone's own frame, so read the pinned hand's length axis instead.
        Transform marker = WristMarker(target);
        bool hasYaw = marker != null;
        Vector3 gunForward = marker != null ? marker.forward : Vector3.zero;
        if (pinnedHand != null && lengthAxis.TryGetValue(pinnedHand, out Vector3 handLength) && handLength.sqrMagnitude > 0.0001f)
        {
            gunForward = pinnedHand.TransformDirection(handLength);
            hasYaw = true;
        }

        if (hasYaw)
        {
            Vector3 flatForward = Vector3.ProjectOnPlane(body.forward, Vector3.up);
            Vector3 flatGun = Vector3.ProjectOnPlane(gunForward, Vector3.up);
            if (flatForward.sqrMagnitude > 0.0001f && flatGun.sqrMagnitude > 0.0001f)
            {
                float yaw = Vector3.SignedAngle(flatForward, flatGun, Vector3.up);
                float excess = yaw - Mathf.Clamp(yaw, -45f, 45f);
                if (Mathf.Abs(excess) > 0.5f)
                    outward = Quaternion.AngleAxis(excess, Vector3.up) * outward;
            }
        }

        return shoulder + outward;
    }

    Transform WristMarker(Transform target)
    {
        Transform gun = GunInHand(target);
        if (gun == null || !UsesWristMarker(gun))
            return null;
        return Find(gun, "Wrist");
    }

    readonly Dictionary<Transform, Vector3> gripFingerLocal = new Dictionary<Transform, Vector3>();
    readonly Dictionary<Transform, Vector3> gripBackLocal = new Dictionary<Transform, Vector3>();
    readonly Dictionary<Transform, Vector3> gripThumbLocal = new Dictionary<Transform, Vector3>();
    readonly Dictionary<Transform, Vector3> gripAcrossLocal = new Dictionary<Transform, Vector3>();

    // An empty hand closes round the controller the way it is really held: knuckles pointing
    // where a gun would shoot (the controller's -Y, as in TurnGunToController) and the row of
    // knuckles running down the grip, index on top (the grip runs up the controller's +Z).
    // Taken from the hand's own bones, so either hand of any rig fits.
    void HoldEmpty(Transform hand, Transform target)
    {
        CacheGripAxes(hand);
        if (gripFingerLocal.TryGetValue(hand, out Vector3 finger) && gripAcrossLocal.TryGetValue(hand, out Vector3 across))
            hand.rotation = MapAxes(finger, across, -target.up, -target.forward);
        else
            hand.rotation = target.rotation * Quaternion.Euler(0f, 180f, 0f);
    }

    void MatchHandPlane(Transform hand, Transform forearm, Transform marker)
    {
        if (hand == null || forearm == null || marker == null)
            return;

        CacheGripAxes(hand);
        Vector3 axis = hand.position - forearm.position;
        if (axis.sqrMagnitude < 0.0001f)
            return;
        axis.Normalize();

        Vector3 back = gripBackLocal.TryGetValue(hand, out Vector3 cached) ? cached : Vector3.up;
        Vector3 current = Vector3.ProjectOnPlane(hand.TransformDirection(back), axis);
        Vector3 desired = Vector3.ProjectOnPlane(marker.up, axis);
        if (current.sqrMagnitude < 0.0001f || desired.sqrMagnitude < 0.0001f)
            return;

        hand.rotation = Quaternion.FromToRotation(current, desired) * hand.rotation;
    }

    void KeepHandSize(Transform hand)
    {
        if (hand == null)
            return;

        Vector3 lossy = hand.lossyScale;
        float x = Mathf.Max(0.05f, Mathf.Abs(lossy.x));
        float y = Mathf.Max(0.05f, Mathf.Abs(lossy.y));
        float z = Mathf.Max(0.05f, Mathf.Abs(lossy.z));
        hand.localScale = new Vector3(
            hand.localScale.x / x,
            hand.localScale.y / y,
            hand.localScale.z / z);
    }

    void CacheGripAxes(Transform hand)
    {
        if (hand == null || gripFingerLocal.ContainsKey(hand))
            return;

        string side = hand.name.EndsWith("R") || hand.name.EndsWith("_R") ? ".R" : ".L";
        Transform middle = Find(hand, "Middle" + side);
        Transform thumb = Find(hand, "Thumb" + side);
        if (middle == null)
            return;

        Vector3 finger = middle.localPosition;
        if (finger.sqrMagnitude < 0.0001f)
            return;
        finger.Normalize();
        gripFingerLocal[hand] = finger;

        // Index knuckle to pinky knuckle, in the hand's space.
        Transform index = Find(hand, "Index" + side);
        Transform pinky = Find(hand, "Pinky" + side);
        if (index != null && pinky != null && (pinky.position - index.position).sqrMagnitude > 0.000001f)
            gripAcrossLocal[hand] = hand.InverseTransformDirection(pinky.position - index.position).normalized;

        Vector3 back = Vector3.up;
        if (thumb != null && thumb.localPosition.sqrMagnitude > 0.0001f)
        {
            gripThumbLocal[hand] = thumb.localPosition.normalized;
            back = Vector3.Cross(finger, thumb.localPosition.normalized);
            if (back.sqrMagnitude < 0.0001f)
                back = Vector3.up;
            else
                back.Normalize();
        }

        gripBackLocal[hand] = back;
    }

    // The grip wrist is aimed like the SMG: up leaves the back of the hand,
    // forward points down the barrel. The forearm follows that aim.
    void AlignForearmToWrist(Transform forearm, Transform hand, Transform target)
    {
        Transform gun = GunInHand(target);
        if (gun == null || !UsesWristMarker(gun))
            return;
        Transform marker = Find(gun, "Wrist");
        if (marker == null || forearm == null || hand == null)
            return;

        Vector3 along = hand.position - forearm.position;
        Vector3 want = Vector3.ProjectOnPlane(marker.right, along);
        Vector3 have = Vector3.ProjectOnPlane(forearm.right, along);
        if (want.sqrMagnitude < 0.0001f || have.sqrMagnitude < 0.0001f)
            return;
        forearm.rotation = Quaternion.FromToRotation(have, want) * forearm.rotation;
    }

    static bool UsesWristMarker(Transform gun)
    {
        return gun.GetComponent<Hd2Pistol>() != null
            || gun.GetComponent<Hd2Shocks>() != null
            || gun.GetComponent<Hd2LaserPistol>() != null
            || gun.GetComponent<Hd2DropShield>() != null
            || gun.GetComponent<Hd2Smg>() != null
            || gun.GetComponent<Hd2BurstPistol>() != null;
    }

    void AimHandAtWrist(Transform hand, Transform marker)
    {
        if (!lengthAxis.TryGetValue(hand, out Vector3 length) || length.sqrMagnitude < 0.0001f)
            return;
        if (!indexSpread.TryGetValue(hand, out Vector3 spread) || spread.sqrMagnitude < 0.0001f)
            return;

        hand.rotation = MapAxes(length, spread, marker.forward, marker.right);
    }

    // MirrorGrip keeps forward and up true on the right-hand copy but flips right,
    // so the index-spread target has to be flipped back for that hand.
    void AimHandAtWrist(Transform hand, Transform marker, bool mirrored)
    {
        if (!lengthAxis.TryGetValue(hand, out Vector3 length) || length.sqrMagnitude < 0.0001f)
            return;
        if (!indexSpread.TryGetValue(hand, out Vector3 spread) || spread.sqrMagnitude < 0.0001f)
            return;

        hand.rotation = MapAxes(length, spread, marker.forward, mirrored ? -marker.right : marker.right);
    }

    void AimPistolGrip(Transform hand, Transform gun)
    {
        if (TryPistolGrip(hand, gun, out _, out _, out Quaternion rotation, out _, out _))
            hand.rotation = rotation;
    }

    bool TryPistolGrip(
        Transform hand,
        Transform gun,
        out Vector3 finger,
        out Vector3 palm,
        out Quaternion rotation,
        out Vector3 up,
        out Vector3 barrel)
    {
        finger = Vector3.forward;
        palm = Vector3.up;
        rotation = Quaternion.identity;
        up = Vector3.up;
        barrel = Vector3.forward;
        if (hand == null || gun == null)
            return false;
        if (!lengthAxis.TryGetValue(hand, out Vector3 length) || length.sqrMagnitude < 0.0001f)
            return false;
        if (!indexSpread.TryGetValue(hand, out Vector3 spread) || spread.sqrMagnitude < 0.0001f)
            return false;
        if (!palmAxis.TryGetValue(hand, out Vector3 palmLocal) || palmLocal.sqrMagnitude < 0.0001f)
            return false;

        barrel = GunBarrel(gun);
        up = Vector3.ProjectOnPlane(gun.up, barrel);
        if (up.sqrMagnitude < 0.0001f)
            up = Vector3.ProjectOnPlane(Vector3.up, barrel);
        if (up.sqrMagnitude < 0.0001f || barrel.sqrMagnitude < 0.0001f)
            return false;

        up.Normalize();
        Vector3 right = Vector3.Cross(up, barrel).normalized;
        float side = hand == handR ? 1f : -1f;
        Vector3 fingerWant = (up + barrel * 0.55f).normalized;
        Vector3 indexWant = right * side;
        rotation = MapAxes(length, spread, fingerWant, indexWant);
        finger = rotation * length.normalized;
        palm = rotation * palmLocal.normalized;
        return finger.sqrMagnitude > 0.0001f;
    }

    static Quaternion MapAxes(Vector3 fromPrimary, Vector3 fromSecondary, Vector3 toPrimary, Vector3 toSecondary)
    {
        Vector3 from = fromPrimary.normalized;
        Vector3 fromSide = Vector3.ProjectOnPlane(fromSecondary, from).normalized;
        Vector3 to = toPrimary.normalized;
        Vector3 toSide = Vector3.ProjectOnPlane(toSecondary, to).normalized;
        if (fromSide.sqrMagnitude < 0.0001f || toSide.sqrMagnitude < 0.0001f)
            return Quaternion.FromToRotation(from, to);

        Quaternion swing = Quaternion.FromToRotation(from, to);
        Quaternion roll = Quaternion.FromToRotation(swing * fromSide, toSide);
        return roll * swing;
    }

    void AimHandAtGun(Transform hand, Transform target, Transform gun)
    {
        hand.rotation = target.rotation * Quaternion.Euler(0f, 180f, 0f);
        if (!fingerAxis.TryGetValue(hand, out Vector3 fingers) || fingers.sqrMagnitude < 0.0001f)
            return;

        Vector3 barrel = GunBarrel(gun);
        Vector3 current = hand.TransformDirection(fingers);
        if (current.sqrMagnitude < 0.0001f || barrel.sqrMagnitude < 0.0001f)
            return;

        hand.rotation = Quaternion.FromToRotation(current, barrel) * hand.rotation;
        if (!palmAxis.TryGetValue(hand, out Vector3 palm) || palm.sqrMagnitude < 0.0001f)
            return;

        Vector3 palmNow = Vector3.ProjectOnPlane(hand.TransformDirection(palm), barrel);
        Vector3 palmWant = Vector3.ProjectOnPlane(target.up, barrel);
        if (palmNow.sqrMagnitude < 0.0001f || palmWant.sqrMagnitude < 0.0001f)
            return;

        hand.rotation = Quaternion.FromToRotation(palmNow, palmWant) * hand.rotation;
    }

    static Vector3 GunBarrel(Transform gun)
    {
        Transform barrel = Find(gun, "Barrel");
        if (barrel != null)
            return barrel.forward;

        Transform muzzle = Find(gun, "Muzzle");
        if (muzzle == null)
            return gun.forward;

        Vector3 along = muzzle.position - gun.position;
        if (along.sqrMagnitude > 0.0004f)
            return along.normalized;
        return muzzle.forward;
    }

    /// <summary>The way the body faces, flat. It follows the head loosely.</summary>
    public Quaternion Facing
    {
        get
        {
            Vector3 forward = Vector3.ProjectOnPlane(transform.forward, Vector3.up);
            if (forward.sqrMagnitude < 0.0001f)
                forward = Vector3.forward;
            return Quaternion.LookRotation(forward) * Quaternion.Euler(0f, bodyYawOffset, 0f);
        }
    }

    /// <summary>The end of the barrel of the gun in this hand (its forward is the aim), or null.</summary>
    public static Transform MuzzleInHand(Transform controller)
    {
        Transform gun = GunInHand(controller);
        if (gun == null)
            return null;
        if (gun.TryGetComponent(out Hd2Pistol pistol))
            return pistol.muzzle;
        if (gun.TryGetComponent(out Hd2Shocks shocks))
            return shocks.muzzle;
        if (gun.TryGetComponent(out Hd2LaserPistol laser))
            return laser.muzzle;
        if (gun.TryGetComponent(out Hd2Shotgun shotgun))
            return shotgun.muzzle;
        if (gun.TryGetComponent(out Hd2Smg smg))
            return smg.muzzle;
        if (gun.TryGetComponent(out Hd2BurstPistol burst))
            return burst.muzzle;
        return gun.TryGetComponent(out Hd2RocketLauncher rocket) ? rocket.muzzle : null;
    }

    static Transform GunInHand(Transform controller)
    {
        if (controller == null)
            return null;
        // A held drop shield hides the previous gun. Attach the arm to the shield.
        var dropShield = controller.GetComponentInChildren<Hd2DropShield>(false);
        if (dropShield != null)
            return dropShield.transform;
        var pistol = controller.GetComponentInChildren<Hd2Pistol>(true);
        if (pistol != null)
            return pistol.transform;
        var shocks = controller.GetComponentInChildren<Hd2Shocks>(true);
        if (shocks != null)
            return shocks.transform;
        var laser = controller.GetComponentInChildren<Hd2LaserPistol>(true);
        if (laser != null)
            return laser.transform;
        var shotgun = controller.GetComponentInChildren<Hd2Shotgun>(true);
        if (shotgun != null)
            return shotgun.transform;
        var smg = controller.GetComponentInChildren<Hd2Smg>(true);
        if (smg != null)
            return smg.transform;
        var burst = controller.GetComponentInChildren<Hd2BurstPistol>(true);
        if (burst != null)
            return burst.transform;
        var rocket = controller.GetComponentInChildren<Hd2RocketLauncher>(true);
        if (rocket != null)
            return rocket.transform;
        return null;
    }

    void PullGunTrigger(Transform gun, float amount)
    {
        Transform trigger = FindTrigger(gun);
        if (trigger == null)
            return;
        if (!triggerRest.TryGetValue(trigger, out Quaternion rest))
        {
            rest = trigger.localRotation;
            triggerRest[trigger] = rest;
        }

        var launcher = gun.GetComponent<Hd2RocketLauncher>();
        if (launcher != null)
        {
            if (!triggerRestPos.TryGetValue(trigger, out Vector3 restPos))
            {
                restPos = trigger.localPosition;
                triggerRestPos[trigger] = restPos;
            }

            Vector3 back = -launcher.Barrel();
            Vector3 localBack = trigger.parent != null
                ? trigger.parent.InverseTransformVector(back.normalized * (0.015f * amount))
                : back.normalized * (0.015f * amount);
            trigger.localRotation = rest;
            trigger.localPosition = restPos + localBack;
            return;
        }

        float degrees = gunTriggerDegrees * amount;
        // These triggers are modeled the other way round; flip so they pull back.
        if (gun.GetComponent<Hd2Smg>() != null || gun.GetComponent<Hd2BurstPistol>() != null)
            degrees = -degrees;
        if (gun.GetComponent<Hd2Pistol>() != null)
        {
            if (!triggerRestPos.TryGetValue(trigger, out Vector3 restPos))
            {
                restPos = trigger.localPosition;
                triggerRestPos[trigger] = restPos;
            }

            if (!triggerHinge.TryGetValue(trigger, out Vector3 hinge))
            {
                hinge = PistolTriggerHinge(trigger);
                triggerHinge[trigger] = hinge;
            }

            Quaternion spin = Quaternion.Euler(degrees, 0f, 0f);
            trigger.localRotation = rest * spin;
            trigger.localPosition = restPos + hinge - spin * hinge;
            return;
        }

        trigger.localRotation = rest * Quaternion.Euler(degrees, 0f, 0f);
    }

    static Vector3 PistolTriggerHinge(Transform trigger)
    {
        var filter = trigger.GetComponent<MeshFilter>();
        if (filter == null || filter.sharedMesh == null)
            return Vector3.zero;

        Vector3[] verts = filter.sharedMesh.vertices;
        float top = float.NegativeInfinity;
        for (int i = 0; i < verts.Length; i++)
        {
            if (verts[i].z > top)
                top = verts[i].z;
        }

        Vector3 sum = Vector3.zero;
        int count = 0;
        float cutoff = top - 0.002f;
        for (int i = 0; i < verts.Length; i++)
        {
            if (verts[i].z < cutoff)
                continue;
            sum += verts[i];
            count++;
        }

        return count > 0 ? sum / count : Vector3.zero;
    }

    static Transform FindTrigger(Transform gun)
    {
        Transform mesh = null;
        Transform[] all = gun.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < all.Length; i++)
        {
            if (!string.Equals(all[i].name, "trigger", System.StringComparison.OrdinalIgnoreCase))
                continue;

            bool visual = all[i].GetComponent<Renderer>() != null || all[i].GetComponent<MeshFilter>() != null;
            if (!visual)
                return all[i];
            if (mesh == null)
                mesh = all[i];
        }

        return mesh;
    }

    void CacheFingers()
    {
        if (handL == null && handR == null)
            return;

        fingers.Clear();
        fingerRest.Clear();
        fingerHinge.Clear();
        lengthAxis.Clear();
        indexSpread.Clear();
        CollectFingers(handL);
        CollectFingers(handR);
        if (fingers.Count == 0)
        {
            CacheSolidHand(handL);
            CacheSolidHand(handR);
        }

        fingersCached = true;
    }

    void CacheSolidHand(Transform hand)
    {
        if (hand == null)
            return;

        Transform tip = null;
        for (int i = 0; i < hand.childCount; i++)
        {
            Transform child = hand.GetChild(i);
            if (child.name.Contains("Tip"))
                tip = child;
        }

        if (tip == null)
            return;

        Vector3 length = tip.position - hand.position;
        if (length.sqrMagnitude < 0.0001f)
            return;

        Vector3 towardBody = Vector3.ProjectOnPlane(body.position - hand.position, length);
        if (towardBody.sqrMagnitude < 0.0001f)
            towardBody = Vector3.down;
        Vector3 side = Vector3.Cross(length, towardBody);
        lengthAxis[hand] = hand.InverseTransformDirection(length.normalized);
        fingerAxis[hand] = lengthAxis[hand];
        palmAxis[hand] = hand.InverseTransformDirection(towardBody.normalized);
        if (side.sqrMagnitude > 0.0001f)
            indexSpread[hand] = hand.InverseTransformDirection(side.normalized);
    }

    void CollectFingers(Transform hand)
    {
        if (hand == null)
            return;

        string side = hand.name.EndsWith("R") ? ".R" : ".L";
        string[] names = { "Index", "Middle", "Ring", "Pinky" };
        Vector3 palm = PalmFromBones(hand, side);
        for (int i = 0; i < names.Length; i++)
        {
            Transform bone = Find(hand, names[i] + side);
            if (bone == null)
                continue;
            Transform mid = Find(bone, names[i] + side + ".001");
            if (mid == null)
                continue;
            Transform tip = Find(mid, names[i] + side + ".Tip");
            if (tip == null)
                continue;

            RememberHinge(hand, bone, mid, palm);
            RememberHinge(hand, mid, tip, palm);
            if (!fingerAxis.ContainsKey(hand))
            {
                fingerAxis[hand] = hand.InverseTransformDirection(bone.position - hand.position).normalized;
                palmAxis[hand] = hand.InverseTransformDirection(Vector3.down);
            }

            if (names[i] == "Index")
                lengthAxis[hand] = hand.InverseTransformDirection(mid.position - bone.position).normalized;
            if (names[i] == "Middle" && lengthAxis.ContainsKey(hand))
            {
                Transform indexBone = Find(hand, "Index" + side);
                if (indexBone != null)
                    indexSpread[hand] = hand.InverseTransformDirection(indexBone.position - bone.position).normalized;
            }
            fingers.Add(new Finger
            {
                hand = hand,
                bone = bone,
                mid = mid,
                tip = tip,
                index = names[i] == "Index"
            });
        }
    }

    // The way the palm faces, from the hand's own bones: across the knuckles from index to
    // pinky, turned by the fingers' direction. The right hand is the mirror image, so its
    // cross product comes out the other way. Down (the old guess) if the bones are missing.
    static Vector3 PalmFromBones(Transform hand, string side)
    {
        Transform index = Find(hand, "Index" + side);
        Transform middle = Find(hand, "Middle" + side);
        Transform pinky = Find(hand, "Pinky" + side);
        if (index == null || middle == null || pinky == null)
            return Vector3.down;
        Vector3 along = middle.position - hand.position;
        Vector3 across = pinky.position - index.position;
        Vector3 palm = Vector3.Cross(along, across);
        if (palm.sqrMagnitude < 0.000001f)
            return Vector3.down;
        return (side == ".R" ? -palm : palm).normalized;
    }

    // Fingers bend toward the palm.
    void RememberHinge(Transform hand, Transform bone, Transform child, Vector3 palm)
    {
        fingerRest[bone] = bone.localRotation;
        Vector3 dir = child.position - bone.position;
        Vector3 axis = Vector3.Cross(dir, palm);
        if (axis.sqrMagnitude < 0.0001f)
            axis = Vector3.Cross(dir, Vector3.forward);
        fingerHinge[bone] = hand.InverseTransformDirection(axis.normalized);
    }

    void CurlFingers(Transform hand, float indexAmount, float otherAmount)
    {
        for (int i = 0; i < fingers.Count; i++)
        {
            Finger finger = fingers[i];
            if (finger.hand != hand)
                continue;

            float amount = finger.index ? indexAmount : otherAmount;
            float degrees = fingerCurlDegrees * amount;
            Bend(finger.bone, finger.mid, hand, degrees);
            Bend(finger.mid, finger.tip, hand, degrees);
        }
    }

    void Bend(Transform bone, Transform child, Transform hand, float degrees)
    {
        if (!fingerRest.TryGetValue(bone, out Quaternion rest))
            return;
        if (!fingerHinge.TryGetValue(bone, out Vector3 hingeLocal))
            return;

        bone.localRotation = rest;
        Vector3 dir = child.position - bone.position;
        if (dir.sqrMagnitude < 0.0000001f)
            return;

        Vector3 axis = hand.TransformDirection(hingeLocal);
        if (axis.sqrMagnitude < 0.0000001f)
            return;

        Vector3 bent = Quaternion.AngleAxis(degrees, axis.normalized) * dir.normalized;
        bone.rotation = Quaternion.FromToRotation(dir.normalized, bent) * bone.rotation;
    }

    float ReadFinger(InputAction action, bool index, bool rightHand)
    {
        float value = action != null ? action.ReadValue<float>() : 0f;
        if (rightHand && EditorFallback)
        {
            if (index && Mouse.current != null && Mouse.current.rightButton.isPressed)
                value = 1f;
            if (!index && Keyboard.current != null && Keyboard.current.gKey.isPressed)
                value = 1f;
        }

        return Mathf.Clamp01(value);
    }

    static bool EditorFallback
    {
        get
        {
            if (!Application.isEditor)
                return false;
            displays.Clear();
            SubsystemManager.GetSubsystems(displays);
            for (int i = 0; i < displays.Count; i++)
            {
                if (displays[i].running)
                    return false;
            }

            return true;
        }
    }

    static void Dispose(ref InputAction action)
    {
        if (action == null)
            return;
        action.Disable();
        action.Dispose();
        action = null;
    }

    struct Finger
    {
        public Transform hand;
        public Transform bone;
        public Transform mid;
        public Transform tip;
        public bool index;
    }

    static void PointAt(Transform bone, Transform child, Vector3 worldPoint)
    {
        Vector3 current = child.position - bone.position;
        Vector3 desired = worldPoint - bone.position;
        if (current.sqrMagnitude < 0.0000001f || desired.sqrMagnitude < 0.0000001f)
            return;

        bone.rotation = Quaternion.FromToRotation(current, desired) * bone.rotation;
    }
}
