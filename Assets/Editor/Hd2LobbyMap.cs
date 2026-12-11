using System.Collections.Generic;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

/// <summary>
/// Builds the Lobby scene (HD2 > Build Lobby): the hall of a large, elegant spaceship.
/// Space shows only through the ceiling and beside the screen; every other wall is closed, as if
/// the rest of the ship lies behind it. The voting screen is on the front wall (+Z), the ten starting places
/// circle the start button in the middle, and a shielded target practice base opens off each
/// side, blue on the left and red on the right.
///
/// Rebuilding replaces everything under "Lobby Hall"; the player, the lights and anything
/// added elsewhere in the scene stay. Meshes, materials and the screen's pictures are in
/// Assets/Art/Lobby. Walls are single faces turned into the room, one mesh per material and
/// area (Hd2LobbyShell), to stay cheap on the headset.
/// </summary>
public static class Hd2LobbyMap
{
    public const string ScenePath = "Assets/Scenes/Lobby.unity";
    public const string Folder = "Assets/Art/Lobby";
    const string RootName = "Lobby Hall";

    // The hall, in meters.
    const float HalfX = 17f;
    const float BackZ = -16f;
    const float FrontZ = 20f;
    const float WallTop = 6.5f;
    const float VaultRise = 5.5f;
    const int VaultSteps = 16;
    static readonly float[] RibsZ = { -16f, -10f, -4f, 2f, 8f, 14f, 20f };
    // The doorways into the practice bases.
    const float DoorZ0 = 3.5f;
    const float DoorZ1 = 12.5f;
    const float DoorTop = 4.4f;
    // A practice base: how far it reaches out, its width and height.
    const float BaseNear = 17.3f;
    const float BaseFar = 45f;
    const float BaseZ0 = 2.5f;
    const float BaseZ1 = 13.5f;
    const float BaseTop = 4.9f;

    const float HoleRadius = 0.72f;
    const float SpawnRadius = 4.05f;

    static Material pearl, panel, slate, marble, navy, gold, warm, glass, dark, blueGlow, redGlow, cushion, walnut, tile, red, white;

    static Vector3 Direction(float degrees) => Hd2LobbyShell.Direction(degrees);

    // ---------------------------------------------------------------- the scene

    [MenuItem("HD2/Build Lobby")]
    public static void Build()
    {
        Scene scene = SceneManager.GetActiveScene();
        if (scene.path != ScenePath)
        {
            if (scene.isDirty)
            {
                Debug.LogError("Hd2 lobby: save or discard the open scene first.");
                return;
            }

            scene = System.IO.File.Exists(ScenePath)
                ? EditorSceneManager.OpenScene(ScenePath)
                : EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        }

        EnsureFolder("Assets/Art", "Lobby");
        EnsureFolder(Folder, "Meshes");
        LoadMaterials();

        GameObject old = GameObject.Find(RootName);
        if (old != null)
            Object.DestroyImmediate(old);
        Transform root = new GameObject(RootName).transform;

        BuildHall(root);
        BuildMiddle(root);
        BuildBase(root, Hd2Team.Blue);
        BuildBase(root, Hd2Team.Red);
        BuildScreen(root);
        PlacePlayer();
        LightScene();

        if (string.IsNullOrEmpty(scene.path))
            EditorSceneManager.SaveScene(scene, ScenePath);
        else
        {
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
        }

        var scenes = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
        if (!scenes.Exists(s => s.path == ScenePath))
        {
            scenes.Add(new EditorBuildSettingsScene(ScenePath, true));
            EditorBuildSettings.scenes = scenes.ToArray();
        }

        AssetDatabase.SaveAssets();
        Debug.Log("Hd2 lobby built.");
    }

    // The vault: an arch from wall top to wall top. Step 0 is at +X.
    static Vector2 Vault(int step)
    {
        float angle = Mathf.PI * step / VaultSteps;
        return new Vector2(HalfX * Mathf.Cos(angle), WallTop + VaultRise * Mathf.Sin(angle));
    }

    static float VaultHeight(float x)
    {
        for (int i = 0; i < VaultSteps; i++)
        {
            Vector2 a = Vault(i);
            Vector2 b = Vault(i + 1);
            if (x <= a.x + 0.001f && x >= b.x - 0.001f)
                return Mathf.Lerp(a.y, b.y, Mathf.InverseLerp(a.x, b.x, x));
        }

        return WallTop;
    }

    static void BuildHall(Transform root)
    {
        var hall = new Hd2LobbyShell();
        var middle = new Vector3(0f, 4f, 2f);

        // Floor: from the round inlay out to the walls.
        const float round = 6.4f;
        var angles = new List<float>();
        for (int i = 0; i < 72; i++)
            angles.Add(i * 5f);
        foreach (Vector3 corner in new[] { new Vector3(HalfX, 0, FrontZ), new Vector3(HalfX, 0, BackZ), new Vector3(-HalfX, 0, BackZ), new Vector3(-HalfX, 0, FrontZ) })
            angles.Add(Mathf.Repeat(Mathf.Atan2(corner.x, corner.z) * Mathf.Rad2Deg, 360f));
        angles.Sort();
        for (int i = 0; i < angles.Count; i++)
        {
            Vector3 a = Direction(angles[i]);
            Vector3 b = Direction(angles[(i + 1) % angles.Count]);
            hall.Facing(navy, Vector3.up * 50f, a * round, ToWall(a), ToWall(b), b * round);
        }

        // Vault: pearl panels between the ribs, with a long skylight along the top.
        const int skyEdge = 5;
        for (int z = 0; z < RibsZ.Length - 1; z++)
        {
            for (int i = 0; i < VaultSteps; i++)
            {
                Vector2 a = Vault(i);
                Vector2 b = Vault(i + 1);
                bool sky = i >= skyEdge && i < VaultSteps - skyEdge;
                hall.Facing(sky ? glass : pearl, middle, new Vector3(a.x, a.y, RibsZ[z]), new Vector3(a.x, a.y, RibsZ[z + 1]),
                    new Vector3(b.x, b.y, RibsZ[z + 1]), new Vector3(b.x, b.y, RibsZ[z]));
            }
        }

        foreach (int edge in new[] { skyEdge, VaultSteps - skyEdge })
        {
            Vector2 p = Vault(edge);
            hall.Box(gold, p.x - 0.09f, p.y - 0.14f, BackZ, p.x + 0.09f, p.y + 0.04f, FrontZ);
        }

        foreach (float side in new[] { -1f, 1f })
        {
            Material team = side < 0f ? blueGlow : redGlow;
            float x = side * HalfX;
            // Between the ribs: wood slats and lamp panels in turn, and a plain wall around the doorway.
            SlatBay(hall, x, BackZ, -10f);
            LampBay(hall, x, -10f, -4f);
            SlatBay(hall, x, -4f, 2f);
            SlatBay(hall, x, 14f, FrontZ);
            Wainscot(hall, x, 2f, DoorZ0 - 0.22f);
            Wainscot(hall, x, DoorZ1 + 0.22f, 14f);
            SideWall(hall, panel, x, 2f, DoorZ0, 0f, WallTop);
            SideWall(hall, panel, x, DoorZ1, 14f, 0f, WallTop);
            SideWall(hall, panel, x, DoorZ0, DoorZ1, DoorTop, WallTop);
            // Door frame, lit in the team's color, and the jambs through the wall.
            float into = x - side * 0.12f;
            float back = side * BaseNear;
            hall.Box(gold, into, 0f, DoorZ0 - 0.22f, back, DoorTop + 0.22f, DoorZ0);
            hall.Box(gold, into, 0f, DoorZ1, back, DoorTop + 0.22f, DoorZ1 + 0.22f);
            hall.Box(gold, into, DoorTop, DoorZ0, back, DoorTop + 0.22f, DoorZ1);
            float lamp = x - side * 0.15f;
            hall.Box(team, lamp, 0f, DoorZ0 - 0.14f, into, DoorTop + 0.14f, DoorZ0 - 0.08f);
            hall.Box(team, lamp, 0f, DoorZ1 + 0.08f, into, DoorTop + 0.14f, DoorZ1 + 0.14f);
            hall.Box(team, lamp, DoorTop + 0.08f, DoorZ0 - 0.14f, into, DoorTop + 0.14f, DoorZ1 + 0.14f);
            hall.Facing(navy, new Vector3(x, 50f, 8f), new Vector3(x, 0f, DoorZ0), new Vector3(x, 0f, DoorZ1), new Vector3(back, 0f, DoorZ1), new Vector3(back, 0f, DoorZ0));
            // A warm line of light along the foot of the walls.
            hall.Box(warm, x, 0.05f, BackZ, x - side * 0.05f, 0.11f, DoorZ0 - 0.3f);
            hall.Box(warm, x, 0.05f, DoorZ1 + 0.3f, x - side * 0.05f, 0.11f, FrontZ);
        }

        foreach (float z in RibsZ)
            Rib(hall, z);

        EndWall(hall, FrontZ, BackZ, new[] { -14.4f, -8.4f, 8.4f, 14.4f }, 0.9f, 7.2f, new[] { true, false, true });

        // Curved benches facing the middle, with the way in from every side left open.
        for (int i = 0; i < 4; i++)
        {
            float at = 45f + 90f * i;
            hall.Arc(gold, 8.5f, 9.2f, 0f, 0.1f, at - 17f, at + 17f, 10);
            hall.Arc(cushion, 8.4f, 9.3f, 0.1f, 0.44f, at - 17.4f, at + 17.4f, 10);
            hall.Arc(cushion, 9.1f, 9.3f, 0.44f, 0.85f, at - 17.4f, at + 17.4f, 10);
            hall.Arc(gold, 9.08f, 9.32f, 0.85f, 0.89f, at - 17.5f, at + 17.5f, 10);
        }

        // Two rings of light hanging over the middle.
        for (int i = 0; i < 2; i++)
        {
            float r = i == 0 ? 4.4f : 2.7f;
            float y = i == 0 ? 8.3f : 9.1f;
            hall.Arc(gold, r - 0.11f, r + 0.11f, y, y + 0.14f, 0f, 360f, 48);
            hall.Arc(warm, r - 0.07f, r + 0.07f, y - 0.05f, y, 0f, 360f, 48);
            for (int k = 0; k < 4; k++)
            {
                Vector3 p = Direction(45f + 90f * k) * r;
                hall.Box(gold, p.x - 0.015f, y + 0.1f, p.z - 0.015f, p.x + 0.015f, VaultHeight(p.x), p.z + 0.015f);
            }
        }

        hall.Finish("Hall", root);
        BackWall(root);
    }

    // Where a direction from the middle meets the hall's walls.
    static Vector3 ToWall(Vector3 direction)
    {
        float far = float.MaxValue;
        if (Mathf.Abs(direction.x) > 1e-5f)
            far = Mathf.Min(far, HalfX / Mathf.Abs(direction.x));
        if (direction.z > 1e-5f)
            far = Mathf.Min(far, FrontZ / direction.z);
        else if (direction.z < -1e-5f)
            far = Mathf.Min(far, BackZ / direction.z);
        return direction * far;
    }

    static void SideWall(Hd2LobbyShell shell, Material m, float x, float z0, float z1, float y0, float y1)
    {
        shell.Facing(m, new Vector3(0f, (y0 + y1) * 0.5f, (z0 + z1) * 0.5f),
            new Vector3(x, y0, z0), new Vector3(x, y1, z0), new Vector3(x, y1, z1), new Vector3(x, y0, z1));
    }

    // A raised piece of a wall: turned from "along the wall, up, off the wall" into the hall.
    delegate void Piece(Material m, float a0, float y0, float a1, float y1, float from, float to);

    static Piece OnSide(Hd2LobbyShell shell, float x)
    {
        float s = Mathf.Sign(x);
        return (m, a0, y0, a1, y1, from, to) => shell.Box(m, x - s * from, y0, a0, x - s * to, y1, a1);
    }

    // The lower part of the walls: dark, with a gold rail.
    static void Wainscot(Hd2LobbyShell shell, float x, float z0, float z1) => Wainscot(OnSide(shell, x), z0, z1);

    static void Wainscot(Piece wall, float a0, float a1)
    {
        wall(slate, a0, 0.12f, a1, 1.05f, 0f, 0.05f);
        wall(gold, a0, 1.05f, a1, 1.11f, 0f, 0.09f);
    }

    // Upright wood slats in a gold frame, with light coming from behind at the top and bottom.
    static void Slats(Piece wall, float a0, float a1, float y0, float y1)
    {
        const float pitch = 0.32f, wide = 0.2f, gap = 0.16f;
        wall(dark, a0, y0, a1, y1, 0f, 0.02f);
        Frame(wall, a0, a1, y0, y1);
        wall(warm, a0, y0, a1, y0 + 0.06f, 0.02f, 0.05f);
        wall(warm, a0, y1 - 0.06f, a1, y1, 0.02f, 0.05f);
        int count = Mathf.FloorToInt((a1 - a0 - 0.1f) / pitch);
        float first = (a0 + a1) * 0.5f - (count - 1) * pitch * 0.5f;
        for (int i = 0; i < count; i++)
        {
            float a = first + i * pitch;
            wall(walnut, a - wide * 0.5f, y0 + gap, a + wide * 0.5f, y1 - gap, 0.02f, 0.1f);
        }
    }

    static void Frame(Piece wall, float a0, float a1, float y0, float y1)
    {
        const float w = 0.06f, deep = 0.13f;
        wall(gold, a0 - w, y0 - w, a1 + w, y0, 0f, deep);
        wall(gold, a0 - w, y1, a1 + w, y1 + w, 0f, deep);
        wall(gold, a0 - w, y0, a0, y1, 0f, deep);
        wall(gold, a1, y0, a1 + w, y1, 0f, deep);
    }

    static void SlatBay(Hd2LobbyShell shell, float x, float z0, float z1)
    {
        SideWall(shell, panel, x, z0, z1, 0f, WallTop);
        Wainscot(shell, x, z0, z1);
        Slats(OnSide(shell, x), z0 + 0.65f, z1 - 0.65f, 1.45f, 5.95f);
    }

    // Three tall light panels with a lamp in each gap.
    static void LampBay(Hd2LobbyShell shell, float x, float z0, float z1)
    {
        SideWall(shell, panel, x, z0, z1, 0f, WallTop);
        Wainscot(shell, x, z0, z1);
        Piece wall = OnSide(shell, x);
        float a0 = z0 + 0.65f, third = (z1 - z0 - 1.3f) / 3f;
        for (int i = 0; i < 3; i++)
        {
            float a = a0 + third * i;
            wall(pearl, a + 0.11f, 1.45f, a + third - 0.11f, 5.95f, 0f, 0.07f);
            if (i == 0)
                continue;
            wall(gold, a - 0.07f, 2.5f, a + 0.07f, 4.7f, 0f, 0.1f);
            wall(warm, a - 0.035f, 2.6f, a + 0.035f, 4.6f, 0.1f, 0.15f);
        }
    }

    // The wall behind the players, plain and an object of its own: a merch store is planned here.
    static void BackWall(Transform root)
    {
        Transform area = new GameObject("Back Wall").transform;
        area.SetParent(root, false);
        var shell = new Hd2LobbyShell();
        EndWall(shell, BackZ, FrontZ, new[] { -HalfX, HalfX }, 0f, 0f, new[] { false });
        Piece wall = (m, a0, y0, a1, y1, from, to) => shell.Box(m, a0, y0, BackZ + from, a1, y1, BackZ + to);
        Wainscot(wall, -HalfX, HalfX);
        wall(warm, -HalfX, 0.05f, HalfX, 0.11f, 0f, 0.05f);
        const int panels = 8;
        const float from0 = -14.8f, wide = 3.7f;
        for (int i = 0; i < panels; i++)
            wall(pearl, from0 + i * wide + 0.1f, 1.45f, from0 + (i + 1) * wide - 0.1f, 6.6f, 0f, 0.07f);
        shell.Finish("Back Wall", area);
    }

    // An arch over the whole hall: pearl, with a gold edge and a line of warm light inside it.
    static void Rib(Hd2LobbyShell shell, float z)
    {
        bool overDoor = z > DoorZ0 && z < DoorZ1;
        float foot = overDoor ? DoorTop + 0.9f : 0f;
        var path = new List<Vector2> { new Vector2(HalfX, foot) };
        for (int i = 0; i <= VaultSteps; i++)
            path.Add(Vault(i));
        path.Add(new Vector2(-HalfX, foot));
        Band(shell, pearl, path, z, 0.34f, 0f, 0.42f);
        Band(shell, gold, path, z, 0.12f, 0.42f, 0.46f);
        Band(shell, warm, path, z, 0.045f, 0.46f, 0.475f);
    }

    // A band along the hall's outline, from depth d0 to d1 into the room.
    static void Band(Hd2LobbyShell shell, Material m, List<Vector2> path, float z, float half, float d0, float d1)
    {
        for (int i = 0; i < path.Count - 1; i++)
        {
            Vector2 a = path[i], b = path[i + 1];
            Vector2 na = Inward(path, i), nb = Inward(path, i + 1);
            Vector3 Pt(Vector2 p, Vector2 n, float d, float dz) => new Vector3(p.x + n.x * d, p.y + n.y * d, z + dz);
            Vector3 heart = (Pt(a, na, (d0 + d1) * 0.5f, 0f) + Pt(b, nb, (d0 + d1) * 0.5f, 0f)) * 0.5f;
            Vector2 inward = (na + nb) * 0.5f;
            shell.Facing(m, heart + new Vector3(inward.x, inward.y, 0f) * 10f, Pt(a, na, d1, -half), Pt(a, na, d1, half), Pt(b, nb, d1, half), Pt(b, nb, d1, -half));
            foreach (float dz in new[] { -half, half })
                shell.Facing(m, heart + Vector3.forward * dz * 100f, Pt(a, na, d0, dz), Pt(a, na, d1, dz), Pt(b, nb, d1, dz), Pt(b, nb, d0, dz));
        }
    }

    static Vector2 Inward(List<Vector2> path, int i)
    {
        Vector2 before = path[Mathf.Max(0, i - 1)], after = path[Mathf.Min(path.Count - 1, i + 1)];
        Vector2 along = (after - before).normalized;
        return new Vector2(-along.y, along.x);
    }

    // A wall across the hall under the vault. Between each pair of edges it is a window or solid.
    static void EndWall(Hd2LobbyShell shell, float z, float facing, float[] edges, float sill, float top, bool[] open)
    {
        var cuts = new List<float>(edges);
        for (int i = 0; i <= VaultSteps; i++)
            cuts.Add(Vault(i).x);
        cuts.Sort();
        float into = z + Mathf.Sign(facing - z) * 0.16f;
        void Strip(Material m, float x0, float x1, float low, float high0, float high1)
        {
            shell.Facing(m, new Vector3((x0 + x1) * 0.5f, 4f, facing), new Vector3(x0, low, z), new Vector3(x0, high0, z), new Vector3(x1, high1, z), new Vector3(x1, low, z));
        }

        for (int i = 0; i < cuts.Count - 1; i++)
        {
            float x0 = cuts[i], x1 = cuts[i + 1];
            if (x1 - x0 < 0.001f)
                continue;
            float mid = (x0 + x1) * 0.5f;
            bool window = false;
            for (int k = 0; k < edges.Length - 1; k++)
                window |= open[k] && mid > edges[k] && mid < edges[k + 1];
            if (window)
            {
                Strip(panel, x0, x1, 0f, sill, sill);
                Strip(glass, x0, x1, sill, top, top);
                Strip(panel, x0, x1, top, VaultHeight(x0), VaultHeight(x1));
            }
            else
                Strip(panel, x0, x1, 0f, VaultHeight(x0), VaultHeight(x1));
        }

        for (int k = 0; k < edges.Length - 1; k++)
        {
            if (!open[k])
                continue;
            shell.Box(gold, edges[k], sill, z, edges[k + 1], sill + 0.07f, into);
            shell.Box(gold, edges[k], top - 0.07f, z, edges[k + 1], top, into);
            shell.Box(gold, edges[k] - 0.07f, sill, z, edges[k], top, into);
            shell.Box(gold, edges[k + 1], sill, z, edges[k + 1] + 0.07f, top, into);
        }
    }

    // ---------------------------------------------------------------- the middle

    static void BuildMiddle(Transform root)
    {
        var ring = new Hd2LobbyShell();
        ring.Ring(gold, Vector3.zero, HoleRadius, 0.9f, 72);
        ring.Ring(marble, Vector3.zero, 0.9f, 3.1f, 72);
        ring.Ring(gold, Vector3.zero, 3.1f, 3.18f, 72);
        ring.Ring(slate, Vector3.zero, 3.18f, 4.95f, 72);
        ring.Ring(gold, Vector3.zero, 4.95f, 5.03f, 72);
        ring.Ring(marble, Vector3.zero, 5.03f, 6.3f, 72);
        ring.Ring(gold, Vector3.zero, 6.3f, 6.4f, 72);

        // The shaft the button waits in.
        const float depth = 2.3f;
        for (int i = 0; i < 36; i++)
        {
            Vector3 a = Direction(i * 10f) * HoleRadius;
            Vector3 b = Direction((i + 1) * 10f) * HoleRadius;
            ring.Facing(dark, Vector3.down, a, b, b + Vector3.down * depth, a + Vector3.down * depth);
        }

        ring.Ring(warm, Vector3.down * depth, 0f, HoleRadius, 36);
        ring.Finish("Middle", root);

        // The hatch: two half discs just under the floor line.
        var hatch = new Transform[2];
        for (int h = 0; h < 2; h++)
        {
            var half = new Hd2LobbyShell();
            half.Arc(marble, 0.002f, HoleRadius - 0.005f, -0.03f, 0f, 0.5f, 179.5f, 18);
            half.Arc(gold, 0.2f, 0.23f, 0f, 0.002f, 0.5f, 179.5f, 18);
            Transform leaf = new GameObject("Hatch " + (h + 1)).transform;
            leaf.SetParent(root, false);
            leaf.localPosition = new Vector3(0f, -0.012f, 0f);
            leaf.localRotation = Quaternion.Euler(0f, 180f * h, 0f);
            half.Finish("Hatch", leaf);
            // These move.
            foreach (MeshRenderer part in leaf.GetComponentsInChildren<MeshRenderer>())
                GameObjectUtility.SetStaticEditorFlags(part.gameObject, 0);
            hatch[h] = leaf;
        }

        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/ButtonBase.prefab");
        var button = (GameObject)PrefabUtility.InstantiatePrefab(prefab, root);
        button.name = "Start Button";
        // As big as the control points on the maps.
        button.transform.localScale = Vector3.one * 1.3f;
        button.transform.localPosition = new Vector3(0f, 0.69f, 0f);

        // Ten places in a circle, one team after the other, all facing the screen.
        Transform spawns = new GameObject("Spawn Points").transform;
        spawns.SetParent(root, false);
        var pads = new Hd2LobbyShell();
        for (int i = 0; i < 10; i++)
        {
            bool blue = i % 2 == 0;
            Vector3 at = Direction(18f + 36f * i) * SpawnRadius;
            pads.Ring(blue ? blueGlow : redGlow, at + Vector3.up * 0.004f, 0.47f, 0.54f, 28);
            var point = new GameObject((blue ? "Blue " : "Red ") + (i / 2 + 1));
            point.transform.SetParent(spawns, false);
            point.transform.localPosition = at;
            var spawn = point.AddComponent<Hd2SpawnPoint>();
            spawn.index = i / 2;
            spawn.team = blue ? Hd2Team.Blue : Hd2Team.Red;
        }

        pads.Finish("Spawn Rings", spawns);

        var lobbyObject = new GameObject("Lobby");
        lobbyObject.transform.SetParent(root, false);
        var lobby = lobbyObject.AddComponent<Hd2Lobby>();
        lobby.startButton = button.GetComponent<Hd2TeamButton>();
        lobby.buttonDepth = 1.75f;
        lobby.hatch = hatch;
        lobby.hatchSlide = HoleRadius + 0.06f;
        lobby.riseSound = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/Resources/Audio/BlitzRestore.mp3");
    }

    // ---------------------------------------------------------------- practice bases

    static void BuildBase(Transform root, Hd2Team side)
    {
        bool blue = side == Hd2Team.Blue;
        string name = blue ? "Blue Base" : "Red Base";
        float s = blue ? -1f : 1f;
        Material team = blue ? blueGlow : redGlow;
        Transform area = new GameObject(name).transform;
        area.SetParent(root, false);
        var shell = new Hd2LobbyShell();
        float near = s * BaseNear, far = s * BaseFar;
        var middle = new Vector3((near + far) * 0.5f, 2.4f, 8f);

        void Face(Material m, Vector3 a, Vector3 b, Vector3 c, Vector3 d) => shell.Facing(m, middle, a, b, c, d);

        Face(navy, new Vector3(near, 0, BaseZ0), new Vector3(near, 0, BaseZ1), new Vector3(far, 0, BaseZ1), new Vector3(far, 0, BaseZ0));
        Face(pearl, new Vector3(near, BaseTop, BaseZ0), new Vector3(near, BaseTop, BaseZ1), new Vector3(far, BaseTop, BaseZ1), new Vector3(far, BaseTop, BaseZ0));
        Face(dark, new Vector3(far, 0, BaseZ0), new Vector3(far, BaseTop, BaseZ0), new Vector3(far, BaseTop, BaseZ1), new Vector3(far, 0, BaseZ1));
        // Around the doorway, on the base's own side.
        Face(panel, new Vector3(near, 0, BaseZ0), new Vector3(near, BaseTop, BaseZ0), new Vector3(near, BaseTop, DoorZ0), new Vector3(near, 0, DoorZ0));
        Face(panel, new Vector3(near, 0, DoorZ1), new Vector3(near, BaseTop, DoorZ1), new Vector3(near, BaseTop, BaseZ1), new Vector3(near, 0, BaseZ1));
        Face(panel, new Vector3(near, DoorTop, DoorZ0), new Vector3(near, BaseTop, DoorZ0), new Vector3(near, BaseTop, DoorZ1), new Vector3(near, DoorTop, DoorZ1));

        const float sill = 1.5f, top = 3.5f;
        foreach (float z in new[] { BaseZ0, BaseZ1 })
        {
            float inward = Mathf.Sign(8f - z);
            Face(panel, new Vector3(near, 0, z), new Vector3(near, BaseTop, z), new Vector3(far, BaseTop, z), new Vector3(far, 0, z));
            shell.Box(gold, near, sill, z, far, sill + 0.06f, z + inward * 0.12f);
            shell.Box(gold, near, top - 0.06f, z, far, top, z + inward * 0.12f);
            // Dark tiles between the two rails.
            const int tiles = 12;
            for (int i = 0; i < tiles; i++)
            {
                float x0 = Mathf.Lerp(near, far, (float)i / tiles), x1 = Mathf.Lerp(near, far, (i + 1f) / tiles);
                shell.Box(tile, x0 + s * 0.06f, sill + 0.14f, z, x1 - s * 0.06f, top - 0.14f, z + inward * 0.06f);
            }

            // None beside the pickups, whose light would wash it out.
            for (int i = 2; i < 6; i++)
            {
                float x = Mathf.Lerp(near, far, (i + 0.5f) / 6f);
                shell.Box(pearl, x - 0.16f, 0f, z, x + 0.16f, BaseTop, z + inward * 0.2f);
            }

            shell.Box(team, near, 0.05f, z, far, 0.1f, z + inward * 0.04f);
            shell.Box(warm, near, BaseTop - 0.08f, z + inward * 2.6f, far, BaseTop, z + inward * 2.75f);
        }

        // The firing line, and three lit stripes on the end wall.
        shell.Box(team, s * 27f, 0f, BaseZ0 + 0.1f, s * 27.08f, 0.006f, BaseZ1 - 0.1f);
        foreach (float z in new[] { 4.6f, 8f, 11.4f })
            shell.Box(team, far, 0.4f, z - 0.03f, far - s * 0.04f, BaseTop - 0.4f, z + 0.03f);
        shell.Finish(name, area);

        var zone = area.gameObject.AddComponent<Hd2LobbyBase>();
        zone.team = side;
        zone.center = new Vector3((near + far) * 0.5f, 2.5f, 8f);
        zone.size = new Vector3(BaseFar - BaseNear + 0.2f, 8f, BaseZ1 - BaseZ0 + 1f);

        // The shield, in the doorway.
        var shield = GameObject.CreatePrimitive(PrimitiveType.Cube);
        shield.name = blue ? "blue shield" : "red shield";
        shield.transform.SetParent(area, false);
        shield.transform.localPosition = new Vector3(s * (HalfX + 0.15f), DoorTop * 0.5f, 8f);
        shield.transform.localRotation = Quaternion.LookRotation(new Vector3(-s, 0f, 0f));
        shield.transform.localScale = new Vector3(DoorZ1 - DoorZ0, DoorTop, 0.06f);
        shield.GetComponent<MeshRenderer>().shadowCastingMode = ShadowCastingMode.Off;
        shield.AddComponent<Hd2ShootoutShield>();

        // One of each weapon, along both walls by the door.
        string[] weapons = { "Smg", "Shotgun", "Laser", "Burst", "Shocks", "Rocket", "DropShield" };
        for (int i = 0; i < weapons.Length; i++)
        {
            bool first = i < 4;
            float x = s * (first ? 19.1f + i * 2f : 20.1f + (i - 4) * 2f);
            float z = first ? BaseZ0 + 1f : BaseZ1 - 1f;
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Pickups/" + weapons[i] + "Pickup.prefab");
            if (prefab == null)
            {
                Debug.LogError("Hd2 lobby: no " + weapons[i] + "Pickup.");
                continue;
            }

            var pickup = (GameObject)PrefabUtility.InstantiatePrefab(prefab, area);
            pickup.name = weapons[i] + "Pickup";
            pickup.transform.localPosition = new Vector3(x, 0f, z);
            bool quick = false;
            foreach (MonoBehaviour script in pickup.GetComponents<MonoBehaviour>())
            {
                var data = new SerializedObject(script);
                SerializedProperty cooldown = data.FindProperty("cooldown");
                if (cooldown == null)
                    continue;
                cooldown.floatValue = 1f;
                data.ApplyModifiedPropertiesWithoutUndo();
                quick = true;
            }

            if (!quick)
                Debug.LogError("Hd2 lobby: " + weapons[i] + "Pickup has no cooldown to set.");
        }

        // Targets 3, 9 and 16 m past the firing line, and a dummy to shoot at.
        Target(area, "Target Near", s, 30f, 4.8f, 0.9f);
        Target(area, "Target Middle", s, 36f, 8f, 1f);
        Target(area, "Target Far", s, 43f, 11f, 1.1f);

        var dummy = new GameObject("Practice Dummy");
        dummy.transform.SetParent(area, false);
        dummy.transform.localPosition = new Vector3(s * 32f, 0f, 11f);
        dummy.transform.localRotation = Quaternion.LookRotation(new Vector3(-s, 0f, 0f));
        var bot = dummy.AddComponent<Hd2PracticeBot>();
        // Placed standing, the way Hd2PracticeBotSetup does it on every map it opens.
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(Hd2PracticeBotSetup.ModelPath);
        bot.robotPrefab = model;
        bot.robotEuler = Vector3.zero;
        PrefabUtility.InstantiatePrefab(model, dummy.transform).name = "PracticeRobot";

        Sign(area, blue ? "Blue target practice" : "Red target practice", new Vector3(s * (HalfX - 0.06f), 4.95f, 8f), new Vector3(s, 0f, 0f), 8f,
            blue ? new Color(0.55f, 0.78f, 1f) : new Color(1f, 0.6f, 0.52f));
    }

    static void Target(Transform area, string name, float s, float x, float z, float size)
    {
        var root = new GameObject(name);
        root.transform.SetParent(area, false);
        root.transform.localPosition = new Vector3(s * x, 0f, z);
        // Its face is toward -forward, so it looks back at the door.
        root.transform.localRotation = Quaternion.LookRotation(new Vector3(s, 0f, 0f));
        var target = root.AddComponent<Hd2ShootTarget>();
        Material[] rings = { white, red, white, red };
        for (int i = 0; i < rings.Length; i++)
        {
            float wide = size * (1f - i * 0.25f);
            var disc = Disc("Ring " + (i + 1), root.transform, new Vector3(0f, 1.5f, -0.012f * i), wide, i == 0 ? 0.05f : 0.03f, rings[i], i == 0);
            if (i == 0)
                target.board = disc.GetComponent<Renderer>();
        }

        var post = GameObject.CreatePrimitive(PrimitiveType.Cube);
        post.name = "Post";
        post.transform.SetParent(root.transform, false);
        post.transform.localPosition = new Vector3(0f, 0.6f, 0.06f);
        post.transform.localScale = new Vector3(0.07f, 1.2f, 0.07f);
        post.GetComponent<Renderer>().sharedMaterial = gold;
        Object.DestroyImmediate(post.GetComponent<Collider>());
    }

    static GameObject Disc(string name, Transform parent, Vector3 at, float wide, float thick, Material m, bool solid)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = at;
        go.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        go.transform.localScale = new Vector3(wide, thick * 0.5f, wide);
        go.GetComponent<Renderer>().sharedMaterial = m;
        Mesh shape = go.GetComponent<MeshFilter>().sharedMesh;
        Object.DestroyImmediate(go.GetComponent<Collider>());
        if (solid)
        {
            // The capsule a cylinder comes with would be far thicker than the board.
            var flat = go.AddComponent<MeshCollider>();
            flat.sharedMesh = shape;
            flat.convex = true;
        }

        return go;
    }

    static void Sign(Transform parent, string words, Vector3 at, Vector3 lookingAt, float wide, Color color)
    {
        var go = new GameObject("Sign");
        go.transform.SetParent(parent, false);
        var text = go.AddComponent<TextMeshPro>();
        text.rectTransform.sizeDelta = new Vector2(wide, 0.7f);
        go.transform.localPosition = at;
        go.transform.localRotation = Quaternion.LookRotation(lookingAt);
        text.text = words;
        text.fontSize = 5f;
        text.fontStyle = FontStyles.Bold;
        text.alignment = TextAlignmentOptions.Center;
        text.color = color;
    }

    // ---------------------------------------------------------------- the screen

    static void BuildScreen(Transform root)
    {
        Transform area = new GameObject("Voting Screen").transform;
        area.SetParent(root, false);
        const float bottom = 1f;
        const float scale = 0.01f;
        float half = Hd2VoteScreen.PixelsWide * scale * 0.5f;
        float top = bottom + Hd2VoteScreen.ScreenHigh * scale;

        var frame = new Hd2LobbyShell();
        frame.Box(dark, -half - 0.1f, bottom - 0.1f, FrontZ - 0.14f, half + 0.1f, top + 0.1f, FrontZ);
        frame.Box(gold, -half - 0.2f, bottom - 0.2f, FrontZ - 0.2f, half + 0.2f, bottom - 0.08f, FrontZ);
        frame.Box(gold, -half - 0.2f, top + 0.08f, FrontZ - 0.2f, half + 0.2f, top + 0.2f, FrontZ);
        frame.Box(gold, -half - 0.2f, bottom - 0.08f, FrontZ - 0.2f, -half - 0.08f, top + 0.08f, FrontZ);
        frame.Box(gold, half + 0.08f, bottom - 0.08f, FrontZ - 0.2f, half + 0.2f, top + 0.08f, FrontZ);
        frame.Box(warm, -half - 0.2f, bottom - 0.3f, FrontZ - 0.06f, half + 0.2f, bottom - 0.24f, FrontZ);
        frame.Finish("Screen Frame", area);

        // A plain object holds the place: a new canvas first fits itself to the game window,
        // which can wipe a position set on the canvas itself before the scene is saved.
        Transform mount = new GameObject("Vote Screen Mount").transform;
        mount.SetParent(area, false);
        float high = (Hd2VoteScreen.ScreenHigh + Hd2VoteScreen.TimerHigh) * scale;
        mount.localPosition = new Vector3(0f, bottom + high * 0.5f, FrontZ - 0.17f);

        var go = new GameObject("Vote Screen");
        go.AddComponent<RectTransform>();
        go.transform.SetParent(mount, false);
        var canvas = go.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        var rect = (RectTransform)go.transform;
        rect.sizeDelta = new Vector2(Hd2VoteScreen.PixelsWide, Hd2VoteScreen.ScreenHigh + Hd2VoteScreen.TimerHigh);
        rect.localScale = Vector3.one * scale;
        rect.anchoredPosition3D = Vector3.zero;
        var screen = go.AddComponent<Hd2VoteScreen>();
        screen.pictures = new[] { Picture("Arena"), Picture("Fortress"), Picture("CrashSite") };
    }

    static Texture2D Picture(string name)
    {
        string path = Folder + "/" + name + ".png";
        var import = AssetImporter.GetAtPath(path) as TextureImporter;
        if (import == null)
        {
            Debug.LogWarning("Hd2 lobby: no picture " + path);
            return null;
        }

        if (!import.mipmapEnabled || import.maxTextureSize != 1024 || import.wrapMode != TextureWrapMode.Clamp)
        {
            import.mipmapEnabled = true;
            import.maxTextureSize = 1024;
            import.wrapMode = TextureWrapMode.Clamp;
            import.anisoLevel = 4;
            import.SaveAndReimport();
        }

        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    // ---------------------------------------------------------------- player and light

    static void PlacePlayer()
    {
        var player = Object.FindFirstObjectByType<Hd2Locomotion>(FindObjectsInactive.Include);
        if (player == null)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/VRPlayer.prefab");
            player = ((GameObject)PrefabUtility.InstantiatePrefab(prefab)).GetComponent<Hd2Locomotion>();
        }

        player.team = Hd2Team.Blue;
        player.transform.SetPositionAndRotation(Direction(18f + 36f * 4f) * SpawnRadius, Quaternion.identity);
        PrefabUtility.RecordPrefabInstancePropertyModifications(player);
        PrefabUtility.RecordPrefabInstancePropertyModifications(player.transform);
    }

    static void LightScene()
    {
        Light key = null;
        foreach (Light light in Object.FindObjectsByType<Light>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (light.type == LightType.Directional)
                key = light;
        }

        if (key == null)
        {
            key = new GameObject("Hall Light").AddComponent<Light>();
            key.type = LightType.Directional;
            key.color = new Color(1f, 0.93f, 0.82f);
            key.intensity = 0.75f;
            key.shadows = LightShadows.Soft;
            key.shadowStrength = 0.6f;
            key.transform.SetPositionAndRotation(new Vector3(0f, 11f, 0f), Quaternion.Euler(62f, 28f, 0f));
        }

        string path = Folder + "/LB_Sky.mat";
        var sky = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (sky == null)
        {
            sky = new Material(AssetDatabase.LoadAssetAtPath<Material>("Assets/Resources/MainMenu/SpaceSky.mat"));
            // Turned so the planet stands in the window to the right of the screen.
            sky.SetFloat("_Rotation", 24f);
            sky.SetFloat("_Exposure", 1.25f);
            AssetDatabase.CreateAsset(sky, path);
        }

        RenderSettings.skybox = sky;
        RenderSettings.ambientMode = AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(0.62f, 0.63f, 0.68f);
        RenderSettings.ambientEquatorColor = new Color(0.66f, 0.63f, 0.6f);
        RenderSettings.ambientGroundColor = new Color(0.56f, 0.52f, 0.48f);
        RenderSettings.reflectionIntensity = 0.6f;
        RenderSettings.fog = false;
    }

    // ---------------------------------------------------------------- materials

    static void EnsureFolder(string parent, string name)
    {
        if (!AssetDatabase.IsValidFolder(parent + "/" + name))
            AssetDatabase.CreateFolder(parent, name);
    }

    static void LoadMaterials()
    {
        pearl = Mat("LB_Pearl", new Color(0.86f, 0.84f, 0.8f), 0.35f, 0f);
        panel = Mat("LB_Panel", new Color(0.62f, 0.61f, 0.6f), 0.4f, 0f);
        marble = Mat("LB_Marble", new Color(0.8f, 0.78f, 0.74f), 0.75f, 0f);
        slate = Mat("LB_Slate", new Color(0.27f, 0.3f, 0.36f), 0.65f, 0f);
        navy = Mat("LB_Navy", new Color(0.12f, 0.15f, 0.22f), 0.75f, 0f);
        dark = Mat("LB_Dark", new Color(0.05f, 0.06f, 0.085f), 0.5f, 0f);
        gold = Mat("LB_Gold", new Color(0.85f, 0.62f, 0.3f), 0.6f, 0.35f);
        cushion = Mat("LB_Cushion", new Color(0.16f, 0.24f, 0.42f), 0.15f, 0f);
        walnut = Mat("LB_Walnut", new Color(0.36f, 0.22f, 0.13f), 0.45f, 0f);
        // Unlit: the pickups' strong lights would glare on it.
        tile = Glow("LB_Tile", new Color(0.115f, 0.125f, 0.15f), 1f);
        white = Mat("LB_TargetWhite", new Color(0.92f, 0.91f, 0.88f), 0.2f, 0f);
        red = Mat("LB_TargetRed", new Color(0.8f, 0.14f, 0.12f), 0.2f, 0f);
        warm = Glow("LB_Warm", new Color(1f, 0.91f, 0.78f), 1f);
        blueGlow = Glow("LB_BlueGlow", new Color(0.12f, 0.4f, 1f), 1f);
        redGlow = Glow("LB_RedGlow", new Color(1f, 0.14f, 0.1f), 1f);
        glass = Glass();
    }

    static Material Mat(string name, Color color, float smooth, float metal)
    {
        string path = Folder + "/" + name + ".mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m != null)
            return m;
        m = new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = color };
        m.SetFloat("_Smoothness", smooth);
        m.SetFloat("_Metallic", metal);
        AssetDatabase.CreateAsset(m, path);
        return m;
    }

    static Material Glow(string name, Color color, float strength)
    {
        string path = Folder + "/" + name + ".mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m != null)
            return m;
        m = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
        m.SetColor("_BaseColor", color * strength);
        AssetDatabase.CreateAsset(m, path);
        return m;
    }

    // A faint blue sheet: space shows through, and you can tell there is glass.
    static Material Glass()
    {
        string path = Folder + "/LB_Glass.mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m != null)
            return m;
        m = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
        m.SetFloat("_Surface", 1f);
        m.SetFloat("_Blend", 0f);
        m.SetOverrideTag("RenderType", "Transparent");
        m.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
        m.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
        m.SetInt("_ZWrite", 0);
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.renderQueue = (int)RenderQueue.Transparent;
        m.SetColor("_BaseColor", new Color(0.45f, 0.65f, 1f, 0.012f));
        AssetDatabase.CreateAsset(m, path);
        return m;
    }
}
