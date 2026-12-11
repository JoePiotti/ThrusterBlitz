using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A team's target practice base in the Lobby. The box (in this object's own space) is the
/// room: a player of the team inside it has weapons, and loses them on the way out.
/// </summary>
public class Hd2LobbyBase : MonoBehaviour
{
    public Hd2Team team;
    public Vector3 center;
    public Vector3 size = new Vector3(10f, 5f, 10f);

    static readonly List<Hd2LobbyBase> all = new List<Hd2LobbyBase>();

    void OnEnable() => all.Add(this);
    void OnDisable() => all.Remove(this);

    /// <summary>The player's eyes are in their own team's practice base.</summary>
    public static bool Holds(Hd2Locomotion player)
    {
        Transform eye = player.head != null ? player.head : player.transform;
        for (int i = 0; i < all.Count; i++)
        {
            if (all[i].team == player.team && all[i].Contains(eye.position))
                return true;
        }

        return false;
    }

    /// <summary>The middle of this team's practice base, if the loaded scene has one.</summary>
    public static bool TryCenter(Hd2Team team, out Vector3 middle)
    {
        for (int i = 0; i < all.Count; i++)
        {
            if (all[i].team != team)
                continue;
            middle = all[i].transform.TransformPoint(all[i].center);
            return true;
        }

        middle = Vector3.zero;
        return false;
    }

    bool Contains(Vector3 point)
    {
        Vector3 local = transform.InverseTransformPoint(point) - center;
        return Mathf.Abs(local.x) <= size.x * 0.5f && Mathf.Abs(local.y) <= size.y * 0.5f && Mathf.Abs(local.z) <= size.z * 0.5f;
    }

    void OnDrawGizmosSelected()
    {
        Gizmos.matrix = transform.localToWorldMatrix;
        Gizmos.color = team == Hd2Team.Red ? Color.red : Color.blue;
        Gizmos.DrawWireCube(center, size);
    }
}
