using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;

/// <summary>
/// Pre-baked walking map for bots. "Tools/HD2/Bake Bot Routes (open scene)" saves one per
/// scene to Resources/BotNav/&lt;scene name&gt;. A scene with no baked map keeps the old
/// straight-line steering. Only walking is mapped (ramps, stairs, steps up to 0.5 m), not
/// jumps, blitzes or rails, so a foe only reachable that way gets a partial route to the
/// nearest walkable spot and the bot's usual hop and blitz logic takes it from there.
/// </summary>
public static class Hd2BotNav
{
    public const string Folder = "BotNav/";
    public const float AgentRadius = 0.35f;
    public const float AgentHeight = 1.8f;
    public const float AgentClimb = 0.5f;
    public const float AgentSlope = 45f;

    static Scene loadedFor;
    static NavMeshDataInstance instance;
    static bool ready;
    static bool hooked;

    /// <summary>True when the scene has a baked map (loaded on first ask).</summary>
    public static bool Ready(Scene scene)
    {
        if (scene == loadedFor)
            return ready;

        if (!hooked)
        {
            hooked = true;
            SceneManager.sceneUnloaded += unloaded =>
            {
                if (unloaded == loadedFor)
                    Clear();
            };
        }

        Clear();
        loadedFor = scene;
        var data = Resources.Load<NavMeshData>(Folder + scene.name);
        if (data == null)
            return false;
        instance = NavMesh.AddNavMeshData(data);
        ready = instance.valid;
        return ready;
    }

    static void Clear()
    {
        if (instance.valid)
            instance.Remove();
        instance = default;
        ready = false;
        loadedFor = default;
    }

    /// <summary>The nearest point on the map, within a couple of metres.</summary>
    public static bool Snap(Vector3 point, out Vector3 snapped)
    {
        if (NavMesh.SamplePosition(point, out NavMeshHit hit, 2.5f, NavMesh.AllAreas))
        {
            snapped = hit.position;
            return true;
        }

        snapped = point;
        return false;
    }
}
