using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.ProBuilder;
using UnityEngine.Rendering;

/// <summary>
/// Tools > HD2 > Apply Atomic Desert Look to Roswell (open scene).
/// Skins the Roswell map (Hd2RoswellMap) face by face, for what each face is and where it sits:
///   ground       - painted desert sand; a scorch over the crater and the skid along the trench
///   edge walls   - dry-stacked red sandstone with flat capstones
///   bases        - Army concrete, tar-and-gravel roof, a starred team band
///   hangar       - corrugated steel outside, green-and-steel inside, concrete floor
///   diner        - chrome skirt and cream enamel outside, checker wainscot and atomic
///                  wallpaper inside, checker floor, a formica counter
///   towers       - painted steel legs (red and white on the radar), tread plate decks with
///                  hazard edges, a team water tank with ROSWELL on it, a white radar dish
///   vehicles     - olive drab with Army stars, grilles and windscreens, canvas, tyres, tracks
///   cover        - stencilled crates, sandbags, concrete, alien debris
///   saucer       - pearly plates, a band of glowing portholes, glowing conduits inside
///   flag stands  - a landing pad on the pedestal; the flags carry an alien face
/// Decor (no colliders, under "Roswell Decor"): floors inside the buildings, the diner's neon
/// sign, the airfield and keep-out signs, and telephone poles along the outside of the wall.
/// Rails, shields, pickups, the desert outside and the scoreboards keep their look. Undo works.
/// Textures and materials: Assets/Materials/RoswellLook (Tools/roswell_look/gen.py).
/// Run it again after rebuilding the map.
/// </summary>
static class Hd2RoswellLook
{
    const string Folder = "Assets/Materials/RoswellLook/";
    const string MeshFolder = "Assets/Materials/RoswellLook/Meshes/";
    const string RootName = "Roswell";
    const string DecorName = "Roswell Decor";
    const float HalfX = 26f;
    const float HalfZ = 37f;
    const float Pit = -1.8f;

    enum Map
    {
        Keep,
        Fit,    // the whole (coplanar) face shows the whole texture
        Bands,  // u repeats in whole tiles along the face, v spans it bottom to top
        Tiles,  // whole tiles both ways, fitted to the face (crates: 2 x 2 faces per texture)
        World   // world-anchored tiles; walls use height above the ground for v
    }

    struct Pick
    {
        public string material;
        public Map map;
        public float tileU;
        public float tileV;

        public Pick(string material, Map map, float tileU = 1f, float tileV = 1f)
        {
            this.material = material;
            this.map = map;
            this.tileU = tileU;
            this.tileV = tileV;
        }
    }

    struct FaceInfo
    {
        public Vector3 normal;
        public float area;
        public float minY;
        public float height;
        public Vector3 center;
        public bool inside;
    }

    static readonly Pick KeepFace = new Pick(null, Map.Keep);
    static Pick W(string m, float u, float v) => new Pick(m, Map.World, u, v);

    [MenuItem("Tools/HD2/Apply Atomic Desert Look to Roswell (open scene)")]
    static void ApplyMenu()
    {
        Apply();
    }

    /// <summary>Batch entry: open Roswell, skin it, save it.</summary>
    public static void ApplyAndSave()
    {
        var scene = EditorSceneManager.OpenScene("Assets/Scenes/Roswell.unity", OpenSceneMode.Single);
        if (Apply())
            EditorSceneManager.SaveScene(scene);
    }

    public static bool Apply()
    {
        Transform root = null;
        foreach (var t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (t.name == RootName && t.parent == null && !EditorUtility.IsPersistent(t))
                root = t;
        }

        if (root == null)
        {
            Debug.LogWarning("Roswell look: no Roswell in the open scene.");
            return false;
        }

        if (!AssetDatabase.IsValidFolder(MeshFolder.TrimEnd('/')))
            AssetDatabase.CreateFolder(Folder.TrimEnd('/'), "Meshes");

        var cache = new Dictionary<string, Material>();
        var missing = new HashSet<string>();
        centers.Clear();

        // Old decor first, so it isn't skinned as part of the map.
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t != null && t.name == DecorName)
                Undo.DestroyObjectImmediate(t.gameObject);
        }

        int styled = 0;
        var skipped = new SortedSet<string>();
        foreach (var pb in root.GetComponentsInChildren<ProBuilderMesh>(true))
        {
            string role = RoleOf(pb.transform);
            var renderer = pb.GetComponent<MeshRenderer>();
            if (role == null || renderer == null)
            {
                skipped.Add(pb.name);
                continue;
            }

            Undo.RegisterCompleteObjectUndo(new Object[] { pb, renderer }, "Atomic Desert look");
            Style(pb, renderer, role, TeamOf(pb.transform), cache, missing);
            EditorUtility.SetDirty(pb);
            EditorUtility.SetDirty(renderer);
            styled++;
        }

        int special = StyleSpecial(root, cache, missing);
        int flags = StyleFlagStands(cache, missing);
        int decor = AddDecor(root, cache, missing);
        if (missing.Count > 0)
            Debug.LogWarning("Roswell look: missing materials in " + Folder + ": " + string.Join(", ", missing));
        EditorSceneManager.MarkSceneDirty(root.gameObject.scene);
        Debug.Log("Roswell look: styled " + styled + " faces' objects, " + special + " special, " + flags + " flag parts, " +
            decor + " decor pieces. Left as they were: " + string.Join(", ", skipped));
        return true;
    }

    // ---------------------------------------------------------------- roles
    static string RoleOf(Transform t)
    {
        string n = t.name;
        if (Under(t, "Rail Blue") || Under(t, "Rail Red") || n.StartsWith("Rail "))
            return null;
        if (Under(t, "Boundary"))
        {
            if (n.StartsWith("Low Wall"))
                return "rockwall";
            if (n == "Base Back Wall")
                return "concrete";
            if (n == "Sign")
                return "billboard";
            if (n == "Sign Post")
                return "post";
            return null;
        }

        if (Under(t, "Base"))
        {
            if (n == "Base Roof")
                return "flatroof";
            if (n == "Base Trim")
                return "band";
            return "concrete";
        }

        bool hangar = Under(t, "Hangar"), diner = Under(t, "Diner");
        if (hangar || diner)
        {
            if (n == "Roof Edge")
                return "band";
            if (n.StartsWith("Catwalk Cover"))
                return "crate";
            if (n.StartsWith("Catwalk"))
                return "deck";
            if (n == "Work Bench")
                return "bench";
            if (n == "Counter")
                return "counter";
            if (n == "Roof")
                return diner ? "dinerroof" : "hangarroof";
            return diner ? "diner" : "hangar";
        }

        bool water = Under(t, "Water Tower"), radar = Under(t, "Radar Tower");
        if (water || radar)
        {
            if (n == "Leg")
                return radar ? "radarleg" : "leg";
            if (n.EndsWith("Cover"))
                return "crate";
            if (n == "Top Edge")
                return "band";
            return "deck";
        }

        if (Under(t, "Vehicles"))
        {
            switch (n)
            {
                case "Canvas":
                case "Seats":
                    return "canvas";
                case "Team Plate":
                    return "band";
                case "Track":
                    return "track";
                case "Hood":
                    return "hood";
                case "Windshield":
                    return "windshield";
                case "Cab":
                case "Body":
                case "Hull":
                    return "starred";
                default:
                    return "army";
            }
        }

        if (Under(t, "Cover"))
        {
            if (n.StartsWith("Crate"))
                return "crate";
            if (n == "Sandbags")
                return "sandbags";
            if (n == "UFO Debris")
                return "debris";
            return "concrete";
        }

        return null;
    }

    static Pick Choose(string role, string team, FaceInfo f, Transform t)
    {
        float ny = f.normal.y;
        bool up = ny > 0.3f;
        bool down = ny < -0.3f;
        bool vertical = !up && !down;
        string side = team ?? "Blue";
        if (f.area < 0.0001f)
            return W("Concrete", 4f, 4f);
        // Toward the middle of the map: each team's vehicles face the crater.
        float middle = -Mathf.Sign(f.center.z) * f.normal.z;

        switch (role)
        {
            case "rockwall":
                if (up)
                    return W("WallCap", 3f, 3f);
                return vertical ? W("RockWall", 3f, 1.5f) : KeepFace;
            case "concrete":
                return W("Concrete", 4f, 4f);
            case "billboard":
                return W("Steel", 2f, 2f);
            case "post":
                return W("Pole", 1f, 2f);
            case "flatroof":
                return up ? W("TarRoof", 3f, 3f) : W("Concrete", 4f, 4f);
            case "band":
                return vertical ? new Pick("Band" + side, Map.Bands, 2f) : W("Steel", 2f, 2f);

            case "hangar":
                if (vertical)
                    return f.inside ? W("HangarIn", 3.6f, 3.6f) : W("Corrugated", 3.6f, 3.6f);
                return W("Steel", 2f, 2f);
            case "hangarroof":
                if (up)
                    return W("Corrugated", 3.6f, 3.6f);
                return down ? W("Corrugated", 3.6f, 3.6f) : W("Steel", 2f, 2f);
            case "diner":
                if (vertical)
                    return f.inside ? W("DinerIn", 1.2f, 7.2f) : W("DinerOut", 2.4f, 7.2f);
                return W("SteelWhite", 2f, 2f);
            case "dinerroof":
                if (up)
                    return W("TarRoof", 3f, 3f);
                return down ? W("Ceiling", 1.2f, 1.2f) : W("DinerOut", 2.4f, 7.2f);
            case "counter":
                return up ? W("Formica", 1.2f, 1.2f) : W("DinerOut", 2.4f, 7.2f);
            case "bench":
                return W("Planks", 2f, 2f);

            case "deck":
                if (up)
                    return W("DiamondPlate", 1.2f, 1.2f);
                if (vertical && f.height <= 0.5f)
                    return new Pick("Hazard", Map.Bands, 1f);
                return W("Steel", 2f, 2f);
            case "leg":
                return W("Steel", 2f, 2f);
            case "radarleg":
                return W("RadarLeg", 2f, 2f);

            case "canvas":
                return W("Canvas", 2f, 2f);
            case "track":
                return W("Tread", 1f, 1f);
            case "hood":
                if (vertical && middle > 0.7f)
                    return new Pick("Grille", Map.Fit);
                return W("Army", 2f, 2f);
            case "windshield":
                return vertical && Mathf.Abs(f.normal.z) > 0.7f ? new Pick("Windshield", Map.Fit) : W("Army", 2f, 2f);
            case "starred":
                if (vertical && middle > 0.7f && t.name == "Body")
                    return new Pick("Grille", Map.Fit);
                return W("Army", 2f, 2f);
            case "army":
                return W("Army", 2f, 2f);

            case "crate":
                return new Pick("Crate", Map.Tiles, 1.2f, 1.2f);
            case "sandbags":
                return vertical ? W("Sandbags", 1f, 0.72f) : W("Sandbags", 1f, 0.72f);
            case "debris":
                return W("AlienHull", 2f, 2f);
        }

        return KeepFace;
    }

    static bool Under(Transform t, string name)
    {
        for (Transform p = t; p != null; p = p.parent)
        {
            if (p.name == name)
                return true;
        }

        return false;
    }

    static string TeamOf(Transform t)
    {
        for (Transform p = t; p != null; p = p.parent)
        {
            if (p.name == "Red Side")
                return "Red";
            if (p.name == "Blue Side")
                return "Blue";
        }

        return null;
    }

    // The middle of the building a wall belongs to: faces pointing toward it are inside.
    static readonly Dictionary<Transform, Vector3> centers = new Dictionary<Transform, Vector3>();

    static Vector3 BuildingCenter(Transform t)
    {
        Transform b = t.parent != null ? t.parent : t;
        if (centers.TryGetValue(b, out Vector3 c))
            return c;
        var bounds = new Bounds();
        bool any = false;
        foreach (var r in b.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (r.name != "Outer Wall" && !r.name.EndsWith(" Wall"))
                continue;
            if (any)
                bounds.Encapsulate(r.bounds);
            else
                bounds = r.bounds;
            any = true;
        }

        c = any ? bounds.center : b.position;
        centers[b] = c;
        return c;
    }

    // ---------------------------------------------------------------- ProBuilder faces
    static Vector3[] World(ProBuilderMesh pb)
    {
        IList<Vector3> local = pb.positions;
        var world = new Vector3[local.Count];
        for (int i = 0; i < local.Count; i++)
            world[i] = pb.transform.TransformPoint(local[i]);
        return world;
    }

    static void Style(ProBuilderMesh pb, MeshRenderer renderer, string role, string team,
        Dictionary<string, Material> cache, HashSet<string> missing)
    {
        Vector3[] world = World(pb);
        bool mirrored = pb.transform.localToWorldMatrix.determinant < 0f;
        var uvs = new Vector2[world.Length];
        IList<Vector2> old = pb.textures;
        if (old != null && old.Count == uvs.Length)
            old.CopyTo(uvs, 0);

        bool building = role == "hangar" || role == "diner";
        Vector3 center = building ? BuildingCenter(pb.transform) : Vector3.zero;
        Material[] oldMaterials = renderer.sharedMaterials;
        IList<Face> faces = pb.faces;
        var infos = new FaceInfo[faces.Count];
        var picks = new Pick[faces.Count];
        var mats = new Material[faces.Count];
        for (int i = 0; i < faces.Count; i++)
        {
            infos[i] = Measure(faces[i], world, mirrored);
            if (building)
            {
                Vector3 to = center - infos[i].center;
                to.y = 0f;
                infos[i].inside = Vector3.Dot(to, infos[i].normal) > 0f;
            }

            picks[i] = Choose(role, team, infos[i], pb.transform);
            if (picks[i].map != Map.Keep)
            {
                mats[i] = Load(picks[i].material, cache, missing);
                if (mats[i] == null)
                    picks[i] = KeepFace;
            }

            if (picks[i].map == Map.Keep && oldMaterials.Length > 0)
                mats[i] = oldMaterials[Mathf.Clamp(faces[i].submeshIndex, 0, oldMaterials.Length - 1)];
        }

        // Fit, Bands and Tiles faces that share a plane and a material and touch are laid out as
        // one surface. World faces need no grouping.
        var ext = new Vector4[faces.Count];
        var keys = new string[faces.Count];
        for (int i = 0; i < faces.Count; i++)
        {
            if (picks[i].map == Map.Keep)
                continue;
            Axes(infos[i], out Vector3 a, out Vector3 b);
            Vector3 n = infos[i].normal;
            keys[i] = string.Format("{0}|{1}|{2:F1},{3:F1},{4:F1}|{5:F1}", picks[i].material, picks[i].map,
                n.x, n.y, n.z, Vector3.Dot(n, infos[i].center));
            var e = new Vector4(float.MaxValue, float.MinValue, float.MaxValue, float.MinValue);
            foreach (int v in faces[i].distinctIndexes)
            {
                float pa = Vector3.Dot(world[v], a), pbv = Vector3.Dot(world[v], b);
                e.x = Mathf.Min(e.x, pa);
                e.y = Mathf.Max(e.y, pa);
                e.z = Mathf.Min(e.z, pbv);
                e.w = Mathf.Max(e.w, pbv);
            }

            ext[i] = e;
        }

        var parent = new int[faces.Count];
        for (int i = 0; i < faces.Count; i++)
            parent[i] = i;
        for (int i = 0; i < faces.Count; i++)
        {
            if (keys[i] == null || picks[i].map == Map.World)
                continue;
            for (int j = i + 1; j < faces.Count; j++)
            {
                if (keys[j] != keys[i])
                    continue;
                bool overlapA = ext[i].x <= ext[j].y + 0.05f && ext[j].x <= ext[i].y + 0.05f;
                bool overlapB = ext[i].z <= ext[j].w + 0.05f && ext[j].z <= ext[i].w + 0.05f;
                if (overlapA && overlapB)
                    parent[Find(parent, i)] = Find(parent, j);
            }
        }

        var groupExt = new Dictionary<int, Vector4>();
        for (int i = 0; i < faces.Count; i++)
        {
            if (keys[i] == null)
                continue;
            int r = Find(parent, i);
            groupExt[r] = groupExt.TryGetValue(r, out Vector4 g)
                ? new Vector4(Mathf.Min(g.x, ext[i].x), Mathf.Max(g.y, ext[i].y), Mathf.Min(g.z, ext[i].z), Mathf.Max(g.w, ext[i].w))
                : ext[i];
        }

        var used = new List<Material>();
        for (int i = 0; i < faces.Count; i++)
        {
            Face face = faces[i];
            if (picks[i].map != Map.Keep)
            {
                Lay(face, world, uvs, infos[i], picks[i], groupExt[Find(parent, i)]);
                face.manualUV = true;
            }

            int index = used.IndexOf(mats[i]);
            if (index < 0)
            {
                used.Add(mats[i]);
                index = used.Count - 1;
            }

            face.submeshIndex = index;
        }

        renderer.sharedMaterials = used.ToArray();
        pb.textures = uvs;
        pb.ToMesh();
        pb.Refresh();
    }

    static int Find(int[] parent, int i)
    {
        while (parent[i] != i)
        {
            parent[i] = parent[parent[i]];
            i = parent[i];
        }

        return i;
    }

    static Material Load(string name, Dictionary<string, Material> cache, HashSet<string> missing)
    {
        if (cache.TryGetValue(name, out Material m))
            return m;
        m = AssetDatabase.LoadAssetAtPath<Material>(Folder + "RL_" + name + ".mat");
        if (m == null)
            missing.Add(name);
        cache[name] = m;
        return m;
    }

    static FaceInfo Measure(Face face, Vector3[] world, bool mirrored)
    {
        var info = new FaceInfo();
        Vector3 sum = Vector3.zero;
        float area = 0f;
        var tris = face.indexes;
        for (int i = 0; i + 2 < tris.Count; i += 3)
        {
            Vector3 a = world[tris[i]], b = world[tris[i + 1]], c = world[tris[i + 2]];
            Vector3 cross = Vector3.Cross(b - a, c - a);
            sum += cross;
            area += cross.magnitude * 0.5f;
        }

        if (mirrored)
            sum = -sum;
        info.normal = sum.sqrMagnitude > 1e-10f ? sum.normalized : Vector3.up;
        info.area = area;
        float minY = float.MaxValue, maxY = float.MinValue;
        Vector3 center = Vector3.zero;
        var verts = face.distinctIndexes;
        foreach (int i in verts)
        {
            minY = Mathf.Min(minY, world[i].y);
            maxY = Mathf.Max(maxY, world[i].y);
            center += world[i];
        }

        info.center = verts.Count > 0 ? center / verts.Count : Vector3.zero;
        info.minY = minY;
        info.height = maxY - minY;
        return info;
    }

    static Vector3 Tangent(Vector3 normal)
    {
        Vector3 t = Vector3.Cross(normal, Vector3.up);
        return t.sqrMagnitude < 1e-6f ? Vector3.right : t.normalized;
    }

    // Two axes on the face (in metres): a runs "right", b runs "up" the texture.
    static void Axes(FaceInfo info, out Vector3 a, out Vector3 b)
    {
        Vector3 n = info.normal;
        if (Mathf.Abs(n.y) <= 0.3f)
        {
            a = Tangent(n);
            b = Vector3.up;
        }
        else if (Mathf.Abs(n.y) < 0.97f)
        {
            Vector3 flat = new Vector3(n.x, 0f, n.z).normalized;
            a = Vector3.Cross(Vector3.up, flat).normalized;
            b = Vector3.Cross(n, a).normalized;
            if (b.y < 0f)
                b = -b;
        }
        else
        {
            a = n.y < 0f ? Vector3.left : Vector3.right;
            b = Vector3.forward;
        }
    }

    static void Lay(Face face, Vector3[] world, Vector2[] uvs, FaceInfo info, Pick pick, Vector4 ext)
    {
        Axes(info, out Vector3 a, out Vector3 b);
        bool vertical = Mathf.Abs(info.normal.y) <= 0.3f;
        float minA = ext.x, minB = ext.z;
        float spanA = Mathf.Max(1e-4f, ext.y - ext.x);
        float spanB = Mathf.Max(1e-4f, ext.w - ext.z);
        float tilesA = Mathf.Max(1f, Mathf.Round(spanA / pick.tileU));
        float tilesB = Mathf.Max(1f, Mathf.Round(spanB / pick.tileV));
        // Crates: which of the four faces in the texture, from where the face is.
        int pickCell = Mathf.Abs(Mathf.RoundToInt(info.center.x * 3.1f + info.center.z * 1.7f + info.center.y * 2.3f)) % 4;
        Vector2 cell = new Vector2(pickCell % 2, pickCell / 2) * 0.5f;
        foreach (int i in face.distinctIndexes)
        {
            Vector3 p = world[i];
            float pa = Vector3.Dot(p, a), pb = Vector3.Dot(p, b);
            Vector2 uv;
            switch (pick.map)
            {
                case Map.Fit:
                    uv = new Vector2((pa - minA) / spanA, (pb - minB) / spanB);
                    break;
                case Map.Bands:
                    uv = new Vector2((pa - minA) / spanA * tilesA, (pb - minB) / spanB);
                    break;
                case Map.Tiles:
                    uv = cell + new Vector2((pa - minA) / spanA * tilesA, (pb - minB) / spanB * tilesB) * 0.5f;
                    break;
                default:
                    pb = vertical ? p.y : pb;
                    uv = new Vector2(pa / pick.tileU, pb / pick.tileV);
                    break;
            }

            uvs[i] = uv;
        }
    }

    // ---------------------------------------------------------------- ground, saucer, round things
    static int StyleSpecial(Transform root, Dictionary<string, Material> cache, HashSet<string> missing)
    {
        int made = 0;
        foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
        {
            Transform t = r.transform;
            var filter = r.GetComponent<MeshFilter>();
            if (filter == null || t.GetComponent<ProBuilderMesh>() != null)
                continue;
            string team = TeamOf(t) ?? "Blue";
            Material[] mats = null;
            Mesh mesh = null;
            switch (t.name)
            {
                case "Ground":
                    mats = new[] { Load("Sand", cache, missing) };
                    break;
                case "Crashed UFO":
                    mesh = SaucerSkin();
                    mats = new[]
                    {
                        Load("AlienHull", cache, missing), Load("AlienRim", cache, missing),
                        Load("AlienHull", cache, missing), Load("AlienInside", cache, missing)
                    };
                    break;
                case "Water Tank":
                    mesh = Drum();
                    mats = new[] { Load("Tank" + team, cache, missing), Load("Steel", cache, missing) };
                    break;
                case "Tank Cap":
                    // A pointed roof on the water tank, as on the real ones.
                    mesh = Cone();
                    mats = new[] { Load("Tank" + team, cache, missing), Load("Steel", cache, missing) };
                    break;
                case "Radar Mast":
                    mesh = Drum();
                    mats = new[] { Load("Steel", cache, missing), Load("Steel", cache, missing) };
                    break;
                case "Dish":
                    mesh = Drum();
                    mats = new[] { Load("SteelWhite", cache, missing), Load("Dish", cache, missing) };
                    break;
                case "Wheel":
                    mesh = Drum();
                    mats = new[] { Load("Tire", cache, missing), Load("Hub", cache, missing) };
                    break;
            }

            if (mats == null)
                continue;
            Undo.RegisterCompleteObjectUndo(new Object[] { r, filter }, "Atomic Desert look");
            if (mesh != null)
                filter.sharedMesh = mesh;
            r.sharedMaterials = mats;
            made++;
        }

        return made;
    }

    static Mesh SaveMesh(Mesh mesh)
    {
        string path = MeshFolder + mesh.name + ".asset";
        var saved = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (saved == null)
        {
            AssetDatabase.CreateAsset(mesh, path);
            return mesh;
        }

        saved.Clear();
        saved.vertices = mesh.vertices;
        saved.uv = mesh.uv;
        saved.subMeshCount = mesh.subMeshCount;
        for (int i = 0; i < mesh.subMeshCount; i++)
            saved.SetTriangles(mesh.GetTriangles(i), i);
        saved.normals = mesh.normals;
        saved.tangents = mesh.tangents;
        saved.RecalculateBounds();
        Object.DestroyImmediate(mesh);
        EditorUtility.SetDirty(saved);
        return saved;
    }

    /// <summary>A cylinder the size of Unity's (radius 0.5, y -1 to 1): the side once round in
    /// submesh 0 (u round, v up), both caps in submesh 1 (laid flat, 0-1 across).</summary>
    static Mesh Drum()
    {
        const int seg = 32;
        var verts = new List<Vector3>();
        var uvs = new List<Vector2>();
        var side = new List<int>();
        var caps = new List<int>();
        for (int i = 0; i <= seg; i++)
        {
            float a = i * Mathf.PI * 2f / seg;
            var p = new Vector3(Mathf.Cos(a) * 0.5f, 0f, Mathf.Sin(a) * 0.5f);
            verts.Add(p + Vector3.down);
            uvs.Add(new Vector2(i / (float)seg, 0f));
            verts.Add(p + Vector3.up);
            uvs.Add(new Vector2(i / (float)seg, 1f));
        }

        for (int i = 0; i < seg; i++)
        {
            int a = i * 2;
            side.AddRange(new[] { a, a + 1, a + 3, a, a + 3, a + 2 });
        }

        foreach (float y in new[] { 1f, -1f })
        {
            int c = verts.Count;
            verts.Add(new Vector3(0f, y, 0f));
            uvs.Add(new Vector2(0.5f, 0.5f));
            for (int i = 0; i <= seg; i++)
            {
                float a = i * Mathf.PI * 2f / seg;
                verts.Add(new Vector3(Mathf.Cos(a) * 0.5f, y, Mathf.Sin(a) * 0.5f));
                uvs.Add(new Vector2(0.5f + Mathf.Cos(a) * 0.5f, 0.5f + Mathf.Sin(a) * 0.5f * Mathf.Sign(y)));
            }

            for (int i = 0; i < seg; i++)
            {
                if (y > 0f)
                    caps.AddRange(new[] { c, c + 2 + i, c + 1 + i });
                else
                    caps.AddRange(new[] { c, c + 1 + i, c + 2 + i });
            }
        }

        var mesh = new Mesh { name = "RL_Drum" };
        mesh.SetVertices(verts);
        mesh.SetUVs(0, uvs);
        mesh.subMeshCount = 2;
        mesh.SetTriangles(side, 0);
        mesh.SetTriangles(caps, 1);
        mesh.RecalculateNormals();
        // Hard edge between side and caps: the caps have their own corners already.
        mesh.RecalculateTangents();
        return SaveMesh(mesh);
    }

    /// <summary>A low cone over a drum's top: the base the size of Unity's cylinder (radius 0.5
    /// at y 1), the point at y 7, so on the flat Tank Cap (y scale 0.15) it rises 0.9 m.
    /// The slope uses the tank's paint (its top rim), the underside steel.</summary>
    static Mesh Cone()
    {
        const int seg = 32;
        var verts = new List<Vector3>();
        var uvs = new List<Vector2>();
        var slope = new List<int>();
        var under = new List<int>();
        for (int i = 0; i < seg; i++)
        {
            float a0 = i * Mathf.PI * 2f / seg, a1 = (i + 1) * Mathf.PI * 2f / seg;
            var p0 = new Vector3(Mathf.Cos(a0) * 0.55f, 0.6f, Mathf.Sin(a0) * 0.55f);
            var p1 = new Vector3(Mathf.Cos(a1) * 0.55f, 0.6f, Mathf.Sin(a1) * 0.55f);
            var tip = new Vector3(0f, 7f, 0f);
            int k = verts.Count;
            verts.AddRange(new[] { p0, tip, p1 });
            uvs.AddRange(new[] { new Vector2(i / (float)seg, 0.94f), new Vector2((i + 0.5f) / seg, 0.99f), new Vector2((i + 1) / (float)seg, 0.94f) });
            slope.AddRange(new[] { k, k + 2, k + 1 });
            k = verts.Count;
            verts.AddRange(new[] { p0, new Vector3(0f, 0.6f, 0f), p1 });
            uvs.AddRange(new[] { new Vector2(0f, 0f), new Vector2(0.5f, 0.5f), new Vector2(1f, 0f) });
            under.AddRange(new[] { k, k + 1, k + 2 });
        }

        var mesh = new Mesh { name = "RL_Cone" };
        mesh.SetVertices(verts);
        mesh.SetUVs(0, uvs);
        mesh.subMeshCount = 2;
        mesh.SetTriangles(slope, 0);
        mesh.SetTriangles(under, 1);
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();
        return SaveMesh(mesh);
    }

    /// <summary>
    /// The saucer of Hd2RoswellMap.SaucerMesh again, with UVs and four parts: 0 the hull below the
    /// rim, 1 the band above the rim (portholes), 2 the top deck, hatch ring and torn edges,
    /// 3 inside. The collider keeps the map's own mesh.
    /// </summary>
    static Mesh SaucerSkin()
    {
        const int segments = 32;
        const int breach = 5;
        Vector2[] wallOut = { new Vector2(4.6f, Pit - 0.3f), new Vector2(5.8f, -0.3f), new Vector2(3.4f, 1.2f) };
        Vector2[] wallIn = { new Vector2(4.2f, Pit - 0.3f), new Vector2(4.5f, -0.2f), new Vector2(3.4f, 0.85f) };
        Vector2 hatchOut = new Vector2(1.4f, 1.75f), hatchIn = new Vector2(1.4f, 1.4f);

        var verts = new List<Vector3>();
        var uvs = new List<Vector2>();
        var parts = new[] { new List<int>(), new List<int>(), new List<int>(), new List<int>() };

        Vector3 At(Vector2 p, int s)
        {
            float angle = (s - breach * 0.5f) * Mathf.PI * 2f / segments;
            return new Vector3(Mathf.Cos(angle) * p.x, p.y, Mathf.Sin(angle) * p.x);
        }

        // u: tiles round the saucer (repeat per full turn); v: metres along the profile / tileV.
        void Quad(int part, Vector2 p0, Vector2 p1, int s, Vector3 facing, float repeat, float tileV, float v0 = 0f)
        {
            Vector3 a = At(p0, s), b = At(p1, s), c = At(p1, s + 1), d = At(p0, s + 1);
            float u0 = s * repeat / segments, u1 = (s + 1) * repeat / segments;
            float va = v0, vb = v0 + Vector2.Distance(p0, p1) / tileV;
            int i = verts.Count;
            verts.AddRange(new[] { a, b, c, d });
            uvs.AddRange(new[] { new Vector2(u0, va), new Vector2(u0, vb), new Vector2(u1, vb), new Vector2(u1, va) });
            bool right = Vector3.Dot(Vector3.Cross(b - a, c - a), facing) > 0f;
            parts[part].AddRange(right ? new[] { i, i + 1, i + 2, i, i + 2, i + 3 } : new[] { i, i + 2, i + 1, i, i + 3, i + 2 });
        }

        void Edge(int part, Vector2 a0, Vector2 a1, Vector2 b0, Vector2 b1, int s, Vector3 facing)
        {
            Vector3 a = At(a0, s), b = At(a1, s), c = At(b1, s), d = At(b0, s);
            int i = verts.Count;
            verts.AddRange(new[] { a, b, c, d });
            float h = Vector2.Distance(a0, a1) / 2f;
            uvs.AddRange(new[] { new Vector2(0f, 0f), new Vector2(0f, h), new Vector2(0.2f, h), new Vector2(0.2f, 0f) });
            bool right = Vector3.Dot(Vector3.Cross(b - a, c - a), facing) > 0f;
            parts[part].AddRange(right ? new[] { i, i + 1, i + 2, i, i + 2, i + 3 } : new[] { i, i + 2, i + 1, i, i + 3, i + 2 });
        }

        for (int s = 0; s < segments; s++)
        {
            int half = s % (segments / 2);
            bool open = half < breach;
            Vector3 mid = At(new Vector2(1f, 0f), s) + At(new Vector2(1f, 0f), s + 1);

            if (!open)
            {
                Quad(0, wallOut[0], wallOut[1], s, mid, 8f, 2f);
                Quad(1, wallOut[1], wallOut[2], s, mid + Vector3.up, 16f, Vector2.Distance(wallOut[1], wallOut[2]));
                Quad(3, wallIn[0], wallIn[1], s, -mid, 8f, 2f);
                Quad(3, wallIn[1], wallIn[2], s, -mid, 8f, 2f, Vector2.Distance(wallIn[0], wallIn[1]) / 2f);
            }
            else
            {
                Quad(2, wallOut[2], wallIn[2], s, mid, 8f, 2f);
            }

            Quad(2, wallOut[2], hatchOut, s, Vector3.up, 8f, 2f);
            Quad(3, wallIn[2], hatchIn, s, Vector3.down, 8f, 2f);
            Quad(2, hatchOut, hatchIn, s, -mid, 8f, 2f);

            if (half == 0 || half == breach)
            {
                Vector3 into = half == 0 ? At(Vector2.right, s + 1) - At(Vector2.right, s) : At(Vector2.right, s - 1) - At(Vector2.right, s);
                Edge(2, wallOut[0], wallOut[1], wallIn[0], wallIn[1], s, into);
                Edge(2, wallOut[1], wallOut[2], wallIn[1], wallIn[2], s, into);
            }
        }

        var mesh = new Mesh { name = "RL_Saucer" };
        mesh.SetVertices(verts);
        mesh.SetUVs(0, uvs);
        mesh.subMeshCount = parts.Length;
        for (int i = 0; i < parts.Length; i++)
            mesh.SetTriangles(parts[i], i);
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();
        return SaveMesh(mesh);
    }

    // ---------------------------------------------------------------- flag stands
    static int StyleFlagStands(Dictionary<string, Material> cache, HashSet<string> missing)
    {
        int made = 0;
        foreach (var t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (EditorUtility.IsPersistent(t) || !t.name.StartsWith("Flag Stand ") || !Under(t, "Game Modes"))
                continue;
            string team = t.name.EndsWith("Red") ? "Red" : "Blue";
            foreach (var r in t.GetComponentsInChildren<MeshRenderer>(true))
            {
                var filter = r.GetComponent<MeshFilter>();
                Undo.RegisterCompleteObjectUndo(new Object[] { r, filter }, "Atomic Desert look");
                if (r.name == "Pedestal")
                {
                    filter.sharedMesh = PadBlock();
                    r.sharedMaterials = new[] { Load("Pad" + team, cache, missing), Load("Concrete", cache, missing) };
                }
                else if (r.name == "Cloth")
                {
                    r.sharedMaterials = new[] { Load("Flag" + team, cache, missing) };
                }
                else if (r.name == "Pole")
                {
                    r.sharedMaterials = new[] { Load("Steel", cache, missing) };
                }
                else
                {
                    continue;
                }

                made++;
            }
        }

        return made;
    }

    /// <summary>A unit cube with its top in submesh 0 (0-1 across) and the rest in submesh 1.</summary>
    static Mesh PadBlock()
    {
        var verts = new List<Vector3>();
        var uvs = new List<Vector2>();
        var top = new List<int>();
        var rest = new List<int>();
        Vector3[] normals = { Vector3.up, Vector3.down, Vector3.right, Vector3.left, Vector3.forward, Vector3.back };
        foreach (Vector3 n in normals)
        {
            Vector3 a = Mathf.Abs(n.y) > 0.5f ? Vector3.right : Vector3.Cross(Vector3.up, n);
            Vector3 b = Vector3.Cross(n, a);
            int i = verts.Count;
            Vector3 c = n * 0.5f;
            verts.AddRange(new[] { c - a * 0.5f - b * 0.5f, c - a * 0.5f + b * 0.5f, c + a * 0.5f + b * 0.5f, c + a * 0.5f - b * 0.5f });
            float h = Mathf.Abs(n.y) > 0.5f ? 1f : 0.17f;
            uvs.AddRange(new[] { new Vector2(0f, 0f), new Vector2(0f, h), new Vector2(1f, h), new Vector2(1f, 0f) });
            var list = n == Vector3.up ? top : rest;
            list.AddRange(new[] { i, i + 1, i + 2, i, i + 2, i + 3 });
        }

        var mesh = new Mesh { name = "RL_PadBlock" };
        mesh.SetVertices(verts);
        mesh.SetUVs(0, uvs);
        mesh.subMeshCount = 2;
        mesh.SetTriangles(top, 0);
        mesh.SetTriangles(rest, 1);
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();
        return SaveMesh(mesh);
    }

    // ---------------------------------------------------------------- decor
    static Transform DecorGroup(Transform parent)
    {
        var g = new GameObject(DecorName).transform;
        Undo.RegisterCreatedObjectUndo(g.gameObject, "Roswell decor");
        g.SetParent(parent, false);
        return g;
    }

    static int AddDecor(Transform root, Dictionary<string, Material> cache, HashSet<string> missing)
    {
        int made = 0;
        Transform center = root.Find("Center");
        Transform ground = center != null ? center.Find("Ground") : null;
        if (center != null)
        {
            Transform d = DecorGroup(center);
            if (ground != null)
            {
                Mesh g = ground.GetComponent<MeshFilter>().sharedMesh;
                made += Overlay(d, "Crater Scorch", g, ground, Load("Scorch", cache, missing), ScorchUV, 0.03f);
                made += Overlay(d, "Saucer Skid", g, ground, Load("Skid", cache, missing), SkidUV, 0.05f);
            }

            made += TelephonePoles(d, cache, missing);
        }

        foreach (string side in new[] { "Blue", "Red" })
        {
            Transform s = root.Find(side + " Side");
            if (s == null)
                continue;
            bool flip = side == "Red";
            Vector3 P(float x, float y, float z) => flip ? new Vector3(-x, y, -z) : new Vector3(x, y, z);
            Transform d = DecorGroup(s);
            float face = flip ? 180f : 0f;

            // Floors over the sand inside the buildings.
            made += Slab(d, flip ? "Diner Floor" : "Hangar Floor", P(-13.5f, 0.02f, -17.75f), new Vector2(15f, 13.5f),
                Load(flip ? "Checker" : "HangarFloor", cache, missing), flip ? 1.2f : 8f);
            made += Slab(d, "Spawn Room Floor", P(0f, 0.02f, -33.75f), new Vector2(13f, 6.5f), Load("Slab", cache, missing), 4f);

            // Over the stronghold's main door, on the face toward the middle.
            if (flip)
                made += Plate(d, "Diner Sign", P(-14f, 5.65f, -10.47f), face, new Vector2(4.6f, 1.72f), Load("DinerSign", cache, missing));
            else
                made += Plate(d, "Airfield Sign", P(-14f, 6.2f, -10.47f), face, new Vector2(4.8f, 0.6f), Load("SignAirfield", cache, missing));

            made += Stars(d, s, Load("ArmyStar", cache, missing));

            // Over the spawn room's middle door.
            made += Plate(d, "Keep Out Sign", P(0f, 3.45f, -29.97f), face, new Vector2(2.2f, 0.82f), Load("SignRestricted", cache, missing));
        }

        return made;
    }

    static GameObject Looks(Transform parent, string name, Mesh mesh, Material m, bool shadows)
    {
        var go = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
        go.transform.SetParent(parent, false);
        go.GetComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.GetComponent<MeshRenderer>();
        r.sharedMaterial = m;
        r.shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
        GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic);
        return go;
    }

    static Mesh Quad(string name, Vector2 size, Vector2 uvScale, bool up)
    {
        float x = size.x * 0.5f, y = size.y * 0.5f;
        var mesh = new Mesh { name = name };
        mesh.vertices = up
            ? new[] { new Vector3(-x, 0, -y), new Vector3(-x, 0, y), new Vector3(x, 0, y), new Vector3(x, 0, -y) }
            : new[] { new Vector3(x, -y, 0), new Vector3(x, y, 0), new Vector3(-x, y, 0), new Vector3(-x, -y, 0) };
        mesh.uv = new[] { new Vector2(0, 0), new Vector2(0, uvScale.y), new Vector2(uvScale.x, uvScale.y), new Vector2(uvScale.x, 0) };
        mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();
        return SaveMesh(mesh);
    }

    static int Slab(Transform parent, string name, Vector3 at, Vector2 size, Material m, float tile)
    {
        Mesh mesh = Quad("RL_" + name.Replace(" ", ""), size, size / tile, true);
        GameObject go = Looks(parent, name, mesh, m, false);
        go.transform.position = at;
        return 1;
    }

    // A sign on a wall: faces +z in Blue coordinates (toward the middle); Red's turned round.
    static int Plate(Transform parent, string name, Vector3 at, float yaw, Vector2 size, Material m)
    {
        Mesh mesh = Quad("RL_" + name.Replace(" ", ""), size, Vector2.one, false);
        GameObject go = Looks(parent, name, mesh, m, false);
        go.transform.SetPositionAndRotation(at, Quaternion.Euler(0f, yaw, 0f));
        return 1;
    }

    delegate bool OverlayUV(Vector3 p, Vector3 centroid, out Vector2 uv);

    // The ground's own triangles where the burn lies, lifted a little, with their own UVs.
    static int Overlay(Transform parent, string name, Mesh ground, Transform at, Material m, OverlayUV map, float lift)
    {
        Vector3[] gv = ground.vertices;
        Vector3[] gn = ground.normals;
        int[] tris = ground.triangles;
        var verts = new List<Vector3>();
        var uvs = new List<Vector2>();
        var outTris = new List<int>();
        for (int i = 0; i < tris.Length; i += 3)
        {
            Vector3 a = at.TransformPoint(gv[tris[i]]), b = at.TransformPoint(gv[tris[i + 1]]), c = at.TransformPoint(gv[tris[i + 2]]);
            Vector3 centroid = (a + b + c) / 3f;
            bool ok = true;
            var tuv = new Vector2[3];
            for (int k = 0; k < 3 && ok; k++)
                ok = map(k == 0 ? a : k == 1 ? b : c, centroid, out tuv[k]);
            if (!ok)
                continue;
            for (int k = 0; k < 3; k++)
            {
                int vi = tris[i + k];
                Vector3 w = at.TransformPoint(gv[vi]) + at.TransformDirection(gn[vi]) * lift;
                verts.Add(w);
                uvs.Add(tuv[k]);
                outTris.Add(verts.Count - 1);
            }
        }

        var mesh = new Mesh { name = "RL_" + name.Replace(" ", "") };
        mesh.indexFormat = verts.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        mesh.SetVertices(verts);
        mesh.SetUVs(0, uvs);
        mesh.SetTriangles(outTris, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();
        Looks(parent, name, SaveMesh(mesh), m, false);
        return 1;
    }

    static bool ScorchUV(Vector3 p, Vector3 centroid, out Vector2 uv)
    {
        uv = new Vector2(p.x / 24f + 0.5f, p.z / 24f + 0.5f);
        return Mathf.Abs(centroid.x) < 11.6f && Mathf.Abs(centroid.z) < 11.6f && new Vector2(centroid.x, centroid.z).magnitude < 11.5f;
    }

    // Along the trench line (west wall to the crater; the east half is the same turned round).
    static bool SkidUV(Vector3 p, Vector3 centroid, out Vector2 uv)
    {
        float s = centroid.x > 0f ? -1f : 1f;
        Vector2 q = new Vector2(p.x * s, p.z * s), cq = new Vector2(centroid.x * s, centroid.z * s);
        Vector2 a = new Vector2(-HalfX - 4f, 7.3f), b = Vector2.zero;
        Vector2 dir = (b - a).normalized;
        Vector2 across = new Vector2(-dir.y, dir.x);
        float along = Vector2.Dot(q - a, dir), side = Vector2.Dot(q - a, across);
        uv = new Vector2(along / 8f, side / 7f + 0.5f);
        float cAlong = Vector2.Dot(cq - a, dir), cSide = Vector2.Dot(cq - a, across);
        // Stops where the crater's burn takes over.
        return Mathf.Abs(cSide) < 3.5f && cAlong > 0f && cq.magnitude > 7f;
    }

    // Outside the wall along both long sides: poles every 12 m with a crossarm and three wires.
    // Two meshes in all: the timber and the wires.
    static int TelephonePoles(Transform parent, Dictionary<string, Material> cache, HashSet<string> missing)
    {
        Mesh cube = CubeMesh();
        var wood = new List<CombineInstance>();
        var wires = new List<CombineInstance>();
        void Add(List<CombineInstance> list, Vector3 at, Quaternion rot, Vector3 size)
        {
            list.Add(new CombineInstance { mesh = cube, transform = Matrix4x4.TRS(at, rot, size) });
        }

        foreach (float s in new[] { -1f, 1f })
        {
            float x = s * (HalfX + 3.5f);
            var tops = new List<Vector3>();
            for (float z = -42f; z <= 42.1f; z += 12f)
            {
                Add(wood, new Vector3(x, 4f, z), Quaternion.identity, new Vector3(0.28f, 8f, 0.28f));
                Add(wood, new Vector3(x, 7.4f, z), Quaternion.identity, new Vector3(2.2f, 0.14f, 0.14f));
                tops.Add(new Vector3(x, 7.55f, z));
            }

            for (int i = 0; i + 1 < tops.Count; i++)
            {
                foreach (float off in new[] { -0.9f, 0f, 0.9f })
                {
                    Vector3 a = tops[i] + new Vector3(off, 0f, 0f), b = tops[i + 1] + new Vector3(off, 0f, 0f);
                    // four straight runs sagging 0.5 m in the middle
                    Vector3 prev = a;
                    for (int k = 1; k <= 4; k++)
                    {
                        float t = k / 4f;
                        Vector3 p = Vector3.Lerp(a, b, t) + Vector3.down * (0.5f * 4f * t * (1f - t));
                        Add(wires, (prev + p) * 0.5f, Quaternion.LookRotation(p - prev), new Vector3(0.03f, 0.03f, (p - prev).magnitude));
                        prev = p;
                    }
                }
            }
        }

        Looks(parent, "Telephone Poles", Combined("RL_TelephonePoles", wood), Load("Pole", cache, missing), true);
        Looks(parent, "Telephone Wires", Combined("RL_TelephoneWires", wires), Load("Tire", cache, missing), false);
        return 2;
    }

    static Mesh Combined(string name, List<CombineInstance> parts)
    {
        var mesh = new Mesh { name = name };
        mesh.CombineMeshes(parts.ToArray(), true, true);
        mesh.RecalculateTangents();
        return SaveMesh(mesh);
    }

    // White Army stars on the vehicles: hood tops, cab doors and the sides of the jeep (the
    // half-track carries its team plate there). Square, so they never stretch; clipped round the star and ring.
    static int Stars(Transform parent, Transform side, Material m)
    {
        Transform vehicles = side.Find("Vehicles");
        if (vehicles == null)
            return 0;
        var parts = new List<CombineInstance>();
        Mesh quad = Quad("RL_StarQuad", Vector2.one, Vector2.one, false);
        foreach (var r in vehicles.GetComponentsInChildren<MeshRenderer>(true))
        {
            Bounds b = r.bounds;
            switch (r.name)
            {
                case "Hood":
                {
                    float size = Mathf.Min(b.size.x, b.size.z) * 0.8f;
                    parts.Add(new CombineInstance
                    {
                        mesh = quad,
                        transform = Matrix4x4.TRS(new Vector3(b.center.x, b.max.y + 0.01f, b.center.z),
                            Quaternion.LookRotation(Vector3.up, -Mathf.Sign(b.center.z) * Vector3.forward), Vector3.one * size)
                    });
                    break;
                }
                case "Cab":
                case "Body":
                {
                    if (r.name == "Cab" && b.size.y < 1.5f)
                        break;
                    float size = Mathf.Min(b.size.z, b.size.y) * 0.75f;
                    if (r.name == "Body")
                        size = b.size.y * 1.4f;
                    foreach (float sx in new[] { -1f, 1f })
                    {
                        var at = new Vector3(sx > 0 ? b.max.x + 0.01f : b.min.x - 0.01f, b.center.y + (r.name == "Body" ? 0.15f : 0f), b.center.z);
                        parts.Add(new CombineInstance
                        {
                            mesh = quad,
                            transform = Matrix4x4.TRS(at, Quaternion.LookRotation(new Vector3(sx, 0f, 0f)), Vector3.one * size)
                        });
                    }

                    break;
                }
            }
        }

        if (parts.Count == 0)
            return 0;
        Looks(parent, "Army Stars", Combined("RL_ArmyStars" + side.name.Replace(" ", ""), parts), m, false);
        return 1;
    }

    static Mesh CubeMesh()
    {
        var verts = new List<Vector3>();
        var uvs = new List<Vector2>();
        var tris = new List<int>();
        Vector3[] normals = { Vector3.up, Vector3.down, Vector3.right, Vector3.left, Vector3.forward, Vector3.back };
        foreach (Vector3 n in normals)
        {
            Vector3 a = Mathf.Abs(n.y) > 0.5f ? Vector3.right : Vector3.Cross(Vector3.up, n);
            Vector3 b = Vector3.Cross(n, a);
            int i = verts.Count;
            Vector3 c = n * 0.5f;
            verts.AddRange(new[] { c - a * 0.5f - b * 0.5f, c - a * 0.5f + b * 0.5f, c + a * 0.5f + b * 0.5f, c + a * 0.5f - b * 0.5f });
            uvs.AddRange(new[] { new Vector2(0f, 0f), new Vector2(0f, 4f), new Vector2(0.25f, 4f), new Vector2(0.25f, 0f) });
            tris.AddRange(new[] { i, i + 1, i + 2, i, i + 2, i + 3 });
        }

        var mesh = new Mesh { name = "RL_Post" };
        mesh.SetVertices(verts);
        mesh.SetUVs(0, uvs);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();
        return SaveMesh(mesh);
    }
}
