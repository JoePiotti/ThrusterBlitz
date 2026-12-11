using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Builds Night Mode into the open map: a "Night Mode" object (Hd2NightMode) with the
/// night sky and a set of wall torches, switched off until a match rolls night.
/// Torches are placed by probing the map's colliders for walls next to open floor, on one
/// half of the map, then mirrored to the other half so neither team gets more light.
/// Running it again replaces the torches.
/// </summary>
public static class Hd2NightTorches
{
    const string Folder = "Assets/Art/Night";
    const float Spacing = 13f;
    // Fortress is tighter (keeps, a village street): torches closer together.
    const float FortressSpacing = 9f;
    static float spacing = Spacing;
    const int MaxPerSide = 22;
    // Fortress: as many torch lights as Payload Race ends up with (32), for the Quest.
    const int FortressMaxPerSide = 16;
    const float TorchHeight = 2.3f;
    const float Grid = 2.5f;

    static readonly string[] SkipRoots = { "Payload", "Pickups", "VRPlayer", "Bots", "Finish Banner", "Spline", "MirrorPlane", "Medieval Decor", "Support",
        "Night Mode", "Water", "Zipline", "Rails", "King of the Hill", "Game Modes", "Flag Stand", "Spawns" };

    // Fortress: torches hang on built walls only, not on the cliffs, the plateau and ledge
    // sides or the rocks (those still count as floor and as the wall behind a torch's light).
    static readonly string[] NaturalRock = { "Cliff", "Plateau", "Village Ledge", "Ridge", "Boulder", "Ground" };

    // Payload Race leaves its raised platforms (decks) out; on Fortress the keep walls, the
    // plateau and the ledges are platforms too, so they count there.
    static bool skipPlatforms = true;

    [MenuItem("HD2/Night Mode/Place Torches")]
    public static void Place()
    {
        var scene = EditorSceneManager.GetActiveScene();
        Physics.SyncTransforms();

        GameObject root = GameObject.Find("Night Mode");
        if (root == null)
            root = new GameObject("Night Mode");
        var night = root.GetComponent<Hd2NightMode>();
        if (night == null)
            night = root.AddComponent<Hd2NightMode>();

        Transform old = root.transform.Find("Torches");
        if (old != null)
            Object.DestroyImmediate(old.gameObject);
        var torchRoot = new GameObject("Torches");
        torchRoot.transform.SetParent(root.transform, false);

        Materials mats = LoadMaterials();
        night.nightSky = mats.sky;
        night.torches = torchRoot;
        foreach (var light in Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
            if (light.type == LightType.Directional)
                night.sun = light;

        Bounds bounds = MapBounds(out Transform mirror);
        Vector3 mirrorPoint = mirror != null ? mirror.position : bounds.center;
        Vector3 mirrorNormal = mirror != null ? MirrorNormal(mirror) : Vector3.right;

        List<Spot> spots = FindSpots(bounds, mirrorPoint, mirrorNormal);
        var picked = new List<Spot>();
        int perSide = 0;
        foreach (Spot s in spots)
        {
            if (perSide >= (skipPlatforms ? MaxPerSide : FortressMaxPerSide))
                break;
            Spot m = Mirror(s, mirrorPoint, mirrorNormal);
            if (!Clear(picked, s.pos) || !Clear(picked, m.pos) || (s.pos - m.pos).magnitude < spacing * 0.6f)
                continue;
            if (!WallAt(m))
                continue;
            picked.Add(s);
            picked.Add(m);
            perSide++;
        }

        for (int i = 0; i < picked.Count; i++)
            BuildTorch(torchRoot.transform, picked[i], i, mats);

        torchRoot.SetActive(false);
        EditorSceneManager.MarkSceneDirty(scene);
        Debug.Log("Hd2 Night Mode: " + picked.Count + " torches placed (" + spots.Count + " candidate spots).");
    }

    struct Spot
    {
        public Vector3 pos;     // On the wall, at torch height.
        public Vector3 normal;  // Out of the wall.
        public float floorY;
        public float score;
    }

    static bool Clear(List<Spot> picked, Vector3 p)
    {
        foreach (Spot s in picked)
            if ((s.pos - p).sqrMagnitude < spacing * spacing)
                return false;
        return true;
    }

    static Bounds MapBounds(out Transform mirror)
    {
        mirror = null;
        GameObject map = GameObject.Find("map");
        skipPlatforms = map != null;
        spacing = skipPlatforms ? Spacing : FortressSpacing;
        if (map == null)
            map = GameObject.Find("Fortress");
        var b = new Bounds();
        bool first = true;
        foreach (var c in map.GetComponentsInChildren<Collider>())
        {
            if (first) { b = c.bounds; first = false; }
            else b.Encapsulate(c.bounds);
        }
        Transform m = map.transform.Find("MirrorPlane");
        if (m == null)
        {
            // Fortress keeps its MirrorPlane at the top of the scene, switched off.
            foreach (var t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (t.name == "MirrorPlane" && !EditorUtility.IsPersistent(t))
                    m = t;
        }
        if (m != null)
            mirror = m;
        return b;
    }

    static Vector3 MirrorNormal(Transform mirror)
    {
        // The plane's flat axis is its smallest scale (a quad or flattened cube).
        Vector3 s = mirror.lossyScale;
        var mf = mirror.GetComponent<MeshFilter>();
        if (mf != null && mf.sharedMesh != null)
        {
            Vector3 size = Vector3.Scale(mf.sharedMesh.bounds.size, s);
            // A plain cube has no flat axis: its up is the normal, as in Hd2MirrorSides.
            if (Mathf.Max(size.x, size.y, size.z) - Mathf.Min(size.x, size.y, size.z) < 0.01f)
                return mirror.up;
            if (size.x <= size.y && size.x <= size.z) return mirror.right;
            if (size.z <= size.y) return mirror.forward;
            return mirror.up;
        }
        // An empty MirrorPlane: its up is the normal, as in Hd2MirrorSides.
        return mirror.up;
    }

    static Spot Mirror(Spot s, Vector3 o, Vector3 n)
    {
        Spot m = s;
        m.pos = s.pos - 2f * Vector3.Dot(s.pos - o, n) * n;
        m.normal = s.normal - 2f * Vector3.Dot(s.normal, n) * n;
        return m;
    }

    static bool Skip(Collider c)
    {
        if (c == null || c.isTrigger || c.attachedRigidbody != null)
            return true;
        for (Transform t = c.transform; t != null; t = t.parent)
            foreach (string s in SkipRoots)
                if (t.name.Contains(s))
                    return true;
        return skipPlatforms && c.GetComponentInParent<Hd2Platform>() != null;
    }

    static bool Rock(Collider c)
    {
        if (skipPlatforms)
            return false;   // Payload Race: placed as before
        foreach (string s in NaturalRock)
            if (c.name.StartsWith(s))
                return true;
        return false;
    }

    static bool Hit(Vector3 from, Vector3 dir, float dist, out RaycastHit hit)
    {
        RaycastHit[] hits = Physics.RaycastAll(from, dir, dist, ~0, QueryTriggerInteraction.Ignore);
        hit = default;
        float best = float.MaxValue;
        foreach (var h in hits)
        {
            if (Skip(h.collider) || h.distance >= best)
                continue;
            best = h.distance;
            hit = h;
        }
        return best < float.MaxValue;
    }

    static bool WallAt(Spot s)
    {
        return Hit(s.pos + s.normal * 0.6f, -s.normal, 1.2f, out RaycastHit h) && Mathf.Abs(h.normal.y) < 0.25f && !Rock(h.collider);
    }

    static List<Spot> FindSpots(Bounds b, Vector3 mirrorPoint, Vector3 mirrorNormal)
    {
        var spots = new List<Spot>();
        // Capture the Flag: the walls round each flag are lit first.
        var flags = new List<Vector3>();
        foreach (var t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (t.name.StartsWith("Flag Stand") && !EditorUtility.IsPersistent(t))
                flags.Add(t.position);
        var dirs = new Vector3[8];
        for (int i = 0; i < 8; i++)
            dirs[i] = Quaternion.Euler(0, i * 45f, 0) * Vector3.forward;

        for (float x = b.min.x; x <= b.max.x; x += Grid)
        for (float z = b.min.z; z <= b.max.z; z += Grid)
        {
            Vector3 top = new Vector3(x, b.max.y + 5f, z);
            if (Vector3.Dot(top - mirrorPoint, mirrorNormal) < 0f)
                continue;

            RaycastHit[] downs = Physics.RaycastAll(top, Vector3.down, b.size.y + 10f, ~0, QueryTriggerInteraction.Ignore);
            foreach (var down in downs)
            {
                if (down.normal.y < 0.9f || Skip(down.collider))
                    continue;
                float floorY = down.point.y;
                Vector3 feet = down.point + Vector3.up * 0.05f;
                // Somewhere a player can stand: room overhead, and not under water or lava.
                if (Hit(feet, Vector3.up, 3.2f, out _))
                    continue;
                string n = down.collider.name.ToLowerInvariant();
                if (n.Contains("water") || n.Contains("lava"))
                    continue;

                foreach (Vector3 d in dirs)
                {
                    Vector3 at = feet + Vector3.up * TorchHeight;
                    if (!Hit(at, d, 2.6f, out RaycastHit wall) || Mathf.Abs(wall.normal.y) > 0.2f || Rock(wall.collider))
                        continue;
                    Vector3 wn = new Vector3(wall.normal.x, 0, wall.normal.z).normalized;
                    // The wall must reach down to this floor and up past the torch.
                    if (!Hit(feet + Vector3.up * 0.6f, -wn, wall.distance + 0.6f, out RaycastHit low) || Mathf.Abs(low.normal.y) > 0.2f)
                        continue;
                    if (!Hit(at + Vector3.up * 0.9f - wn * (wall.distance - 0.5f), -wn, 1.2f, out RaycastHit high) || Mathf.Abs(high.normal.y) > 0.2f)
                        continue;
                    // Wide enough to look like a proper wall either side.
                    Vector3 side = Vector3.Cross(Vector3.up, wn);
                    Vector3 onWall = wall.point + wn * 0.3f;
                    if (!Hit(onWall + side * 1.2f, -wn, 0.6f, out _) || !Hit(onWall - side * 1.2f, -wn, 0.6f, out _))
                        continue;

                    // Facing into the arena: the outside of the boundary walls looks at open sky.
                    if (!Hit(wall.point + wn * 0.5f, wn, 200f, out _))
                        continue;

                    var s = new Spot
                    {
                        pos = wall.point + wn * 0.02f,
                        normal = wn,
                        floorY = floorY,
                        score = Hash(wall.point) + (floorY < b.min.y + 3f ? 0.25f : 0f) + NearFlag(flags, wall.point + wn * 0.3f)
                    };
                    spots.Add(s);
                }
            }
        }

        spots.Sort((a, c) => c.score.CompareTo(a.score));
        return spots;
    }

    static float NearFlag(List<Vector3> flags, Vector3 p)
    {
        // Close to a flag and in plain sight of it (not behind the wall of a spawn hall).
        foreach (Vector3 f in flags)
        {
            Vector3 to = f + Vector3.up * 1f - p;
            if (new Vector2(to.x, to.z).sqrMagnitude < 15f * 15f && Mathf.Abs(to.y) < 4f && !Hit(p, to.normalized, to.magnitude, out _))
                return 2f;
        }
        return 0f;
    }

    static float Hash(Vector3 p)
    {
        float h = Mathf.Sin(p.x * 12.9898f + p.z * 78.233f + p.y * 37.719f) * 43758.5453f;
        return h - Mathf.Floor(h);
    }

    class Materials
    {
        public Material sky, wood, iron, flame, halo, pool;
    }

    static Materials LoadMaterials()
    {
        if (!AssetDatabase.IsValidFolder(Folder))
            AssetDatabase.CreateFolder("Assets/Art", "Night");
        var m = new Materials();
        m.sky = Mat("NightSky", "HD2/NightSky", null);
        m.wood = Lit("TorchWood", new Color(0.32f, 0.2f, 0.12f));
        m.iron = Lit("TorchIron", new Color(0.16f, 0.15f, 0.15f));
        m.flame = Mat("TorchFlame", "HD2/TorchGlow", x =>
        {
            x.SetFloat("_Shape", 1); x.SetFloat("_Billboard", 1); x.SetFloat("_Intensity", 1.6f);
            x.SetColor("_Color", new Color(1f, 0.42f, 0.08f)); x.SetColor("_Core", new Color(1f, 0.9f, 0.55f));
        });
        m.halo = Mat("TorchHalo", "HD2/TorchGlow", x =>
        {
            x.SetFloat("_Shape", 0); x.SetFloat("_Billboard", 1); x.SetFloat("_Intensity", 0.35f);
            x.SetColor("_Color", new Color(1f, 0.45f, 0.12f)); x.SetColor("_Core", new Color(1f, 0.75f, 0.4f));
        });
        m.pool = Mat("TorchPool", "HD2/TorchGlow", x =>
        {
            x.SetFloat("_Shape", 0); x.SetFloat("_Billboard", 0); x.SetFloat("_Intensity", 0.75f);
            x.SetColor("_Color", new Color(1f, 0.42f, 0.1f)); x.SetColor("_Core", new Color(1f, 0.62f, 0.28f));
        });
        AssetDatabase.SaveAssets();
        return m;
    }

    static Material Mat(string name, string shader, System.Action<Material> setup)
    {
        string path = Folder + "/" + name + ".mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            mat = new Material(Shader.Find(shader));
            AssetDatabase.CreateAsset(mat, path);
        }
        mat.shader = Shader.Find(shader);
        setup?.Invoke(mat);
        mat.enableInstancing = true;
        EditorUtility.SetDirty(mat);
        return mat;
    }

    static Material Lit(string name, Color color)
    {
        return Mat(name, "Universal Render Pipeline/Simple Lit", x =>
        {
            x.SetColor("_BaseColor", color);
            x.SetFloat("_Smoothness", 0.15f);
        });
    }

    static void BuildTorch(Transform parent, Spot s, int index, Materials mats)
    {
        var torch = new GameObject("Torch " + index);
        torch.transform.SetParent(parent, false);
        torch.transform.position = s.pos;
        torch.transform.rotation = Quaternion.LookRotation(s.normal, Vector3.up);
        var model = new GameObject("Model").transform;
        model.SetParent(torch.transform, false);
        model.localScale = Vector3.one * 1.35f;

        // Wall plate and bracket.
        Part(model, PrimitiveType.Cube, mats.iron, new Vector3(0, -0.05f, 0.02f), Quaternion.identity, new Vector3(0.14f, 0.3f, 0.04f));
        Part(model, PrimitiveType.Cube, mats.iron, new Vector3(0, -0.12f, 0.12f), Quaternion.identity, new Vector3(0.05f, 0.04f, 0.2f));
        // Handle, leaning out from the wall, with a small iron cup at the top.
        Quaternion lean = Quaternion.Euler(25f, 0, 0);
        Vector3 handleCentre = new Vector3(0, -0.02f, 0.2f);
        Part(model, PrimitiveType.Cylinder, mats.wood, handleCentre, lean, new Vector3(0.06f, 0.25f, 0.06f));
        Vector3 cupPos = handleCentre + lean * new Vector3(0, 0.25f, 0);
        Part(model, PrimitiveType.Cylinder, mats.iron, cupPos, lean, new Vector3(0.13f, 0.05f, 0.13f));

        Vector3 flamePos = cupPos + new Vector3(0, 0.2f, 0.03f);
        Quad(model, "Flame", mats.flame, flamePos, Quaternion.identity, new Vector2(0.3f, 0.5f));
        Quad(model, "Halo", mats.halo, flamePos + new Vector3(0, -0.05f, 0), Quaternion.identity, new Vector2(1.4f, 1.4f));

        // Pools of light on the wall behind and the floor below.
        Quad(torch.transform, "Wall Glow", mats.pool, new Vector3(0, 0.05f, 0.01f), Quaternion.identity, new Vector2(4f, 4f));
        float drop = s.pos.y - s.floorY;
        Quad(torch.transform, "Floor Glow", mats.pool, new Vector3(0, -drop + 0.02f, 1.2f), Quaternion.Euler(90f, 0, 0), new Vector2(5f, 5f));

        var lightGo = new GameObject("Light");
        lightGo.transform.SetParent(model, false);
        lightGo.transform.localPosition = flamePos + new Vector3(0, 0, 0.35f);
        var light = lightGo.AddComponent<Light>();
        light.type = LightType.Point;
        light.color = new Color(1f, 0.58f, 0.24f);
        light.range = 9f;
        light.intensity = 6f;
        light.shadows = LightShadows.None;
        light.lightmapBakeType = LightmapBakeType.Realtime;
    }

    static void Part(Transform parent, PrimitiveType type, Material mat, Vector3 pos, Quaternion rot, Vector3 scale)
    {
        GameObject g = GameObject.CreatePrimitive(type);
        Object.DestroyImmediate(g.GetComponent<Collider>());
        g.name = type.ToString();
        g.transform.SetParent(parent, false);
        g.transform.localPosition = pos;
        g.transform.localRotation = rot;
        g.transform.localScale = scale;
        var r = g.GetComponent<MeshRenderer>();
        r.sharedMaterial = mat;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    static void Quad(Transform parent, string name, Material mat, Vector3 pos, Quaternion rot, Vector2 size)
    {
        GameObject g = GameObject.CreatePrimitive(PrimitiveType.Quad);
        Object.DestroyImmediate(g.GetComponent<Collider>());
        g.name = name;
        g.transform.SetParent(parent, false);
        g.transform.localPosition = pos;
        g.transform.localRotation = rot;
        g.transform.localScale = new Vector3(size.x, size.y, 1f);
        var r = g.GetComponent<MeshRenderer>();
        r.sharedMaterial = mat;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
    }
}
