using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.ProBuilder;
using UnityEngine.SceneManagement;

/// <summary>
/// HD2/Mirror Blue Side To Red Side: rebuilds the "Red Side" node as the mirror image of
/// "Blue Side" across the "MirrorPlane" object (its plane, normal = its up). Safe to run
/// again: Red Side is emptied first. Anything outside the two nodes is left alone.
///
/// Level geometry is truly mirrored (negative scale). Prefab instances (pickups, signs, the
/// payload) and spawn points are placed at the mirrored spot and facing but keep their
/// handedness, so text reads and guns stay right-handed.
///
/// Blue becomes Red: names ("blue shield" becomes "red shield", which is how shields pick
/// their team), Hd2Team fields (spawn points, spawn fields), and materials with "Blue" in the
/// name (swapped for the "Red" one; one is made by swapping red and blue if it doesn't exist).
///
/// Colors set by hand on Red Side are kept: before Red Side is emptied, every Color field on its
/// components (a rail's color, a light's color) is remembered by object path, and put back on the
/// object with the same path after mirroring. New objects keep the colors copied from Blue Side.
/// </summary>
public static class Hd2MirrorSides
{
    const string Menu = "HD2/Mirror Blue Side To Red Side";
    static readonly Matrix4x4 FlipX = Matrix4x4.Scale(new Vector3(-1f, 1f, 1f));

    [MenuItem(Menu)]
    static void Mirror()
    {
        Transform blue = FindInScene("Blue Side");
        Transform red = FindInScene("Red Side");
        Transform plane = FindInScene("MirrorPlane");
        if (blue == null || red == null || plane == null)
        {
            EditorUtility.DisplayDialog("Mirror sides", "The open scene needs objects named Blue Side, Red Side and MirrorPlane.", "OK");
            return;
        }

        Undo.IncrementCurrentGroup();
        int group = Undo.GetCurrentGroup();
        Undo.SetCurrentGroupName("Mirror Blue Side To Red Side");
        Object[] selection = Selection.objects;

        // 0. A ProBuilder piece whose mesh is gone (an earlier copy shared and destroyed it)
        //    is rebuilt from its own shape data.
        int rebuilt = Rebuild(blue);

        // 1. Copy Blue Side as one piece (like Ctrl+D) so prefab links and references between
        //    its objects (a payload's rail, say) carry over to the copies. Done before Red Side
        //    is emptied, so a failed copy leaves Red Side as it was.
        GameObject copy = GameObjectUtility.DuplicateGameObject(blue.gameObject);
        if (copy == null || copy == blue.gameObject || copy.transform.childCount != blue.childCount)
        {
            if (copy != null && copy != blue.gameObject)
                Object.DestroyImmediate(copy);
            Selection.objects = selection;
            Debug.LogError("Mirror sides: could not copy Blue Side; nothing changed.");
            return;
        }

        Undo.RegisterCreatedObjectUndo(copy, "Mirror sides");

        // Remember Red Side's own colors before it is emptied (see KeepColors).
        Dictionary<string, Color> keptColors = KeepColors(red);

        // 2. Empty Red Side. Old copies may still share Blue Side's meshes, so they get their
        //    own first; deleting them then can't take Blue Side's meshes with them.
        foreach (ProBuilderMesh pb in red.GetComponentsInChildren<ProBuilderMesh>(true))
            OwnMesh(pb);
        for (int i = red.childCount - 1; i >= 0; i--)
            Undo.DestroyObjectImmediate(red.GetChild(i).gameObject);

        // ProBuilder copies share the original's mesh, and deleting one destroys that mesh.
        // Each copy gets its own, so emptying Red Side next time leaves Blue Side alone.
        foreach (ProBuilderMesh pb in copy.GetComponentsInChildren<ProBuilderMesh>(true))
            OwnMesh(pb);

        // 3. Mirror each copied object to its place on the red side.
        Vector3 n = plane.up.normalized;
        Vector3 q = plane.position;
        Matrix4x4 reflect = Matrix4x4.Translate(q)
            * Reflection(n)
            * Matrix4x4.Translate(-q);

        var originals = new List<Transform>();
        var copies = new List<Transform>();
        for (int i = 0; i < blue.childCount; i++)
        {
            originals.Add(blue.GetChild(i));
            copies.Add(copy.transform.GetChild(i));
        }

        for (int i = 0; i < copies.Count; i++)
            Undo.SetTransformParent(copies[i], red, "Mirror sides");
        Undo.DestroyObjectImmediate(copy);

        for (int i = 0; i < copies.Count; i++)
            Place(originals[i], copies[i], reflect, true);

        // 4. Blue becomes Red.
        int renamed = 0, teams = 0, materials = 0, rails = 0, lava = 0;
        var made = new List<string>();
        var redFor = new Dictionary<Material, Material>();
        for (int i = 0; i < copies.Count; i++)
        {
            foreach (Transform t in copies[i].GetComponentsInChildren<Transform>(true))
            {
                renamed += Rename(t.gameObject);
                teams += SwapTeams(t.gameObject);
                materials += SwapMaterials(t.gameObject, redFor, made);
                rails += RedRail(t.gameObject);
                lava += WaterToLava(t.gameObject);
            }
        }

        // 5. Put back colors set by hand on Red Side.
        int restored = RestoreColors(red, keptColors);

        EditorSceneManager.MarkSceneDirty(red.gameObject.scene);
        Undo.CollapseUndoOperations(group);
        Selection.objects = selection;
        Debug.Log($"Mirror sides: {copies.Count} objects mirrored into Red Side; {renamed} renamed, {teams} team fields, {materials} material slots and {rails} rails switched to red, {lava} water to lava."
            + (made.Count > 0 ? " New red materials made: " + string.Join(", ", made) + "." : "")
            + (rebuilt > 0 ? $" Rebuilt {rebuilt} missing Blue Side meshes." : "")
            + (restored > 0 ? $" Kept {restored} Red Side colors." : ""));
    }

    [MenuItem(Menu, true)]
    static bool CanMirror()
    {
        return !Application.isPlaying && FindInScene("Blue Side") != null && FindInScene("Red Side") != null && FindInScene("MirrorPlane") != null;
    }

    static int Rebuild(Transform root)
    {
        int count = 0;
        foreach (ProBuilderMesh pb in root.GetComponentsInChildren<ProBuilderMesh>(true))
        {
            MeshFilter filter = pb.GetComponent<MeshFilter>();
            if (filter != null && filter.sharedMesh != null && filter.sharedMesh.vertexCount > 0)
                continue;
            OwnMesh(pb);
            count++;
        }

        return count;
    }

    // Gives the piece a mesh of its own, built from its shape data. (MakeUnique alone
    // leaves the new mesh empty, so the piece goes invisible.)
    static void OwnMesh(ProBuilderMesh pb)
    {
        pb.MakeUnique();
        pb.ToMesh();
        pb.Refresh();
        MeshCollider collider = pb.GetComponent<MeshCollider>();
        MeshFilter filter = pb.GetComponent<MeshFilter>();
        if (collider != null && filter != null)
        {
            collider.sharedMesh = null;
            collider.sharedMesh = filter.sharedMesh;
        }
    }

    // Key for a Color field: object path under the side, component type and its index among
    // components of that type on the object, then the field's path.
    static string ColorKey(Transform side, Transform t, Component component, int index, string field)
    {
        string path = "";
        for (Transform n = t; n != null && n != side; n = n.parent)
            path = n.name + "/" + path;
        return path + "|" + component.GetType().FullName + "#" + index + "|" + field;
    }

    static IEnumerable<(Component component, int index)> ColorComponents(GameObject go)
    {
        var seen = new Dictionary<System.Type, int>();
        foreach (Component component in go.GetComponents<Component>())
        {
            if (component == null || component is Transform)
                continue;
            System.Type type = component.GetType();
            seen.TryGetValue(type, out int index);
            seen[type] = index + 1;
            yield return (component, index);
        }
    }

    static Dictionary<string, Color> KeepColors(Transform side)
    {
        var kept = new Dictionary<string, Color>();
        foreach (Transform t in side.GetComponentsInChildren<Transform>(true))
        {
            if (t == side)
                continue;
            foreach ((Component component, int index) in ColorComponents(t.gameObject))
            {
                SerializedProperty p = new SerializedObject(component).GetIterator();
                while (p.Next(true))
                {
                    if (p.propertyType == SerializedPropertyType.Color)
                        kept[ColorKey(side, t, component, index, p.propertyPath)] = p.colorValue;
                }
            }
        }

        return kept;
    }

    static int RestoreColors(Transform side, Dictionary<string, Color> kept)
    {
        if (kept.Count == 0)
            return 0;
        int restored = 0;
        foreach (Transform t in side.GetComponentsInChildren<Transform>(true))
        {
            if (t == side)
                continue;
            foreach ((Component component, int index) in ColorComponents(t.gameObject))
            {
                var so = new SerializedObject(component);
                SerializedProperty p = so.GetIterator();
                bool changed = false;
                while (p.Next(true))
                {
                    if (p.propertyType != SerializedPropertyType.Color)
                        continue;
                    if (!kept.TryGetValue(ColorKey(side, t, component, index, p.propertyPath), out Color color) || p.colorValue == color)
                        continue;
                    p.colorValue = color;
                    changed = true;
                    restored++;
                }

                if (changed)
                    so.ApplyModifiedProperties();
            }
        }

        return restored;
    }

    static Matrix4x4 Reflection(Vector3 n)
    {
        Matrix4x4 m = Matrix4x4.identity;
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 3; c++)
                m[r, c] = (r == c ? 1f : 0f) - 2f * n[r] * n[c];
        }

        return m;
    }

    // Puts the copy where the original's mirror image is. Geometry is truly mirrored and its
    // children come along as they are; a prefab instance or spawn point keeps its handedness.
    static void Place(Transform original, Transform copy, Matrix4x4 reflect, bool top)
    {
        bool keepHanded = KeepsHandedness(copy);
        if (top || keepHanded)
        {
            Matrix4x4 world = reflect * original.localToWorldMatrix;
            if (keepHanded)
                world *= FlipX;
            Matrix4x4 parent = copy.parent != null ? copy.parent.worldToLocalMatrix : Matrix4x4.identity;
            SetLocal(copy, parent * world);
        }

        if (keepHanded)
            return;
        for (int i = 0; i < copy.childCount && i < original.childCount; i++)
            Place(original.GetChild(i), copy.GetChild(i), reflect, false);
    }

    static bool KeepsHandedness(Transform t)
    {
        if (PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject))
            return true;
        return t.GetComponent<Hd2SpawnPoint>() != null;
    }

    static void SetLocal(Transform t, Matrix4x4 m)
    {
        Vector3 c0 = m.GetColumn(0);
        Vector3 c1 = m.GetColumn(1);
        Vector3 c2 = m.GetColumn(2);
        float sx = c0.magnitude;
        float sy = c1.magnitude;
        float sz = c2.magnitude;
        if (Vector3.Dot(Vector3.Cross(c0, c1), c2) < 0f)
            sx = -sx;

        Undo.RecordObject(t, "Mirror sides");
        t.localPosition = m.GetColumn(3);
        t.localRotation = Quaternion.LookRotation(c2 / sz, c1 / sy);
        t.localScale = new Vector3(sx, sy, sz);
    }

    static int Rename(GameObject go)
    {
        string name = go.name.Replace("Blue", "Red").Replace("blue", "red").Replace("BLUE", "RED");
        if (name == go.name)
            return 0;
        Undo.RecordObject(go, "Mirror sides");
        go.name = name;
        return 1;
    }

    // Any enum field with Red and Blue values (Hd2Team) flips to the other team.
    static int SwapTeams(GameObject go)
    {
        int swapped = 0;
        foreach (Component component in go.GetComponents<Component>())
        {
            if (component == null || component is Transform)
                continue;
            var so = new SerializedObject(component);
            SerializedProperty p = so.GetIterator();
            bool changed = false;
            while (p.Next(true))
            {
                if (p.propertyType != SerializedPropertyType.Enum)
                    continue;
                string[] names = p.enumNames;
                int redIndex = System.Array.IndexOf(names, "Red");
                int blueIndex = System.Array.IndexOf(names, "Blue");
                if (redIndex < 0 || blueIndex < 0)
                    continue;
                if (p.enumValueIndex == blueIndex)
                    p.enumValueIndex = redIndex;
                else if (p.enumValueIndex == redIndex)
                    p.enumValueIndex = blueIndex;
                else
                    continue;
                changed = true;
                swapped++;
            }

            if (changed)
                so.ApplyModifiedProperties();
        }

        return swapped;
    }

    static int SwapMaterials(GameObject go, Dictionary<Material, Material> redFor, List<string> made)
    {
        var renderer = go.GetComponent<Renderer>();
        if (renderer == null)
            return 0;
        Material[] mats = renderer.sharedMaterials;
        int swapped = 0;
        for (int i = 0; i < mats.Length; i++)
        {
            Material m = mats[i];
            if (m == null || m.name.IndexOf("blue", System.StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            if (!redFor.TryGetValue(m, out Material red))
            {
                red = RedVersion(m, made);
                redFor[m] = red;
            }

            if (red == null || red == m)
                continue;
            mats[i] = red;
            swapped++;
        }

        if (swapped > 0)
        {
            Undo.RecordObject(renderer, "Mirror sides");
            renderer.sharedMaterials = mats;
        }

        return swapped;
    }

    // A blue rail (more blue than red) turns red by swapping its red and blue channels, so a
    // renamed rail no longer keeps Blue Side's color. Colors set by hand are put back after.
    static int RedRail(GameObject go)
    {
        var rail = go.GetComponent<Hd2GrindRail>();
        if (rail == null || rail.color.b <= rail.color.r)
            return 0;
        Undo.RecordObject(rail, "Mirror sides");
        Color c = rail.color;
        rail.color = new Color(c.b, c.g, c.r, c.a);
        rail.SendMessage("OnValidate", SendMessageOptions.DontRequireReceiver); // repaint the beam
        EditorUtility.SetDirty(rail);
        return 1;
    }

    // Blue Side's water is lava on Red Side: the kill volume becomes Hd2Lava (embers and smoke
    // instead of a splash), the surface takes the Lava material, and "water" in the name becomes "lava".
    static int WaterToLava(GameObject go)
    {
        var water = go.GetComponent<Hd2Water>();
        if (water == null || water is Hd2Lava)
            return 0;
        Undo.DestroyObjectImmediate(water);
        Undo.AddComponent<Hd2Lava>(go);
        var renderer = go.GetComponent<Renderer>();
        var lava = AssetDatabase.LoadAssetAtPath<Material>("Assets/Materials/Lava.mat");
        if (renderer != null && lava != null)
        {
            Undo.RecordObject(renderer, "Mirror sides");
            var slots = renderer.sharedMaterials;
            for (int i = 0; i < slots.Length; i++)
                slots[i] = lava;
            renderer.sharedMaterials = slots;
        }

        Undo.RecordObject(go, "Mirror sides");
        go.name = go.name.Replace("Water", "Lava").Replace("water", "lava").Replace("WATER", "LAVA");
        return 1;
    }

    static Material RedVersion(Material blue, List<string> made)
    {
        string redName = blue.name.Replace("Blue", "Red").Replace("blue", "red").Replace("BLUE", "RED");
        foreach (string guid in AssetDatabase.FindAssets(redName + " t:Material"))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (System.IO.Path.GetFileNameWithoutExtension(path) == redName)
                return AssetDatabase.LoadAssetAtPath<Material>(path);
        }

        string bluePath = AssetDatabase.GetAssetPath(blue);
        if (string.IsNullOrEmpty(bluePath))
            return null;

        // No red one yet: copy the blue one with red and blue swapped in every color.
        var red = new Material(blue) { name = redName };
        Shader shader = red.shader;
        for (int i = 0; i < shader.GetPropertyCount(); i++)
        {
            if (shader.GetPropertyType(i) != UnityEngine.Rendering.ShaderPropertyType.Color)
                continue;
            string prop = shader.GetPropertyName(i);
            Color c = red.GetColor(prop);
            red.SetColor(prop, new Color(c.b, c.g, c.r, c.a));
        }

        string path2 = System.IO.Path.GetDirectoryName(bluePath).Replace('\\', '/') + "/" + redName + ".mat";
        AssetDatabase.CreateAsset(red, path2);
        made.Add(path2);
        return red;
    }

    static Transform FindInScene(string name)
    {
        Scene scene = SceneManager.GetActiveScene();
        if (!scene.IsValid())
            return null;
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == name)
                    return t;
            }
        }

        return null;
    }
}
