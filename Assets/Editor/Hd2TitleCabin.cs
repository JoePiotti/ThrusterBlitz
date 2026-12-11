using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Dresses the title cabin (Title.unity, Title/Cabin/ShipRoom) in the Lobby's style: walnut
/// wainscots under gold rails, pearl panels with warm lamps between them, gold corner posts,
/// a warm light in the ceiling and a navy rug. Everything goes under ShipRoom/Dressing, which
/// Hd2Passthrough hides on the headset with the rest of the room. Run it again to rebuild.
/// </summary>
public static class Hd2TitleCabin
{
    const string ScenePath = "Assets/Scenes/Title.unity";
    const float Half = Hd2ShipRoom.HalfWidth;
    const float Back = Hd2ShipRoom.Back;
    const float Front = Hd2ShipRoom.Front;
    const float Height = Hd2ShipRoom.Height;
    const float Sill = 0.85f;
    const float DoorHalf = 0.62f;

    static Material pearl, panel, gold, warm, walnut, navy;
    static Transform root;

    [MenuItem("Tools/HD2/Dress Title Cabin")]
    public static void Build()
    {
        var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        GameObject title = GameObject.Find("Title");
        Transform room = title != null ? title.transform.Find("Cabin/ShipRoom") : null;
        if (room == null)
        {
            Debug.LogError("Hd2 Title/Cabin/ShipRoom not found");
            return;
        }

        pearl = Load("LB_Pearl");
        panel = Load("LB_Panel");
        gold = Load("LB_Gold");
        warm = Load("LB_Warm");
        walnut = Load("LB_Walnut");
        navy = Load("LB_Navy");

        Transform old = room.Find("Dressing");
        if (old != null)
            Object.DestroyImmediate(old.gameObject);
        root = new GameObject("Dressing").transform;
        root.SetParent(room, false);

        // The plain walls behind the panels are the darker grey, as in the Lobby.
        foreach (Transform part in room)
        {
            var renderer = part.GetComponent<MeshRenderer>();
            if (renderer == null)
                continue;
            if (part.name == "BackWall" || part.name == "FrontWall")
                renderer.sharedMaterial = panel;
            else if (part.name == "WallLow")
                renderer.sharedMaterial = walnut;
        }

        EndWall(Back + 0.02f, 1f, true);
        EndWall(Front - 0.02f, -1f, false);

        // Gold posts in the corners.
        for (int sx = -1; sx <= 1; sx += 2)
            for (int sz = 0; sz < 2; sz++)
                Box(new Vector3(sx * (Half - 0.035f), Height * 0.5f, sz == 0 ? Back + 0.035f : Front - 0.035f), new Vector3(0.07f, Height, 0.07f), gold);

        // A warm light set in the ceiling, framed in gold.
        Vector3 lamp = new Vector3(0f, Height - 0.006f, 0.4f);
        Vector2 size = new Vector2(2.2f, 2.8f);
        Box(lamp, new Vector3(size.x, 0.012f, size.y), warm);
        Frame(lamp - Vector3.up * 0.01f, size, 0.07f, 0.03f);

        // A navy rug under the player, edged in gold.
        Vector3 rug = new Vector3(0f, 0.006f, -0.35f);
        Vector2 rugSize = new Vector2(2.6f, 2.3f);
        Box(rug, new Vector3(rugSize.x, 0.012f, rugSize.y), navy);
        Frame(rug + Vector3.up * 0.004f, rugSize, 0.05f, 0.014f);

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Debug.Log("Hd2 title cabin dressed: " + root.childCount + " parts");
    }

    // A wall across the room at z, facing +Z (inward = 1) or -Z: walnut wainscot under a gold
    // rail, then pearl panels with warm lamps in the gaps. The back wall leaves its door clear.
    static void EndWall(float z, float inward, bool door)
    {
        float d = 0.02f * inward;
        float[,] runs = door ? new[,] { { -Half, -DoorHalf }, { DoorHalf, Half } } : new[,] { { -Half, Half } };
        for (int r = 0; r < runs.GetLength(0); r++)
        {
            float a = runs[r, 0], b = runs[r, 1];
            Box(new Vector3((a + b) * 0.5f, Sill * 0.5f, z), new Vector3(b - a, Sill, 0.04f), walnut);
            Box(new Vector3((a + b) * 0.5f, Sill + 0.025f, z + d), new Vector3(b - a, 0.05f, 0.07f), gold);
        }

        // Panels from the rail up to under the ceiling.
        float low = Sill + 0.13f;
        float high = Height - 0.2f;
        float[] edges = door ? new[] { -Half + 0.1f, -1.5f, -DoorHalf - 0.08f } : new[] { -Half + 0.1f, -1.2f, 0f };
        for (int side = -1; side <= 1; side += 2)
        {
            for (int p = 0; p + 1 < edges.Length; p++)
            {
                float a = edges[p] + 0.05f, b = edges[p + 1] - 0.05f;
                Inset(side * (a + b) * 0.5f, b - a, low, high, z, d);
            }
            // A warm lamp in the gap between the two panels.
            float gap = side * edges[1];
            Box(new Vector3(gap, (low + high) * 0.5f, z + d), new Vector3(0.035f, high - low - 0.3f, 0.03f), warm);
        }

        if (door)
            Inset(0f, DoorHalf * 2f - 0.1f, 2.3f, high, z, d);
    }

    static void Inset(float x, float wide, float low, float high, float z, float d)
    {
        Box(new Vector3(x, (low + high) * 0.5f, z + d * 0.5f), new Vector3(wide, high - low, 0.03f), pearl);
    }

    static void Frame(Vector3 center, Vector2 size, float bar, float thick)
    {
        for (int s = -1; s <= 1; s += 2)
        {
            Box(center + new Vector3(s * (size.x + bar) * 0.5f, 0f, 0f), new Vector3(bar, thick, size.y + bar * 2f), gold);
            Box(center + new Vector3(0f, 0f, s * (size.y + bar) * 0.5f), new Vector3(size.x, thick, bar), gold);
        }
    }

    static void Box(Vector3 center, Vector3 size, Material material)
    {
        GameObject box = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Object.DestroyImmediate(box.GetComponent<Collider>());
        box.name = material.name.Replace("LB_", "");
        box.transform.SetParent(root, false);
        box.transform.localPosition = center;
        box.transform.localScale = size;
        var renderer = box.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
    }

    static Material Load(string name)
    {
        return AssetDatabase.LoadAssetAtPath<Material>("Assets/Art/Lobby/" + name + ".mat");
    }
}
