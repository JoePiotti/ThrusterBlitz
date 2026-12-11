using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;

/// <summary>
/// One pistol on one hand. A quick trigger release fires a normal shot.
/// Holding the trigger past chargeHoldTime, then releasing, fires a charged shot.
/// A future pickup should call BeginHeldCharge when the trigger is already down.
/// The charge sound is muted for now.
/// Grip starts a timed reload on that gun only. An empty magazine starts the same reload.
/// Blue text on display shows the rounds left, or R while reloading.
/// Move display on the grip prefab. Play mode does not move it.
/// </summary>
public class Hd2Pistol : MonoBehaviour, IHd2NetGun
{
    public enum Hand
    {
        Right = 0,
        Left = 1
    }

    [Header("Hand")]
    public Hand hand = Hand.Right;

    [Header("Magazine")]
    public int magazineSize = 16;
    [Tooltip("Not used: the pistol fires on every trigger release, as fast as you can pull.")]
    public float shotsPerSecond = 16f;
    public float reloadDuration = 1f;

    [Header("Shot")]
    public float shotSpeed = 120f;
    public float shotLifetime = 2f;
    public float shotRadius = 0.04f;
    public float normalDamage = 10f;
    public Color shotColor = new Color(0.55f, 0.88f, 1f, 1f);

    [Header("Charged shot")]
    public float chargeHoldTime = 1f;
    public float chargedRadius = 0.108f;
    [Tooltip("Share of shotSpeed: 120 x 0.5833 = 70 m/s.")]
    public float chargedSpeedMultiplier = 0.583333f;
    public int chargedAmmoCost = 3;
    public int chargedBounces = 6;

    [Header("Kick")]
    public float kickDegrees = 4f;
    public float kickReturnSpeed = 18f;

    [Header("Haptics")]
    [Tooltip("Strength of the tick on each shot, from 0 to 1.")]
    public float shotHapticAmplitude = 0.7f;
    [Tooltip("Length of the tick on each shot, in seconds.")]
    public float shotHapticDuration = 0.04f;
    [Tooltip("Strength of the pulse when a charged shot becomes ready, from 0 to 1.")]
    public float chargeReadyHapticAmplitude = 0.5f;
    [Tooltip("Length of the pulse when a charged shot becomes ready, in seconds.")]
    public float chargeReadyHapticDuration = 0.16f;

    [Tooltip("Bore tip. Local euler (90, 0, 0) so forward is the pistol's -Y, out the barrel away from the player.")]
    public Transform muzzle;
    [Tooltip("Rounds text. Uses the display child on the grip when there is one.")]
    public Hd2Text ammoLabel;

    int rounds;
    float triggerPressedAt = -1f;
    bool chargeWaiting;
    bool waitForTriggerRelease = true;
    bool chargeReadyPulsed;
    bool chargeRumbling;
    float nextChargeHapticAt;
    bool reloading;
    int reloadPulsesLeft;
    float nextReloadPulseAt;
    float reloadEndsAt;
    float kick;
    Quaternion restLocalRotation;

    // Blue glow that swells at the muzzle while a charged shot builds, like the shocks' red one.
    static readonly Color ChargeBlue = new Color(0.1f, 0.45f, 1f, 1f);
    const float ChargeOrbWorldSize = 0.055f;
    Transform chargeOrb;
    Renderer chargeOrbRenderer;
    Material chargeOrbMaterial;
    Light chargeOrbLight;
    MeshFilter chargeOrbFilter;
    Mesh chargeOrbMesh;

    // Hd2Body turns a held gun to match the controller once it is picked up. Recoil puts the
    // gun back to restLocalRotation every frame, so take the turned angle as the new rest.
    public void RebaseRestRotation()
    {
        restLocalRotation = transform.localRotation;
    }

    InputAction triggerAction;
    InputAction reloadAction;
    InputAction editorFireAction;
    InputAction editorReloadAction;
    AudioSource shotSource;
    AudioSource chargeSource;
    AudioClip shotClip;
    AudioClip chargedShotClip;
    AudioClip chargeClip;
    AudioClip reloadClip;

    static readonly System.Collections.Generic.List<XRDisplaySubsystem> displays =
        new System.Collections.Generic.List<XRDisplaySubsystem>();
    static readonly System.Collections.Generic.List<UnityEngine.XR.InputDevice> hapticDevices =
        new System.Collections.Generic.List<UnityEngine.XR.InputDevice>();

    public int Rounds => rounds;
    public bool IsReloading => reloading;
    [SerializeField] bool gripMirrored;

    void Awake()
    {
        if (hand == Hand.Right && !gripMirrored && transform.Find("Hand") != null)
        {
            Hd2ShotgunPickup.MirrorGrip(transform);
            gripMirrored = true;
        }

        if (muzzle == null)
        {
            var found = Hd2GripFingers.Find(transform, "Muzzle");
            if (found != null)
                muzzle = found;
        }

        restLocalRotation = transform.localRotation;
        rounds = magazineSize;

        shotClip = Resources.Load<AudioClip>("Audio/PistolPewShort"); // trying "pistol pew short" (was Audio/PistolPew, before that Audio/PistolShot)
        chargedShotClip = Resources.Load<AudioClip>("Audio/ChargedPistolShot");
        chargeClip = Resources.Load<AudioClip>("Audio/PistolCharge");
        reloadClip = Resources.Load<AudioClip>("Audio/PistolReload");
        if (shotSource == null && (shotClip != null || chargedShotClip != null || reloadClip != null))
            shotSource = AddGunVoice();
        if (chargeSource == null && chargeClip != null)
        {
            chargeSource = AddGunVoice();
            chargeSource.clip = chargeClip;
            chargeSource.loop = false;
        }

        EnsureAmmoScreen();
        EnsureChargeOrb();
    }

    void EnsureChargeOrb()
    {
        if (chargeOrb != null)
            return;

        // A respawn copy is cloned from a live pistol and brings that pistol's glow along.
        Transform holderOf = muzzle != null ? muzzle : transform;
        Transform copied = holderOf.Find("ChargeGlow");
        if (copied != null)
            Destroy(copied.gameObject);

        var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        sphere.name = "ChargeGlow";
        var collider = sphere.GetComponent<Collider>();
        if (collider != null)
            Destroy(collider);
        chargeOrb = sphere.transform;
        chargeOrbFilter = sphere.GetComponent<MeshFilter>();
        chargeOrbMesh = chargeOrbFilter != null ? chargeOrbFilter.sharedMesh : null;
        chargeOrb.SetParent(muzzle != null ? muzzle : transform, false);
        chargeOrb.localScale = Vector3.zero;

        chargeOrbRenderer = sphere.GetComponent<Renderer>();
        Material source = Resources.Load<Material>("ShockOrbGlow");
        if (source != null)
            chargeOrbMaterial = new Material(source);
        else
        {
            Shader shader = Shader.Find("HD2/ShockOrbGlow");
            if (shader == null)
                shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader != null)
                chargeOrbMaterial = new Material(shader);
        }

        if (chargeOrbRenderer != null)
        {
            if (chargeOrbMaterial != null)
                chargeOrbRenderer.sharedMaterial = chargeOrbMaterial;
            chargeOrbRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            chargeOrbRenderer.receiveShadows = false;
            chargeOrbRenderer.enabled = false;
        }

        chargeOrbLight = sphere.AddComponent<Light>();
        chargeOrbLight.type = LightType.Point;
        chargeOrbLight.color = ChargeBlue;
        chargeOrbLight.shadows = LightShadows.None;
        chargeOrbLight.bounceIntensity = 0f;
        chargeOrbLight.range = 0.6f;
        chargeOrbLight.intensity = 0f;
        chargeOrbLight.enabled = false;
    }

    void UpdateChargeOrb()
    {
        if (chargeOrb == null)
            return;

        // Mirroring a right-hand gun rebuilds every mesh under it, and the orb, sized to
        // zero while idle, came out broken and invisible. Keep the plain sphere on it.
        if (chargeOrbFilter != null && chargeOrbMesh != null && chargeOrbFilter.sharedMesh != chargeOrbMesh)
            chargeOrbFilter.sharedMesh = chargeOrbMesh;

        float amount = 0f;
        if (triggerPressedAt >= 0f && !reloading && rounds > 0)
            amount = Mathf.Clamp01((Time.time - triggerPressedAt) / Mathf.Max(0.01f, chargeHoldTime));

        bool on = amount > 0.001f;
        if (chargeOrbRenderer != null)
            chargeOrbRenderer.enabled = on;
        if (chargeOrbLight != null)
            chargeOrbLight.enabled = on;
        if (!on)
        {
            chargeOrb.localScale = Vector3.zero;
            return;
        }

        // Ease out so it reads early, then a gentle throb once the charged shot is ready.
        float hot = amount * (2f - amount);
        if (amount >= 1f)
            hot *= 0.9f + 0.1f * Mathf.Sin(Time.time * 18f);

        Transform holder = chargeOrb.parent;
        float unit = holder != null ? Mathf.Abs(holder.lossyScale.x) : 1f;
        if (unit < 0.0001f)
            unit = 1f;
        float size = ChargeOrbWorldSize * hot / unit;
        chargeOrb.localScale = Vector3.one * size;
        chargeOrb.localPosition = new Vector3(0f, 0f, size * 0.5f);

        if (chargeOrbMaterial != null)
        {
            chargeOrbMaterial.SetColor("_Color", ChargeBlue * hot);
            chargeOrbMaterial.SetColor("_Core", Color.white * hot);
        }

        if (chargeOrbLight != null)
            chargeOrbLight.intensity = 40f * hot;
    }

    void OnDestroy()
    {
        if (chargeOrbMaterial != null)
            Destroy(chargeOrbMaterial);
    }

    // Called after a respawn copy is parented to the hand, so the kick rests
    // on that pose and the magazine is full.
    bool HeldByBot => GetComponentInParent<Hd2EnemyBot>() != null;

    public void AdoptHandPose()
    {
        restLocalRotation = transform.localRotation;
        rounds = magazineSize;
        triggerPressedAt = -1f;
        chargeReadyPulsed = false;
        reloading = false;
        reloadPulsesLeft = 0;
        kick = 0f;
        StopCharge();
        RefreshAmmo();
    }

    AudioSource AddGunVoice()
    {
        var source = gameObject.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.loop = false;
        source.spatialBlend = 1f;
        source.dopplerLevel = 0f;
        Hd2GunSound.Fade(source);
        return source;
    }

    void OnEnable()
    {
        string node = hand == Hand.Left ? "LeftHand" : "RightHand";

        triggerAction = new InputAction("Hd2Fire", InputActionType.Button);
        triggerAction.AddBinding("<XRController>{" + node + "}/triggerPressed");
        triggerAction.Enable();

        reloadAction = new InputAction("Hd2Reload", InputActionType.Button);
        reloadAction.AddBinding("<XRController>{" + node + "}/gripPressed");
        reloadAction.Enable();

        // Editor mouse/keyboard stays on the right gun so the two magazines stay separate.
        if (hand == Hand.Right)
        {
            editorFireAction = new InputAction("Hd2FireEditor", InputActionType.Button);
            editorFireAction.AddBinding("<Mouse>/rightButton");
            editorFireAction.Enable();

            editorReloadAction = new InputAction("Hd2ReloadEditor", InputActionType.Button);
            editorReloadAction.AddBinding("<Keyboard>/r");
            editorReloadAction.Enable();
        }
    }

    void OnDisable()
    {
        // Put away mid-charge: it doesn't come back charged.
        triggerPressedAt = -1f;
        chargeWaiting = false;
        StopChargeRumble();
        StopCharge();
        Dispose(ref triggerAction);
        Dispose(ref reloadAction);
        Dispose(ref editorFireAction);
        Dispose(ref editorReloadAction);
    }

    void Update()
    {
        // No ammo HUD. While reloading, this gun simply will not fire.
        if (reloading && Time.time >= reloadEndsAt)
            FinishReload();

        // An empty magazine always reloads, even if the shot that emptied it was cut short.
        if (!reloading && rounds <= 0)
            Reload();

        if (reloadPulsesLeft > 0 && Time.time >= nextReloadPulseAt)
        {
            reloadPulsesLeft--;
            Pulse(shotHapticAmplitude, shotHapticDuration);
            nextReloadPulseAt = Time.time + 0.09f;
        }

        if (GetComponentInParent<Hd2EnemyBot>() == null)
        {
            bool editorReload = EditorFallback && editorReloadAction != null && editorReloadAction.WasPressedThisFrame();
            if (ActionPressed(hand == Hand.Left ? Hd2ControlMap.Action.ReloadLeft : Hd2ControlMap.Action.ReloadRight, reloadAction) || editorReload)
                Reload();

            bool menuOpen = ControlMap() != null && ControlMap().MenuOpen;
            if (menuOpen && triggerPressedAt >= 0f)
            {
                triggerPressedAt = -1f;
                StopCharge();
            }

            bool pressed = !menuOpen && ActionPressed(hand == Hand.Left ? Hd2ControlMap.Action.FireLeft : Hd2ControlMap.Action.FireRight, triggerAction);
            bool released = !menuOpen && ActionReleased(hand == Hand.Left ? Hd2ControlMap.Action.FireLeft : Hd2ControlMap.Action.FireRight, triggerAction);
            if (EditorFallback && editorFireAction != null)
            {
                pressed = pressed || editorFireAction.WasPressedThisFrame();
                released = released || editorFireAction.WasReleasedThisFrame();
            }

            if (Hd2Elimination.ChargeWaits(chargeHoldTime))
            {
                if (waitForTriggerRelease && TriggerIsDown())
                {
                    waitForTriggerRelease = false;
                    chargeWaiting = true;
                }
                else if (triggerPressedAt >= 0f)
                {
                    triggerPressedAt = -1f;
                    StopCharge();
                    chargeWaiting = true;
                }
            }

            if (waitForTriggerRelease)
            {
                pressed = false;
                released = false;
                if (!TriggerIsDown())
                    waitForTriggerRelease = false;
            }

            // Elimination countdown: a held trigger starts charging chargeHoldTime before GO,
            // so the charge (sound, orb, meter) fills exactly as shots are allowed.
            if (pressed)
            {
                if (Hd2Elimination.ChargeWaits(chargeHoldTime))
                    chargeWaiting = true;
                else
                {
                    chargeWaiting = false;
                    triggerPressedAt = Time.time;
                    chargeReadyPulsed = false;
                    nextChargeHapticAt = 0f;
                    PlayCharge();
                }
            }
            else if (chargeWaiting && !Hd2Elimination.ChargeWaits(chargeHoldTime))
            {
                chargeWaiting = false;
                if (!released && triggerPressedAt < 0f && TriggerIsDown())
                {
                    triggerPressedAt = Time.time;
                    chargeReadyPulsed = false;
                    nextChargeHapticAt = 0f;
                    PlayCharge();
                }
            }

            if (released)
                chargeWaiting = false;

            bool charging = triggerPressedAt >= 0f && !chargeReadyPulsed && !reloading && rounds > 0
                && Time.time - triggerPressedAt < chargeHoldTime;
            if (charging)
            {
                if (Time.time >= nextChargeHapticAt)
                {
                    chargeRumbling = true;
                    Pulse(chargeReadyHapticAmplitude, 0.05f);
                    nextChargeHapticAt = Time.time + 0.05f;
                }
            }
            else if (chargeRumbling)
                StopChargeRumble();

            if (!chargeReadyPulsed && triggerPressedAt >= 0f && !reloading && rounds > 0
                && Time.time - triggerPressedAt >= chargeHoldTime)
                chargeReadyPulsed = true;

            if (released)
            {
                float held = triggerPressedAt >= 0f ? Time.time - triggerPressedAt : 0f;
                triggerPressedAt = -1f;
                StopCharge();
                TryFire(held >= chargeHoldTime);
            }
        }

        if (kick > 0f)
        {
            kick = Mathf.MoveTowards(kick, 0f, kickReturnSpeed * Time.deltaTime);
            if (!HeldByBot)
                transform.localRotation = restLocalRotation * Quaternion.Euler(-kick, 0f, 0f);
        }

        UpdateChargeOrb();
        Hd2AmmoReadout.Ring(ammoLabel, RingFill());
    }

    // Reload progress, or how far a charged shot has built while the trigger is held.
    float RingFill()
    {
        if (reloading)
            return Hd2AmmoReadout.Progress(reloadEndsAt, reloadDuration);
        if (triggerPressedAt >= 0f && rounds > 0)
            return Mathf.Clamp01((Time.time - triggerPressedAt) / Mathf.Max(0.01f, chargeHoldTime));
        return 0f;
    }

    public void BotTap()
    {
        if (!enabled)
            return;
        waitForTriggerRelease = false;
        StopCharge();
        triggerPressedAt = -1f;
        TryFire(false);
    }

    /// <summary>
    /// The trigger was already down when this gun was picked up. Charge from now.
    /// A short release is a normal shot. A full hold fires the charged shot on release.
    /// Starting pistols do not call this.
    /// </summary>
    public void BeginHeldCharge()
    {
        if (reloading || rounds <= 0 || !TriggerIsDown())
            return;

        waitForTriggerRelease = false;
        if (Hd2Elimination.ChargeWaits(chargeHoldTime))
        {
            chargeWaiting = true;
            return;
        }

        triggerPressedAt = Time.time;
        chargeReadyPulsed = false;
        nextChargeHapticAt = 0f;
        PlayCharge();
    }

    public void Reload()
    {
        // A reload already in progress is left alone, including one started by an empty magazine.
        if (reloading || rounds >= magazineSize)
            return;

        reloading = true;
        reloadEndsAt = Time.time + Mathf.Max(0f, reloadDuration);
        PlayReload();
        RefreshAmmo();
    }

    void FinishReload()
    {
        rounds = magazineSize;
        reloading = false;
        Pulse(shotHapticAmplitude, shotHapticDuration);
        reloadPulsesLeft = 1;
        nextReloadPulseAt = Time.time + 0.09f;
        RefreshAmmo();
    }

    void TryFire(bool charged)
    {
        if (reloading || rounds <= 0)
            return;
        // No fire-rate cap: every trigger release fires.
        Transform barrel = muzzle != null ? muzzle : transform;
        if (Hd2Locomotion.ShotBlocked(this, barrel.position))
            return;

        int cost = charged ? Mathf.Min(Mathf.Max(1, chargedAmmoCost), rounds) : 1;
        rounds -= cost;
        RefreshAmmo();
        kick = charged ? kickDegrees * 1.5f : kickDegrees;
        Pulse(shotHapticAmplitude, shotHapticDuration);
        PlayShot(charged);
        SpawnShot(charged);

        if (rounds <= 0)
            Reload();
    }

    void EnsureAmmoScreen()
    {
        if (ammoLabel == null)
            ammoLabel = Hd2AmmoReadout.Bind(transform);

        if (ammoLabel != null)
        {
            Hd2AmmoReadout.Style(ammoLabel);
            RefreshAmmo();
            return;
        }

        Vector3 back = Vector3.back;
        if (muzzle != null)
        {
            Vector3 toMuzzle = transform.InverseTransformPoint(muzzle.position);
            if (toMuzzle.sqrMagnitude > 0.0004f)
                back = -toMuzzle.normalized;
        }

        var samples = new Vector3[32];
        int sampleCount = 0;
        var filters = GetComponentsInChildren<MeshFilter>();
        for (int f = 0; f < filters.Length && sampleCount < samples.Length; f++)
        {
            Mesh mesh = filters[f].sharedMesh;
            if (mesh == null)
                continue;

            Bounds box = mesh.bounds;
            Vector3 center = box.center;
            Vector3 extents = box.extents;
            for (int i = 0; i < 8 && sampleCount < samples.Length; i++)
            {
                Vector3 corner = center + new Vector3(
                    (i & 1) == 0 ? -extents.x : extents.x,
                    (i & 2) == 0 ? -extents.y : extents.y,
                    (i & 4) == 0 ? -extents.z : extents.z);
                samples[sampleCount++] = transform.InverseTransformPoint(filters[f].transform.TransformPoint(corner));
            }
        }

        Vector3 pos = back * 0.12f;
        if (sampleCount > 0)
        {
            float furthest = float.NegativeInfinity;
            for (int i = 0; i < sampleCount; i++)
                furthest = Mathf.Max(furthest, Vector3.Dot(samples[i], back));

            Vector3 sum = Vector3.zero;
            int count = 0;
            for (int i = 0; i < sampleCount; i++)
            {
                if (Vector3.Dot(samples[i], back) < furthest - 0.012f)
                    continue;
                sum += samples[i];
                count++;
            }

            pos = sum / Mathf.Max(1, count);
            Vector3 up = Vector3.ProjectOnPlane(Vector3.up, back);
            if (up.sqrMagnitude > 0.0001f)
                pos += up.normalized * 0.121f;
        }

        pos -= back * 0.042f;

        var root = new GameObject("AmmoReadout");
        root.transform.SetParent(transform, false);
        root.transform.localPosition = pos;
        root.transform.localRotation = Quaternion.LookRotation(-back, Vector3.up);
        ammoLabel = Hd2Text.On(root, false);
        ammoLabel.fontSize = 32;
        ammoLabel.characterSize = 0.005f;
        ammoLabel.anchor = TextAnchor.MiddleCenter;
        ammoLabel.alignment = TextAlignment.Center;
        Hd2AmmoReadout.Style(ammoLabel);
        RefreshAmmo();
    }

    void RefreshAmmo()
    {
        Hd2AmmoReadout.Show(ammoLabel, rounds, reloading);
    }

    void PlayReload()
    {
        if (shotSource == null || reloadClip == null)
            return;

        shotSource.PlayOneShot(reloadClip);
    }

    void PlayCharge()
    {
        // Muted while we try a silent charge. Shocks still play ShocksCharge.
    }

    void StopCharge()
    {
        if (chargeSource != null && chargeSource.isPlaying)
            chargeSource.Stop();
    }

    void PlayShot(bool charged)
    {
        if (shotSource == null)
            return;

        AudioClip clip = charged ? chargedShotClip : shotClip;
        if (clip == null)
            clip = shotClip;
        if (clip != null)
            shotSource.PlayOneShot(clip, charged ? 1f : 0.72f);
    }

    void SpawnShot(bool charged)
    {
        Transform origin = muzzle != null ? muzzle : transform;
        Hd2NetShots.Fired(this, origin.position, origin.forward, charged);
        SpawnShotFrom(origin.position, origin.forward, charged);
    }

    /// <summary>Another player's shot, replayed on this copy of their pistol. Cosmetic.</summary>
    public void NetReplay(Vector3 origin, Vector3 direction, bool charged, Vector3 aim, byte pattern)
    {
        SpawnShotFrom(origin, direction, charged);
        PlayShot(charged);
    }

    void SpawnShotFrom(Vector3 from, Vector3 direction, bool charged)
    {
        Transform origin = muzzle != null ? muzzle : transform;
        float radius = charged ? chargedRadius : shotRadius;
        float speed = shotSpeed * (charged ? chargedSpeedMultiplier : 1f);
        var projectile = Hd2Shot.Rent();
        projectile.gameObject.name = charged ? "ChargedShot" : "Shot";
        projectile.transform.SetParent(null, true);
        projectile.transform.position = from;
        projectile.transform.rotation = Quaternion.LookRotation(direction);
        projectile.velocity = direction * speed;
        projectile.lifetime = shotLifetime;
        projectile.owner = Hd2SpawnField.FighterBody(this);
        projectile.damage = normalDamage * (charged ? chargedAmmoCost : 1);
        projectile.bouncesRemaining = charged ? chargedBounces : 0;
        projectile.gravel = !charged;
        projectile.UsePlasma(shotColor, charged ? radius * 2.2f : radius * 1.8f);
        projectile.minBoltLength = charged ? 1.6f : shotSpeed * 0.016f;
        projectile.ReleaseFromMuzzle(from, direction);
        SpawnFlash(origin);
    }

    void SpawnFlash(Transform barrel)
    {
        if (barrel == null)
            return;

        Vector3 parentScale = barrel.lossyScale;
        float ScaleOf(float axis, float worldSize)
        {
            return Mathf.Abs(axis) > 0.001f ? worldSize / axis : worldSize;
        }

        Hd2MuzzleFlash.Show(
            barrel,
            new Vector3(0f, 0f, ScaleOf(parentScale.z, 0.06f)),
            new Vector3(ScaleOf(parentScale.x, 0.1f), ScaleOf(parentScale.y, 0.1f), ScaleOf(parentScale.z, 0.28f)),
            shotColor,
            0.1f);
    }

    void StopChargeRumble()
    {
        if (!chargeRumbling)
            return;
        chargeRumbling = false;
        SendImpulse(0f, 0.02f);
    }

    void Pulse(float amplitude, float duration)
    {
        if (amplitude <= 0f || duration <= 0f || GetComponentInParent<Hd2EnemyBot>() != null)
            return;
        SendImpulse(amplitude, duration);
    }

    public static void PulseEquip(Transform hand)
    {
        if (hand == null || hand.GetComponentInParent<Hd2EnemyBot>() != null)
            return;

        var node = hand.name == "LeftHand" ? XRNode.LeftHand : XRNode.RightHand;
        InputDevices.GetDevicesAtXRNode(node, hapticDevices);
        for (int i = 0; i < hapticDevices.Count; i++)
        {
            UnityEngine.XR.InputDevice device = hapticDevices[i];
            if (device.TryGetHapticCapabilities(out HapticCapabilities caps) && caps.supportsImpulse)
                device.SendHapticImpulse(0, 0.35f, 0.05f);
        }
    }

    void SendImpulse(float amplitude, float duration)
    {
        if (GetComponentInParent<Hd2EnemyBot>() != null)
            return;

        var node = hand == Hand.Left ? XRNode.LeftHand : XRNode.RightHand;
        InputDevices.GetDevicesAtXRNode(node, hapticDevices);
        for (int i = 0; i < hapticDevices.Count; i++)
        {
            UnityEngine.XR.InputDevice device = hapticDevices[i];
            if (device.TryGetHapticCapabilities(out HapticCapabilities caps) && caps.supportsImpulse)
                device.SendHapticImpulse(0, Mathf.Clamp01(amplitude), duration);
        }
    }

    Hd2ControlMap controlMap;

    Hd2ControlMap ControlMap()
    {
        if (controlMap == null)
            controlMap = GetComponentInParent<Hd2ControlMap>();
        return controlMap;
    }

    bool TriggerIsDown()
    {
        var fire = hand == Hand.Left ? Hd2ControlMap.Action.FireLeft : Hd2ControlMap.Action.FireRight;
        var map = ControlMap();
        if (map != null && map.Held(fire))
            return true;
        if (EditorFallback && editorFireAction != null && editorFireAction.IsPressed())
            return true;
        return map == null && triggerAction != null && triggerAction.IsPressed();
    }

    bool ActionPressed(Hd2ControlMap.Action action, InputAction fallback)
    {
        var map = ControlMap();
        if (map != null)
            return map.Pressed(action);
        return fallback != null && fallback.WasPressedThisFrame();
    }

    bool ActionReleased(Hd2ControlMap.Action action, InputAction fallback)
    {
        var map = ControlMap();
        if (map != null)
            return map.Released(action);
        return fallback != null && fallback.WasReleasedThisFrame();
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
}

/// <summary>
/// A short glow at the barrel so the bolt can begin a meter ahead without a visible gap.
/// </summary>
public class Hd2MuzzleFlash : MonoBehaviour
{
    const float life = 0.05f;
    static readonly System.Collections.Generic.List<Hd2MuzzleFlash> pool = new System.Collections.Generic.List<Hd2MuzzleFlash>();
    float age;
    Vector3 startScale;
    bool inPool;

    public static void Show(Transform parent, Vector3 localPosition, Vector3 localScale, Color color, float thickness)
    {
        if (parent == null)
            return;

        Hd2MuzzleFlash flash = null;
        // Pooled flashes die with their scene (the pool is static). Skip destroyed ones.
        while (flash == null && pool.Count > 0)
        {
            int last = pool.Count - 1;
            flash = pool[last];
            pool.RemoveAt(last);
        }

        if (flash == null)
        {
            var go = new GameObject("MuzzleFlash");
            go.AddComponent<MeshFilter>().sharedMesh = Hd2Shot.BoltMesh();
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            go.AddComponent<Hd2Shot>().enabled = false;
            flash = go.AddComponent<Hd2MuzzleFlash>();
        }

        flash.inPool = false;
        flash.transform.SetParent(parent, false);
        flash.transform.localPosition = localPosition;
        flash.transform.localRotation = Quaternion.identity;
        flash.transform.localScale = localScale;
        flash.gameObject.SetActive(true);
        var glow = flash.GetComponent<Hd2Shot>();
        glow.enabled = false;
        glow.UsePlasma(color, thickness);
        flash.Restart();
    }

    void Restart()
    {
        age = 0f;
        startScale = transform.localScale;
    }

    void Update()
    {
        if (inPool)
            return;

        age += Time.deltaTime;
        float t = age / life;
        if (t >= 1f)
        {
            inPool = true;
            gameObject.SetActive(false);
            transform.SetParent(null, false);
            pool.Add(this);
            return;
        }

        transform.localScale = startScale * Mathf.Lerp(1.15f, 0.15f, t);
    }
}
