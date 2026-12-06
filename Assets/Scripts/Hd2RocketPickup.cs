using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Cream pad with the rocket icon inside the sphere. A hand inside the sphere
/// swaps that hand's gun for the launcher only while that hand's grip is held.
/// Either hand can take it. A hand that already holds one does nothing.
/// </summary>
[ExecuteAlways]
public class Hd2RocketPickup : MonoBehaviour, IHd2Pickup
{
    public Texture2D icon;
    public GameObject rocketModel;
    public float cooldown = 10f;

    static readonly Color pickupColor = new Color(0.98f, 0.961f, 0.847f, 1f);
    const float GlowIntensity = 18f;
    static readonly Vector3 equippedPosition = new Vector3(0f, 0.01f, 0.05f);
    static readonly Vector3 equippedEuler = new Vector3(0f, 90f, 90f);

    Transform sphere;
    Transform iconQuad;
    LineRenderer ring;
    bool ready = true;
    float cooldownLeft;

    /// <summary>True while the pickup can be taken.</summary>
    public bool Ready => ready;
    /// <summary>0 just after it was taken, rising to 1 when it is ready again.</summary>
    public float Progress => ready ? 1f : 1f - Mathf.Clamp01(cooldownLeft / Mathf.Max(0.01f, cooldown));
    public Color LookColor => pickupColor;
    InputAction rightGrip;
    InputAction leftGrip;

    void OnEnable()
    {
        BuildVisuals();
        // The look in play (built at run time over the saved pad and sphere).
        if (Application.isPlaying && GetComponent<Hd2FloatRings>() == null)
            gameObject.AddComponent<Hd2FloatRings>();
        // Its near-white light was the brightest of the pickups; about half strength.
        Hd2PickupGlow.Ensure(transform, pickupColor, GlowIntensity);
        SetReady(true);
        if (!Application.isPlaying)
            return;

        rightGrip = GripAction("RightHand");
        leftGrip = GripAction("LeftHand");
    }

    void OnDisable()
    {
        Dispose(ref rightGrip);
        Dispose(ref leftGrip);
    }

    static InputAction GripAction(string node)
    {
        var action = new InputAction("Hd2RocketPickup" + node, InputActionType.Button);
        action.AddBinding("<XRController>{" + node + "}/gripPressed");
        action.Enable();
        return action;
    }

    void LateUpdate()
    {
        Hd2PickupIcon.Face(iconQuad, ring != null ? ring.transform : null);
    }

    void Update()
    {
        if (!ready)
        {
            cooldownLeft -= Time.deltaTime;
            SetRing(1f - Mathf.Clamp01(cooldownLeft / Mathf.Max(0.01f, cooldown)));
            if (cooldownLeft <= 0f)
                SetReady(true);
            return;
        }

        if (!Application.isPlaying || sphere == null || rocketModel == null)
            return;

        var player = FindFirstObjectByType<Hd2Locomotion>();
        // A dead player flying around (Elimination) can't take pickups.
        if (player == null || player.Spectating)
            return;

        Transform hand = HandInside(player);
        if (hand != null)
            TryCollect(hand);
    }

    Transform HandInside(Hd2Locomotion player)
    {
        float radius = sphere.lossyScale.x * 0.5f;
        float reach = radius * radius;
        Transform best = null;
        float bestDistance = float.MaxValue;
        Consider(player.transform, "RightHand", ref best, ref bestDistance, reach);
        Consider(player.transform, "LeftHand", ref best, ref bestDistance, reach);
        return best;
    }

    void Consider(Transform root, string handName, ref Transform best, ref float bestDistance, float reachSqr)
    {
        Transform hand = FindNamed(root, handName);
        if (hand == null || !Hd2ControlMap.WantsPickup(hand, GripHeld(handName)))
            return;
        if (hand.GetComponentInChildren<Hd2RocketLauncher>(true) != null)
            return;

        float distance = (hand.position - sphere.position).sqrMagnitude;
        if (distance > reachSqr || distance >= bestDistance)
            return;

        best = hand;
        bestDistance = distance;
    }

    static Transform FindNamed(Transform root, string name)
    {
        Transform[] transforms = root.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < transforms.Length; i++)
        {
            if (transforms[i].name == name)
                return transforms[i];
        }

        return null;
    }

    bool GripHeld(string handName)
    {
        InputAction action = handName == "LeftHand" ? leftGrip : rightGrip;
        return action != null && action.IsPressed();
    }

    static void Dispose(ref InputAction action)
    {
        if (action == null)
            return;
        action.Disable();
        action.Dispose();
        action = null;
    }

    /// <summary>Puts this weapon in the hand directly, ignoring the pickup's cooldown (Elimination loadouts).</summary>
    public bool GiveTo(Transform hand)
    {
        return hand != null && Equip(hand);
    }

    public bool BotTake(Transform hand)
    {
        if (!ready || hand == null)
            return false;
        TryCollect(hand);
        return !ready;
    }

    void TryCollect(Transform hand)
    {
        if (!Equip(hand))
            return;

        ready = false;
        cooldownLeft = cooldown;
        if (sphere != null)
            sphere.gameObject.SetActive(false);
        if (ring != null)
            ring.enabled = true;
        SetRing(0f);
    }

    bool Equip(Transform hand)
    {
        if (rocketModel == null || hand.GetComponentInChildren<Hd2RocketLauncher>(true) != null)
            return false;

        Hd2DropShield.DiscardHeld(hand);
        DestroyAll<Hd2Pistol>(hand);
        DestroyAll<Hd2Smg>(hand);
        DestroyAll<Hd2RocketLauncher>(hand);
        DestroyAll<Hd2Shocks>(hand);
        DestroyAll<Hd2LaserPistol>(hand);
        DestroyAll<Hd2Shotgun>(hand);
        DestroyAll<Hd2BurstPistol>(hand);

        var gun = Instantiate(rocketModel, hand);
        gun.name = "RocketLauncher";
        gun.transform.localPosition = equippedPosition;
        gun.transform.localRotation = Quaternion.Euler(equippedEuler);
        if (hand.name == "LeftHand")
            gun.transform.localRotation *= Quaternion.AngleAxis(180f, Vector3.up);
        // Same size as the prefab, so what you see posing the grip in Prefab Mode is what you get.
        gun.transform.localScale = rocketModel.transform.localScale;
        StripColliders(gun);

        var launcher = gun.GetComponent<Hd2RocketLauncher>();
        if (launcher == null)
            launcher = gun.AddComponent<Hd2RocketLauncher>();
        launcher.SetHand(hand.name == "LeftHand" ? Hd2Pistol.Hand.Left : Hd2Pistol.Hand.Right);
        if (hand.name != "LeftHand")
            MirrorAcrossLocalX(gun.transform);
        Hd2Pistol.PulseEquip(hand);
        return true;
    }

    static void MirrorAcrossLocalX(Transform root)
    {
        // Hd2Body mirrors any right-hand grip gun that isn't marked mirrored yet;
        // mark this one so it isn't mirrored a second time (that flips the grip upside down).
        var gripPose = root.GetComponent<Hd2GripPose>();
        if (gripPose != null)
        {
            if (gripPose.mirrored)
                return;
            gripPose.mirrored = true;
        }

        SkinnedMeshRenderer[] skins = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        var worlds = new Vector3[skins.Length][];
        var normalWorlds = new Vector3[skins.Length][];
        for (int s = 0; s < skins.Length; s++)
        {
            Mesh source = skins[s].sharedMesh;
            if (source == null)
                continue;
            Vector3[] verts = source.vertices;
            Vector3[] sourceNormals = source.normals;
            worlds[s] = new Vector3[verts.Length];
            normalWorlds[s] = new Vector3[verts.Length];
            for (int i = 0; i < verts.Length; i++)
            {
                worlds[s][i] = skins[s].transform.TransformPoint(verts[i]);
                Vector3 normal = sourceNormals != null && i < sourceNormals.Length ? sourceNormals[i] : Vector3.up;
                normalWorlds[s][i] = skins[s].transform.TransformDirection(normal);
            }
        }

        Transform[] all = root.GetComponentsInChildren<Transform>(true);
        var mirroredPos = new Vector3[all.Length];
        var mirroredRot = new Quaternion[all.Length];
        for (int i = 0; i < all.Length; i++)
        {
            Vector3 local = root.InverseTransformPoint(all[i].position);
            local.x = -local.x;
            mirroredPos[i] = root.TransformPoint(local);
            Quaternion localRot = Quaternion.Inverse(root.rotation) * all[i].rotation;
            localRot = new Quaternion(localRot.x, -localRot.y, -localRot.z, localRot.w);
            mirroredRot[i] = root.rotation * localRot;
        }

        for (int i = 0; i < all.Length; i++)
        {
            if (all[i] == root)
                continue;
            all[i].SetPositionAndRotation(mirroredPos[i], mirroredRot[i]);
        }

        for (int s = 0; s < skins.Length; s++)
        {
            if (worlds[s] == null || skins[s].sharedMesh == null)
                continue;

            Mesh mesh = Instantiate(skins[s].sharedMesh);
            mesh.name = skins[s].sharedMesh.name + " Right";
            Vector3[] verts = new Vector3[worlds[s].Length];
            Vector3[] normals = new Vector3[worlds[s].Length];
            for (int i = 0; i < verts.Length; i++)
            {
                verts[i] = skins[s].transform.InverseTransformPoint(MirrorPoint(root, worlds[s][i]));
                normals[i] = skins[s].transform.InverseTransformDirection(MirrorDirection(root, normalWorlds[s][i])).normalized;
            }

            mesh.vertices = verts;
            mesh.normals = normals;
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                int[] tris = mesh.GetTriangles(sub);
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    int swap = tris[t + 1];
                    tris[t + 1] = tris[t + 2];
                    tris[t + 2] = swap;
                }

                mesh.SetTriangles(tris, sub);
            }

            Transform[] bones = skins[s].bones;
            var bindposes = new Matrix4x4[bones.Length];
            for (int i = 0; i < bones.Length; i++)
            {
                if (bones[i] == null)
                    continue;
                bindposes[i] = bones[i].worldToLocalMatrix * skins[s].transform.localToWorldMatrix;
            }

            mesh.bindposes = bindposes;
            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            skins[s].sharedMesh = mesh;
        }
    }

    static Vector3 MirrorPoint(Transform root, Vector3 world)
    {
        Vector3 local = root.InverseTransformPoint(world);
        local.x = -local.x;
        return root.TransformPoint(local);
    }

    static Vector3 MirrorDirection(Transform root, Vector3 world)
    {
        Vector3 local = root.InverseTransformDirection(world);
        local.x = -local.x;
        return root.TransformDirection(local);
    }

    static void DestroyAll<T>(Transform hand) where T : Component
    {
        T[] found = hand.GetComponentsInChildren<T>(true);
        for (int i = 0; i < found.Length; i++)
        {
            if (found[i] != null)
                Destroy(found[i].gameObject);
        }
    }

    public void RepairSavedMaterials()
    {
        EnsureMaterial(transform.Find("Pad"), pickupColor, false);
        EnsureMaterial(transform.Find("Sphere"), new Color(pickupColor.r, pickupColor.g, pickupColor.b, 0.35f), true);
        EnsureLine(transform.Find("Ring"));
        Transform iconTransform = transform.Find("Sphere/Icon");
        if (iconTransform == null)
            return;

        var renderer = iconTransform.GetComponent<Renderer>();
        if (renderer != null && (renderer.sharedMaterial == null || renderer.sharedMaterial.shader == null))
        {
            var iconMaterial = new Material(Shader.Find("HD2/PickupIcon"));
            if (icon != null)
                iconMaterial.mainTexture = icon;
            renderer.sharedMaterial = iconMaterial;
        }
    }

    static void EnsureMaterial(Transform target, Color color, bool transparent)
    {
        if (target == null)
            return;
        var renderer = target.GetComponent<Renderer>();
        if (renderer != null && renderer.sharedMaterial != null && renderer.sharedMaterial.shader != null)
            return;
        Paint(target.gameObject, color, transparent);
    }

    void EnsureLine(Transform target)
    {
        if (target == null)
            return;
        var line = target.GetComponent<LineRenderer>();
        if (line == null || (line.sharedMaterial != null && line.sharedMaterial.shader != null))
            return;
        line.material = new Material(Shader.Find("Sprites/Default"));
        line.startColor = line.endColor = pickupColor;
    }

    void SetReady(bool value)
    {
        ready = value;
        if (sphere != null)
            sphere.gameObject.SetActive(value);
        if (ring != null)
            ring.enabled = !value;
    }

    void BuildVisuals()
    {
        if (transform.Find("Pad") != null)
        {
            sphere = transform.Find("Sphere");
            iconQuad = transform.Find("Sphere/Icon");
            ring = transform.Find("Ring") != null ? transform.Find("Ring").GetComponent<LineRenderer>() : null;
            if (iconQuad == null)
                BuildIcon();
            return;
        }

        var pad = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        pad.name = "Pad";
        pad.transform.SetParent(transform, false);
        pad.transform.localPosition = new Vector3(0f, 0.015f, 0f);
        pad.transform.localScale = new Vector3(0.7f, 0.03f, 0.7f);
        RemoveCollider(pad);
        Paint(pad, pickupColor, false);

        var ball = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        ball.name = "Sphere";
        ball.transform.SetParent(transform, false);
        ball.transform.localPosition = new Vector3(0f, 1.3f, 0f);
        ball.transform.localScale = Vector3.one * 0.7f;
        RemoveCollider(ball);
        Paint(ball, new Color(pickupColor.r, pickupColor.g, pickupColor.b, 0.35f), true);
        sphere = ball.transform;

        var ringObject = new GameObject("Ring");
        ringObject.transform.SetParent(transform, false);
        ringObject.transform.localPosition = new Vector3(0f, 1.3f, 0f);
        ringObject.transform.localScale = Vector3.one * 0.7f;
        ring = ringObject.AddComponent<LineRenderer>();
        ring.useWorldSpace = false;
        ring.loop = false;
        ring.widthMultiplier = 0.025f;
        ring.positionCount = 0;
        ring.material = new Material(Shader.Find("Sprites/Default"));
        ring.startColor = ring.endColor = pickupColor;
        ring.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        ring.enabled = false;

        BuildIcon();
    }

    void BuildIcon()
    {
        if (sphere == null || sphere.Find("Icon") != null)
            return;

        var iconObject = GameObject.CreatePrimitive(PrimitiveType.Quad);
        iconObject.name = "Icon";
        iconObject.transform.SetParent(sphere, false);
        iconObject.transform.localPosition = Vector3.zero;
        iconObject.transform.localScale = Vector3.one * 0.48f;
        RemoveCollider(iconObject);
        var iconMaterial = new Material(Shader.Find("HD2/PickupIcon"));
        if (icon != null)
            iconMaterial.mainTexture = icon;
        iconObject.GetComponent<Renderer>().sharedMaterial = iconMaterial;
        iconQuad = iconObject.transform;
    }

    void SetRing(float amount)
    {
        if (ring == null)
            return;

        const int segments = 40;
        int count = Mathf.Max(2, Mathf.CeilToInt(segments * Mathf.Clamp01(amount)));
        ring.positionCount = count;
        float radius = 0.28f;
        for (int i = 0; i < count; i++)
        {
            float t = count == 1 ? 0f : i / (float)(segments - 1);
            float angle = t * Mathf.PI * 2f - Mathf.PI * 0.5f;
            ring.SetPosition(i, new Vector3(Mathf.Cos(angle) * radius, Mathf.Sin(angle) * radius, 0f));
        }
    }

    static void StripColliders(GameObject target)
    {
        Collider[] colliders = target.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < colliders.Length; i++)
            RemoveCollider(colliders[i].gameObject);
    }

    static void RemoveCollider(GameObject target)
    {
        var collider = target.GetComponent<Collider>();
        if (collider == null)
            return;
        if (Application.isPlaying)
            Destroy(collider);
        else
            DestroyImmediate(collider);
    }

    static void Paint(GameObject target, Color color, bool transparent)
    {
        var shader = Shader.Find(transparent ? "Universal Render Pipeline/Unlit" : "Universal Render Pipeline/Lit");
        var material = new Material(shader);
        material.color = color;
        if (transparent)
        {
            material.SetFloat("_Surface", 1f);
            material.SetOverrideTag("RenderType", "Transparent");
            material.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            material.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            material.SetInt("_ZWrite", 0);
            material.renderQueue = 3000;
        }

        target.GetComponent<Renderer>().sharedMaterial = material;
    }
}
