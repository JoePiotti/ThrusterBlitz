using UnityEngine;

/// <summary>
/// One place the hill can be in King of the Hill (Hd2KingOfTheHill). Put these under the map's
/// "Game Modes/King of the Hill" object: they come up in that order, top to bottom. The object
/// sits on the floor at the middle of the hill; size is its width, wall height and depth. Move,
/// turn and resize it in the scene (the yellow box shows it), no code needed.
///
/// A catch-up hill is not in the rotation. It stands in for a hill near the leaders when the
/// team it helps is well behind.
/// </summary>
public class Hd2Hill : MonoBehaviour
{
    [Tooltip("Width, wall height and depth in meters.")]
    public Vector3 size = new Vector3(10f, 3f, 10f);
    [Tooltip("The team whose side of the map this hill is on. None for the middle.")]
    public Hd2Team side = Hd2Team.None;
    [Tooltip("Only used when this hill's side is well behind, in place of a hill on the other team's side.")]
    public bool catchUp;

    // A body counts once it is this far in from the wall, so touching the outside isn't holding.
    const float WallMargin = 0.3f;
    // Feet this far under the floor line still count (ramps, rough ground).
    const float FloorSlack = 0.6f;

    static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
    static readonly int Strength = Shader.PropertyToID("_Strength");
    static readonly int WallHeight = Shader.PropertyToID("_WallHeight");

    MeshRenderer wall;
    Material paint;
    Mesh mesh;

    public Vector3 Center => transform.position;
    public Vector3 Top => transform.position + Vector3.up * size.y;

    /// <summary>True when feet here stand in the hill. Height counts: another storey doesn't.</summary>
    public bool Contains(Vector3 feet, float margin = WallMargin)
    {
        Vector3 local = Quaternion.Inverse(transform.rotation) * (feet - transform.position);
        return Mathf.Abs(local.x) <= size.x * 0.5f - margin
            && Mathf.Abs(local.z) <= size.z * 0.5f - margin
            && local.y >= -FloorSlack && local.y <= size.y;
    }

    /// <summary>A point on the hill's floor plane: x and z from -1 to 1 across it.</summary>
    public Vector3 PointAt(float x, float z)
    {
        return transform.position + transform.rotation * new Vector3(x * size.x * 0.5f, 0f, z * size.z * 0.5f);
    }

    /// <summary>Show the wall in this color. Strength 0 hides it.</summary>
    public void Paint(Color color, float strength)
    {
        if (strength <= 0.001f)
        {
            if (wall != null && wall.enabled)
                wall.enabled = false;
            return;
        }

        if (wall == null)
            Build();
        if (wall == null)
            return;
        wall.enabled = true;
        paint.SetColor(BaseColor, color);
        paint.SetFloat(Strength, strength);
    }

    void Build()
    {
        var source = Resources.Load<Material>("HillWall");
        if (source == null)
            return;

        paint = new Material(source);
        paint.SetFloat(WallHeight, size.y);
        var go = new GameObject("Hill Wall");
        go.transform.SetParent(transform, false);
        // The size is in meters whatever the parents' scale.
        Vector3 scale = transform.lossyScale;
        go.transform.localScale = new Vector3(1f / Safe(scale.x), 1f / Safe(scale.y), 1f / Safe(scale.z));
        mesh = WallMesh(size);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        wall = go.AddComponent<MeshRenderer>();
        wall.sharedMaterial = paint;
        wall.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        wall.receiveShadows = false;
    }

    static float Safe(float value)
    {
        return Mathf.Abs(value) < 0.0001f ? 1f : value;
    }

    // Four upright faces. UV is in meters: along the wall, and up from the floor.
    static Mesh WallMesh(Vector3 size)
    {
        float x = size.x * 0.5f;
        float z = size.z * 0.5f;
        Vector3[] corners = { new Vector3(-x, 0f, -z), new Vector3(x, 0f, -z), new Vector3(x, 0f, z), new Vector3(-x, 0f, z) };
        var verts = new Vector3[16];
        var uvs = new Vector2[16];
        var tris = new int[24];
        float along = 0f;
        for (int i = 0; i < 4; i++)
        {
            Vector3 a = corners[i];
            Vector3 b = corners[(i + 1) % 4];
            float next = along + Vector3.Distance(a, b);
            int v = i * 4;
            verts[v] = a;
            verts[v + 1] = b;
            verts[v + 2] = b + Vector3.up * size.y;
            verts[v + 3] = a + Vector3.up * size.y;
            uvs[v] = new Vector2(along, 0f);
            uvs[v + 1] = new Vector2(next, 0f);
            uvs[v + 2] = new Vector2(next, size.y);
            uvs[v + 3] = new Vector2(along, size.y);
            int t = i * 6;
            tris[t] = v; tris[t + 1] = v + 2; tris[t + 2] = v + 1;
            tris[t + 3] = v; tris[t + 4] = v + 3; tris[t + 5] = v + 2;
            along = next;
        }

        var mesh = new Mesh();
        mesh.name = "HillWall";
        mesh.vertices = verts;
        mesh.uv = uvs;
        mesh.triangles = tris;
        mesh.RecalculateBounds();
        return mesh;
    }

    void OnDestroy()
    {
        if (paint != null)
            Destroy(paint);
        if (mesh != null)
            Destroy(mesh);
    }

    void OnDrawGizmos()
    {
        Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
        Gizmos.color = catchUp ? new Color(0.5f, 1f, 0.5f, 0.9f) : new Color(1f, 0.85f, 0.2f, 0.9f);
        Gizmos.DrawWireCube(Vector3.up * size.y * 0.5f, size);
        Gizmos.color = new Color(Gizmos.color.r, Gizmos.color.g, Gizmos.color.b, 0.12f);
        Gizmos.DrawCube(Vector3.up * size.y * 0.5f, size);
    }
}
