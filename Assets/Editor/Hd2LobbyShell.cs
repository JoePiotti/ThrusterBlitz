using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Collects flat faces per material for one area of the Lobby (Hd2LobbyMap), then makes one
/// object of each: a saved mesh, its renderer and its collider.
/// </summary>
public sealed class Hd2LobbyShell
{
    readonly Dictionary<Material, List<Vector3>> quads = new Dictionary<Material, List<Vector3>>();

    /// <summary>0 is toward the screen (+Z), then clockwise from above.</summary>
    public static Vector3 Direction(float degrees)
    {
        float angle = degrees * Mathf.Deg2Rad;
        return new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle));
    }

    /// <summary>A face that shows on the side where a point is. Corners in order around it.</summary>
    public void Facing(Material m, Vector3 toward, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        Vector3 normal = Vector3.Cross(b - a, c - a);
        if (normal.sqrMagnitude < 1e-12f)
            normal = Vector3.Cross(c - a, d - a);
        bool asIs = Vector3.Dot(normal, toward - (a + c) * 0.5f) >= 0f;
        if (!quads.TryGetValue(m, out List<Vector3> list))
            quads[m] = list = new List<Vector3>();
        list.Add(a);
        list.Add(asIs ? b : d);
        list.Add(c);
        list.Add(asIs ? d : b);
    }

    /// <summary>A box between two corners, given in any order.</summary>
    public void Box(Material m, float x0, float y0, float z0, float x1, float y1, float z1)
    {
        var center = new Vector3((x0 + x1) * 0.5f, (y0 + y1) * 0.5f, (z0 + z1) * 0.5f);
        Vector3 x = Vector3.right * Mathf.Abs(x1 - x0) * 0.5f;
        Vector3 y = Vector3.up * Mathf.Abs(y1 - y0) * 0.5f;
        Vector3 z = Vector3.forward * Mathf.Abs(z1 - z0) * 0.5f;
        Vector3[,] sides = { { x, y, z }, { -x, y, z }, { y, x, z }, { -y, x, z }, { z, x, y }, { -z, x, y } };
        for (int i = 0; i < 6; i++)
        {
            Vector3 n = center + sides[i, 0];
            Vector3 u = sides[i, 1];
            Vector3 v = sides[i, 2];
            Facing(m, n + sides[i, 0], n - u - v, n + u - v, n + u + v, n - u + v);
        }
    }

    /// <summary>A flat ring on the floor, facing up.</summary>
    public void Ring(Material m, Vector3 middle, float inner, float outer, int steps)
    {
        for (int i = 0; i < steps; i++)
        {
            Vector3 a = Direction(360f * i / steps);
            Vector3 b = Direction(360f * (i + 1) / steps);
            Facing(m, middle + Vector3.up * 50f, middle + a * inner, middle + a * outer, middle + b * outer, middle + b * inner);
        }
    }

    /// <summary>A square bar bent along a circle around the origin, or part of one.</summary>
    public void Arc(Material m, float inner, float outer, float y0, float y1, float from, float to, int steps)
    {
        Vector3 up0 = Vector3.up * y0, up1 = Vector3.up * y1;
        for (int i = 0; i < steps; i++)
        {
            Vector3 a = Direction(Mathf.Lerp(from, to, (float)i / steps));
            Vector3 b = Direction(Mathf.Lerp(from, to, (float)(i + 1) / steps));
            Vector3 heart = (a + b) * 0.25f * (inner + outer) + (up0 + up1) * 0.5f;
            Away(m, heart, a * inner + up1, a * outer + up1, b * outer + up1, b * inner + up1);
            Away(m, heart, a * inner + up0, a * outer + up0, b * outer + up0, b * inner + up0);
            Away(m, heart, a * outer + up0, a * outer + up1, b * outer + up1, b * outer + up0);
            Away(m, heart, a * inner + up0, a * inner + up1, b * inner + up1, b * inner + up0);
        }

        if (Mathf.Abs(to - from) >= 359f)
            return;
        for (int i = 0; i < 2; i++)
        {
            Vector3 e = Direction(i == 0 ? from : to);
            Vector3 next = Direction(i == 0 ? Mathf.Lerp(from, to, 0.05f) : Mathf.Lerp(from, to, 0.95f));
            Vector3 heart = next * (inner + outer) * 0.5f + (up0 + up1) * 0.5f;
            Away(m, heart, e * inner + up0, e * outer + up0, e * outer + up1, e * inner + up1);
        }
    }

    // A face turned away from a point inside the solid.
    void Away(Material m, Vector3 inside, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        Facing(m, a + c - inside, a, b, c, d);
    }

    /// <summary>Makes the area's objects under parent, one per material.</summary>
    public void Finish(string area, Transform parent)
    {
        foreach (KeyValuePair<Material, List<Vector3>> part in quads)
        {
            string material = part.Key.name.Replace("LB_", "");
            Mesh mesh = Save(Build("LB_" + area.Replace(" ", "") + "_" + material, part.Value));
            var go = new GameObject(area + " " + material);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = part.Key;
            // The hall is lit as if its ceiling let the light in; only people and things cast shadows.
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            go.AddComponent<MeshCollider>().sharedMesh = mesh;
            GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic);
        }
    }

    static Mesh Build(string name, List<Vector3> corners)
    {
        var mesh = new Mesh { name = name };
        if (corners.Count > 65000)
            mesh.indexFormat = IndexFormat.UInt32;
        var triangles = new List<int>(corners.Count / 4 * 6);
        var uv = new Vector2[corners.Count];
        for (int i = 0; i < corners.Count; i += 4)
        {
            triangles.AddRange(new[] { i, i + 1, i + 2, i, i + 2, i + 3 });
            // A texture would lie flat on each face, one tile per meter.
            Vector3 n = Vector3.Cross(corners[i + 1] - corners[i], corners[i + 2] - corners[i]);
            for (int k = i; k < i + 4; k++)
            {
                Vector3 p = corners[k];
                uv[k] = Mathf.Abs(n.y) > Mathf.Abs(n.x) + Mathf.Abs(n.z) ? new Vector2(p.x, p.z)
                    : Mathf.Abs(n.x) > Mathf.Abs(n.z) ? new Vector2(p.z, p.y) : new Vector2(p.x, p.y);
            }
        }

        mesh.SetVertices(corners);
        mesh.uv = uv;
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    static Mesh Save(Mesh mesh)
    {
        string path = Hd2LobbyMap.Folder + "/Meshes/" + mesh.name + ".asset";
        var saved = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (saved == null)
        {
            AssetDatabase.CreateAsset(mesh, path);
            return mesh;
        }

        // Keep the asset's identity so the scene stays linked.
        saved.Clear();
        saved.indexFormat = mesh.indexFormat;
        saved.vertices = mesh.vertices;
        saved.uv = mesh.uv;
        saved.triangles = mesh.triangles;
        saved.normals = mesh.normals;
        saved.RecalculateBounds();
        EditorUtility.SetDirty(saved);
        return saved;
    }
}
