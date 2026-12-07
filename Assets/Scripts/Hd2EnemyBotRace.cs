using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Payload Race routes and overwatch for bots (TickRace in Hd2EnemyBot).
///
/// Leaving base for their own cart, by where the cart is along its rail:
///  - turn 4 to turn 6: grind the yellow side rail out of base, then blitz onto their rail
///    at turn 4 and ride up behind the cart;
///  - past turn 6 up to road 10: ride their rail to turn 2, then blitz across to the road
///    10 stretch of the same rail, ride back toward the cart and blitz over it to board
///    from behind;
///  - past road 10: walk straight to it (the track has looped back near base), no rails.
/// Leaving base to attack the enemy cart: never the yellow rail. Ride their own rail to
/// turn 2, blitz across to the enemy rail and ride toward the enemy cart.
///
/// Overwatch: with their own cart up (two teammates riding) and the enemy cart down (no
/// enemy riding it), attackers fetch a better weapon if they only have pistols, then take
/// high ground near the enemy cart and shoot whoever tries to push it.
/// </summary>
public partial class Hd2EnemyBot
{
    enum LegKind
    {
        Walk,       // On foot to a point.
        Ride,       // Grind a rail to a distance along it.
        Hop,        // Blitz onto a rail at a distance along it.
        OverCart    // Riding toward a cart's nose: blitz over it to land behind its tail.
    }

    struct RaceLeg
    {
        public LegKind kind;
        public Hd2GrindRail rail;
        public float along;
        public float sign;
        public Vector3 point;
    }

    const float RaceLegTimeout = 20f;

    /// <summary>Log each bot's planned route and progress to the console (testing).</summary>
    public static bool LogRaceRoutes;

    void RouteLog(string what)
    {
        if (LogRaceRoutes)
            Debug.Log("[route] " + name + " " + what + " pos=" + transform.position.ToString("F0") + " | " + RaceRouteText);
    }
    const float OverwatchSearch = 20f;
    const float OverwatchRise = 1.5f;
    const float WeaponSearch = 45f;

    readonly List<RaceLeg> raceRoute = new List<RaceLeg>();
    int raceLeg;
    float raceLegSince;
    Hd2Payload raceRouteCart;
    bool raceRoutePlanned;
    bool raceDirect;
    bool overCartLaunched;
    Vector3 overwatchSpot;
    bool hasOverwatchSpot;
    float overwatchSpotAt;

    static readonly Collider[] overwatchHits = new Collider[64];

    // ---------------------------------------------------------------- map knowledge

    // Distance along a team's rail of a named track piece ("turn 4", "road 10"), measured
    // from the piece under map/<Team> Side/Track. Falls back to the layout as built.
    static float Mark(Hd2Payload cart, string piece, float fallback)
    {
        if (cart == null || cart.rail == null)
            return fallback;
        GameObject map = GameObject.Find("map");
        Transform track = map != null ? map.transform.Find(cart.team + " Side/Track") : null;
        Transform marker = track != null ? track.Find(piece) : null;
        return marker != null ? cart.rail.DistanceAlong(marker.position) : fallback;
    }

    static readonly Dictionary<Hd2Team, Bounds> baseBounds = new Dictionary<Hd2Team, Bounds>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetRaceStatics()
    {
        baseBounds.Clear();
    }

    // The team's base (map/<Team> Side/Base), a little enlarged.
    bool AtOwnBase()
    {
        if (!baseBounds.TryGetValue(team, out Bounds box))
        {
            GameObject map = GameObject.Find("map");
            Transform root = map != null ? map.transform.Find(team + " Side/Base") : null;
            box = new Bounds(Vector3.zero, Vector3.zero);
            if (root != null)
            {
                bool first = true;
                foreach (var r in root.GetComponentsInChildren<Renderer>())
                {
                    if (first) { box = r.bounds; first = false; }
                    else box.Encapsulate(r.bounds);
                }
                box.Expand(new Vector3(4f, 20f, 4f));
            }
            baseBounds[team] = box;
        }
        if (box.size.sqrMagnitude < 0.01f)
            return false;
        Vector3 p = transform.position;
        return p.x > box.min.x && p.x < box.max.x && p.z > box.min.z && p.z < box.max.z;
    }

    // The yellow side rail out of this team's base: the nearest rail no cart runs on.
    Hd2GrindRail YellowRail(Hd2Payload mine)
    {
        Hd2GrindRail best = null;
        float bestGap = 45f;
        Vector3 home = mine.rail.PointAlong(0f);
        foreach (var rail in FindObjectsByType<Hd2GrindRail>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (rail == null || rail.length < 5f || Hd2Payload.OnRail(rail) != null)
                continue;
            float gap = Mathf.Min(FlatDistance(rail.PointAlong(0f), home), FlatDistance(rail.PointAlong(rail.length), home));
            if (gap < bestGap)
            {
                bestGap = gap;
                best = rail;
            }
        }
        return best;
    }

    // ---------------------------------------------------------------- planning

    void ClearRaceRoute()
    {
        raceRoute.Clear();
        raceLeg = 0;
        raceDirect = false;
        overCartLaunched = false;
    }

    void AddLeg(LegKind kind, Hd2GrindRail rail, float along, float sign)
    {
        raceRoute.Add(new RaceLeg { kind = kind, rail = rail, along = along, sign = sign });
    }

    void PlanRaceRoute(Hd2Payload mine, Hd2Payload theirs, Hd2Payload cart)
    {
        ClearRaceRoute();
        raceRouteCart = cart;
        raceLegSince = Time.time;
        if (mine == null || mine.rail == null || cart == null || cart.rail == null)
            return;

        float turn2 = Mark(mine, "turn 2", 43f);
        float turn4 = Mark(mine, "turn 4", 95f);
        float turn6 = Mark(mine, "turn 6", 150f);
        float road10 = Mark(mine, "road 10", 193f);
        cart.RailSpan(out float tail, out float nose);

        if (cart == mine)
        {
            if (nose >= turn4 && nose <= turn6)
            {
                Hd2GrindRail yellow = YellowRail(mine);
                if (yellow == null)
                    return;
                // Ride from the end nearer base to the far end, hopping just before it.
                Vector3 me = transform.position;
                bool startAtZero = FlatDistance(yellow.PointAlong(0f), me) <= FlatDistance(yellow.PointAlong(yellow.length), me);
                float sign = startAtZero ? 1f : -1f;
                float far = startAtZero ? yellow.length - 2.5f : 2.5f;
                AddLeg(LegKind.Ride, yellow, far, sign);
                AddLeg(LegKind.Hop, mine.rail, Mathf.Min(turn4, tail - 1.5f), 1f);
            }
            else if (nose > turn6 && nose <= road10)
            {
                AddLeg(LegKind.Ride, mine.rail, turn2, 1f);
                // The stretch of road 10 beside turn 2 (the track doubles back past it).
                float across = NearestAlong(mine.rail, mine.rail.PointAlong(turn2), road10, mine.rail.length);
                AddLeg(LegKind.Hop, mine.rail, across, -1f);
                AddLeg(LegKind.OverCart, mine.rail, 0f, -1f);
            }
            else if (nose > road10)
            {
                raceDirect = true;
            }
            return;
        }

        // Attacking: own rail to turn 2 (on foot if our own cart sits on that stretch),
        // then across to the enemy rail, toward the enemy cart.
        mine.RailSpan(out float myTail, out float myNose);
        float here = mine.rail.DistanceAlong(transform.position);
        bool ownCartInWay = myNose > here && myTail < turn2 + 1f;
        if (ownCartInWay)
            raceRoute.Add(new RaceLeg { kind = LegKind.Walk, point = mine.rail.PointAlong(turn2) });
        else
            AddLeg(LegKind.Ride, mine.rail, turn2, 1f);

        float landing = theirs.rail.DistanceAlong(mine.rail.PointAlong(turn2));
        if (landing >= tail - 2f && landing <= nose + 2f)
        {
            // The enemy cart is right there: land behind it and ride into its tail.
            AddLeg(LegKind.Hop, theirs.rail, Mathf.Max(0f, tail - 2f), 1f);
            return;
        }
        float toward = nose < landing ? -1f : 1f;
        AddLeg(LegKind.Hop, theirs.rail, landing, toward);
        if (toward < 0f)
            AddLeg(LegKind.OverCart, theirs.rail, 0f, -1f);
    }

    // The distance in [from, to] along rail nearest to point.
    static float NearestAlong(Hd2GrindRail rail, Vector3 point, float from, float to)
    {
        float best = from;
        float bestGap = float.MaxValue;
        for (float d = from; d <= to; d += 1f)
        {
            float gap = FlatDistance(rail.PointAlong(d), point);
            if (gap < bestGap)
            {
                bestGap = gap;
                best = d;
            }
        }
        return best;
    }

    /// <summary>The planned route as text, for testing.</summary>
    public string RaceRouteText
    {
        get
        {
            if (raceDirect)
                return "direct";
            var text = new System.Text.StringBuilder();
            for (int i = 0; i < raceRoute.Count; i++)
            {
                RaceLeg leg = raceRoute[i];
                text.Append(i == raceLeg ? "[" : "").Append(leg.kind).Append(' ')
                    .Append(leg.rail != null ? leg.rail.transform.parent.name + "/" + leg.rail.name + "@" + leg.along.ToString("F0") : leg.point.ToString("F0"))
                    .Append(i == raceLeg ? "] " : " ");
            }
            return text.ToString();
        }
    }

    // ---------------------------------------------------------------- following

    /// <summary>
    /// Plans a route when leaving base and follows it. True while the route is steering
    /// this bot (TickRace then leaves movement alone).
    /// </summary>
    bool FollowRaceRoute(Hd2Payload mine, Hd2Payload theirs, Hd2Payload cart)
    {
        if (cart != raceRouteCart)
        {
            ClearRaceRoute();
            raceRouteCart = cart;
            raceRoutePlanned = false;
        }

        bool atBase = AtOwnBase();
        if (atBase && !raceRoutePlanned && !Hd2SpawnField.Locked)
        {
            PlanRaceRoute(mine, theirs, cart);
            raceRoutePlanned = true;
            RouteLog("planned for " + cart.team + " cart");
        }
        else if (!atBase && raceRoute.Count == 0)
        {
            raceRoutePlanned = false;
        }

        if (raceLeg >= raceRoute.Count)
        {
            if (raceRoute.Count > 0)
            {
                RouteLog("finished");
                // Done: carry on riding the cart's rail the usual way.
                ClearRaceRoute();
                payloadRailRide = grinding && grindRail == cart.rail;
            }
            return false;
        }

        if (Time.time - raceLegSince > RaceLegTimeout)
        {
            RouteLog("timed out");
            ClearRaceRoute();
            return false;
        }

        RaceLeg leg = raceRoute[raceLeg];
        bool done;
        switch (leg.kind)
        {
            case LegKind.Walk: done = WalkLeg(leg.point); break;
            case LegKind.Ride: done = RideLeg(leg); break;
            case LegKind.Hop: done = HopLeg(leg); break;
            default: done = OverCartLeg(leg, cart); break;
        }

        if (done)
        {
            raceLeg++;
            raceLegSince = Time.time;
            RouteLog("leg done");
        }
        return raceRoute.Count > 0;
    }

    bool WalkLeg(Vector3 point)
    {
        if (Horizontal(point) < 1.5f)
            return true;
        moveDir = ClearOfWater(Flat(point - transform.position));
        if (WallAhead(1.6f, out Vector3 away) && moveDir.sqrMagnitude > 0.0001f)
            moveDir = Vector3.Slerp(moveDir, away, 0.5f).normalized;
        return false;
    }

    bool RideLeg(RaceLeg leg)
    {
        if (grinding && grindRail == leg.rail)
        {
            grindSign = leg.sign;
            moveDir = Vector3.zero;
            return leg.sign > 0f ? grindDistance >= leg.along - 0.5f : grindDistance <= leg.along + 0.5f;
        }
        if (traveling || blitzPending)
        {
            moveDir = Vector3.zero;
            return false;
        }
        // Already at the end of the stretch (the rail ran out under us).
        if (Horizontal(leg.rail.PointAlong(leg.along)) < 2f)
            return true;

        // Get on: blitz to the nearest point of the rail, or walk there.
        float along = leg.rail.DistanceAlong(transform.position);
        Vector3 mount = leg.rail.PointAlong(along);
        float gap = Horizontal(mount);
        if (gap >= 0.8f && gap <= BlitzRange && TryBlitz(mount, leg.rail, leg.sign))
        {
            moveDir = Vector3.zero;
            return false;
        }
        if (gap >= 0.8f)
        {
            moveDir = ClearOfWater(Flat(mount - transform.position));
            return false;
        }
        grinding = true;
        grindRail = leg.rail;
        grindDistance = along;
        grindSign = leg.sign;
        moveDir = Vector3.zero;
        smoothedMove = Vector3.zero;
        if (body != null)
            body.enabled = false;
        return false;
    }

    bool HopLeg(RaceLeg leg)
    {
        moveDir = Vector3.zero;
        // Done once landed and grinding on the new rail.
        if (traveling || blitzPending)
            return false;
        if (grinding && grindRail == leg.rail && Mathf.Abs(grindDistance - leg.along) < 6f)
            return true;
        Vector3 landing = leg.rail.PointAlong(Mathf.Clamp(leg.along, 0f, leg.rail.length));
        if (Horizontal(landing) > BlitzRange)
        {
            if (grinding)
                DismountRail();
            moveDir = ClearOfWater(Flat(landing - transform.position));
            return false;
        }
        TryBlitz(landing, leg.rail, leg.sign);
        return false;
    }

    // Riding toward the cart's nose: once close, blitz over it to land behind its tail,
    // still on the rail, and ride into it to board.
    bool OverCartLeg(RaceLeg leg, Hd2Payload cart)
    {
        moveDir = Vector3.zero;
        if (traveling || blitzPending)
            return false;
        if (overCartLaunched)
            return true;
        Hd2Payload target = Hd2Payload.OnRail(leg.rail);
        if (target == null)
            return true;
        target.RailSpan(out float tail, out float nose);
        if (!grinding || grindRail != leg.rail)
            return true;
        grindSign = -1f;
        if (grindDistance - nose > 6f)
            return false;
        if (meter != null && !meter.TrySpend())
        {
            // No thrust: get off before the nose and walk round as usual.
            DismountRail();
            return true;
        }
        BeginTravel(leg.rail.PointAlong(Mathf.Max(0f, tail - 2f)), leg.rail, 1f);
        overCartLaunched = true;
        return false;
    }

    // ---------------------------------------------------------------- overwatch

    bool HasBetterGun()
    {
        return rightHand != null && rightHand.GetComponentInChildren<Hd2Pistol>(true) == null;
    }

    /// <summary>
    /// Our cart is up and theirs is down: arm up, then hold high ground near their cart.
    /// True while steering this bot.
    /// </summary>
    bool TickOverwatch(Hd2Payload theirs)
    {
        if (traveling || blitzPending)
        {
            moveDir = Vector3.zero;
            return true;
        }
        if (grinding)
            DismountRail();

        if (!HasBetterGun() && FindWeapon(WeaponSearch, out Component pickup))
        {
            // GrabNearbyWeapon takes it once in reach.
            Vector3 at = PickupPoint(pickup);
            float gap = Horizontal(at);
            moveDir = ClearOfWater(Flat(at - transform.position));
            if (gap > 7f && gap < BlitzRange && FloorBelow(at, out Vector3 floor))
                TryBlitz(floor, null, 1f);
            return true;
        }

        if (!hasOverwatchSpot || Time.time >= overwatchSpotAt)
        {
            overwatchSpotAt = Time.time + 4f;
            hasOverwatchSpot = FindHighGround(theirs, out overwatchSpot);
        }
        if (!hasOverwatchSpot)
            return false;

        float spotGap = Horizontal(overwatchSpot);
        bool up = transform.position.y > overwatchSpot.y - 0.4f;
        if (spotGap < 1f && up)
        {
            moveDir = Vector3.zero;
            return true;
        }
        if (spotGap <= BlitzRange && TryBlitz(overwatchSpot, null, 1f))
        {
            moveDir = Vector3.zero;
            return true;
        }
        moveDir = ClearOfWater(Flat(overwatchSpot - transform.position));
        if (WallAhead(1.6f, out Vector3 away) && moveDir.sqrMagnitude > 0.0001f)
            moveDir = Vector3.Slerp(moveDir, away, 0.5f).normalized;
        return true;
    }

    // The highest platform top near the cart that stands well above it.
    bool FindHighGround(Hd2Payload cart, out Vector3 spot)
    {
        spot = Vector3.zero;
        Vector3 centre = cart.transform.position;
        int count = Physics.OverlapSphereNonAlloc(centre, OverwatchSearch, overwatchHits, ~0, QueryTriggerInteraction.Ignore);
        float bestScore = float.MinValue;
        bool found = false;
        for (int i = 0; i < count; i++)
        {
            Collider collider = overwatchHits[i];
            overwatchHits[i] = null;
            if (collider == null || !IsPlatform(collider))
                continue;
            Bounds box = collider.bounds;
            if (box.max.y < centre.y + OverwatchRise || box.size.x < 1f || box.size.z < 1f)
                continue;
            Vector3 stand = new Vector3(
                Mathf.Clamp(centre.x, box.min.x + 0.5f, box.max.x - 0.5f),
                box.max.y,
                Mathf.Clamp(centre.z, box.min.z + 0.5f, box.max.z - 0.5f));
            if (StandingOnWater(stand) || OutsidePlay(stand))
                continue;
            // Higher is better; nearer the cart breaks ties.
            float score = box.max.y - FlatDistance(stand, centre) * 0.1f;
            if (score > bestScore)
            {
                bestScore = score;
                spot = stand;
                found = true;
            }
        }
        return found;
    }
}
