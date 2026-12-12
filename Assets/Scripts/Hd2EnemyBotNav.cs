using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// Walking around walls (Hd2EnemyBot).
///  - RouteToward follows the scene's baked walking map (Hd2BotNav) toward a goal, so a bot
///    hunting a foe behind a wall walks round to a door or ramp instead of into the wall.
///  - AroundWall is the fallback for any mode: a tall wall dead ahead (too high to hop)
///    turns the walk along the wall, to the side the goal leans to, until the way is clear.
///  - A flag carrier's route keeps out of its own spawn room, where the flag would drop.
/// </summary>
public partial class Hd2EnemyBot
{
    const float NavReplanSeconds = 0.5f;
    const float NavCornerReached = 0.7f;
    const float WallFeel = 0.9f;
    const float WallSideCommit = 1.5f;

    NavMeshPath navPath;
    readonly Vector3[] navCorners = new Vector3[48];
    int navCount;
    int navIndex;
    float navReplanAt;
    Vector3 navGoal;
    bool navValid;

    int wallSide;
    float wallSideUntil;

    /// <summary>Flat direction to walk toward goal along the baked map. False with no map or no route.</summary>
    bool RouteToward(Vector3 goal, out Vector3 dir, float cornerReached = NavCornerReached)
    {
        dir = Vector3.zero;
        if (!Hd2BotNav.Ready(gameObject.scene))
            return false;

        if (Time.time >= navReplanAt || (goal - navGoal).sqrMagnitude > 4f)
            Replan(goal);
        if (!navValid)
            return false;

        while (navIndex < navCount - 1 && Horizontal(navCorners[navIndex]) < cornerReached)
            navIndex++;

        Vector3 to = Flat(navCorners[navIndex] - transform.position);
        if (to.sqrMagnitude < 0.0001f)
            return false;

        dir = to.normalized;
        return true;
    }

    void Replan(Vector3 goal)
    {
        navReplanAt = Time.time + NavReplanSeconds;
        navGoal = goal;
        navValid = false;
        if (navPath == null)
            navPath = new NavMeshPath();
        if (!Hd2BotNav.Snap(transform.position, out Vector3 from) || !Hd2BotNav.Snap(goal, out Vector3 to))
            return;
        if (!NavMesh.CalculatePath(from, to, NavMesh.AllAreas, navPath) || navPath.status == NavMeshPathStatus.PathInvalid)
            return;

        navCount = navPath.GetCornersNonAlloc(navCorners);
        if (CarryingFlag() && ThroughOwnSpawnRoom(navCorners, navCount))
            GoRoundSpawnRoom(from, to);
        navIndex = navCount > 1 ? 1 : 0;
        navValid = navCount > 0;
    }

    // ---------------------------------------------------------------- flag carriers

    static readonly List<Vector3> roundBy = new List<Vector3>();
    static readonly Vector3[] legCorners = new Vector3[48];
    NavMeshPath legPath;

    bool CarryingFlag()
    {
        Hd2Flag theirs = Hd2CaptureTheFlag.FlagOf(EnemyOf(team));
        return theirs != null && theirs.Carrier != null && theirs.Carrier == health;
    }

    // The flag can't be taken into our own spawn room: it drops at the shield. The shortest way
    // home can lead through it (Roswell's stands are round the side of the base), so a carrier
    // goes by a place just outside one of the shields instead.
    void GoRoundSpawnRoom(Vector3 from, Vector3 to)
    {
        Hd2CaptureTheFlag.OutsideSpawnRoom(team, roundBy);
        if (legPath == null)
            legPath = new NavMeshPath();
        float best = float.MaxValue;
        Vector3 bestBy = Vector3.zero;
        for (int i = 0; i < roundBy.Count; i++)
        {
            if (!Hd2BotNav.Snap(roundBy[i], out Vector3 by) || Hd2CaptureTheFlag.InSpawnRoomOf(team, by))
                continue;
            float first = LegLength(from, by);
            float second = first >= 0f ? LegLength(by, to) : -1f;
            if (second >= 0f && first + second < best)
            {
                best = first + second;
                bestBy = by;
            }
        }

        if (best == float.MaxValue)
            return;
        // Both legs again, end to end. They fitted alone, so only the join can run out of room.
        navCount = 0;
        foreach (Vector3 end in new[] { bestBy, to })
        {
            Vector3 start = navCount > 0 ? navCorners[navCount - 1] : from;
            if (!NavMesh.CalculatePath(start, end, NavMesh.AllAreas, legPath))
                return;
            int count = legPath.GetCornersNonAlloc(legCorners);
            for (int i = navCount > 0 ? 1 : 0; i < count && navCount < navCorners.Length; i++)
                navCorners[navCount++] = legCorners[i];
        }
    }

    // Walking length, or -1 with no way, or a way through our own spawn room.
    float LegLength(Vector3 from, Vector3 to)
    {
        if (!NavMesh.CalculatePath(from, to, NavMesh.AllAreas, legPath) || legPath.status != NavMeshPathStatus.PathComplete)
            return -1f;
        int count = legPath.GetCornersNonAlloc(legCorners);
        if (ThroughOwnSpawnRoom(legCorners, count))
            return -1f;
        float length = 0f;
        for (int i = 1; i < count; i++)
            length += Vector3.Distance(legCorners[i - 1], legCorners[i]);
        return length;
    }

    bool ThroughOwnSpawnRoom(Vector3[] corners, int count)
    {
        for (int i = 1; i < count; i++)
        {
            Vector3 a = corners[i - 1], b = corners[i];
            int steps = Mathf.CeilToInt(Vector3.Distance(a, b) / 0.5f);
            for (int s = 1; s <= steps; s++)
            {
                if (Hd2CaptureTheFlag.InSpawnRoomOf(team, Vector3.Lerp(a, b, (float)s / steps)))
                    return true;
            }
        }

        return false;
    }

    /// <summary>Turns a walk that runs head-on into a tall wall along it instead.</summary>
    Vector3 AroundWall(Vector3 dir)
    {
        if (dir.sqrMagnitude < 0.01f || traveling || grinding || body == null || !body.isGrounded)
            return dir;

        Vector3 flat = Flat(dir).normalized;
        if (!TallWall(flat, WallFeel, out Vector3 normal) || Vector3.Dot(flat, -normal) < 0.5f)
        {
            // Clear, or only a glancing wall the body slides along by itself.
            if (Time.time > wallSideUntil)
                wallSide = 0;
            return dir;
        }

        Vector3 along = Vector3.Cross(Vector3.up, normal);
        if (wallSide == 0)
        {
            wallSide = Vector3.Dot(flat, along) >= 0f ? 1 : -1;
            wallSideUntil = Time.time + WallSideCommit;
        }

        // A corner on this side: go the other way.
        if (TallWall(along * wallSide, 0.6f, out _))
        {
            wallSide = -wallSide;
            wallSideUntil = Time.time + WallSideCommit;
        }

        return (along * wallSide * 0.92f + normal * 0.08f).normalized * dir.magnitude;
    }

    /// <summary>A wall at chest height that also stands above head height (no hop gets over it).</summary>
    bool TallWall(Vector3 dir, float distance, out Vector3 normal)
    {
        if (!WallAlong(dir, distance, out normal))
            return false;

        int count = Probe(transform.position + Vector3.up * 1.9f, dir, distance + 0.3f);
        for (int i = 0; i < count; i++)
        {
            Collider collider = probeHits[i].collider;
            if (collider == null || collider.transform.root == transform || probeHits[i].normal.y > 0.45f)
                continue;
            if (Hd2DropShield.PassesBody(collider))
                continue;
            return true;
        }

        return false;
    }
}
