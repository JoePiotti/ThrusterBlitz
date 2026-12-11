using UnityEngine;

/// <summary>
/// Capture the Flag (Hd2EnemyBot). Each bot picks one job and looks again whenever a flag
/// changes hands:
///  - Carry: bring the enemy flag to our stand. With our own flag gone, wait beside the stand.
///  - Return: the two nearest bots go and touch our dropped flag.
///  - Steal: go and take the enemy flag, by one of the ways across the map.
///  - Chase: our flag is being carried off: the two nearest bots and the keeper hunt the
///    carrier. The rest keep after the enemy flag.
///  - Escort: keep near a teammate who has their flag.
///  - Defend: one bot stays around our stand.
/// Bots that set out around the same time take the same way across, so they arrive together.
/// A carrier holds the flag in its left hand and shoots with the right.
/// Walking uses the baked routes the hill uses (Hd2EnemyBotHill).
/// </summary>
public partial class Hd2EnemyBot
{
    enum FlagJob
    {
        Defend,
        Steal,
        Carry,
        Return,
        Chase,
        Escort
    }

    const float FlagPlanSeconds = 0.5f;
    // Already this close to their stand: finish the theft instead of turning back.
    const float FlagNearlyThere = 18f;
    const float FlagLaneSeconds = 25f;

    FlagJob flagJob;
    float flagPlanAt;
    int flagChangesSeen = -1;
    Vector3 flagSpot;
    float flagSpotUntil;
    bool flagLaneOn;
    Vector3 flagLane;

    // On an errand that a fight shouldn't slow down.
    bool FlagUrgent => Hd2CaptureTheFlag.Playing && (flagJob == FlagJob.Carry || flagJob == FlagJob.Return
        || flagJob == FlagJob.Chase || flagJob == FlagJob.Steal);

    /// <summary>The hand this bot carries a flag in. The gun in the other one keeps firing.</summary>
    public Transform FlagHand
    {
        get
        {
            Hd2DropShield shield = leftHand != null ? leftHand.GetComponentInChildren<Hd2DropShield>(false) : null;
            return leftHand != null && (shield == null || !shield.IsHeld) ? leftHand : rightHand;
        }
    }

    public Hd2GripHand FistOf(bool left) => left ? gripHandL : gripHandR;

    bool FlagGoal(out Vector3 spot)
    {
        spot = transform.position;
        Hd2Flag ours = Hd2CaptureTheFlag.FlagOf(team);
        Hd2Flag theirs = Hd2CaptureTheFlag.FlagOf(EnemyOf(team));
        if (ours == null || theirs == null)
            return false;

        int changes = ours.Changes + theirs.Changes;
        if (Time.time >= flagPlanAt || changes != flagChangesSeen)
        {
            flagPlanAt = Time.time + FlagPlanSeconds;
            flagChangesSeen = changes;
            FlagJob job = PickFlagJob(ours, theirs);
            if (job != flagJob)
            {
                flagSpotUntil = 0f;
                flagLaneOn = false;
                // Out with it and back home: not always by the same way.
                if (job == FlagJob.Steal && theirs.Now == Hd2Flag.State.Home || job == FlagJob.Carry)
                    PickFlagLane(ours, theirs);
            }

            flagJob = job;
        }

        switch (flagJob)
        {
            case FlagJob.Carry:
                spot = ours.Now == Hd2Flag.State.Home ? ours.Home : FlagPost(ours.Home, 2f, 5f);
                break;
            case FlagJob.Return:
                spot = ours.Position;
                break;
            case FlagJob.Steal:
                spot = theirs.Position;
                break;
            case FlagJob.Chase:
                spot = ours.Position;
                break;
            case FlagJob.Escort:
                spot = theirs.Position;
                break;
            default:
                spot = FlagPost(ours.Home, 3f, 9f);
                break;
        }

        if (flagLaneOn)
        {
            if (FlagLanePassed(ours, theirs))
                flagLaneOn = false;
            else
                spot = flagLane;
        }

        if (Time.time >= hillWalkableAt)
            CheckHillRoute(spot);
        return true;
    }

    FlagJob PickFlagJob(Hd2Flag ours, Hd2Flag theirs)
    {
        if (theirs.Carrier != null && theirs.Carrier == health)
            return FlagJob.Carry;

        bool keeper = true;
        for (int i = 0; i < active.Count; i++)
        {
            Hd2EnemyBot mate = active[i];
            if (mate == null || mate.team != team)
                continue;
            if (mate != this && (mate.spawnSlot < spawnSlot || mate.spawnSlot == spawnSlot && mate.GetInstanceID() < GetInstanceID()))
                keeper = false;
        }

        if (ours.Now == Hd2Flag.State.Dropped && FlagMatesNearer(ours.Position) < 2)
            return FlagJob.Return;
        if (theirs.Now == Hd2Flag.State.Dropped && FlagMatesNearer(theirs.Position) < 2)
            return FlagJob.Steal;

        bool mateHasIt = theirs.Now == Hd2Flag.State.Carried;
        if (ours.Now == Hd2Flag.State.Carried)
        {
            if (mateHasIt && !keeper && FlagMatesNearer(theirs.Position) < 2)
                return FlagJob.Escort;
            if (theirs.Now == Hd2Flag.State.Home && Horizontal(theirs.Home) < FlagNearlyThere)
                return FlagJob.Steal;
            if (keeper || FlagMatesNearer(ours.Position) < 2)
                return FlagJob.Chase;
            return mateHasIt ? FlagJob.Escort : FlagJob.Steal;
        }

        if (keeper)
            return FlagJob.Defend;
        return mateHasIt ? FlagJob.Escort : FlagJob.Steal;
    }

    // Living teammates closer to this place than this bot. The one standing on it (a carrier) counts.
    int FlagMatesNearer(Vector3 at)
    {
        float mine = (at - transform.position).sqrMagnitude;
        int nearer = 0;
        for (int i = 0; i < active.Count; i++)
        {
            Hd2EnemyBot mate = active[i];
            if (mate == null || mate == this || mate.team != team || mate.health == null || mate.health.IsDead)
                continue;
            if ((at - mate.transform.position).sqrMagnitude < mine)
                nearer++;
        }

        return nearer;
    }

    void PickFlagLane(Hd2Flag ours, Hd2Flag theirs)
    {
        var ways = Hd2CaptureTheFlag.Crossings;
        if (ways.Count < 2)
            return;
        // The same pick for everyone on this team who sets out in the same stretch of time.
        int stretch = Mathf.FloorToInt(Time.time / FlagLaneSeconds) * 2 + (team == Hd2Team.Red ? 1 : 0);
        flagLane = ways[Mathf.Abs((stretch * 7919 + 13) ^ (stretch >> 2)) % ways.Count];
        flagLaneOn = !FlagLanePassed(ours, theirs);
    }

    // Over the middle, counted along the line from one stand to the other.
    bool FlagLanePassed(Hd2Flag ours, Hd2Flag theirs)
    {
        Vector3 along = flagJob == FlagJob.Carry || theirs.Carrier == health ? Flat(ours.Home - theirs.Home) : Flat(theirs.Home - ours.Home);
        if (along.sqrMagnitude < 0.0001f)
            return true;
        return Vector3.Dot(transform.position - flagLane, along.normalized) > -2f;
    }

    // A place to stand near a flag stand. A new one every few seconds.
    Vector3 FlagPost(Vector3 stand, float near, float far)
    {
        if (Time.time < flagSpotUntil)
            return flagSpot;
        flagSpotUntil = Time.time + Random.Range(5f, 10f);
        flagSpot = stand;
        for (int attempt = 0; attempt < 10; attempt++)
        {
            Vector3 dir = Quaternion.AngleAxis(Random.Range(0f, 360f), Vector3.up) * Vector3.forward;
            if (!FloorBelow(stand + dir * Random.Range(near, far), out Vector3 floor) || Mathf.Abs(floor.y - stand.y) > 1.2f
                || StandingOnWater(floor) || OutsidePlay(floor) || !FitsAt(floor) || InOwnSpawnRoom(floor))
                continue;
            flagSpot = floor;
            break;
        }

        return flagSpot;
    }

    bool InOwnSpawnRoom(Vector3 at)
    {
        return Hd2SpawnField.Blocks(this, transform.position + Vector3.up, at + Vector3.up) || Horizontal2(at, HomePosition()) < 5f;
    }

    static float Horizontal2(Vector3 a, Vector3 b)
    {
        a.y = b.y = 0f;
        return (a - b).magnitude;
    }

    void TickFlag()
    {
        ReleaseGuns();
        if (!FlagGoal(out Vector3 spot))
        {
            moveDir = Vector3.zero;
            return;
        }

        bool posted = flagJob == FlagJob.Defend || flagJob == FlagJob.Carry && !FlagOursHome;
        float gap = Horizontal(spot);
        bool there = !flagLaneOn && (posted && gap < 1f || flagJob == FlagJob.Escort && gap < 3.5f);
        if (there)
        {
            // Look left and right around the way the enemy comes.
            moveDir = Vector3.zero;
            if (Time.time >= guardPostAt)
            {
                guardPostAt = Time.time + 5f;
                guardPost = EnemyBaseDirection(transform.position);
            }

            Face(Quaternion.AngleAxis(Mathf.Sin(Time.time * 0.9f + spawnSlot * 1.7f) * 85f, Vector3.up) * guardPost);
        }
        else
        {
            moveDir = TowardSpot(spot, spot, 3.5f, true);
            if (moveDir.sqrMagnitude > 0.0001f)
                Face(moveDir);
            if (!posted || gap > 7f)
                TryHillBlitz(null, spot, true);
        }

        AimAt(transform.position + Vector3.up * 1.2f + transform.forward * 8f, false);
    }

    bool FlagOursHome
    {
        get
        {
            Hd2Flag ours = Hd2CaptureTheFlag.FlagOf(team);
            return ours != null && ours.Now == Hd2Flag.State.Home;
        }
    }

    // Shooting, but the flag comes first: keep moving to it, dodging a little on the way.
    void FollowFlagWhileFighting()
    {
        if (!FlagGoal(out Vector3 spot))
            return;

        float gap = Horizontal(spot);
        if (flagJob == FlagJob.Defend && gap < 9f || flagJob == FlagJob.Escort && gap < 7f
            || flagJob == FlagJob.Carry && !FlagOursHome && gap < 4f)
            return;

        Vector3 to = TowardSpot(spot, spot, 3.5f, false);
        float push = flagJob == FlagJob.Carry ? 0.9f : 0.8f;
        moveDir = ClearOfWater(moveDir.sqrMagnitude > 0.0001f ? (to * push + moveDir.normalized * (1f - push)).normalized : to);
        TryHillBlitz(null, spot, flagJob == FlagJob.Carry);
    }

    // Whoever has our flag is worth more than anyone else in sight; a keeper watches the stand.
    bool OnFoughtFlag(Transform other)
    {
        Hd2Flag ours = Hd2CaptureTheFlag.FlagOf(team);
        if (ours == null)
            return false;
        if (ours.Carrier != null && ours.Carrier.transform == other)
            return true;
        return flagJob == FlagJob.Defend && Horizontal2(other.position, ours.Home) < 8f && Horizontal(ours.Home) < 26f;
    }
}
