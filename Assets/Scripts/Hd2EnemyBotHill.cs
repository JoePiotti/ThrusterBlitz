using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// King of the Hill (Hd2EnemyBot): walk the baked routes to the hill, blitz up when no route
/// climbs to it, step off a ledge when stranded above it, then spread out inside, each bot at its own spot, and fight from there.
/// In the last seconds before the hill moves, two of each five leave early for the next one.
/// </summary>
public partial class Hd2EnemyBot
{
    const float HillLeaveEarly = 7f;
    // Round corners closely: doorways and stairs are only a little wider than a bot.
    const float HillCornerReached = 0.35f;

    Hd2Hill hillGoal;
    Vector3 hillSpot;
    float hillSpotUntil;
    bool hillWalkable;
    float hillWalkableAt;
    bool hillDropFound;
    Vector3 hillDrop;
    float hillDropAt;
    float hillBlitzAt;
    float hillApproachTurn;
    float hillApproachAt;
    NavMeshPath hillPath;
    int onRouteFrame = -1;

    // This frame's walk follows a whole baked route, which already keeps off walls and water.
    // Turning away from either there sent bots back from doorways and bridges again and again.
    bool OnBakedRoute => onRouteFrame == Time.frameCount;

    Hd2Hill WantedHill()
    {
        Hd2Hill next = Hd2KingOfTheHill.Next;
        if (next != null && Hd2KingOfTheHill.SecondsLeft < HillLeaveEarly && Mathf.Abs(spawnSlot) % 5 >= 3)
            return next;
        return Hd2KingOfTheHill.Hill;
    }

    // Where in the hill this bot wants to stand. A new spot every few seconds.
    bool HillSpot(out Hd2Hill hill, out Vector3 spot)
    {
        hill = WantedHill();
        spot = hillSpot;
        if (hill == null)
            return false;
        if (hill == hillGoal && Time.time < hillSpotUntil)
        {
            if (Time.time >= hillWalkableAt)
                CheckHillRoute(spot);
            return true;
        }

        if (hill != hillGoal)
            hillApproachTurn = 0f;
        hillGoal = hill;
        hillSpotUntil = Time.time + Random.Range(4f, 9f);
        hillSpot = hill.Center;
        for (int attempt = 0; attempt < 12; attempt++)
        {
            Vector3 at = hill.PointAt(Random.Range(-0.8f, 0.8f), Random.Range(-0.8f, 0.8f));
            if (HillFloor(hill, at, out Vector3 floor) && FitsAt(floor) && !StandingOnWater(floor))
            {
                hillSpot = floor;
                break;
            }
        }

        spot = hillSpot;
        CheckHillRoute(spot);
        return true;
    }

    // Does the baked map lead from here to there? Asked again often: a blitz or a fall changes it.
    void CheckHillRoute(Vector3 spot)
    {
        hillWalkableAt = Time.time + 1f;
        hillWalkable = false;
        if (!Hd2BotNav.Ready(gameObject.scene) || !Hd2BotNav.Snap(transform.position, out Vector3 from) || !Hd2BotNav.Snap(spot, out Vector3 to))
            return;
        if (hillPath == null)
            hillPath = new NavMeshPath();
        hillWalkable = Mathf.Abs(to.y - spot.y) < 1f
            && NavMesh.CalculatePath(from, to, NavMesh.AllAreas, hillPath) && hillPath.status == NavMeshPathStatus.PathComplete;
    }

    // Stranded above the hill: the nearest ledge to step off, then the floor under it.
    bool HillWayDown(Vector3 spot, out Vector3 drop)
    {
        if (Time.time >= hillDropAt)
        {
            hillDropAt = Time.time + 1.5f;
            hillDropFound = false;
            float best = float.MaxValue;
            for (int i = 0; i < 12; i++)
            {
                Vector3 dir = Quaternion.AngleAxis(i * 30f, Vector3.up) * Vector3.forward;
                if (!LedgeAlong(dir, out Vector3 landing, out float distance))
                    continue;
                float score = distance + new Vector2(spot.x - landing.x, spot.z - landing.z).magnitude * 0.3f;
                if (score >= best)
                    continue;
                best = score;
                hillDrop = landing;
                hillDropFound = true;
            }
        }

        drop = hillDrop;
        return hillDropFound;
    }

    // Walking this way, the first place the floor falls away onto safe ground.
    bool LedgeAlong(Vector3 dir, out Vector3 landing, out float distance)
    {
        landing = transform.position;
        Vector3 feet = transform.position;
        float clear = 12f;
        int walls = Probe(feet + Vector3.up * 0.6f, dir, clear);
        for (int i = 0; i < walls; i++)
        {
            if (probeHits[i].normal.y < 0.6f && probeHits[i].distance < clear && StopsFlight(probeHits[i].collider))
                clear = probeHits[i].distance;
        }

        for (distance = 1f; distance < clear - 0.4f; distance += 0.75f)
        {
            int count = Probe(feet + dir * distance + Vector3.up * 0.6f, Vector3.down, 16f);
            float nearest = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                if (probeHits[i].distance >= nearest || !StopsFlight(probeHits[i].collider))
                    continue;
                nearest = probeHits[i].distance;
                landing = probeHits[i].point;
            }

            if (nearest == float.MaxValue)
                return false;
            if (feet.y - landing.y > 1.2f && FitsAt(landing))
                return !StandingOnWater(landing) && !OutsidePlay(landing);
        }

        return false;
    }

    // The hill's own floor, not a roof over it.
    bool HillFloor(Hd2Hill hill, Vector3 at, out Vector3 floor)
    {
        floor = at;
        int count = Probe(at + Vector3.up * 1.9f, Vector3.down, 2.9f);
        float best = float.MaxValue;
        bool found = false;
        for (int i = 0; i < count; i++)
        {
            Collider collider = probeHits[i].collider;
            if (collider == null || probeHits[i].distance >= best || probeHits[i].normal.y < 0.7f || !StopsFlight(collider))
                continue;
            best = probeHits[i].distance;
            floor = probeHits[i].point;
            found = true;
        }

        return found && hill.Contains(floor);
    }

    void TickHill()
    {
        ReleaseGuns();
        if (!HillSpot(out Hd2Hill hill, out Vector3 spot))
        {
            moveDir = Vector3.zero;
            return;
        }

        bool there = hill.Contains(transform.position) && Horizontal(spot) < 0.9f;
        if (there)
        {
            // Watch the enemy's side, looking left and right.
            moveDir = Vector3.zero;
            if (Time.time >= guardPostAt)
            {
                guardPostAt = Time.time + 5f;
                guardPost = EnemyBaseDirection(hill.Center);
            }

            Face(Quaternion.AngleAxis(Mathf.Sin(Time.time * 0.9f + spawnSlot * 1.7f) * 85f, Vector3.up) * guardPost);
        }
        else
        {
            moveDir = TowardHill(hill, spot, true);
            if (moveDir.sqrMagnitude > 0.0001f)
                Face(moveDir);
            TryHillBlitz(hill, spot, true);
        }

        AimAt(transform.position + Vector3.up * 1.2f + transform.forward * 8f, false);
    }

    // Fighting: get to the hill first, and once inside don't step out of it.
    void HoldHillWhileFighting()
    {
        if (!HillSpot(out Hd2Hill hill, out Vector3 spot))
            return;

        if (hill.Contains(transform.position))
        {
            if (moveDir.sqrMagnitude > 0.0001f && !hill.Contains(transform.position + Flat(moveDir) * 1.2f))
                moveDir = Flat(spot - transform.position);
            return;
        }

        Vector3 to = TowardHill(hill, spot, false);
        moveDir = ClearOfWater(moveDir.sqrMagnitude > 0.0001f ? (to * 0.8f + moveDir.normalized * 0.2f).normalized : to);
        TryHillBlitz(hill, spot, false);
    }

    Vector3 TowardHill(Hd2Hill hill, Vector3 spot, bool strict)
    {
        return TowardSpot(spot, hill.Center, Mathf.Max(hill.size.x, hill.size.z) * 0.5f + 3.5f, strict);
    }

    // Standoff is how far from center to wait when the spot is up where nothing walks.
    Vector3 TowardSpot(Vector3 spot, Vector3 center, float standoff, bool strict)
    {
        Vector3 goal = spot;
        if (!hillWalkable && spot.y > transform.position.y + 1.2f)
        {
            // Nothing walks up there: stand off a few meters outside, where a blitz can arc up.
            // No luck from here for a while: try further round.
            Vector3 outward = Flat(transform.position - center);
            if (outward.sqrMagnitude < 0.0001f)
                outward = Vector3.forward;
            if (hillApproachTurn == 0f || Time.time >= hillApproachAt)
            {
                hillApproachAt = Time.time + 3f;
                hillApproachTurn = Random.Range(-60f, 60f);
            }

            goal = center + Quaternion.AngleAxis(hillApproachTurn, Vector3.up) * outward * standoff;
            goal.y = transform.position.y;
            if (Horizontal(goal) < 1f)
                return Vector3.zero;
        }

        // Directly over or near it with no way to walk down.
        if (!hillWalkable && spot.y < transform.position.y - 1.2f && HillWayDown(spot, out Vector3 drop))
            return Flat(drop - transform.position);

        if (RouteToward(goal, out Vector3 dir, HillCornerReached))
        {
            // Unless the next step itself is over water (knocked off the line).
            if (!strict || !hillWalkable || DropsToWater(transform.position + dir * 0.3f))
                return ClearOfWater(dir);
            onRouteFrame = Time.frameCount;
            return dir;
        }

        return ClearOfWater(Flat(goal - transform.position));
    }

    // With no hill (a flag) only the spot itself will do.
    void TryHillBlitz(Hd2Hill hill, Vector3 spot, bool travel)
    {
        if (Time.time < hillBlitzAt || traveling || grinding || blitzPending || body == null || !body.isGrounded)
            return;
        if (meter == null || meter.Charges < 1f)
            return;

        hillBlitzAt = Time.time + 0.4f;
        float gap = Horizontal(spot);
        bool up = !hillWalkable && spot.y > transform.position.y + 1.2f;
        if (gap < BlitzRange - 0.3f && (up || gap > 7f))
        {
            if (TryBlitz(spot, null, 1f) || !up || hill == null)
                return;
            // That spot has no clear arc; any other on the same floor will do.
            for (int attempt = 0; attempt < 4; attempt++)
            {
                Vector3 at = hill.PointAt(Random.Range(-0.85f, 0.85f), Random.Range(-0.85f, 0.85f));
                if (!HillFloor(hill, at, out Vector3 floor))
                    continue;
                flightBlockedUntil = 0f;
                if (TryBlitz(floor, null, 1f))
                    return;
            }

            return;
        }

        // Crossing the map.
        if (travel && gap > 18f && moveDir.sqrMagnitude > 0.0001f)
            TryBlitz(BlitzLanding(moveDir, false), null, 1f);
    }

    bool OnFoughtHill(Transform other)
    {
        Hd2Hill hill = Hd2KingOfTheHill.Hill;
        return hill != null && hill.Contains(other.position) && Horizontal(hill.Center) <= 26f;
    }
}
