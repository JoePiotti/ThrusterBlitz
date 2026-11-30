using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>A pickup that can be marked taken because another player took it online.</summary>
public interface IHd2NetPickup
{
    /// <summary>Another player took this: hide it and start its cooldown, with no effect here.</summary>
    void NetTaken();
}

/// <summary>
/// Online pickups. When the local player takes a pickup, every other headset hides its
/// copy and starts the same cooldown, so a pad can't be taken twice. Pickups are found
/// by their place in the scene (hierarchy path), which is the same on every headset.
/// Two players touching one pad within the same moment can both get it; the server does
/// not arbitrate yet. Elimination resets every pickup each round on every headset.
/// </summary>
public static class Hd2NetPickups
{
    static readonly List<MonoBehaviour> pickups = new List<MonoBehaviour>(32);
    static Scene indexed;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        pickups.Clear();
        indexed = default;
    }

    /// <summary>The local player took pickup. Offline this does nothing.</summary>
    public static void Taken(MonoBehaviour pickup)
    {
        Hd2NetPlayer local = Hd2NetPlayer.Mine;
        if (local == null || pickup == null)
            return;
        int id = IdOf(pickup);
        if (id >= 0)
            local.SendPickup(id);
    }

    /// <summary>Another player took pickup id.</summary>
    public static void ApplyTaken(int id)
    {
        Index();
        if (id < 0 || id >= pickups.Count || pickups[id] == null)
            return;
        if (pickups[id] is IHd2NetPickup net)
            net.NetTaken();
    }

    static int IdOf(MonoBehaviour pickup)
    {
        Index();
        return pickups.IndexOf(pickup);
    }

    // Every net pickup in the scene, active or not, in hierarchy-path order.
    static void Index()
    {
        Scene scene = SceneManager.GetActiveScene();
        if (indexed == scene && pickups.Count > 0 && pickups[0] != null)
            return;
        indexed = scene;
        pickups.Clear();
        var found = Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < found.Length; i++)
        {
            if (found[i] is IHd2NetPickup && found[i].gameObject.scene == scene)
                pickups.Add(found[i]);
        }

        pickups.Sort((a, b) => string.CompareOrdinal(PathOf(a.transform), PathOf(b.transform)));
    }

    static string PathOf(Transform t)
    {
        string path = t.GetSiblingIndex().ToString("D3") + t.name;
        while (t.parent != null)
        {
            t = t.parent;
            path = t.GetSiblingIndex().ToString("D3") + t.name + "/" + path;
        }

        return path;
    }
}
