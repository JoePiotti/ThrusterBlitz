using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Lava kills on contact, exactly like water: it is an Hd2Water, so bodies
/// can't stand on it, bots steer clear of it and touching it is instant death.
/// It burns with embers and smoke instead of splashing.
/// </summary>
public class Hd2Lava : Hd2Water
{
    static readonly List<Hd2Lava> active = new List<Hd2Lava>();

    void OnEnable() { active.Add(this); }
    void OnDisable() { active.Remove(this); }

    /// <summary>True when the point is on or just above any lava surface.</summary>
    public static bool Covers(Vector3 point)
    {
        for (int i = 0; i < active.Count; i++)
        {
            var colliders = active[i].GetComponentsInChildren<Collider>();
            for (int c = 0; c < colliders.Length; c++)
            {
                Bounds bounds = colliders[c].bounds;
                bounds.Expand(new Vector3(0.1f, 1f, 0.1f));
                if (bounds.Contains(point))
                    return true;
            }
        }

        return false;
    }

    public static void Burn(Vector3 point, bool body)
    {
        var burn = new GameObject(body ? "RobotBurn" : "BulletBurn");
        burn.transform.SetPositionAndRotation(point + Vector3.up * 0.04f, Quaternion.LookRotation(Vector3.up));

        float scale = body ? 1f : 0.42f;
        var embers = burn.AddComponent<ParticleSystem>();
        Configure(embers, scale, body ? 32 : 10, false, new Color(1f, 0.55f, 0.1f, 1f), new Color(1f, 0.85f, 0.3f, 1f));
        var smokeObject = new GameObject("Smoke");
        smokeObject.transform.SetParent(burn.transform, false);
        var smoke = smokeObject.AddComponent<ParticleSystem>();
        Configure(smoke, scale * 1.6f, body ? 20 : 6, true, new Color(0.12f, 0.1f, 0.09f, 0.6f), new Color(0.3f, 0.26f, 0.22f, 0.35f));
        var smokeMain = smoke.main;
        smokeMain.gravityModifier = -0.25f;
        smokeMain.startLifetime = new ParticleSystem.MinMaxCurve(0.6f, 1.2f);
        embers.Play();
        smoke.Play();
        Object.Destroy(burn, 2f);
    }
}
