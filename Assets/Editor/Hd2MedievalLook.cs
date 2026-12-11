using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.ProBuilder;

/// <summary>
/// Tools > HD2 > Apply Storybook Medieval Look (open scene).
/// Skins the Payload Race map face by face, for what each face is and where it sits:
///   floor      - painted meadow grass, tiled every 8 m
///   track      - cobbled roads and ramps, stone edging on the sides
///   castle     - coursed stone walls, flagstone tops and walkways, stone merlons, and a
///                team-coloured heraldic band on each tower ring
///   ramparts   - the tall map, tunnel and base walls: plinth, courses, arrow slits,
///                corbels and battlements, with a team banner every 12 m
///   houses     - timber framing on cream plaster (one storey every 3.4 m), plank floors,
///                beams on the slab edges, team-coloured shingle roofs
///   shack      - upright boards with a team roof
///   platforms  - plank decks and ramps, beam edges, board or stone sides (and the base roof ledges)
///   supports   - neutral stone pillars (centre and track supports)
/// Tools > HD2 > Add Storybook Medieval Decor adds the FINISH banner over the track ends, team flags on the keeps and pennants on
/// the tower merlons (no colliders).
/// Team colour comes from the Blue Side / Red Side parent, so run it after mirroring; each
/// side is laid out in world space, so nothing reads backwards on the mirrored side.
/// Rails, carts, shields, signs, pickups, water and lava keep their look. Undo works.
/// Textures and materials: Assets/Materials/MedievalLook (Tools/medieval_look/gen.py).
/// </summary>
static class Hd2MedievalLook
{
    const string Folder = "Assets/Materials/MedievalLook/";

    enum Map
    {
        Keep,
        Fit,    // the whole (coplanar) face shows the whole texture
        Bands,  // u repeats in whole tiles along the face, v spans it bottom to top
        Bays,   // u repeats in whole tiles along the face (so a banner never straddles a
                // corner), v is world height above the ground as in World
        Gap,    // as Bays, but the face is centred on the plain stretch between two banners
                // (bays meet there, clear of the arrow slits), for walls too narrow for one
        World   // world-anchored tiles: walls use height above the ground for v, so
                // courses, storeys and battlements line up across separate objects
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
    }

    static readonly Pick KeepFace = new Pick(null, Map.Keep);

    // World tiles are counted from the mirror plane, so the two sides match and a 12 m
    // rampart bay (one banner each) ends exactly where Blue Side's walls meet Red Side's.
    static Vector3 origin;

    const float RampartMinWidth = 8f;

    // Width of the plain wall where two rampart bays meet, between their arrow slits (metres).
    const float RampartGap = 5.4f;

    static Pick Stone => new Pick("CastleStone", Map.World, 3f, 3f);
    static Pick Flags => new Pick("Flagstone", Map.World, 3f, 3f);
    static Pick Planks => new Pick("Planks", Map.World, 2f, 2f);
    static Pick Boards => new Pick("Boards", Map.World, 2f, 2f);
    static Pick Beam => new Pick("Beam", Map.Bands, 2f);
    static Pick Meadow => new Pick("Grass", Map.World, 8f, 8f);
    static Pick CliffFace => new Pick("Cliff", Map.World, 8f, 8f);

    [MenuItem("Tools/HD2/Apply Storybook Medieval Look (open scene)")]
    static void Apply()
    {
        var meshes = Object.FindObjectsByType<ProBuilderMesh>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        float floorY = FloorHeight(meshes);
        int styled = StyleAll(meshes, RoleOf, floorY, out _);
        Debug.Log("Medieval look: styled " + styled + " objects (ground at y=" + floorY.ToString("F2") + "). Save the scene to keep it.");
    }

    static int StyleAll(IEnumerable<ProBuilderMesh> meshes, System.Func<Transform, string> roleOf, float floorY, out List<string> skipped)
    {
        Transform plane = FindMirrorPlane();
        origin = plane != null ? plane.position : Vector3.zero;
        var materials = new Dictionary<string, Material>();
        var missing = new HashSet<string>();
        skipped = new List<string>();
        int styled = 0;
        foreach (var pb in meshes)
        {
            if (EditorUtility.IsPersistent(pb))
                continue;
            string role = roleOf(pb.transform);
            var renderer = pb.GetComponent<MeshRenderer>();
            if (role == null || renderer == null)
            {
                skipped.Add(pb.name);
                continue;
            }

            Undo.RegisterCompleteObjectUndo(new Object[] { pb, renderer }, "Storybook Medieval look");
            Style(pb, renderer, role, TeamOf(pb.transform), floorY, materials, missing);
            EditorUtility.SetDirty(pb);
            EditorUtility.SetDirty(renderer);
            EditorSceneManager.MarkSceneDirty(pb.gameObject.scene);
            styled++;
        }

        if (missing.Count > 0)
            Debug.LogWarning("Medieval look: missing materials in " + Folder + ": " + string.Join(", ", missing));
        return styled;
    }

    // ---------------------------------------------------------------- Fortress
    // The same storybook country for the Fortress CTF map (Hd2FortressMap), face by face:
    //   ground, cliff tops, planters  - meadow grass
    //   boundary cliffs, plateau and village ledge sides - layered cliff rock (strata level everywhere)
    //   village ledge, canyon ramps   - cobbles
    //   keep curtain walls            - coursed stone, a team banner in every 12 m bay
    //   towers, bridge, watchtower, mill ruin, low walls, well, pedestal - castle stone, flagstone tops
    //   merlons stone; roof trims and barracks trim - the team's heraldic band
    //   village houses                - timber framing on plaster, plank roofs, beam lintels
    //   decks, balconies, lofts, crates, carts, fences - planks, boards and beams
    //   boulders and the ridge        - mossy rock
    // Decor (no colliders): flagstone paving over each courtyard and spawn hall floor, a team
    // flag on each corner tower and pennants on its merlons. The sky and ambient light are
    // Payload Race's. Water, rails, flags, shields, signs and pickups keep their look.
    const string FortressRoot = "Fortress";
    const float FortL1 = 3.5f;

    [MenuItem("Tools/HD2/Apply Storybook Medieval Look to Fortress (open scene)")]
    static void ApplyFortressMenu()
    {
        ApplyFortress();
    }

    /// <summary>Batch entry: open Fortress, skin it, save it.</summary>
    public static void ApplyFortressAndSave()
    {
        var scene = EditorSceneManager.OpenScene("Assets/Scenes/Fortress.unity", OpenSceneMode.Single);
        if (ApplyFortress())
            EditorSceneManager.SaveScene(scene);
    }

    static bool ApplyFortress()
    {
        Transform root = null;
        foreach (var t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (t.name == FortressRoot && t.parent == null && !EditorUtility.IsPersistent(t))
                root = t;
        }

        if (root == null)
        {
            Debug.LogWarning("Medieval look: no Fortress in the open scene.");
            return false;
        }

        int decor = FortressDecor(root);
        var meshes = root.GetComponentsInChildren<ProBuilderMesh>(true);
        int styled = StyleAll(meshes, FortressRole, 0f, out List<string> skipped);
        FortressSky();
        var names = new SortedSet<string>(skipped);
        Debug.Log("Medieval look (Fortress): styled " + styled + " objects, " + decor + " decor pieces. Left as they were: " +
            string.Join(", ", names));
        return true;
    }

    static string FortressRole(Transform t)
    {
        string n = t.name;
        string parent = t.parent != null ? t.parent.name : "";
        if (Under(t, "Medieval Decor"))
            return n.EndsWith("Paving") ? "paving" : null;
        if (n == "Water" || n.StartsWith("Water ") && !n.StartsWith("Water Edge") || n.StartsWith("Zipline") || Under(t, "Rails") ||
            Under(t, "King of the Hill") || Under(t, "Game Modes") || Under(t, "Signs") || n.Contains("shield") || n.Contains("Score"))
            return null;
        if (Under(t, "Flag Stand Blue") || Under(t, "Flag Stand Red"))
            return n == "Pedestal" ? "castle" : null;
        if (n == "Ground")
            return "floor";
        if (n.StartsWith("Cliff") && parent == "Boundary")
            return "cliff";
        if (n == "Plateau")
            return "plateau";
        if (n == "Village Ledge")
            return "ledge";
        if (n == "Ridge" || n == "Boulder")
            return "rock";
        if (n == "River Ramp" || n == "Canyon Ramp")
            return "path";
        if (n.Contains("Merlon"))
            return "merlon";
        if (n == "Barracks Trim" || n.EndsWith("Roof Trim"))
            return "band";
        if (n == "Planter")
            return "planter";
        if (n == "Crate" || n == "Barricade" || n == "Cart" || n == "Table")
            return "crate";
        if (n == "Cliff Fence")
            return "fence";
        if (n == "Plank Village" || n == "Plank Tower" || n == "Loft" || n.StartsWith("Balcony") || n.StartsWith("Parapet"))
            return "deck";
        if (n.StartsWith("Upper Floor"))
            return "floorslab";
        if (n == "Hall Roof" || (n.StartsWith("Roof ") && Under(t, "Watchtower")))
            return "roofslab";
        if (parent == "House Hollow")
            return n == "Roof" ? "flatroof" : "cottage";
        if (n == "House Cliff" || n == "House End")
            return "cottage";
        if (n == "Bridge Pillar")
            return "pillar";
        if (Under(t, "Keep") && n != "Corner Tower" && n != "Rampart Ramp" && (n.Contains("Wall") || n.Contains("Lintel") || n == "Barracks"))
            return "keep";
        // everything else of stone: corner towers, rampart ramps, bridge spans, the watchtower,
        // the mill ruin, low walls, the fallen column, millstone, well, water edges
        if (Under(t, FortressRoot))
            return "castle";
        return null;
    }

    static int FortressDecor(Transform root)
    {
        Mesh flag = ClothMesh("MV_FlagMesh", false);
        Mesh pennant = ClothMesh("MV_PennantMesh", true);
        Material pole = AssetDatabase.LoadAssetAtPath<Material>(Folder + "MV_Beam.mat");
        int made = 0;
        foreach (string side in new[] { "Blue", "Red" })
        {
            Transform sideRoot = root.Find(side + " Side");
            if (sideRoot == null)
                continue;
            Transform old = sideRoot.Find("Medieval Decor");
            if (old != null)
                Undo.DestroyObjectImmediate(old.gameObject);
            var decor = new GameObject("Medieval Decor").transform;
            Undo.RegisterCreatedObjectUndo(decor.gameObject, "Medieval decor");
            decor.SetParent(sideRoot, false);
            Material cloth = AssetDatabase.LoadAssetAtPath<Material>(Folder + "MV_Flag" + side + ".mat");

            // Paving over the courtyard and the spawn hall floor (the plateau top is meadow
            // elsewhere): x between the side walls, z from the hall's back wall to the front wall.
            Transform keep = sideRoot.Find("Keep");
            if (keep != null)
            {
                float s = Mathf.Sign(keep.GetComponentInChildren<Renderer>().bounds.center.z);
                float z0 = s * 67f, z1 = s * 46f;
                var paving = ShapeGenerator.GenerateCube(PivotLocation.Center, new Vector3(28f, 0.02f, Mathf.Abs(z1 - z0)));
                paving.name = "Courtyard Paving";
                paving.transform.SetParent(decor, false);
                paving.transform.position = new Vector3(0f, FortL1 + 0.01f, (z0 + z1) * 0.5f);
                paving.ToMesh();
                paving.Refresh();
                paving.GetComponent<MeshRenderer>().sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>(Folder + "MV_Flagstone.mat");
                made++;
            }

            foreach (var r in sideRoot.GetComponentsInChildren<MeshRenderer>(true))
            {
                Transform t = r.transform;
                if (Under(t, "Medieval Decor"))
                    continue;
                Bounds b = r.bounds;
                // cloth flies out toward the middle of the map
                var fly = new Vector3(0f, 0f, -Mathf.Sign(b.center.z));
                if (t.name == "Corner Tower")
                {
                    Place(decor, "Tower Flag", new Vector3(b.center.x, b.max.y, b.center.z), 4.5f, 0.07f, 2.0f, 1f, flag, cloth, pole, fly);
                    made++;
                }
                else if (t.name == "Tower Merlon")
                {
                    Place(decor, "Pennant", new Vector3(b.center.x, b.max.y, b.center.z), 2.0f, 0.04f, 1.0f, 1f, pennant, cloth, pole, fly);
                    made++;
                }
            }
        }

        return made;
    }

    // Payload Race's painted sky and the trilight ambient that goes with it.
    static void FortressSky()
    {
        var sky = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath("c96d6cb0cfd561c3c02395d97f7ce850"));
        if (sky == null)
        {
            Debug.LogWarning("Medieval look: Payload Race's sky material is missing.");
            return;
        }

        RenderSettings.skybox = sky;
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(0.92f, 0.96f, 1.05f);
        RenderSettings.ambientEquatorColor = new Color(0.88f, 0.84f, 0.76f);
        RenderSettings.ambientGroundColor = new Color(0.52f, 0.48f, 0.4f);
        RenderSettings.ambientIntensity = 1.54f;
        DynamicGI.UpdateEnvironment();
    }

    // ---------------------------------------------------------------- decor
    // Flags on each keep and pennants on the tower merlons, under "<side>/Medieval Decor".
    // Decoration only: no colliders, no shadows from the cloth, nothing gameplay sees.
    [MenuItem("Tools/HD2/Add Storybook Medieval Decor (open scene)")]
    static void AddDecor()
    {
        Mesh flag = ClothMesh("MV_FlagMesh", false);
        Mesh pennant = ClothMesh("MV_PennantMesh", true);
        Material pole = AssetDatabase.LoadAssetAtPath<Material>(Folder + "MV_Beam.mat");
        Transform plane = FindMirrorPlane();
        float midX = plane != null ? plane.position.x : 0f;
        int made = 0;
        foreach (string side in new[] { "Blue", "Red" })
        {
            Transform root = null;
            foreach (var t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (t.name == side + " Side" && Under(t, "map") && !EditorUtility.IsPersistent(t))
                    root = t;
            }

            if (root == null)
                continue;
            Transform old = root.Find("Medieval Decor");
            if (old != null)
                Undo.DestroyObjectImmediate(old.gameObject);
            var decor = new GameObject("Medieval Decor").transform;
            Undo.RegisterCreatedObjectUndo(decor.gameObject, "Medieval decor");
            decor.SetParent(root, false);
            Material cloth = AssetDatabase.LoadAssetAtPath<Material>(Folder + "MV_Flag" + side + ".mat");

            foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                Transform t = r.transform;
                Bounds b = r.bounds;
                float toward = Mathf.Sign(midX - b.center.x);
                if (t.name == "keep" && Under(t, "Castle"))
                {
                    Place(decor, "Keep Flag", new Vector3(b.center.x, b.max.y, b.center.z), 6.5f, 0.09f, 2.6f, toward, flag, cloth, pole);
                    made++;
                }
                else if (t.name.StartsWith("Cube") && t.parent != null && t.parent.name.StartsWith("Octo Tower"))
                {
                    Place(decor, "Pennant", new Vector3(b.center.x, b.max.y, b.center.z), 2.2f, 0.04f, 1.1f, toward, pennant, cloth, pole);
                    made++;
                }
            }
        }

        bool banner = FinishBanner(pennant, pole);
        EditorSceneManager.MarkSceneDirty(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
        Debug.Log("Medieval decor: placed " + made + " flags and pennants" + (banner ? " and the finish banner" : "") +
            ". Save the scene to keep them.");
    }

    // ---------------------------------------------------------------- finish banner
    const int FinishPoints = 14;      // hanging points, as POINTS in Tools/medieval_look/finish.py
    const float FinishTeeth = 0.18f;  // share of each texture half taken by the points (TEETH)
    const float FinishWidth = 11.4f, FinishBody = 2.2f, FinishTop = 6.0f, FinishBack = 5.5f, FinishPostGap = 0.9f;

    // A FINISH banner across both payload tracks a few metres before they end, hung from a
    // crossbar on two posts, each topped with its team's pennant. Lives under map/Finish Banner.
    static bool FinishBanner(Mesh pennant, Material poleMat)
    {
        Transform map = null;
        var ends = new List<Vector3>();
        var dirs = new List<Vector3>();
        foreach (var rail in Object.FindObjectsByType<Hd2GrindRail>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (rail.name != "Spline Payload" || !Under(rail.transform, "map") || rail.length < 2f)
                continue;
            for (map = rail.transform; map.name != "map"; map = map.parent) { }
            Vector3 end = rail.PointAlong(rail.length);
            ends.Add(end);
            dirs.Add(end - rail.PointAlong(rail.length - 1f));
        }

        if (ends.Count != 2 || map == null)
        {
            Debug.LogWarning("Medieval decor: expected two 'Spline Payload' rails under map, found " + ends.Count + "; no finish banner.");
            return false;
        }

        Transform old = map.Find("Finish Banner");
        if (old != null)
            Undo.DestroyObjectImmediate(old.gameObject);

        Vector3 dir = dirs[0] + dirs[1];
        dir.y = 0f;
        dir.Normalize();
        Vector3 mid = (ends[0] + ends[1]) * 0.5f - dir * FinishBack;
        float ground = mid.y;
        if (Physics.Raycast(mid + Vector3.up * 20f, Vector3.down, out RaycastHit hit, 40f))
            ground = hit.point.y;
        mid.y = ground;

        var root = new GameObject("Finish Banner").transform;
        Undo.RegisterCreatedObjectUndo(root.gameObject, "Finish banner");
        root.SetParent(map, false);
        root.SetPositionAndRotation(mid, Quaternion.LookRotation(-dir, Vector3.up));
        Vector3 s = root.lossyScale;
        root.localScale = new Vector3(1f / s.x, 1f / s.y, 1f / s.z);

        float half = FinishWidth * 0.5f + FinishPostGap;
        foreach (float sx in new[] { -1f, 1f })
        {
            Vector3 foot = root.TransformPoint(new Vector3(sx * half, 0f, 0f));
            // which team's track is on this side
            int nearest = Vector3.Distance(foot, ends[0]) < Vector3.Distance(foot, ends[1]) ? 0 : 1;
            string team = null;
            foreach (var rail in Object.FindObjectsByType<Hd2GrindRail>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (rail.name == "Spline Payload" && rail.length >= 2f && (rail.PointAlong(rail.length) - ends[nearest]).sqrMagnitude < 0.01f)
                    team = TeamOf(rail.transform);
            }

            var cloth = AssetDatabase.LoadAssetAtPath<Material>(Folder + "MV_Flag" + (team ?? "Blue") + ".mat");
            Place(root, team + " Post", foot, FinishTop + 1.6f, 0.16f, 1.3f, sx, pennant, cloth, poleMat);
            // Place points the pennant along world x; turn the post so it flies outward from the banner
            Transform post = root.GetChild(root.childCount - 1);
            post.rotation = Quaternion.LookRotation(Vector3.Cross(sx * root.right, Vector3.up), Vector3.up);
            // the cloth's printed face is its local -z; mirror it through its depth where that
            // would face the wall, so both pennants show their print up the tracks
            if (Vector3.Dot(-post.forward, root.forward) < 0f)
            {
                Transform flagCloth = post.Find("Cloth");
                Vector3 ls = flagCloth.localScale;
                flagCloth.localScale = new Vector3(ls.x, ls.y, -Mathf.Abs(ls.z));
                // and turn the finial (cloth-textured) so its gold band faces the same way
                post.Find("Finial").localRotation = Quaternion.Euler(0f, 180f, 0f);
            }
        }

        var bar = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        bar.name = "Crossbar";
        Object.DestroyImmediate(bar.GetComponent<Collider>());
        bar.transform.SetParent(root, false);
        bar.transform.localPosition = new Vector3(0f, FinishTop + 0.1f, 0f);
        bar.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
        bar.transform.localScale = new Vector3(0.2f, half, 0.2f);
        bar.GetComponent<MeshRenderer>().sharedMaterial = poleMat;

        var cloth2 = new GameObject("Banner", typeof(MeshFilter), typeof(MeshRenderer));
        cloth2.transform.SetParent(root, false);
        cloth2.transform.localPosition = new Vector3(0f, FinishTop, 0f);
        cloth2.GetComponent<MeshFilter>().sharedMesh = FinishMesh();
        var mr = cloth2.GetComponent<MeshRenderer>();
        mr.sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>(Folder + "MV_Finish.mat");
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

        // the winning team's confetti falls from the banner (Hd2PayloadRace calls it)
        var confetti = root.gameObject.AddComponent<Hd2FinishConfetti>();
        confetti.width = FinishWidth;
        confetti.height = FinishTop + 0.5f;
        return true;
    }

    // The banner cloth, hung from y = 0 down, centred on x, front facing +z. Front and back are
    // separate faces so the lettering reads the right way round from both sides: the front uses
    // the top half of the texture, the back the bottom half.
    static Mesh FinishMesh()
    {
        string path = Folder + "MV_FinishBannerMesh.asset";
        var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        bool created = mesh == null;
        if (created)
            mesh = new Mesh { name = "MV_FinishBannerMesh" };

        float teeth = FinishBody * FinishTeeth / (1f - FinishTeeth);
        var verts = new List<Vector3>();
        var uvs = new List<Vector2>();
        var tris = new List<int>();
        int nx = FinishPoints * 2, ny = 4;
        foreach (bool front in new[] { true, false })
        {
            float v0 = front ? 0.5f : 0f;
            Vector2 UV(float x, float vh)
            {
                float u = front ? 0.5f - x / FinishWidth : 0.5f + x / FinishWidth;
                return new Vector2(u, v0 + vh * 0.5f);
            }

            Vector3 P(float x, float y)
            {
                float z = Mathf.Sin(x * 1.9f) * 0.05f + Mathf.Sin(x * 0.7f + 1f) * 0.04f;
                return new Vector3(x, y, z * Mathf.Clamp01(-y / 0.6f)); // the hem ripples, the top stays on the bar
            }

            int start = verts.Count;
            for (int j = 0; j <= ny; j++)
            {
                for (int i = 0; i <= nx; i++)
                {
                    float x = (i / (float)nx - 0.5f) * FinishWidth;
                    float y = -FinishBody * j / ny;
                    verts.Add(P(x, y));
                    uvs.Add(UV(x, 1f - (1f - FinishTeeth) * j / ny));
                }
            }

            for (int j = 0; j < ny; j++)
            {
                for (int i = 0; i < nx; i++)
                {
                    int a = start + j * (nx + 1) + i, b = a + 1, c = a + nx + 1, d = c + 1;
                    // a top-left, c below it; facing +z for the front, -z for the back
                    if (front)
                        tris.AddRange(new[] { a, c, b, b, c, d });
                    else
                        tris.AddRange(new[] { a, b, c, b, d, c });
                }
            }

            for (int k = 0; k < FinishPoints; k++)
            {
                float xl = (k / (float)FinishPoints - 0.5f) * FinishWidth;
                float xr = ((k + 1) / (float)FinishPoints - 0.5f) * FinishWidth;
                float xm = (xl + xr) * 0.5f;
                int t = verts.Count;
                verts.Add(P(xl, -FinishBody));
                uvs.Add(UV(xl, FinishTeeth));
                verts.Add(P(xr, -FinishBody));
                uvs.Add(UV(xr, FinishTeeth));
                verts.Add(P(xm, -FinishBody - teeth));
                uvs.Add(UV(xm, 0f));
                if (front)
                    tris.AddRange(new[] { t, t + 2, t + 1 });
                else
                    tris.AddRange(new[] { t, t + 1, t + 2 });
            }
        }

        mesh.Clear();
        mesh.SetVertices(verts);
        mesh.SetUVs(0, uvs);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();
        mesh.RecalculateBounds();
        if (created)
            AssetDatabase.CreateAsset(mesh, path);
        else
            EditorUtility.SetDirty(mesh);
        AssetDatabase.SaveAssets();
        return mesh;
    }

    static void Place(Transform parent, string name, Vector3 foot, float height, float radius, float clothLength,
        float toward, Mesh clothMesh, Material cloth, Material poleMat, Vector3 fly = default)
    {
        var holder = new GameObject(name).transform;
        holder.SetParent(parent, false);
        holder.position = foot;
        // The cloth runs along the holder's +x: toward +-x, or along fly when it is given.
        holder.rotation = fly != Vector3.zero
            ? Quaternion.LookRotation(Vector3.Cross(fly.normalized, Vector3.up))
            : Quaternion.LookRotation(new Vector3(0f, 0f, 1f)) * Quaternion.Euler(0f, toward > 0f ? 0f : 180f, 0f);
        Vector3 s = holder.lossyScale;
        holder.localScale = new Vector3(1f / s.x, 1f / s.y, 1f / s.z);

        var pole = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        pole.name = "Pole";
        Object.DestroyImmediate(pole.GetComponent<Collider>());
        pole.transform.SetParent(holder, false);
        pole.transform.localPosition = new Vector3(0f, height * 0.5f, 0f);
        pole.transform.localScale = new Vector3(radius * 2f, height * 0.5f, radius * 2f);
        pole.GetComponent<MeshRenderer>().sharedMaterial = poleMat;

        var knob = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        knob.name = "Finial";
        Object.DestroyImmediate(knob.GetComponent<Collider>());
        knob.transform.SetParent(holder, false);
        knob.transform.localPosition = new Vector3(0f, height + radius * 1.5f, 0f);
        knob.transform.localScale = Vector3.one * radius * 4f;
        knob.GetComponent<MeshRenderer>().sharedMaterial = cloth;

        var flag = new GameObject("Cloth", typeof(MeshFilter), typeof(MeshRenderer));
        flag.transform.SetParent(holder, false);
        flag.transform.localPosition = new Vector3(radius, height - clothLength * 0.5f - radius * 2f, 0f);
        flag.transform.localScale = Vector3.one * clothLength;
        flag.GetComponent<MeshFilter>().sharedMesh = clothMesh;
        var mr = flag.GetComponent<MeshRenderer>();
        mr.sharedMaterial = cloth;
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    // A rippled strip 1 long (+x) by 0.5 high, hoisted at x = 0; the pennant tapers to a point.
    static Mesh ClothMesh(string name, bool taper)
    {
        string path = Folder + name + ".asset";
        var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        bool created = mesh == null;
        if (created)
            mesh = new Mesh { name = name };
        const int nx = 12, ny = 3;
        var verts = new List<Vector3>();
        var uvs = new List<Vector2>();
        var tris = new List<int>();
        for (int j = 0; j <= ny; j++)
        {
            for (int i = 0; i <= nx; i++)
            {
                float u = i / (float)nx, v = j / (float)ny;
                float half = taper ? 0.25f * (1f - u) : 0.25f;
                float y = (v - 0.5f) * 2f * half - u * 0.06f;
                float z = Mathf.Sin(u * Mathf.PI * 2.2f) * 0.07f * u;
                verts.Add(new Vector3(u, y, z));
                uvs.Add(new Vector2(u, taper ? 0.5f + (v - 0.5f) * (1f - u) : v));
            }
        }

        for (int j = 0; j < ny; j++)
        {
            for (int i = 0; i < nx; i++)
            {
                int a = j * (nx + 1) + i, b = a + 1, c = a + nx + 1, d = c + 1;
                tris.AddRange(new[] { a, c, b, b, c, d });
            }
        }

        mesh.Clear();
        mesh.SetVertices(verts);
        mesh.SetUVs(0, uvs);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();
        mesh.RecalculateBounds();
        if (created)
            AssetDatabase.CreateAsset(mesh, path);
        else
            EditorUtility.SetDirty(mesh);
        AssetDatabase.SaveAssets();
        return mesh;
    }

    // ---------------------------------------------------------------- roles
    static bool Under(Transform t, string name)
    {
        for (Transform p = t.parent; p != null; p = p.parent)
        {
            if (p.name == name)
                return true;
        }

        return false;
    }

    static string RoleOf(Transform t)
    {
        if (!Under(t, "map") || t.name.Contains("Payload") || Under(t, "Pickups"))
            return null;
        for (Transform p = t.parent; p != null; p = p.parent)
        {
            if (p.name.Contains("Payload"))
                return null;
        }

        string n = t.name;
        string parent = t.parent != null ? t.parent.name : "";
        if (n == "Floor")
            return "floor";
        if (parent == "Track" || n.StartsWith("Track"))
            return "track";
        if (n == "Map wall" || n.StartsWith("Tunnel wall") || n.StartsWith("tunnel wall") || n == "Base")
            return "rampart";
        if (parent == "Half House")
            return "roof";
        if (n == "Half House")
            return "house";
        if (n == "Shack")
            return "shack";
        if (n == "Weapons Platform" || n == "Defense Platform" || (n == "ledge" && parent == "Base"))
            return "deck";
        if (n == "platform")
            return "pier";
        if (n.StartsWith("Support"))
            return "pillar";
        if (n.StartsWith("Pipe") && parent.StartsWith("Octo Tower"))
            return "band";
        if (n.StartsWith("Cube") && parent.StartsWith("Octo Tower"))
            return "merlon";
        if (Under(t, "Castle") || n == "Castle")
        {
            if (n.StartsWith("water") || n.StartsWith("lava") || n.StartsWith("TB Sign"))
                return null;
            return "castle";
        }

        return null;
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

    static Pick Choose(string role, string team, FaceInfo f)
    {
        float ny = f.normal.y;
        bool up = ny > 0.3f;
        bool down = ny < -0.3f;
        bool vertical = !up && !down;
        string side = team ?? "Blue";
        if (f.area < 0.0001f)
            return Stone;

        switch (role)
        {
            // ---- Fortress
            case "cliff":
                return vertical ? CliffFace : up ? Meadow : KeepFace;
            case "plateau":
                return up ? Meadow : vertical ? CliffFace : KeepFace;
            case "ledge":
                return up ? new Pick("Cobble", Map.World, 2.5f, 2.5f) : vertical ? CliffFace : KeepFace;
            case "rock":
                return new Pick("Rock", Map.World, 4f, 4f);
            case "path":
                return up ? new Pick("Cobble", Map.World, 2.5f, 2.5f) : Stone;
            case "keep":
                if (vertical)
                {
                    // 12 m bays with a banner each; a stretch too narrow for one shows the plain wall between
                    if (team == null)
                        return Stone;
                    bool narrow = f.area / Mathf.Max(0.01f, f.height) < RampartMinWidth;
                    return new Pick("Keep" + team, narrow ? Map.Gap : Map.Bays, 12f, 7.5f);
                }
                return up ? Flags : Stone;
            case "planter":
                return up ? Meadow : Stone;
            case "crate":
                return up ? Planks : Boards;
            case "fence":
                return vertical ? Beam : Planks;
            case "floorslab":
            case "flatroof":
                return up ? Planks : down ? Boards : Beam;
            case "roofslab":
                return up ? Flags : down ? Boards : Stone;
            case "cottage":
                // one 4 m storey from the ledge (3.5 m) to the roofs (7.5 m): sill and top plate on those lines
                if (vertical)
                    return f.height <= 1.5f ? Beam : new Pick("TimberPlaster", Map.World, 3f, 3.75f);
                return up ? Planks : Boards;
            case "paving":
                return up ? Flags : KeepFace;

            case "floor":
                return up ? new Pick("Grass", Map.World, 8f, 8f) : KeepFace;

            case "track":
                if (up)
                    return new Pick("Cobble", Map.World, 2.5f, 2.5f);
                return down ? Flags : Stone;

            case "castle":
            case "pillar":
                return up ? Flags : Stone;

            case "merlon":
                return Stone;

            case "band":
                return vertical ? new Pick("Band" + side, Map.Bands, 2f) : Flags;

            case "rampart":
                if (vertical)
                {
                    // whole 12 m bays (one banner each) fitted to the wall, so no banner is cut by
                    // a corner; a stretch too narrow for a banner gets the plain wall between banners
                    if (team == null)
                        return Stone;
                    bool narrow = f.area / Mathf.Max(0.01f, f.height) < RampartMinWidth;
                    return new Pick("Rampart" + team, narrow ? Map.Gap : Map.Bays, 12f, 24.4f);
                }
                return up ? Flags : Stone;

            case "house":
                if (vertical)
                    return f.height <= 0.8f ? Beam : new Pick("TimberPlaster", Map.World, 3f, 3.4f);
                return Planks;

            case "roof":
                if (up)
                    return new Pick("Roof" + side, Map.World, 1.5f, 1.5f);
                return vertical ? Beam : Planks;

            case "shack":
                if (up && f.minY > 1.5f)
                    return new Pick("Roof" + side, Map.World, 1.5f, 1.5f);
                if (vertical)
                    return f.height <= 0.5f ? Beam : Boards;
                return Planks;

            case "deck":
            case "pier":
                if (up)
                    return Planks;
                if (down)
                    return Boards;
                if (f.height <= 0.8f)
                    return Beam;
                return role == "pier" ? Stone : Boards;
        }

        return KeepFace;
    }

    // ---------------------------------------------------------------- styling
    static float FloorHeight(ProBuilderMesh[] meshes)
    {
        foreach (var pb in meshes)
        {
            if (pb.name != "Floor" || !Under(pb.transform, "map"))
                continue;
            Vector3[] world = World(pb);
            float best = 0f, y = 0f;
            foreach (var face in pb.faces)
            {
                FaceInfo f = Measure(face, world, Mirrored(pb.transform));
                if (f.normal.y > 0.9f && f.area > best)
                {
                    best = f.area;
                    y = f.center.y;
                }
            }

            return y;
        }

        return 0f;
    }

    static Transform FindMirrorPlane()
    {
        foreach (var t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (t.name == "MirrorPlane" && !EditorUtility.IsPersistent(t))
                return t;
        }

        return null;
    }

    static bool Mirrored(Transform t)
    {
        return t.localToWorldMatrix.determinant < 0f;
    }

    static Vector3[] World(ProBuilderMesh pb)
    {
        IList<Vector3> local = pb.positions;
        var world = new Vector3[local.Count];
        for (int i = 0; i < local.Count; i++)
            world[i] = pb.transform.TransformPoint(local[i]);
        return world;
    }

    static void Style(ProBuilderMesh pb, MeshRenderer renderer, string role, string team, float floorY,
        Dictionary<string, Material> cache, HashSet<string> missing)
    {
        Vector3[] world = World(pb);
        bool mirrored = Mirrored(pb.transform);
        var uvs = new Vector2[world.Length];
        IList<Vector2> old = pb.textures;
        if (old != null && old.Count == uvs.Length)
            old.CopyTo(uvs, 0);

        Material[] oldMaterials = renderer.sharedMaterials;
        IList<Face> faces = pb.faces;
        var infos = new FaceInfo[faces.Count];
        var picks = new Pick[faces.Count];
        var mats = new Material[faces.Count];
        for (int i = 0; i < faces.Count; i++)
        {
            infos[i] = Measure(faces[i], world, mirrored);
            picks[i] = Choose(role, team, infos[i]);
            if (picks[i].map != Map.Keep)
            {
                mats[i] = Load(picks[i].material, cache, missing);
                if (mats[i] == null)
                    picks[i] = KeepFace;
            }

            if (picks[i].map == Map.Keep && oldMaterials.Length > 0)
                mats[i] = oldMaterials[Mathf.Clamp(faces[i].submeshIndex, 0, oldMaterials.Length - 1)];
        }

        // Fit and Bands faces that share a plane and a material and touch are laid out as one
        // surface, so a run of tiles carries across them. World faces need no grouping.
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
        const float touch = 0.05f;
        for (int i = 0; i < faces.Count; i++)
        {
            if (keys[i] == null || picks[i].map == Map.World)
                continue;
            for (int j = i + 1; j < faces.Count; j++)
            {
                if (keys[j] != keys[i])
                    continue;
                bool overlapA = ext[i].x <= ext[j].y + touch && ext[j].x <= ext[i].y + touch;
                bool overlapB = ext[i].z <= ext[j].w + touch && ext[j].z <= ext[i].w + touch;
                if (overlapA && overlapB)
                    parent[Find(parent, i)] = Find(parent, j);
            }
        }

        var groupExt = new Dictionary<int, Vector4>();
        for (int i = 0; i < faces.Count; i++)
        {
            if (keys[i] == null)
                continue;
            int root = Find(parent, i);
            groupExt[root] = groupExt.TryGetValue(root, out Vector4 g)
                ? new Vector4(Mathf.Min(g.x, ext[i].x), Mathf.Max(g.y, ext[i].y), Mathf.Min(g.z, ext[i].z), Mathf.Max(g.w, ext[i].w))
                : ext[i];
        }

        var used = new List<Material>();
        for (int i = 0; i < faces.Count; i++)
        {
            Face face = faces[i];
            if (picks[i].map != Map.Keep)
            {
                Lay(face, world, uvs, infos[i], picks[i], groupExt[Find(parent, i)], floorY);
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
        m = AssetDatabase.LoadAssetAtPath<Material>(Folder + "MV_" + name + ".mat");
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

        // A mirrored transform flips the winding in world space; the face still faces out.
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

    // Horizontal direction that runs to the right when you look straight at the face.
    static Vector3 Tangent(Vector3 normal)
    {
        Vector3 t = Vector3.Cross(normal, Vector3.up);
        if (t.sqrMagnitude < 1e-6f)
            return Vector3.right;
        return t.normalized;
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
            // Slopes: a runs across, b runs up (or down) the slope.
            Vector3 flat = new Vector3(n.x, 0f, n.z).normalized;
            a = Vector3.Cross(Vector3.up, flat).normalized;
            b = Vector3.Cross(n, a).normalized;
            if (b.y < 0f)
                b = -b;
        }
        else
        {
            // Floors, tops and ceilings: world X right, world Z up (seen from above).
            a = n.y < 0f ? Vector3.left : Vector3.right;
            b = Vector3.forward;
        }
    }

    static void Lay(Face face, Vector3[] world, Vector2[] uvs, FaceInfo info, Pick pick, Vector4 ext, float floorY)
    {
        Axes(info, out Vector3 a, out Vector3 b);
        bool vertical = Mathf.Abs(info.normal.y) <= 0.3f;
        float minA = ext.x, minB = ext.z;
        float spanA = Mathf.Max(1e-4f, ext.y - ext.x);
        float spanB = Mathf.Max(1e-4f, ext.w - ext.z);
        float tilesA = Mathf.Max(1f, Mathf.Round(spanA / pick.tileU));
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
                case Map.Bays:
                    uv = new Vector2((pa - minA) / spanA * tilesA, (p.y - floorY) / pick.tileV);
                    break;
                case Map.Gap:
                {
                    float squeeze = Mathf.Min(1f, RampartGap / spanA);
                    float centre = (ext.x + ext.y) * 0.5f;
                    uv = new Vector2(1f + (pa - centre) * squeeze / pick.tileU, (p.y - floorY) / pick.tileV);
                    break;
                }
                default:
                    pa = Vector3.Dot(p - origin, a);
                    pb = vertical ? p.y - floorY : Vector3.Dot(p - origin, b);
                    uv = new Vector2(pa / pick.tileU, pb / pick.tileV);
                    break;
            }

            uvs[i] = uv;
        }
    }
}
