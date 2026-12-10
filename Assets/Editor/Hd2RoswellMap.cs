using System.Collections.Generic;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.ProBuilder;
using UnityEngine.Splines;

/// <summary>
/// Tools > HD2 > Build Roswell Map (open scene).
/// Greybox for the Roswell crash-site map. Running it again deletes the "Roswell" object and
/// rebuilds it, so hand edits belong outside that object (or stop running this once the
/// layout is settled). Spawns, pickups and objectives are separate scene objects: not touched.
///
/// 52 x 74 m. Blue at -z, Red at +z. Red's half is Blue's turned half a turn about the middle,
/// (x, z) to (-x, -z), so each team sees the same map. Everything below is in Blue coordinates.
/// Heights: crater and trench floor -1.8, ground 0, catwalks and tower decks 3.5 (L1),
/// roofs and tower middle floors 7.5 (L2), tower tops 11.5 (L3).
///
///   Middle     - crashed UFO in a crater: torn open toward the trench on both sides (x),
///                and an open hatch in the top.
///   Trench     - the skid mark, wall to wall through the crater. Low route, open from above.
///   Stronghold - Blue: Army hangar. Red: roadside diner. Same shape inside and out.
///   Tower      - Blue: water tower. Red: radar tower. A rail runs from each to the enemy roof.
///   Vehicles   - truck, jeep and half-track per side. The half-track shields the spawn.
/// </summary>
static class Hd2RoswellMap
{
    const string RootName = "Roswell";
    const string Folder = "Assets/Art/Roswell";

    const string AlienName = "Curled Alien";

    const float L1 = 3.5f;
    const float L2 = 7.5f;
    const float L3 = 11.5f;
    const float Pit = -1.8f;
    const float HalfX = 26f;
    const float HalfZ = 37f;
    const float EdgeHeight = 1.2f; // the outer wall: chest high, so you look out over it
    const float DesertSize = 360f;

    static bool flip;
    static Vector3 move; // added to everything placed, in Blue coordinates
    static Material sand, cliff, concrete, metal, army, canvas, alien, rubber, crate, diner, red, blue;

    [MenuItem("Tools/HD2/Build Roswell Map (open scene)")]
    static void Build()
    {
        string scene = EditorSceneManager.GetActiveScene().name;
        if (scene != RootName)
        {
            Debug.LogError("Open the Roswell scene first (open now: " + scene + ").");
            return;
        }

        var old = GameObject.Find(RootName);
        if (old != null)
            Undo.DestroyObjectImmediate(old);

        LoadMaterials();
        move = Vector3.zero;
        var root = new GameObject(RootName);
        Undo.RegisterCreatedObjectUndo(root, "Build Roswell Map");

        flip = false;
        BuildCenter(Group(root.transform, "Center"));
        BuildSide(Group(root.transform, "Blue Side"), blue, metal);
        flip = true;
        BuildSide(Group(root.transform, "Red Side"), red, diner);
        flip = false;

        EditorSceneManager.MarkSceneDirty(root.scene);
        Debug.Log("Roswell map built.");
    }

    // ---------------------------------------------------------------- center

    static void BuildCenter(Transform parent)
    {
        MeshObject("Ground", parent, GroundMesh(), sand);

        BuildBoundary(parent);

        GameObject ufo = MeshObject("Crashed UFO", parent, SaucerMesh(), alien);
        ufo.AddComponent<Hd2Platform>();

        // Invisible lining that keeps a head off the leaning hull. Shots pass through.
        GameObject lining = MeshObject("UFO Lining", parent, SaucerLiningMesh(), alien);
        Object.DestroyImmediate(lining.GetComponent<MeshRenderer>());
        lining.AddComponent<Hd2NoJump>().handsPass = true;
        lining.AddComponent<Hd2NoLanding>();
    }

    /// <summary>Replaces only the edge of the map: low wall, invisible walls, desert outside.</summary>
    [MenuItem("Tools/HD2/Rebuild Roswell Edge (open scene)")]
    static void RebuildBoundary()
    {
        GameObject center = GameObject.Find(RootName + "/Center");
        if (center == null)
        {
            Debug.LogError("No map here. Open the Roswell scene first.");
            return;
        }

        Transform old = center.transform.Find("Boundary");
        if (old != null)
            Undo.DestroyObjectImmediate(old.gameObject);
        LoadMaterials();
        flip = false;
        move = Vector3.zero;
        Undo.RegisterCreatedObjectUndo(BuildBoundary(center.transform).gameObject, "Rebuild Roswell Edge");
        EditorSceneManager.MarkSceneDirty(center.scene);
    }

    // A wall to see over, with an invisible one on the same line that keeps players in. Shots
    // cross the invisible one (Hd2NoJump) and fly off into the desert instead of hitting thin air.
    static Transform BuildBoundary(Transform parent)
    {
        Transform bounds = Group(parent, "Boundary");
        const float thick = 0.5f, ox = HalfX + thick, oz = HalfZ + thick;
        // Down past the trench floor, which runs out to the west and east walls.
        Box("Low Wall West", bounds, -ox, -3, -oz, -HalfX, EdgeHeight, oz, cliff, noLanding: true);
        Box("Low Wall East", bounds, HalfX, -3, -oz, ox, EdgeHeight, oz, cliff, noLanding: true);
        for (int s = -1; s <= 1; s += 2)
        {
            // Not behind the spawn rooms: they have their own back wall.
            float a = Mathf.Min(s * HalfZ, s * oz), b = Mathf.Max(s * HalfZ, s * oz);
            Box("Low Wall End", bounds, -HalfX, -3, a, -7, EdgeHeight, b, cliff, noLanding: true);
            Box("Low Wall End", bounds, 7, -3, a, HalfX, EdgeHeight, b, cliff, noLanding: true);
            Box("Base Back Wall", bounds, -7, -0.2f, a, 7, 4.5f, b, concrete, noLanding: true);
        }

        const float high = 40f;
        Barrier("Invisible Wall West", bounds, -HalfX - 3, -HalfZ - 3, -HalfX, HalfZ + 3, high);
        Barrier("Invisible Wall East", bounds, HalfX, -HalfZ - 3, HalfX + 3, HalfZ + 3, high);
        Barrier("Invisible Wall South", bounds, -HalfX, -HalfZ - 3, HalfX, -HalfZ, high);
        Barrier("Invisible Wall North", bounds, -HalfX, HalfZ, HalfX, HalfZ + 3, high);

        // The scores hung on the tall walls: now roadside signs, standing outside.
        for (int s = -1; s <= 1; s += 2)
        {
            float a = s * (HalfX + 0.1f), b = s * (HalfX + 0.3f), c = s * (HalfX + 0.6f);
            Box("Sign", bounds, Mathf.Min(a, b), 9.2f, -5.4f, Mathf.Max(a, b), 13.8f, 5.4f, metal);
            foreach (float z in new[] { -4f, 4f })
                Box("Sign Post", bounds, Mathf.Min(b, c), 0, z - 0.2f, Mathf.Max(b, c), 13.4f, z + 0.2f, crate);
        }

        BuildDesert(Group(bounds, "Desert"));
        return bounds;
    }

    static void Barrier(string name, Transform parent, float x0, float z0, float x1, float z1, float high)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var box = go.AddComponent<BoxCollider>();
        box.center = new Vector3((x0 + x1) * 0.5f, (high - 3f) * 0.5f, (z0 + z1) * 0.5f);
        box.size = new Vector3(x1 - x0, high + 3f, z1 - z0);
        go.AddComponent<Hd2NoJump>();
        go.AddComponent<Hd2NoLanding>();
    }

    // Looks only. Sand that darkens into the hills of the sky photo, with rocks and scrub near
    // enough to move past each other as you walk.
    static void BuildDesert(Transform parent)
    {
        const float ox = HalfX + 0.4f, oz = HalfZ + 0.4f, far = DesertSize * 0.5f;
        var verts = new List<Vector3>
        {
            new Vector3(-ox, 0, -oz), new Vector3(ox, 0, -oz), new Vector3(ox, 0, oz), new Vector3(-ox, 0, oz),
            new Vector3(-far, 0, -far), new Vector3(far, 0, -far), new Vector3(far, 0, far), new Vector3(-far, 0, far)
        };
        var tris = new List<int>();
        for (int i = 0; i < 4; i++)
        {
            int n = (i + 1) % 4;
            tris.AddRange(new[] { i, n, i + 4, n, n + 4, i + 4 });
        }

        var sandMesh = new Mesh { name = "RW_Desert" };
        sandMesh.SetVertices(verts);
        sandMesh.SetTriangles(tris, 0);
        var uv = new Vector2[verts.Count];
        for (int i = 0; i < uv.Length; i++)
            uv[i] = new Vector2(verts[i].x / DesertSize + 0.5f, verts[i].z / DesertSize + 0.5f);
        sandMesh.uv = uv;
        Material ground = Mat("RW_Desert", Color.white);
        ground.mainTexture = DesertTexture();
        EditorUtility.SetDirty(ground);
        Scenery("Desert Floor", parent, sandMesh, ground);

        // Same rocks every build.
        var random = new System.Random(1947);
        float Range(float a, float b) => a + (float)random.NextDouble() * (b - a);
        Vector3 Spot(float near, float away)
        {
            // Out from a point on the edge of the map.
            bool side = random.NextDouble() < 0.6;
            float s = random.NextDouble() < 0.5 ? -1f : 1f, gap = near + (away - near) * Mathf.Pow((float)random.NextDouble(), 1.5f);
            return side
                ? new Vector3(s * (HalfX + gap), 0, Range(-HalfZ - 20f, HalfZ + 20f))
                : new Vector3(Range(-HalfX - 20f, HalfX + 20f), 0, s * (HalfZ + gap));
        }

        var rocks = new Lumps();
        for (int i = 0; i < 46; i++)
        {
            float size = Range(0.5f, 1.6f) * (i < 8 ? 2.2f : 1f);
            rocks.Add(Spot(i < 8 ? 18f : 3f, 60f), new Vector3(size, size * Range(0.5f, 0.9f), size * Range(0.7f, 1.2f)), random);
        }

        Scenery("Rocks", parent, rocks.ToMesh("RW_Rocks"), Mat("RW_Rock", new Color(0.33f, 0.24f, 0.18f)));
        var scrub = new Lumps();
        for (int i = 0; i < 70; i++)
        {
            float size = Range(0.35f, 0.95f);
            scrub.Add(Spot(1.5f, 55f), new Vector3(size, size * Range(0.7f, 1.1f), size), random);
        }

        Scenery("Scrub", parent, scrub.ToMesh("RW_Scrub"), Mat("RW_Scrub", new Color(0.27f, 0.31f, 0.19f)));
    }

    static void Scenery(string name, Transform parent, Mesh mesh, Material m)
    {
        GameObject go = MeshObject(name, parent, Finish(mesh), m);
        Object.DestroyImmediate(go.GetComponent<Collider>());
    }

    // Sand at the wall, down to the brown of the sky photo's ground, with blotches of scrub.
    static Texture2D DesertTexture()
    {
        const int size = 512;
        string path = Folder + "/RW_Desert.png";
        var t = new Texture2D(size, size, TextureFormat.RGB24, false);
        var night = new Color(0.16f, 0.125f, 0.085f);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float wx = (x + 0.5f) / size * DesertSize - DesertSize * 0.5f, wz = (y + 0.5f) / size * DesertSize - DesertSize * 0.5f;
                float gap = new Vector2(Mathf.Max(0f, Mathf.Abs(wx) - HalfX), Mathf.Max(0f, Mathf.Abs(wz) - HalfZ)).magnitude;
                float n = Mathf.PerlinNoise(wx * 0.11f + 50f, wz * 0.11f + 50f) * 0.6f + Mathf.PerlinNoise(wx * 0.4f + 90f, wz * 0.4f + 90f) * 0.4f;
                float fade = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1f, 55f, gap + (n - 0.5f) * 22f * Mathf.Clamp01(gap / 8f)));
                Color c = Color.Lerp(sand.color, night, fade);
                t.SetPixel(x, y, c * Mathf.Lerp(1f, 0.8f + n * 0.4f, Mathf.Clamp01(gap / 8f)));
            }
        }

        System.IO.File.WriteAllBytes(path, t.EncodeToPNG());
        Object.DestroyImmediate(t);
        AssetDatabase.ImportAsset(path);
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.filterMode = FilterMode.Trilinear;
        importer.anisoLevel = 4;
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    // Many low-poly lumps (15 triangles each) in one mesh.
    sealed class Lumps
    {
        readonly List<Vector3> verts = new List<Vector3>();
        readonly List<int> tris = new List<int>();

        public void Add(Vector3 at, Vector3 size, System.Random random)
        {
            const int sides = 5;
            var ring = new Vector3[2][];
            for (int k = 0; k < 2; k++)
            {
                ring[k] = new Vector3[sides];
                float radius = k == 0 ? 1f : 0.72f, height = k == 0 ? -0.15f : 0.62f;
                for (int i = 0; i < sides; i++)
                {
                    float angle = (i + k * 0.4f + (float)random.NextDouble() * 0.5f) * Mathf.PI * 2f / sides;
                    float bump = 0.75f + (float)random.NextDouble() * 0.5f;
                    ring[k][i] = at + Vector3.Scale(size, new Vector3(Mathf.Cos(angle) * radius * bump, height * bump, Mathf.Sin(angle) * radius * bump));
                }
            }

            Vector3 top = at + Vector3.Scale(size, new Vector3(0.1f, 1f, -0.1f));
            for (int i = 0; i < sides; i++)
            {
                int n = (i + 1) % sides;
                Face(ring[0][i], ring[1][i], ring[0][n]);
                Face(ring[0][n], ring[1][i], ring[1][n]);
                Face(ring[1][i], top, ring[1][n]);
            }
        }

        // Own corners per face: flat shading, like the rest of the map.
        void Face(Vector3 a, Vector3 b, Vector3 c)
        {
            int i = verts.Count;
            verts.AddRange(new[] { a, b, c });
            tris.AddRange(new[] { i, i + 1, i + 2 });
        }

        public Mesh ToMesh(string name)
        {
            var mesh = new Mesh { name = name };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.uv = new Vector2[verts.Count];
            return mesh;
        }
    }

    // Distance from the middle line of the trench (from the west wall to the crater; the other
    // half is the same line turned about the middle).
    static float TrenchDistance(float x, float z)
    {
        if (x > 0f)
        {
            x = -x;
            z = -z;
        }

        Vector2 a = new Vector2(-HalfX - 4f, 7.3f), b = Vector2.zero, p = new Vector2(x, z);
        float t = Mathf.Clamp01(Vector2.Dot(p - a, b - a) / (b - a).sqrMagnitude);
        return (p - (a + (b - a) * t)).magnitude;
    }

    static float GroundHeight(float x, float z)
    {
        // Flat pit floor, then a bank of 3 m (crater) or 2.2 m (trench): walkable, under 40 degrees.
        float crater = Mathf.InverseLerp(8.4f, 5.4f, new Vector2(x, z).magnitude);
        float trench = Mathf.InverseLerp(3.3f, 1.1f, TrenchDistance(x, z));
        return Pit * Mathf.Max(crater, trench);
    }

    static Mesh GroundMesh()
    {
        const float cell = 1f;
        int nx = Mathf.RoundToInt(HalfX * 2f / cell), nz = Mathf.RoundToInt(HalfZ * 2f / cell);
        var verts = new List<Vector3>();
        var tris = new List<int>();
        for (int iz = 0; iz <= nz; iz++)
        {
            for (int ix = 0; ix <= nx; ix++)
            {
                float x = -HalfX + ix * cell, z = -HalfZ + iz * cell;
                verts.Add(new Vector3(x, GroundHeight(x, z), z));
            }
        }

        for (int iz = 0; iz < nz; iz++)
        {
            for (int ix = 0; ix < nx; ix++)
            {
                int a = iz * (nx + 1) + ix, b = a + 1, c = a + nx + 1, d = c + 1;
                tris.AddRange(new[] { a, c, d, a, d, b });
            }
        }

        var mesh = new Mesh { name = "RW_Ground" };
        mesh.SetVertices(verts);
        mesh.SetTriangles(tris, 0);
        var uv = new Vector2[verts.Count];
        for (int i = 0; i < uv.Length; i++)
            uv[i] = new Vector2(verts[i].x, verts[i].z);
        mesh.uv = uv;
        return Finish(mesh);
    }

    /// <summary>
    /// Hollow saucer, turned on a lathe. The hull wall is left out over both breaches; the
    /// deck above them is a full ring around the hatch.
    /// </summary>
    static Mesh SaucerMesh()
    {
        const int segments = 32;
        const int breach = 5; // segments per opening, about 4 m wide
        // radius, height
        Vector2[] wallOut = { new Vector2(4.6f, Pit - 0.3f), new Vector2(5.8f, -0.3f), new Vector2(3.4f, 1.2f) };
        Vector2[] wallIn = { new Vector2(4.2f, Pit - 0.3f), new Vector2(4.5f, -0.2f), new Vector2(3.4f, 0.85f) };
        Vector2 hatchOut = new Vector2(1.4f, 1.75f), hatchIn = new Vector2(1.4f, 1.4f);

        var verts = new List<Vector3>();
        var tris = new List<int>();

        Vector3 At(Vector2 p, int s)
        {
            // Half a segment of offset centers a breach on the x axis.
            float angle = (s - breach * 0.5f) * Mathf.PI * 2f / segments;
            return new Vector3(Mathf.Cos(angle) * p.x, p.y, Mathf.Sin(angle) * p.x);
        }

        // Own corners for every face: hard edges, and the winding follows the wanted direction.
        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 facing)
        {
            int i = verts.Count;
            verts.AddRange(new[] { a, b, c, d });
            bool right = Vector3.Dot(Vector3.Cross(b - a, c - a), facing) > 0f;
            tris.AddRange(right ? new[] { i, i + 1, i + 2, i, i + 2, i + 3 } : new[] { i, i + 2, i + 1, i, i + 3, i + 2 });
        }

        for (int s = 0; s < segments; s++)
        {
            int half = s % (segments / 2);
            bool open = half < breach;
            Vector3 mid = At(new Vector2(1f, 0f), s) + At(new Vector2(1f, 0f), s + 1);

            if (!open)
            {
                Quad(At(wallOut[0], s), At(wallOut[1], s), At(wallOut[1], s + 1), At(wallOut[0], s + 1), mid);
                Quad(At(wallOut[1], s), At(wallOut[2], s), At(wallOut[2], s + 1), At(wallOut[1], s + 1), mid + Vector3.up);
                Quad(At(wallIn[0], s), At(wallIn[1], s), At(wallIn[1], s + 1), At(wallIn[0], s + 1), -mid);
                Quad(At(wallIn[1], s), At(wallIn[2], s), At(wallIn[2], s + 1), At(wallIn[1], s + 1), -mid);
            }
            else
            {
                Quad(At(wallOut[2], s), At(wallIn[2], s), At(wallIn[2], s + 1), At(wallOut[2], s + 1), mid);
            }

            Quad(At(wallOut[2], s), At(hatchOut, s), At(hatchOut, s + 1), At(wallOut[2], s + 1), Vector3.up);
            Quad(At(wallIn[2], s), At(hatchIn, s), At(hatchIn, s + 1), At(wallIn[2], s + 1), Vector3.down);
            Quad(At(hatchOut, s), At(hatchIn, s), At(hatchIn, s + 1), At(hatchOut, s + 1), -mid);

            // Torn edges of the hull beside a breach.
            if (half == 0 || half == breach)
            {
                Vector3 into = half == 0 ? At(Vector2.right, s + 1) - At(Vector2.right, s) : At(Vector2.right, s - 1) - At(Vector2.right, s);
                Quad(At(wallOut[0], s), At(wallOut[1], s), At(wallIn[1], s), At(wallIn[0], s), into);
                Quad(At(wallOut[1], s), At(wallOut[2], s), At(wallIn[2], s), At(wallIn[1], s), into);
            }
        }

        var mesh = new Mesh { name = "RW_Saucer" };
        mesh.SetVertices(verts);
        mesh.SetTriangles(tris, 0);
        mesh.uv = new Vector2[verts.Count];
        return Finish(mesh);
    }

    // The hull leans in over the player: a body stops against it at the shoulders while the
    // head is already through. This stands far enough in for the head too, all the way round
    // except at the breaches, and under the roof up to the hatch.
    static Mesh SaucerLiningMesh()
    {
        const int segments = 32;
        const int breach = 5;
        Vector2[] line =
        {
            new Vector2(4.0f, Pit - 0.3f), new Vector2(4.0f, 0.25f), new Vector2(3.3f, 0.62f),
            new Vector2(1.4f, 1.15f), new Vector2(1.4f, 1.4f)
        };
        var verts = new List<Vector3>();
        var tris = new List<int>();

        Vector3 At(Vector2 p, int s)
        {
            float angle = (s - breach * 0.5f) * Mathf.PI * 2f / segments;
            return new Vector3(Mathf.Cos(angle) * p.x, p.y, Mathf.Sin(angle) * p.x);
        }

        for (int s = 0; s < segments; s++)
        {
            bool open = s % (segments / 2) < breach;
            for (int k = open ? 2 : 0; k < line.Length - 1; k++)
            {
                Vector3 a = At(line[k], s), b = At(line[k + 1], s), c = At(line[k + 1], s + 1), d = At(line[k], s + 1);
                // Facing the room: in toward the middle, and down.
                Vector3 middle = new Vector3(0f, Pit + 1f, 0f);
                int i = verts.Count;
                verts.AddRange(new[] { a, b, c, d });
                bool right = Vector3.Dot(Vector3.Cross(b - a, c - a), middle - (a + c) * 0.5f) > 0f;
                tris.AddRange(right ? new[] { i, i + 1, i + 2, i, i + 2, i + 3 } : new[] { i, i + 2, i + 1, i, i + 3, i + 2 });
            }
        }

        var mesh = new Mesh { name = "RW_SaucerLining" };
        mesh.SetVertices(verts);
        mesh.SetTriangles(tris, 0);
        mesh.uv = new Vector2[verts.Count];
        return Finish(mesh);
    }

    static Mesh Finish(Mesh mesh)
    {
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();
        mesh.RecalculateBounds();
        string path = Folder + "/" + mesh.name + ".asset";
        var saved = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (saved == null)
        {
            AssetDatabase.CreateAsset(mesh, path);
            return mesh;
        }

        // Keep the asset's identity so scenes and prefabs stay linked. Filled in by hand:
        // after CopySerialized the Editor kept drawing the old shape.
        saved.Clear();
        saved.vertices = mesh.vertices;
        saved.triangles = mesh.triangles;
        saved.uv = mesh.uv;
        saved.normals = mesh.normals;
        saved.tangents = mesh.tangents;
        saved.RecalculateBounds();
        Object.DestroyImmediate(mesh);
        EditorUtility.SetDirty(saved);
        AssetDatabase.SaveAssetIfDirty(saved);
        return saved;
    }

    static GameObject MeshObject(string name, Transform parent, Mesh mesh, Material m)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = m;
        go.AddComponent<MeshCollider>().sharedMesh = mesh;
        MarkStatic(go);
        return go;
    }

    // ---------------------------------------------------------------- one team's half

    static void BuildSide(Transform side, Material team, Material walls)
    {
        move = new Vector3(0, 0, -5);
        BuildBase(Group(side, "Base"), team);
        move = Vector3.zero;
        BuildStronghold(Group(side, flip ? "Diner" : "Hangar"), team, walls);
        move = new Vector3(2, 0, -2.5f);
        BuildTower(Group(side, flip ? "Radar Tower" : "Water Tower"), team);
        move = Vector3.zero;
        BuildVehicles(Group(side, "Vehicles"), team);
        BuildCover(Group(side, "Cover"));
        move = Vector3.zero;
        BuildRail(side);
    }

    static void BuildBase(Transform b, Material team)
    {
        const float top = 4.1f;
        // Front: three doorways. Sides: one doorway each, so the front can't be camped.
        float from = -7f;
        foreach (float d in new[] { -4.5f, 0f, 4.5f })
        {
            Box("Front Wall", b, from, 0, -25.5f, d - 1.25f, top, -25, concrete);
            Box("Front Lintel", b, d - 1.25f, 2.8f, -25.5f, d + 1.25f, top, -25, concrete);
            from = d + 1.25f;
        }

        Box("Front Wall", b, from, 0, -25.5f, 7, top, -25, concrete);
        for (int s = -1; s <= 1; s += 2)
        {
            float a = Mathf.Min(s * 6.5f, s * 7f), c = Mathf.Max(s * 6.5f, s * 7f);
            Box("Side Wall", b, a, 0, -32, c, top, -30.5f, concrete);
            Box("Side Lintel", b, a, 2.8f, -30.5f, c, top, -28, concrete);
            Box("Side Wall", b, a, 0, -28, c, top, -25.5f, concrete);
        }

        Box("Base Roof", b, -7, top, -32, 7, top + 0.4f, -25, concrete, platform: true);
        Box("Base Trim", b, -7, top + 0.4f, -25.3f, 7, top + 0.8f, -25, team);
    }

    // 16 m wide, 14.5 m deep.
    static void BuildStronghold(Transform h, Material team, Material walls)
    {
        const float x0 = -21.5f, x1 = -5.5f, z0 = -25, z1 = -10.5f, w = 0.5f, top = 7.1f;

        // Front (toward the middle): tall main door, and a window from the catwalk.
        Box("Front Wall", h, x0, 0, z1 - w, -20.5f, top, z1, walls);
        Box("Front Window Sill", h, -20.5f, 0, z1 - w, -18, 4.5f, z1, walls);
        Box("Front Window Lintel", h, -20.5f, 6f, z1 - w, -18, top, z1, walls);
        Box("Front Wall", h, -18, 0, z1 - w, -16.5f, top, z1, walls);
        Box("Front Door Lintel", h, -16.5f, 4.2f, z1 - w, -11.5f, top, z1, walls);
        Box("Front Wall", h, -11.5f, 0, z1 - w, x1, top, z1, walls);

        // Back (toward the base): a door under the catwalk.
        Box("Back Wall", h, x0, 0, z0, -15, top, z0 + w, walls);
        Box("Back Door Lintel", h, -15, 2.8f, z0, -11.5f, top, z0 + w, walls);
        Box("Back Wall", h, -11.5f, 0, z0, x1, top, z0 + w, walls);

        // Inner side: a door at ground level, a window at the end of the back catwalk.
        Box("Inner Wall", h, x1 - w, 0, z0 + w, x1, 4.5f, -21.5f, walls);
        Box("Inner Window Lintel", h, x1 - w, 6f, z0 + w, x1, top, -21.5f, walls);
        Box("Inner Wall", h, x1 - w, 0, -21.5f, x1, top, -18.5f, walls);
        Box("Inner Door Lintel", h, x1 - w, 2.8f, -18.5f, x1, top, -15, walls);
        Box("Inner Wall", h, x1 - w, 0, -15, x1, top, z1 - w, walls);

        Box("Outer Wall", h, x0, 0, z0 + w, x0 + w, top, z1 - w, walls);

        // L-shaped catwalk with a ramp up from the main door.
        Box("Catwalk Back", h, x0 + w, L1 - 0.3f, z0 + w, x1 - w, L1, -21, metal, platform: true);
        Box("Catwalk Outer", h, x0 + w, L1 - 0.3f, -21, -17, L1, z1 - w, metal, platform: true);
        Ramp("Catwalk Ramp", h, new Vector3(-9.4f, 0, -13.7f), new Vector3(-9.4f, L1, -21), 2.4f, metal);
        Box("Catwalk Cover", h, -16, L1, -21.4f, -13.2f, L1 + 1f, -21, crate);

        // Roof with a 3.5 m hatch over the open floor: jump through from the ground.
        const float hx0 = -16.3f, hx1 = -12.8f, hz0 = -17, hz1 = -13.5f;
        Box("Roof", h, x0, top, z0, x1, L2, hz0, walls, platform: true);
        Box("Roof", h, x0, top, hz1, x1, L2, z1, walls, platform: true);
        Box("Roof", h, x0, top, hz0, hx0, L2, hz1, walls, platform: true);
        Box("Roof", h, hx1, top, hz0, x1, L2, hz1, walls, platform: true);

        // Roof edge toward the middle: crouch cover, open where the enemy rail comes in.
        Box("Roof Edge", h, -16.5f, L2, z1 - 0.4f, -12.3f, L2 + 0.9f, z1, team);
        Box("Roof Edge", h, -10, L2, z1 - 0.4f, x1, L2 + 0.9f, z1, team);
        Box("Roof Edge", h, x1 - 0.4f, L2, -18.5f, x1, L2 + 0.9f, -13.5f, team);

        // Work bench in the hangar, counter in the diner.
        Box(flip ? "Counter" : "Work Bench", h, -20.6f, 0, -19, -19.5f, 1.1f, -14, crate);

        if (flip)
            PlaceAlien(h);
    }

    /// <summary>The UFO's survivor, curled up in the diner's back corner under the catwalk.
    /// Looks only: no collider, so it never blocks a bot or a shot.</summary>
    [MenuItem("Tools/HD2/Put Alien in Roswell Diner (open scene)")]
    static void PlaceAlien()
    {
        GameObject home = GameObject.Find(RootName + "/Red Side/Diner");
        if (home == null)
        {
            Debug.LogError("No diner here. Open the Roswell scene first.");
            return;
        }

        Transform old = home.transform.Find(AlienName);
        if (old != null)
            Undo.DestroyObjectImmediate(old.gameObject);
        Undo.RegisterCreatedObjectUndo(PlaceAlien(home.transform), "Place Alien");
        EditorSceneManager.MarkSceneDirty(home.scene);
    }

    static GameObject PlaceAlien(Transform diner)
    {
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(Folder + "/CurledAlien.fbx");
        Material skin = Mat("RW_CurledAlien", Color.white);
        skin.mainTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(Folder + "/CurledAlien.png");
        skin.color = new Color(1f, 0.92f, 0.8f); // the blue sky light turns him blue otherwise
        EditorUtility.SetDirty(skin);

        var holder = new GameObject(AlienName);
        holder.transform.SetParent(diner, false);
        // Face to the room, back in the corner where the outer and back walls meet.
        holder.transform.SetPositionAndRotation(new Vector3(20.67f, 0f, 24.14f), Quaternion.Euler(0f, 225f, 0f));
        holder.transform.localScale = Vector3.one * 1.2f; // about 1.6 m tall standing
        var body = (GameObject)PrefabUtility.InstantiatePrefab(model, holder.transform);
        foreach (var r in body.GetComponentsInChildren<MeshRenderer>())
        {
            r.sharedMaterial = skin;
            MarkStatic(r.gameObject);
        }

        return holder;
    }

    // Three floors, each reached from below by thrusting past an edge that sticks out less: the
    // deck (L1) runs wide to the outside, the middle floor (L2) has a balcony to the rear, and
    // the top (L3) has the tank. Built around x 13, z -17, then moved.
    static void BuildTower(Transform t, Material team)
    {
        foreach (float x in new[] { 10.1f, 15.9f })
        {
            foreach (float z in new[] { -19.9f, -14.1f })
                Box("Leg", t, x - 0.25f, 0, z - 0.25f, x + 0.25f, L3 - 0.4f, z + 0.25f, metal);
        }

        Box("Deck", t, 9.8f, L1 - 0.3f, -20.2f, 19, L1, -17, metal, platform: true);
        Ramp("Deck Ramp", t, new Vector3(18, 0, -11), new Vector3(18, L1, -17), 2f, metal);
        Box("Deck Cover", t, 9.8f, L1, -17.3f, 12.5f, L1 + 1f, -17, crate);

        Box("Middle Floor", t, 9.8f, L2 - 0.4f, -22.8f, 16.2f, L2, -13.8f, metal, platform: true);
        Box("Middle Cover", t, 12.6f, L2, -14.1f, 15.65f, L2 + 1f, -13.8f, crate);

        Box("Top", t, 9.8f, L3 - 0.4f, -20.2f, 16.2f, L3, -13.8f, metal, platform: true);
        Box("Top Edge", t, 9.8f, L3, -14.1f, 12.2f, L3 + 0.9f, -13.8f, team);

        // Water tank or radar mast: the only real cover up here. Same collider, different hat.
        GameObject tank = Cylinder(flip ? "Radar Mast" : "Water Tank", t, new Vector3(13, L3 + 1.3f, -17), 1.4f, 2.6f, flip ? metal : team);
        var col = tank.AddComponent<MeshCollider>();
        col.sharedMesh = tank.GetComponent<MeshFilter>().sharedMesh;
        col.convex = true;
        MarkStatic(tank);
        if (flip)
        {
            GameObject dish = Cylinder("Dish", t, new Vector3(13, L3 + 4f, -17), 2.4f, 0.3f, concrete);
            dish.transform.rotation = Quaternion.Euler(55, 200, 0);
        }
        else
        {
            Cylinder("Tank Cap", t, new Vector3(13, L3 + 2.75f, -17), 1.6f, 0.3f, metal);
        }
    }

    static void BuildVehicles(Transform v, Material team)
    {
        // Truck: canvas bed toward the base, cab toward the crater.
        move = new Vector3(1, 0, -1.2f);
        Transform truck = Group(v, "Truck");
        Box("Bed", truck, 5, 0.5f, -14.5f, 7.8f, 1.2f, -9.6f, army);
        Box("Canvas", truck, 5, 1.2f, -14.5f, 7.8f, 2.8f, -9.8f, canvas, platform: true);
        Box("Cab", truck, 5.1f, 0.5f, -9.6f, 7.7f, 2.3f, -8.4f, army, platform: true);
        Box("Hood", truck, 5.3f, 0.5f, -8.4f, 7.5f, 1.4f, -7.4f, army);
        Wheels(truck, 5.2f, 7.6f, 0.5f, -13.4f, -11.9f, -8.4f);

        move = new Vector3(-1.5f, 0, -0.5f);
        Transform jeep = Group(v, "Jeep");
        Box("Body", jeep, -15, 0.4f, -6.5f, -12.8f, 1f, -2.5f, army, platform: true);
        Box("Windshield", jeep, -15, 1f, -4.1f, -12.8f, 1.6f, -4f, army);
        Box("Seats", jeep, -14.8f, 1f, -5.8f, -13, 1.4f, -5.2f, canvas);
        Wheels(jeep, -14.9f, -12.9f, 0.4f, -5.7f, -3.2f);

        // Half-track: right in front of the base, tall enough to hide a standing player.
        move = new Vector3(0, 0, -4);
        Transform track = Group(v, "Half-track");
        Box("Hull", track, -1.5f, 0.4f, -22, 1.5f, 2.1f, -17.2f, army, platform: true);
        Box("Cab", track, -1.4f, 0.4f, -17.2f, 1.4f, 2.3f, -15.9f, army, platform: true);
        Box("Hood", track, -1.2f, 0.4f, -15.9f, 1.2f, 1.5f, -14.6f, army);
        Box("Track", track, -1.7f, 0, -21.6f, -1.1f, 0.9f, -17.6f, rubber);
        Box("Track", track, 1.1f, 0, -21.6f, 1.7f, 0.9f, -17.6f, rubber);
        Box("Team Plate", track, -1.52f, 1.3f, -20, 1.52f, 1.8f, -19, team);
        Wheels(track, -1.3f, 1.3f, 0.45f, -15.3f);
    }

    static void Wheels(Transform t, float left, float right, float radius, params float[] at)
    {
        foreach (float z in at)
        {
            foreach (float x in new[] { left, right })
            {
                GameObject wheel = Cylinder("Wheel", t, new Vector3(x, radius, z), radius, 0.35f, rubber);
                wheel.transform.rotation = Quaternion.Euler(0, 0, 90);
            }
        }
    }

    static void BuildCover(Transform c)
    {
        move = Vector3.zero;
        // Breaks the long view from base door to base door beside the crater.
        Box("Crate Stack", c, 3, 0, -14.5f, 5.5f, 2.6f, -13, crate, platform: true);
        Box("Crate", c, -4.2f, 0, -14, -2.7f, 1.2f, -12.5f, crate);

        // Sandbags at the crater rim and by the trench.
        Box("Sandbags", c, -3.5f, 0, -10.2f, 0.5f, 1.1f, -9.5f, canvas);
        Box("Sandbags", c, 14.5f, 0, -9.6f, 18.5f, 1.1f, -8.9f, canvas);
        Box("Sandbags", c, -24, 0, -9.6f, -22, 1.1f, -8.9f, canvas);

        // Hull piece torn off in the slide, and one lying in the trench.
        Turned("UFO Debris", c, new Vector3(-10, 0.6f, -6.6f), new Vector3(2.6f, 1.6f, 0.5f), 25, alien);
        Turned("UFO Debris", c, new Vector3(19, Pit + 0.5f, -4.6f), new Vector3(0.5f, 1.4f, 1.6f), 15, alien);

        // Along the outer lanes and in the yard behind the buildings.
        Box("Crate", c, -25.2f, 0, -19, -23.6f, 1.4f, -17.5f, crate);
        Box("Crate", c, 23, 0, -15.5f, 24.5f, 1.4f, -14, crate);
        Box("Crate Stack", c, 7, 0, -26.6f, 9.4f, 2, -25, crate, platform: true);

        // Flag corner: a low wall to fight behind.
        Box("Flag Wall", c, 15.5f, 0, -30.2f, 21, 1.2f, -29.6f, concrete);
        Box("Crate", c, -23.5f, 0, -31.5f, -21.9f, 1.4f, -30, crate);
    }

    static void BuildRail(Transform side)
    {
        // Own tower top to the enemy's roof, swinging out along the mesa. Feet positions.
        var points = new[]
        {
            new Vector3(16.6f, 12f, -17.1f), new Vector3(20.5f, 10.4f, -8.5f), new Vector3(21.3f, 8.9f, 0),
            new Vector3(20.3f, 8.1f, 7), new Vector3(18.5f, 8f, 12.2f),
        };
        var go = new GameObject(flip ? "Rail Red" : "Rail Blue");
        go.transform.SetParent(side, false);
        var container = go.AddComponent<SplineContainer>();
        Spline spline = container.Spline;
        spline.Clear();
        foreach (Vector3 p in points)
            spline.Add(new BezierKnot((float3)P(p)), TangentMode.AutoSmooth);
        go.AddComponent<Hd2SplineRail>().Sync();
    }

    // ---------------------------------------------------------------- helpers

    static Vector3 P(Vector3 p)
    {
        p += move;
        return flip ? new Vector3(-p.x, p.y, -p.z) : p;
    }

    static Transform Group(Transform parent, string name)
    {
        var g = new GameObject(name).transform;
        g.SetParent(parent, false);
        return g;
    }

    static void Box(string name, Transform parent, float x0, float y0, float z0, float x1, float y1, float z1,
        Material m, bool platform = false, bool noLanding = false)
    {
        var size = new Vector3(x1 - x0, y1 - y0, z1 - z0);
        var center = new Vector3((x0 + x1) * 0.5f, (y0 + y1) * 0.5f, (z0 + z1) * 0.5f);
        Make(name, parent, P(center), size, Quaternion.identity, m, platform, noLanding);
    }

    static void Turned(string name, Transform parent, Vector3 center, Vector3 size, float yaw, Material m)
    {
        // Half a turn leaves a box's yaw looking the same.
        Make(name, parent, P(center), size, Quaternion.Euler(0, yaw, 0), m, false, false);
    }

    static void Ramp(string name, Transform parent, Vector3 a, Vector3 b, float width, Material m)
    {
        a = P(a);
        b = P(b);
        const float thick = 0.3f;
        Vector3 dir = b - a;
        Quaternion rot = Quaternion.LookRotation(dir.normalized, Vector3.up);
        Vector3 center = (a + b) * 0.5f - rot * Vector3.up * (thick * 0.5f);
        Make(name, parent, center, new Vector3(width, thick, dir.magnitude + 0.3f), rot, m, true, false);
    }

    static void Make(string name, Transform parent, Vector3 center, Vector3 size, Quaternion rot, Material m,
        bool platform, bool noLanding)
    {
        ProBuilderMesh pb = ShapeGenerator.GenerateCube(PivotLocation.Center, size);
        GameObject go = pb.gameObject;
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.SetPositionAndRotation(center, rot);
        pb.ToMesh();
        pb.Refresh();
        go.GetComponent<MeshRenderer>().sharedMaterial = m;
        go.AddComponent<MeshCollider>().sharedMesh = go.GetComponent<MeshFilter>().sharedMesh;
        if (platform)
            go.AddComponent<Hd2Platform>();
        if (noLanding)
            go.AddComponent<Hd2NoLanding>();
        MarkStatic(go);
    }

    // Looks only: no collider.
    static GameObject Cylinder(string name, Transform parent, Vector3 center, float radius, float height, Material m)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        go.name = name;
        Object.DestroyImmediate(go.GetComponent<Collider>());
        go.transform.SetParent(parent, false);
        go.transform.position = P(center);
        go.transform.localScale = new Vector3(radius * 2f, height * 0.5f, radius * 2f);
        go.GetComponent<MeshRenderer>().sharedMaterial = m;
        return go;
    }

    static void MarkStatic(GameObject go)
    {
        GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic);
    }

    static void LoadMaterials()
    {
        if (!AssetDatabase.IsValidFolder(Folder))
            AssetDatabase.CreateFolder("Assets/Art", "Roswell");
        sand = Mat("RW_Sand", new Color(0.76f, 0.60f, 0.42f));
        cliff = Mat("RW_Mesa", new Color(0.62f, 0.36f, 0.25f));
        concrete = Mat("RW_Concrete", new Color(0.66f, 0.65f, 0.61f));
        metal = Mat("RW_Metal", new Color(0.48f, 0.52f, 0.53f));
        army = Mat("RW_Army", new Color(0.31f, 0.35f, 0.20f));
        canvas = Mat("RW_Canvas", new Color(0.55f, 0.51f, 0.35f));
        alien = Mat("RW_Alien", new Color(0.50f, 0.66f, 0.68f));
        rubber = Mat("RW_Rubber", new Color(0.10f, 0.10f, 0.10f));
        crate = Mat("RW_Crate", new Color(0.52f, 0.38f, 0.23f));
        diner = Mat("RW_Diner", new Color(0.86f, 0.82f, 0.72f));
        red = Mat("RW_Red", new Color(0.78f, 0.16f, 0.13f));
        blue = Mat("RW_Blue", new Color(0.18f, 0.38f, 0.85f));
    }

    static Material Mat(string name, Color color)
    {
        string path = Folder + "/" + name + ".mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null)
        {
            m = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            m.SetFloat("_Smoothness", 0.1f);
            m.color = color;
            AssetDatabase.CreateAsset(m, path);
        }

        return m;
    }
}
