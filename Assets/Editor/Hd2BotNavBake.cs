using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;

/// <summary>
/// Bakes the open scene's walking map for bots (Hd2BotNav) from its colliders and saves it
/// to Assets/Resources/BotNav/&lt;scene name&gt;.asset. Bake again after moving walls or floors.
/// Water (Hd2Water, lava too) is left off the map, and so is the floor right beside it: bots
/// cut corners and bump each other, and a route along a narrow edge drowned them. Bots, players, triggers, loose physics
/// objects and the spawn shields (they open at GO) are ignored.
/// </summary>
public static class Hd2BotNavBake
{
    const float WaterMargin = 0.9f;
    // Floors up to this far above the water count as its edge; bridges higher up don't.
    const float WaterEdgeHeight = 0.6f;

    [MenuItem("Tools/HD2/Bake Bot Routes (open scene)")]
    public static void BakeOpenScene()
    {
        Bake(SceneManager.GetActiveScene());
    }

    public static void Bake(Scene scene)
    {
        Physics.SyncTransforms();
        var bounds = new Bounds(Vector3.zero, Vector3.one * 2000f);
        var sources = new List<NavMeshBuildSource>();
        UnityEngine.AI.NavMeshBuilder.CollectSources(bounds, ~0, NavMeshCollectGeometry.PhysicsColliders, 0,
            new List<NavMeshBuildMarkup>(), sources);

        int water = 0;
        for (int i = sources.Count - 1; i >= 0; i--)
        {
            var collider = sources[i].component as Collider;
            if (collider == null || collider.gameObject.scene != scene || Skip(collider))
            {
                sources.RemoveAt(i);
                continue;
            }

            if (collider.GetComponentInParent<Hd2Water>() != null)
            {
                var source = sources[i];
                source.area = 1; // Not Walkable
                sources[i] = source;
                water++;

                Bounds edge = collider.bounds;
                edge.Expand(new Vector3(WaterMargin * 2f, 0f, WaterMargin * 2f));
                edge.max += Vector3.up * WaterEdgeHeight;
                sources.Add(new NavMeshBuildSource
                {
                    shape = NavMeshBuildSourceShape.ModifierBox,
                    area = 1,
                    size = edge.size,
                    transform = Matrix4x4.Translate(edge.center)
                });
            }
        }

        NavMeshBuildSettings settings = NavMesh.GetSettingsByID(0);
        settings.agentRadius = Hd2BotNav.AgentRadius;
        settings.agentHeight = Hd2BotNav.AgentHeight;
        settings.agentClimb = Hd2BotNav.AgentClimb;
        settings.agentSlope = Hd2BotNav.AgentSlope;
        NavMeshData data = UnityEngine.AI.NavMeshBuilder.BuildNavMeshData(settings, sources, bounds, Vector3.zero, Quaternion.identity);
        if (data == null)
        {
            Debug.LogError("[BotNav] Bake failed for " + scene.name);
            return;
        }

        data.name = scene.name;
        const string folder = "Assets/Resources/BotNav";
        if (!AssetDatabase.IsValidFolder(folder))
            AssetDatabase.CreateFolder("Assets/Resources", "BotNav");
        string path = folder + "/" + scene.name + ".asset";
        AssetDatabase.DeleteAsset(path);
        AssetDatabase.CreateAsset(data, path);
        AssetDatabase.SaveAssets();
        Debug.Log("[BotNav] Baked " + path + " from " + sources.Count + " colliders (" + water + " water)");
    }

    static bool Skip(Collider collider)
    {
        if (collider.isTrigger || collider is CharacterController)
            return true;
        if (collider.attachedRigidbody != null && !collider.attachedRigidbody.isKinematic)
            return true;
        return collider.GetComponentInParent<Hd2EnemyBot>() != null
            || collider.GetComponentInParent<Hd2Locomotion>() != null
            || collider.GetComponentInParent<Hd2SpawnField>() != null
            || collider.GetComponentInParent<Hd2ShootoutShield>() != null;
    }
}
