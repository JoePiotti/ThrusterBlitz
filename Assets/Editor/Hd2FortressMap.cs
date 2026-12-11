using System.Collections.Generic;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.ProBuilder;
using UnityEngine.ProBuilder.MeshOperations;
using UnityEngine.Splines;

/// <summary>
/// Tools > HD2 > Build Fortress CTF Map (open scene).
/// Greybox for the "Cliffside Fortress" capture-the-flag map. Running it again deletes the
/// "Fortress" object and rebuilds it, so hand edits belong outside that object (or stop
/// running this once the layout is settled).
/// It builds the greybox only: afterwards run Tools > HD2 > Apply Storybook Medieval Look to Fortress
/// (Hd2MedievalLook) for the textures, decor and sky.
///
/// Mirrored across z = 0: Blue keep at -z, Red keep at +z, flags 106 m apart.
/// Heights: canyon floor 0 (L0), plateaus / village / tower floor 3.5 (L1),
/// ramparts / roofs / bridge 7.5 (L2), keep corner towers 11 (L3).
/// One thrust (13 m, arc tops out about 4.5 m above the feet) climbs one level; the
/// jetpack jump (about 8 m) climbs two.
///
/// Lanes from flag to flag:
///   Left  - river canyon (L0): ramp off the keep's left terrace, the mill ruin (loft at L1),
///           the river rail along the cliff, a rock ridge between it and the middle.
///   Middle- broken bridge (L2): keep front rampart to the watchtower roof, one 9 m gap per side
///           (a thrust). Under it: the canyon floor and the tower's ground room (L0).
///   Right - village ledge (L1): street between houses, one hollow house, flat roofs at L2
///           (3-5 m roof hops; the 18 m roof gap across the middle needs a jump + thrust),
///           a plank over the collapsed middle, planks to the tower's L1 balcony.
/// Each keep: spawn hall behind the courtyard (shield), flag in the courtyard, a front gate,
/// two side gates, ramps up to the rampart, two front corner towers.
/// </summary>
static class Hd2FortressMap
{
    const string RootName = "Fortress";
    const string Folder = "Assets/Art/Fortress";
    const string SignPrefab = "Assets/Prefabs/TB Sign.prefab";

    public const float L1 = 3.5f;
    public const float L2 = 7.5f;

    static bool flip;
    static Material ground, cliff, stone, wood, roof, rock, team, red, blue;

    [MenuItem("Tools/HD2/Build Fortress CTF Map (open scene)")]
    static void Build()
    {
        var old = GameObject.Find(RootName);
        if (old != null)
            Undo.DestroyObjectImmediate(old);

        LoadMaterials();
        var root = new GameObject(RootName);
        Undo.RegisterCreatedObjectUndo(root, "Build Fortress Map");

        flip = false;
        BuildCenter(Group(root.transform, "Center"));

        flip = false;
        team = blue;
        BuildSide(Group(root.transform, "Blue Side"));
        flip = true;
        team = red;
        BuildSide(Group(root.transform, "Red Side"));
        flip = false;

        BuildRails(Group(root.transform, "Rails"));
        BuildSigns(Group(root.transform, "Signs"));

        EditorSceneManager.MarkSceneDirty(root.scene);
        Debug.Log("Fortress map built.");
    }

    // ---------------------------------------------------------------- center (not mirrored)

    static void BuildCenter(Transform parent)
    {
        Box("Ground", parent, -36, -1, -71, 36, 0, 71, ground);

        Transform bounds = Group(parent, "Boundary");
        Box("Cliff West", bounds, -38, 0, -71, -35, 16, 71, cliff, noLanding: true);
        Box("Cliff East", bounds, 35, 0, -71, 38, 16, 71, cliff, noLanding: true);
        Box("Cliff South", bounds, -38, 0, -72, 38, 16, -69, cliff, noLanding: true);
        Box("Cliff North", bounds, -38, 0, 69, 38, 16, 72, cliff, noLanding: true);

        BuildTower(Group(parent, "Watchtower"));

        Box("Plank Village", parent, 29.5f, L1 - 0.3f, -4f, 32f, L1, 4f, wood, platform: true);
        Box("Fallen Column", parent, -24, 0, -0.8f, -16, 1.3f, 0.8f, stone);
        Box("Low Wall Mid", parent, 8, 0, -0.5f, 12, 1.2f, 0.5f, stone);
    }

    static void BuildTower(Transform t)
    {
        // Ground room: doorway in the middle of each wall, 3 m wide and 2.6 m tall.
        for (int s = -1; s <= 1; s += 2)
        {
            float w0 = s * 6f, w1 = s * 5f;
            float a = Mathf.Min(w0, w1), b = Mathf.Max(w0, w1);
            // walls facing +-z
            Box("Wall Z" + s + " Low L", t, -6, 0, a, -1.5f, L1, b, stone);
            Box("Wall Z" + s + " Low R", t, 1.5f, 0, a, 6, L1, b, stone);
            Box("Wall Z" + s + " Low Lintel", t, -1.5f, 2.6f, a, 1.5f, L1, b, stone);
            // walls facing +-x
            Box("Wall X" + s + " Low L", t, a, 0, -5, b, L1, -1.5f, stone);
            Box("Wall X" + s + " Low R", t, a, 0, 1.5f, b, L1, 5, stone);
            Box("Wall X" + s + " Low Lintel", t, a, 2.6f, -1.5f, b, L1, 1.5f, stone);

            // Upper room: windows toward the keeps (z), doorways to the balconies (x).
            Box("Wall Z" + s + " High L", t, -6, L1, a, -1, 7.1f, b, stone);
            Box("Wall Z" + s + " High R", t, 1, L1, a, 6, 7.1f, b, stone);
            Box("Wall Z" + s + " Sill", t, -1, L1, a, 1, 4.6f, b, stone);
            Box("Wall Z" + s + " High Lintel", t, -1, 6.1f, a, 1, 7.1f, b, stone);
            Box("Wall X" + s + " High L", t, a, L1, -5, b, 7.1f, -1.5f, stone);
            Box("Wall X" + s + " High R", t, a, L1, 1.5f, b, 7.1f, 5, stone);
            Box("Wall X" + s + " High Lintel", t, a, 6.1f, -1.5f, b, 7.1f, 1.5f, stone);

            // Balcony on each x side, low parapet for cover.
            float o0 = s * 6f, o1 = s * 7.8f;
            Box("Balcony X" + s, t, Mathf.Min(o0, o1), L1 - 0.4f, -7.8f, Mathf.Max(o0, o1), L1, 7.8f, wood, platform: true);
            float p0 = s * 7.5f, p1 = s * 7.8f;
            if (s > 0)
                Box("Parapet X" + s, t, Mathf.Min(p0, p1), L1, -3, Mathf.Max(p0, p1), L1 + 0.9f, 3, wood);
            else
                Box("Parapet X" + s, t, Mathf.Min(p0, p1), L1, -6.5f, Mathf.Max(p0, p1), L1 + 0.9f, 6.5f, wood);
        }

        // Floors with a 3 m hatch over the middle: jump from the ground room to the roof.
        Hatched("Upper Floor", t, 5f, L1 - 0.4f, L1);
        Hatched("Roof", t, 6f, 7.1f, L2);

        // Roof merlons, leaving the bridge landings (x -2..2 on the z edges) open.
        float[] edge = { -5.5f, -3.5f, 3.5f, 5.5f };
        foreach (float e in edge)
        {
            Merlon(t, e, -5.5f);
            Merlon(t, e, 5.5f);
        }
        foreach (float e in new[] { -2.5f, 2.5f })
        {
            Merlon(t, -5.5f, e);
            Merlon(t, 5.5f, e);
        }
    }

    static void Hatched(string name, Transform t, float half, float y0, float y1)
    {
        Box(name + " S", t, -half, y0, -half, half, y1, -1.5f, stone, platform: true);
        Box(name + " N", t, -half, y0, 1.5f, half, y1, half, stone, platform: true);
        Box(name + " W", t, -half, y0, -1.5f, -1.5f, y1, 1.5f, stone, platform: true);
        Box(name + " E", t, 1.5f, y0, -1.5f, half, y1, 1.5f, stone, platform: true);
    }

    static void Merlon(Transform t, float x, float z)
    {
        Box("Merlon", t, x - 0.5f, L2, z - 0.5f, x + 0.5f, L2 + 1.1f, z + 0.5f, stone);
    }

    // ---------------------------------------------------------------- one team's half (Blue coords, mirrored for Red)

    static void BuildSide(Transform side)
    {
        BuildKeep(Group(side, "Keep"));
        BuildBridge(Group(side, "Bridge"));
        BuildVillage(Group(side, "Village"));
        BuildRiver(Group(side, "River"));
        BuildCanyon(Group(side, "Canyon"));
        BuildFlagStand(side);
    }

    static void BuildKeep(Transform k)
    {
        Box("Plateau", k, -35, 0, -69, 35, L1, -38, cliff, platform: true);

        // Spawn hall: back wall, front wall with three doorways, roof (the back rampart).
        Box("Hall Back Wall", k, -16, L1, -69, 16, L2, -67, stone);
        float[] doors = { -8, 0, 8 };
        float from = -16;
        foreach (float d in doors)
        {
            Box("Hall Front Wall", k, from, L1, -62, d - 1.5f, 7.1f, -60, stone);
            Box("Hall Door Lintel", k, d - 1.5f, 6.5f, -62, d + 1.5f, 7.1f, -60, stone);
            from = d + 1.5f;
        }
        Box("Hall Front Wall", k, from, L1, -62, 16, 7.1f, -60, stone);
        Box("Hall Roof", k, -16, 7.1f, -69, 16, L2, -60, stone, platform: true);

        // Side walls with a gate (z -52..-48), front wall with the main gate (x -3..3).
        for (int s = -1; s <= 1; s += 2)
        {
            float a = Mathf.Min(s * 14f, s * 16f), b = Mathf.Max(s * 14f, s * 16f);
            Box("Side Wall Back", k, a, L1, -67, b, L2, -52, stone, platform: true);
            Box("Side Gate Lintel", k, a, 6.5f, -52, b, L2, -48, stone, platform: true);
            Box("Side Wall Front", k, a, L1, -48, b, L2, -44, stone, platform: true);

            // Front corner tower (L3).
            float t0 = Mathf.Min(s * 13f, s * 17f), t1 = Mathf.Max(s * 13f, s * 17f);
            Box("Corner Tower", k, t0, L1, -47, t1, 11, -43, stone, platform: true);
            Box("Tower Merlon", k, t0, 11, -43.8f, t0 + 0.8f, 11.9f, -43, team);
            Box("Tower Merlon", k, t1 - 0.8f, 11, -43.8f, t1, 11.9f, -43, team);

            // Ramp from the courtyard up to the rampart, along the inside of the front wall.
            Ramp("Rampart Ramp", k, new Vector3(s * 3.5f, L1, -47), new Vector3(s * 13.6f, L2, -47), 2f, stone);

            // Front rampart merlons (team colour), bridge entry left open.
            foreach (float x in new[] { 4.5f, 7.5f, 10.5f })
                Box("Rampart Merlon", k, s * x - 0.6f, L2, -44.6f, s * x + 0.6f, L2 + 1.1f, -44, team);

            // Barracks on each side terrace, roof at L2, 6 m from the side rampart.
            float r0 = Mathf.Min(s * 22f, s * 35f), r1 = Mathf.Max(s * 22f, s * 35f);
            Box("Barracks", k, r0, L1, -69, r1, L2, -58, stone, platform: true);
            Box("Barracks Trim", k, r0, L2, -58.6f, r1, L2 + 0.5f, -58, team);
        }
        Box("Front Wall L", k, -16, L1, -46, -3, L2, -44, stone, platform: true);
        Box("Front Wall R", k, 3, L1, -46, 16, L2, -44, stone, platform: true);
        Box("Front Gate Lintel", k, -3, 6.5f, -46, 3, L2, -44, stone, platform: true);

        // Courtyard cover.
        Box("Planter", k, -10, L1, -55, -6.5f, L1 + 1.2f, -54, stone);
        Box("Planter", k, 6.5f, L1, -55, 10, L1 + 1.2f, -54, stone);

        // Terraces: front barricades, side crates.
        Box("Barricade", k, -12, L1, -40.5f, -7, L1 + 1.2f, -39.7f, wood);
        Box("Barricade", k, 7, L1, -40.5f, 12, L1 + 1.2f, -39.7f, wood);
        Box("Crate", k, -26, L1, -50, -24, L1 + 1.5f, -48, wood);
        Box("Crate", k, -30, L1, -46, -28.5f, L1 + 1.1f, -44.5f, wood);
        Box("Crate", k, 24, L1, -47, 26, L1 + 1.5f, -45, wood);
        Box("Crate", k, 28.5f, L1, -52, 30, L1 + 1.1f, -50.5f, wood);

        // Ramps from the canyon floor up to the plateau.
        Ramp("River Ramp", k, new Vector3(-32, L1, -38), new Vector3(-32, 0, -26), 6f, cliff);
        Ramp("Canyon Ramp", k, new Vector3(11, 0, -26), new Vector3(11, L1, -38), 4f, cliff);
    }

    static void BuildBridge(Transform b)
    {
        Box("Bridge Keep Span", b, -2, 6.9f, -45, 2, L2, -27, stone, platform: true);
        Box("Bridge Tower Span", b, -2, 6.9f, -18, 2, L2, -6, stone, platform: true);
        Box("Bridge Pillar", b, -1.2f, 0, -36, 1.2f, 6.9f, -34, stone);
        Box("Bridge Pillar", b, -1.2f, 0, -29, 1.2f, 6.9f, -27, stone);
        Box("Bridge Pillar", b, -1.2f, 0, -18, 1.2f, 6.9f, -16, stone);

        // Staggered edge blocks: crouch cover while crossing.
        foreach (float z in new[] { -40f, -32f })
            Box("Bridge Merlon", b, -2, L2, z - 0.6f, -1.4f, L2 + 1.1f, z + 0.6f, stone);
        foreach (float z in new[] { -36f, -28.6f })
            Box("Bridge Merlon", b, 1.4f, L2, z - 0.6f, 2, L2 + 1.1f, z + 0.6f, stone);
        Box("Bridge Merlon", b, -2, L2, -16.6f, -1.4f, L2 + 1.1f, -15.4f, stone);
        Box("Bridge Merlon", b, -2, L2, -9.6f, -1.4f, L2 + 1.1f, -8.4f, stone);
        Box("Bridge Merlon", b, 1.4f, L2, -13.1f, 2, L2 + 1.1f, -11.9f, stone);
    }

    static void BuildVillage(Transform v)
    {
        Box("Village Ledge", v, 14, 0, -38, 35, L1, -4, cliff, platform: true);

        // Hollow house: doors on the street side and both ends.
        Transform h = Group(v, "House Hollow");
        const float x0 = 24, x1 = 35, z0 = -34, z1 = -24, top = 7.1f, wt = 0.6f;
        Box("Wall W", h, x0, L1, z0, x0 + wt, top, -30.5f, wood);
        Box("Wall W", h, x0, L1, -27.5f, x0 + wt, top, z1, wood);
        Box("Wall W Lintel", h, x0, 6.1f, -30.5f, x0 + wt, top, -27.5f, wood);
        Box("Wall S", h, x0, L1, z0, 27.5f, top, z0 + wt, wood);
        Box("Wall S", h, 30.5f, L1, z0, x1, top, z0 + wt, wood);
        Box("Wall S Lintel", h, 27.5f, 6.1f, z0, 30.5f, top, z0 + wt, wood);
        Box("Wall N", h, x0, L1, z1 - wt, 27.5f, top, z1, wood);
        Box("Wall N", h, 30.5f, L1, z1 - wt, x1, top, z1, wood);
        Box("Wall N Lintel", h, 27.5f, 6.1f, z1 - wt, 30.5f, top, z1, wood);
        Box("Wall E", h, x1 - wt, L1, z0, x1, top, z1, wood);
        Box("Roof", h, x0, top, z0, x1, L2, z1, roof, platform: true);
        Box("Table", h, 30, L1, -30.5f, 32.5f, L1 + 1f, -28f, wood);

        Box("House Cliff", v, 14, L1, -28, 21, L2, -18, wood, platform: true);
        Box("House Cliff Roof Trim", v, 14, L2, -28, 21, L2 + 0.3f, -27.4f, team);
        Box("House End", v, 26, L1, -16, 35, L2, -9, wood, platform: true);
        Box("House End Roof Trim", v, 26, L2, -9.6f, 35, L2 + 0.3f, -9, team);

        Box("Cart", v, 16, L1, -35, 18.5f, L1 + 1.2f, -33, wood);
        Box("Well", v, 21.5f, L1, -13, 23.5f, L1 + 1.1f, -11, stone);
        Box("Cliff Fence", v, 14, L1, -15, 14.5f, L1 + 0.9f, -6, wood);

        // Plank from the ledge to the tower's east balcony.
        Box("Plank Tower", v, 7.8f, L1 - 0.3f, -5.2f, 14.2f, L1, -3.6f, wood, platform: true);
    }

    static void BuildRiver(Transform r)
    {
        // Mill ruin: broken walls, a loft at L1 on the west half, a back alley behind it.
        Transform m = Group(r, "Mill Ruin");
        Box("Wall S", m, -33, 0, -22, -28, L1, -21, stone);
        Box("Wall S Broken", m, -25, 0, -22, -21, 2.2f, -21, stone);
        Box("Wall N Broken", m, -33, 0, -13, -30, 2.2f, -12, stone);
        Box("Wall N", m, -27, 0, -13, -21, L1, -12, stone);
        Box("Wall E", m, -22, 0, -22, -21, L1, -18.5f, stone);
        Box("Wall E", m, -22, 0, -15.5f, -21, 2.6f, -12, stone);
        Box("Wall W", m, -33, 0, -22, -32, L1, -12, stone);
        Box("Loft", m, -32, L1 - 0.4f, -21, -27, L1, -13, wood, platform: true);
        Box("Millstone", m, -25, 0, -18, -23.5f, 0.9f, -16.5f, stone);

        Rock("Ridge", r, new Vector3(-14, 1.25f, -31), new Vector3(3, 2.5f, 7), 8);
        Rock("Ridge", r, new Vector3(-13, 1.5f, -17), new Vector3(3.5f, 3, 8), -6);
        Rock("Boulder", r, new Vector3(-20, 0.8f, -30), new Vector3(2.2f, 1.6f, 2.2f), 30);
        Rock("Boulder", r, new Vector3(-27, 0.9f, -6), new Vector3(3, 1.8f, 2.5f), 15);
        Rock("Boulder", r, new Vector3(-18, 0.7f, -7), new Vector3(2, 1.4f, 2), 40);
        Rock("Boulder", r, new Vector3(-31, 0.8f, -28), new Vector3(2, 1.6f, 2.4f), 70);
    }

    static void BuildCanyon(Transform c)
    {
        Box("Low Wall", c, -10.5f, 0, -24.4f, -5, 1.2f, -23.6f, stone);
        Box("Low Wall", c, 4, 0, -24.4f, 8.5f, 1.2f, -23.6f, stone);
        Rock("Boulder", c, new Vector3(6, 0.8f, -31), new Vector3(2.5f, 1.6f, 2.5f), 20);
        Rock("Boulder", c, new Vector3(-6.5f, 0.9f, -13), new Vector3(2, 1.8f, 2), 50);
        Rock("Boulder", c, new Vector3(9, 1f, -12), new Vector3(2.4f, 2f, 2.4f), 10);
        Rock("Boulder", c, new Vector3(-8, 0.8f, -33), new Vector3(2.2f, 1.6f, 2f), 65);
    }

    static void BuildFlagStand(Transform side)
    {
        Transform f = Group(side, flip ? "Flag Stand Red" : "Flag Stand Blue");
        Vector3 at = P(new Vector3(0, L1, -53));
        f.position = at;
        Box("Pedestal", f, -0.9f, L1, -53.9f, 0.9f, L1 + 0.3f, -52.1f, stone);

        var flag = new GameObject("Flag").transform;
        flag.SetParent(f, false);
        flag.position = at + Vector3.up * 0.3f;
        var pole = Visual(PrimitiveType.Cylinder, "Pole", flag, new Vector3(0, 1.2f, 0), new Vector3(0.08f, 1.2f, 0.08f), wood);
        var cloth = Visual(PrimitiveType.Cube, "Cloth", flag, new Vector3(0, 2.0f, 0.55f), new Vector3(0.04f, 0.7f, 1.0f), team);
    }

    // ---------------------------------------------------------------- rails and signs

    static void BuildRails(Transform r)
    {
        // River rail: left cliff, keep terrace to keep terrace, over the mill.
        Rail("River Rail", r, new[]
        {
            new Vector3(-31.5f, 4.2f, -42), new Vector3(-33, 3.6f, -32), new Vector3(-33, 4.6f, -17),
            new Vector3(-29, 3.4f, 0),
            new Vector3(-33, 4.6f, 17), new Vector3(-33, 3.6f, 32), new Vector3(-31.5f, 4.2f, 42),
        });
        for (int s = -1; s <= 1; s += 2)
        {
            string n = s < 0 ? " Blue" : " Red";
            // Village roof to tower roof.
            Rail("Roof Rail" + n, r, new[]
            {
                new Vector3(19, 8.2f, s * 20), new Vector3(12, 9.4f, s * 12), new Vector3(4, 8.6f, s * 4),
            });
            // Zipline: keep's front-left tower down to the mill loft.
            Rail("Zipline" + n, r, new[]
            {
                new Vector3(-15, 11.6f, s * 45), new Vector3(-22, 8.4f, s * 30), new Vector3(-29, 4.3f, s * 15.5f),
            });
        }
    }

    [MenuItem("Tools/HD2/Rebuild Fortress Signs (open scene)")]
    static void RebuildSigns()
    {
        var root = GameObject.Find(RootName);
        if (root == null)
            return;
        Transform old = root.transform.Find("Signs");
        if (old != null)
            Undo.DestroyObjectImmediate(old.gameObject);
        Transform signs = Group(root.transform, "Signs");
        Undo.RegisterCreatedObjectUndo(signs.gameObject, "Rebuild Fortress Signs");
        BuildSigns(signs);
        EditorSceneManager.MarkSceneDirty(root.scene);
    }

    // Signs stand on floors at a drop, reading outward. Yaw is the direction of the drop
    // (0 = +z), in Blue coordinates; Red's are mirrored.
    static void BuildSigns(Transform parent)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(SignPrefab);
        if (prefab == null)
            return;
        for (int s = 0; s < 2; s++)
        {
            flip = s == 1;
            Sign(prefab, parent, new Vector3(-4.5f, L1, -38.8f), 0);     // keep terrace, over the canyon
            Sign(prefab, parent, new Vector3(4.5f, L1, -38.8f), 0);
            Sign(prefab, parent, new Vector3(14.8f, L1, -31f), 270);     // village ledge, over the canyon
            Sign(prefab, parent, new Vector3(-27.8f, L1, -17f), 90);     // mill loft edge
            Sign(prefab, parent, new Vector3(0, L2, -27.6f), 0);         // bridge end at the gap
        }
        flip = false;
    }

    static void Sign(GameObject prefab, Transform parent, Vector3 at, float yaw)
    {
        if (flip)
            yaw = 180f - yaw;
        var sign = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
        // The model imports lying down: -90 on x stands it up.
        sign.transform.SetPositionAndRotation(P(at), Quaternion.Euler(-90f, yaw, 0));
        sign.transform.localScale = new Vector3(2.5f, 2f, 2f);
    }

    // ---------------------------------------------------------------- helpers

    static Vector3 P(Vector3 p) => flip ? new Vector3(p.x, p.y, -p.z) : p;

    static Transform Group(Transform parent, string name)
    {
        var g = new GameObject(name).transform;
        g.SetParent(parent, false);
        return g;
    }

    static GameObject Box(string name, Transform parent, float x0, float y0, float z0, float x1, float y1, float z1,
        Material m, bool platform = false, bool noLanding = false)
    {
        if (flip)
        {
            float a = -z1, b = -z0;
            z0 = a;
            z1 = b;
        }
        var size = new Vector3(x1 - x0, y1 - y0, z1 - z0);
        var center = new Vector3((x0 + x1) * 0.5f, (y0 + y1) * 0.5f, (z0 + z1) * 0.5f);
        return Make(name, parent, center, size, Quaternion.identity, m, platform, noLanding);
    }

    static void Ramp(string name, Transform parent, Vector3 a, Vector3 b, float width, Material m)
    {
        a = P(a);
        b = P(b);
        const float thick = 0.5f;
        Vector3 dir = b - a;
        Quaternion rot = Quaternion.LookRotation(dir.normalized, Vector3.up);
        Vector3 center = (a + b) * 0.5f - rot * Vector3.up * (thick * 0.5f);
        Make(name, parent, center, new Vector3(width, thick, dir.magnitude + 0.6f), rot, m, true, false);
    }

    static void Rock(string name, Transform parent, Vector3 center, Vector3 size, float yaw)
    {
        if (flip)
            yaw = 180f - yaw;
        Make(name, parent, P(center), size, Quaternion.Euler(0, yaw, 0), rock, false, false);
    }

    static GameObject Make(string name, Transform parent, Vector3 center, Vector3 size, Quaternion rot, Material m,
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
        var col = go.AddComponent<MeshCollider>();
        col.sharedMesh = go.GetComponent<MeshFilter>().sharedMesh;
        if (platform)
            go.AddComponent<Hd2Platform>();
        if (noLanding)
            go.AddComponent<Hd2NoLanding>();
        GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic);
        return go;
    }

    static GameObject Visual(PrimitiveType type, string name, Transform parent, Vector3 local, Vector3 scale, Material m)
    {
        var go = GameObject.CreatePrimitive(type);
        go.name = name;
        Object.DestroyImmediate(go.GetComponent<Collider>());
        go.transform.SetParent(parent, false);
        go.transform.localPosition = flip ? new Vector3(local.x, local.y, -local.z) : local;
        go.transform.localScale = scale;
        go.GetComponent<MeshRenderer>().sharedMaterial = m;
        return go;
    }

    static void Rail(string name, Transform parent, Vector3[] points)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var container = go.AddComponent<SplineContainer>();
        Spline spline = container.Spline;
        spline.Clear();
        foreach (Vector3 p in points)
            spline.Add(new BezierKnot((float3)p), TangentMode.AutoSmooth);
        var link = go.AddComponent<Hd2SplineRail>();
        link.Sync();
    }

    static void LoadMaterials()
    {
        if (!AssetDatabase.IsValidFolder(Folder))
            AssetDatabase.CreateFolder("Assets/Art", "Fortress");
        ground = Mat("FT_Ground", new Color(0.38f, 0.45f, 0.30f));
        cliff = Mat("FT_Cliff", new Color(0.50f, 0.46f, 0.40f));
        stone = Mat("FT_Stone", new Color(0.66f, 0.64f, 0.60f));
        wood = Mat("FT_Wood", new Color(0.52f, 0.37f, 0.23f));
        roof = Mat("FT_Roof", new Color(0.42f, 0.28f, 0.22f));
        rock = Mat("FT_Rock", new Color(0.44f, 0.42f, 0.40f));
        red = Mat("FT_Red", new Color(0.78f, 0.16f, 0.13f));
        blue = Mat("FT_Blue", new Color(0.18f, 0.38f, 0.85f));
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
