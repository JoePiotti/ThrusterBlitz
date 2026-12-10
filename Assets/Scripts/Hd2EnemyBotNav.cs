using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// Walking around walls (Hd2EnemyBot).
///  - RouteToward follows the scene's baked walking map (Hd2BotNav) toward a goal, so a bot
///    hunting a foe behind a wall walks round to a door or ramp instead of into the wall.
///  - AroundWall is the fallback for any mode: a tall wall dead ahead (too high to hop)
///    turns the walk along the wall, to the side the goal leans to, until the way is clear.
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
        navIndex = navCount > 1 ? 1 : 0;
        navValid = navCount > 0;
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
