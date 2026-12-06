using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Lava kills on contact, exactly like water: it is an Hd2Water, so bodies
/// can't stand on it, bots steer clear of it and touching it is instant death.
/// It burns with embers and smoke instead of splashing.
/// </summary>
public class Hd2Lava : Hd2Water
{
    static readonly List<Hd2Lava> active = new List<Hd2Lava>();

    void OnEnable() { active.Add(this); }
    void OnDisable() { active.Remove(this); }

    /// <summary>True when the point is on or just above any lava surface.</summary>
    public static bool Covers(Vector3 point)
    {
        for (int i = 0; i < active.Count; i++)
        {
            var colliders = active[i].GetComponentsInChildren<Collider>();
            for (int c = 0; c < colliders.Length; c++)
            {
                Bounds bounds = colliders[c].bounds;
                bounds.Expand(new Vector3(0.1f, 1f, 0.1f));
                if (bounds.Contains(point))
                    return true;
            }
        }

        return false;
    }

    // Bubbles and the bubbling sound only where the lava is open to the sky (much of a pool
    // can run under floors), found once with a grid of downward rays.
    const float BubbleCell = 0.5f;
    const float SoundNear = 1f;   // full volume within this many metres of open lava
    const float SoundFar = 4.5f;  // silent beyond this: only heard standing at the edge
    readonly List<Vector3> openCells = new List<Vector3>();
    AudioSource bubbling;
    AudioListener listener;

    void Start()
    {
        var surface = GetComponent<MeshRenderer>();
        if (surface == null)
            return;
        Mesh open = OpenSurface(surface.bounds, out float area);
        if (open == null || area < 1f)
            return;
        AddBubbles(open, area);
        AddSound();
    }

    void AddSound()
    {
        var clip = Resources.Load<AudioClip>("Audio/LavaLoop");
        if (clip == null)
            return;
        var soundObject = new GameObject("Bubbling");
        soundObject.transform.SetParent(transform, false);
        bubbling = soundObject.AddComponent<AudioSource>();
        Hd2Audio.Route(bubbling, Hd2Audio.Channel.Game);
        bubbling.clip = clip;
        bubbling.loop = true;
        bubbling.playOnAwake = false;
        bubbling.spatialBlend = 1f;
        bubbling.dopplerLevel = 0f;
        bubbling.rolloffMode = AudioRolloffMode.Linear;
        bubbling.minDistance = SoundNear;
        bubbling.maxDistance = SoundFar;
        bubbling.time = Random.Range(0f, clip.length * 0.9f);
        bubbling.Play();
    }

    // The sound sits on the open lava nearest the listener, so the whole edge sounds the same.
    void Update()
    {
        if (bubbling == null || openCells.Count == 0)
            return;
        if (listener == null || !listener.isActiveAndEnabled)
        {
            listener = FindFirstObjectByType<AudioListener>();
            if (listener == null)
                return;
        }

        Vector3 ear = listener.transform.position;
        float h = BubbleCell * 0.5f;
        Vector3 best = openCells[0];
        float bestDistance = float.MaxValue;
        for (int i = 0; i < openCells.Count; i++)
        {
            Vector3 c = openCells[i];
            Vector3 p = new Vector3(Mathf.Clamp(ear.x, c.x - h, c.x + h), c.y, Mathf.Clamp(ear.z, c.z - h, c.z + h));
            float d = (p - ear).sqrMagnitude;
            if (d < bestDistance)
            {
                bestDistance = d;
                best = p;
            }
        }

        bubbling.transform.position = best;
    }

    // Glowing bubbles that swell on the surface and pop with a few sparks; decoration only.
    // About one every 6 square metres of open lava per second.
    void AddBubbles(Mesh open, float area)
    {
        var material = Resources.Load<Material>("LavaBubble");
        if (material == null)
            return;

        var bubblesObject = new GameObject("Bubbles");
        bubblesObject.transform.SetParent(transform, false);
        var bubbles = bubblesObject.AddComponent<ParticleSystem>();
        bubbles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = bubbles.main;
        main.loop = true;
        main.playOnAwake = false;
        main.startLifetime = new ParticleSystem.MinMaxCurve(1.2f, 2.6f);
        main.startSpeed = 0f;
        main.startSize = new ParticleSystem.MinMaxCurve(0.16f, 0.5f);
        main.startColor = new ParticleSystem.MinMaxGradient(new Color(1f, 0.6f, 0.18f), new Color(1f, 0.42f, 0.1f));
        main.gravityModifier = 0f;
        main.maxParticles = Mathf.Clamp(Mathf.CeilToInt(area * 0.5f), 8, 120);
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.scalingMode = ParticleSystemScalingMode.Hierarchy; // the lava itself is scaled and mirrored

        var emission = bubbles.emission;
        emission.rateOverTime = area / 6f;

        // the open cells, in world space (the bubbles object sits at the world origin)
        bubblesObject.transform.SetParent(null, false);
        bubblesObject.transform.SetParent(transform, true);
        var shape = bubbles.shape;
        shape.shapeType = ParticleSystemShapeType.Mesh;
        shape.mesh = open;
        shape.meshShapeType = ParticleSystemMeshShapeType.Triangle;
        shape.position = Vector3.zero;

        // swell slowly, then pop at the end of life
        var size = bubbles.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
            new Keyframe(0f, 0f, 0f, 2f), new Keyframe(0.75f, 0.85f), new Keyframe(1f, 1f)));

        // the skin cools a little as it stretches
        var colour = bubbles.colorOverLifetime;
        colour.enabled = true;
        var g = new Gradient();
        g.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(new Color(0.8f, 0.55f, 0.45f), 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
        colour.color = g;

        var renderer = bubblesObject.GetComponent<ParticleSystemRenderer>();
        renderer.renderMode = ParticleSystemRenderMode.Mesh;
        renderer.mesh = Resources.GetBuiltinResource<Mesh>("Sphere.fbx"); // centred on the surface: a dome
        renderer.sharedMaterial = material;
        renderer.enableGPUInstancing = true;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;

        // a few sparks when each one pops
        var popObject = new GameObject("Pop");
        popObject.transform.SetParent(bubblesObject.transform, false);
        var pop = popObject.AddComponent<ParticleSystem>();
        pop.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var popMain = pop.main;
        popMain.loop = false;
        popMain.playOnAwake = false;
        popMain.startLifetime = new ParticleSystem.MinMaxCurve(0.3f, 0.65f);
        popMain.startSpeed = new ParticleSystem.MinMaxCurve(0.8f, 2.2f);
        popMain.startSize = new ParticleSystem.MinMaxCurve(0.03f, 0.06f);
        popMain.startColor = new ParticleSystem.MinMaxGradient(new Color(1f, 0.55f, 0.12f), new Color(1f, 0.85f, 0.35f));
        popMain.gravityModifier = 1f;
        popMain.maxParticles = 200;
        popMain.simulationSpace = ParticleSystemSimulationSpace.World;
        var popEmission = pop.emission;
        popEmission.rateOverTime = 0f;
        popEmission.SetBursts(new[] { new ParticleSystem.Burst(0f, 3, 6) });
        var popShape = pop.shape;
        popShape.shapeType = ParticleSystemShapeType.Hemisphere;
        popShape.radius = 0.1f;
        popShape.rotation = new Vector3(-90f, 0f, 0f);
        var popRenderer = popObject.GetComponent<ParticleSystemRenderer>();
        popRenderer.sharedMaterial = Hd2Shot.ParticleMaterial();
        popRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        popRenderer.receiveShadows = false;

        var subs = bubbles.subEmitters;
        subs.enabled = true;
        subs.AddSubEmitter(pop, ParticleSystemSubEmitterType.Death, ParticleSystemSubEmitterProperties.InheritNothing);

        bubbles.Play(true);
    }

    // A mesh of the BubbleCell squares of lava surface that nothing covers, in world space.
    Mesh OpenSurface(Bounds lava, out float area)
    {
        area = 0f;
        var verts = new List<Vector3>();
        var tris = new List<int>();
        float top = lava.max.y;
        float h = BubbleCell * 0.5f;
        var colliders = GetComponentsInChildren<Collider>();

        // Test against what is drawn, not just colliders (a walkway's collider need not match
        // its mesh): give each visible piece above the lava a temporary mesh collider.
        var probes = new List<GameObject>();
        var reach = new Bounds(lava.center + Vector3.up * 10f, lava.size + new Vector3(0f, 20f, 0f));
        foreach (var r in FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
        {
            if (r.transform.IsChildOf(transform) || !r.enabled || r.bounds.max.y <= top + 0.005f || !r.bounds.Intersects(reach))
                continue;
            var f = r.GetComponent<MeshFilter>();
            if (f == null || f.sharedMesh == null || !f.sharedMesh.isReadable)
                continue;
            var probe = new GameObject("Lava cover probe");
            probe.transform.SetParent(r.transform, false);
            probe.AddComponent<MeshCollider>().sharedMesh = f.sharedMesh;
            probes.Add(probe);
        }

        Physics.SyncTransforms();
        for (float x = lava.min.x + h; x < lava.max.x; x += BubbleCell)
        {
            for (float z = lava.min.z + h; z < lava.max.z; z += BubbleCell)
            {
                var hits = Physics.RaycastAll(new Vector3(x, top + 30f, z), Vector3.down, 31f, ~0, QueryTriggerInteraction.Collide);
                bool overLava = false, covered = false;
                for (int i = 0; i < hits.Length; i++)
                {
                    if (System.Array.IndexOf(colliders, hits[i].collider) >= 0)
                        overLava = true;
                    else if (!hits[i].collider.isTrigger && hits[i].point.y > top + 0.005f)
                        covered = true;
                }

                if (!overLava || covered)
                    continue;
                openCells.Add(new Vector3(x, top, z));
                int v = verts.Count;
                verts.Add(new Vector3(x - h, top, z - h));
                verts.Add(new Vector3(x - h, top, z + h));
                verts.Add(new Vector3(x + h, top, z + h));
                verts.Add(new Vector3(x + h, top, z - h));
                tris.AddRange(new[] { v, v + 1, v + 2, v, v + 2, v + 3 });
                area += BubbleCell * BubbleCell;
            }
        }

        for (int i = 0; i < probes.Count; i++)
            DestroyImmediate(probes[i]);
        if (verts.Count == 0)
            return null;
        var mesh = new Mesh { name = "Open lava" };
        mesh.SetVertices(verts);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    public static void Burn(Vector3 point, bool body)
    {
        var burn = new GameObject(body ? "RobotBurn" : "BulletBurn");
        burn.transform.SetPositionAndRotation(point + Vector3.up * 0.04f, Quaternion.LookRotation(Vector3.up));

        float scale = body ? 1f : 0.42f;
        var embers = burn.AddComponent<ParticleSystem>();
        Configure(embers, scale, body ? 32 : 10, false, new Color(1f, 0.55f, 0.1f, 1f), new Color(1f, 0.85f, 0.3f, 1f));
        var smokeObject = new GameObject("Smoke");
        smokeObject.transform.SetParent(burn.transform, false);
        var smoke = smokeObject.AddComponent<ParticleSystem>();
        Configure(smoke, scale * 1.6f, body ? 20 : 6, true, new Color(0.12f, 0.1f, 0.09f, 0.6f), new Color(0.3f, 0.26f, 0.22f, 0.35f));
        var smokeMain = smoke.main;
        smokeMain.gravityModifier = -0.25f;
        smokeMain.startLifetime = new ParticleSystem.MinMaxCurve(0.6f, 1.2f);
        embers.Play();
        smoke.Play();
        Object.Destroy(burn, 2f);
    }
}
