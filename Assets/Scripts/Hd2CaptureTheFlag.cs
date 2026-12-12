using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// Capture the Flag. The match, clock, base gates, lead lines and winner come from
/// Hd2ControlPoint; the flags are the map's two Hd2Flag objects, one per team.
///  - Take the enemy flag, on its stand or lying on the ground, into a hand like a weapon
///    pickup: by touching it, or with that hand's Reload button if the pickup setting asks.
///    That hand's gun is away meanwhile; firing with that hand drops the flag and brings it back.
///  - Bring it to your own stand to score. Your own flag has to be on that stand.
///  - A carrier who dies drops it where they were. Its own team sends it home by walking into it.
///    Left alone it goes home after ReturnSeconds.
///  - A flag that lands in water or lava, or off the map, goes home at once.
///  - A flag can't be taken into a spawn room, where the enemy can't follow: it stays outside
///    the shield.
///  - First to CapturesToWin, or the leader when the clock runs out (even is a draw).
/// Markers over the flags show through walls, with what to do about each.
/// Offline only so far: online rooms don't share the flags or the score.
///
/// Announcer lines for a flag being taken, dropped or returned play when the clips exist in
/// Resources/Audio (RedFlagTaken, BlueFlagTaken, RedFlagDropped, BlueFlagDropped,
/// RedFlagReturned, BlueFlagReturned). Until then a chime stands in.
/// </summary>
[DefaultExecutionOrder(100)]
public class Hd2CaptureTheFlag : Hd2ControlPoint
{
    public const int CapturesToWin = 5;
    public const float FlagMatchSeconds = 900f;
    public const float ReturnSeconds = 30f;

    const float TouchRadius = 1.3f;
    const float TouchHeight = 2.2f;
    const float StandRadius = 1.6f;

    static readonly Color RedColor = new Color(1f, 0.16f, 0.12f);
    static readonly Color BlueColor = new Color(0.16f, 0.45f, 1f);

    static Hd2CaptureTheFlag current;

    public static bool Playing => current != null && current.isActiveAndEnabled && current.red != null && current.blue != null;

    /// <summary>A team's own flag (null outside this mode).</summary>
    public static Hd2Flag FlagOf(Hd2Team team)
    {
        if (!Playing)
            return null;
        return team == Hd2Team.Red ? current.red : team == Hd2Team.Blue ? current.blue : null;
    }

    /// <summary>Ways across the middle of the map for bots to pick from. Empty with no baked routes.</summary>
    public static IReadOnlyList<Vector3> Crossings => current != null ? current.crossings : none;
    static readonly List<Vector3> none = new List<Vector3>();

    readonly List<Vector3> crossings = new List<Vector3>();
    readonly Dictionary<Hd2Health, Vector3> lastFeet = new Dictionary<Hd2Health, Vector3>();
    Hd2Health[] fighters = new Hd2Health[0];
    float fightersAt;
    Hd2Flag red;
    Hd2Flag blue;
    Hd2SpawnField[] shields = new Hd2SpawnField[0];
    bool warned;
    Hd2WorldMarker redMark;
    Hd2WorldMarker blueMark;
    Hd2WorldMarker standMark;
    AudioSource chime;
    AudioClip goodChime;
    AudioClip badChime;
    readonly List<AudioClip> lines = new List<AudioClip>();

    protected override int GoalPoints => CapturesToWin;
    protected override float LengthSeconds => FlagMatchSeconds;
    // Points come from captures, not from time.
    protected override Hd2Team ScoringTeam() => Hd2Team.None;

    static Hd2Team Other(Hd2Team team)
    {
        return team == Hd2Team.Red ? Hd2Team.Blue : Hd2Team.Red;
    }

    void Update()
    {
        if (current != this)
            SetUp();
        if (red == null || blue == null)
            return;

        if (!Decided && GatesOpen)
        {
            FindFighters();
            Tick(red);
            if (!Decided)
                Tick(blue);
            RememberFeet();
        }

        if (!Decided)
            warned = Hd2TimeWarning.Tick(warned, TimeLeft);
        PumpLines();
        PlaceMarkers();
    }

    void SetUp()
    {
        current = this;
        foreach (Hd2Flag flag in FindObjectsByType<Hd2Flag>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (flag.team == Hd2Team.Red)
                red = flag;
            else if (flag.team == Hd2Team.Blue)
                blue = flag;
        }

        if (red == null || blue == null)
        {
            Debug.LogWarning("Capture the Flag: the map needs a red and a blue Hd2Flag");
            return;
        }

        red.Fell += OnFell;
        blue.Fell += OnFell;
        shields = FindObjectsByType<Hd2SpawnField>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        redMark = new Hd2WorldMarker("Red Flag Marker");
        blueMark = new Hd2WorldMarker("Blue Flag Marker");
        standMark = new Hd2WorldMarker("Flag Stand Marker");
        chime = gameObject.AddComponent<AudioSource>();
        Hd2Audio.Route(chime, Hd2Audio.Channel.Announcer);
        chime.playOnAwake = false;
        chime.spatialBlend = 0f;
        goodChime = Resources.Load<AudioClip>("Audio/PickupChime");
        badChime = Resources.Load<AudioClip>("Audio/DropShieldEnd");
        FindCrossings();
    }

    void FindFighters()
    {
        if (Time.time < fightersAt)
            return;
        fightersAt = Time.time + 0.5f;
        fighters = FindObjectsByType<Hd2Health>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
    }

    // ---------------------------------------------------------------- rules

    void Tick(Hd2Flag flag)
    {
        switch (flag.Now)
        {
            case Hd2Flag.State.Carried:
                TickCarried(flag);
                break;
            case Hd2Flag.State.Dropped:
                if (flag.Lost || Time.time - flag.DroppedAt >= ReturnSeconds)
                    Return(flag, null);
                else
                    TickTouch(flag);
                break;
            default:
                TickTouch(flag);
                break;
        }
    }

    void TickCarried(Hd2Flag flag)
    {
        Hd2Health carrier = flag.Carrier;
        // Left the match, or switched to the flag's own team.
        if (carrier == null || !carrier.isActiveAndEnabled || carrier.IsDead || Hd2SpawnField.TeamOf(carrier) != Other(flag.team))
        {
            flag.Drop(carrier != null ? Hd2Flag.FeetOf(carrier) : flag.transform.position);
            OnFell(flag);
            return;
        }

        Vector3 feet = Hd2Flag.FeetOf(carrier);
        if (InSpawnRoom(feet, carrier, out Vector3 outside))
        {
            flag.Drop(outside);
            OnFell(flag);
            return;
        }

        Hd2Flag own = flag.team == Hd2Team.Red ? blue : red;
        if (own.Now != Hd2Flag.State.Home || !Touches(carrier, own.Home, StandRadius))
            return;

        Hd2Team scorer = own.team;
        flag.GoHome();
        Hd2MatchStats.AddScore(carrier, Hd2MatchStats.CapturePoints);
        lines.Clear();
        Play(Resources.Load<AudioClip>(scorer == Hd2Team.Red ? "Audio/RedTeamScores" : "Audio/BlueTeamScores"));
        Award(scorer);
    }

    void TickTouch(Hd2Flag flag)
    {
        Hd2Health taker = null;
        Transform takerHand = null;
        float nearest = float.MaxValue;
        for (int i = 0; i < fighters.Length; i++)
        {
            Hd2Health fighter = fighters[i];
            if (fighter == null || !fighter.isActiveAndEnabled || fighter.IsDead)
                continue;
            Hd2Team side = Hd2SpawnField.TeamOf(fighter);
            if (side == Hd2Team.None)
                continue;
            if (side == flag.team)
            {
                // Its own team only has something to do when it is lying around.
                if (flag.Now != Hd2Flag.State.Dropped || !Touches(fighter, flag.transform.position, TouchRadius))
                    continue;
                Return(flag, fighter);
                return;
            }

            Transform hand = TakingHand(flag, fighter);
            if (hand == null || InSpawnRoom(Hd2Flag.FeetOf(fighter), fighter, out _))
                continue;
            float gap = (fighter.transform.position - flag.transform.position).sqrMagnitude;
            if (gap >= nearest)
                continue;
            nearest = gap;
            taker = fighter;
            takerHand = hand;
        }

        if (taker == null)
            return;
        bool fromStand = flag.Now == Hd2Flag.State.Home;
        flag.Take(taker, takerHand);
        Hd2Pistol.PulseEquip(takerHand);
        // Picking it up again after a fight isn't news: a chime does.
        Announce(flag, fromStand ? "Taken" : "PickedUp", flag.team != LocalTeam);
    }

    // The hand this fighter takes the flag with now, or null.
    Transform TakingHand(Hd2Flag flag, Hd2Health fighter)
    {
        if (fighter.TryGetComponent(out Hd2Locomotion player))
        {
            if (player.Spectating)
                return null;
            // Both are asked every frame: each keeps track of where that hand was.
            bool byRight = flag.WantedBy(player.Hand(false), false);
            bool byLeft = flag.WantedBy(player.Hand(true), true);
            return byRight ? player.Hand(false) : byLeft ? player.Hand(true) : null;
        }

        return Touches(fighter, flag.transform.position, TouchRadius) && fighter.TryGetComponent(out Hd2EnemyBot bot)
            ? bot.FlagHand : null;
    }

    void Return(Hd2Flag flag, Hd2Health by)
    {
        flag.GoHome();
        if (by != null)
            Hd2MatchStats.AddScore(by, Hd2MatchStats.FlagReturnPoints);
        Announce(flag, "Returned", flag.team == LocalTeam);
    }

    void OnFell(Hd2Flag flag)
    {
        if (!Decided)
            Announce(flag, "Dropped", flag.team == LocalTeam);
    }

    // A blitz can cross the flag between two frames, so the whole step counts.
    bool Touches(Hd2Health fighter, Vector3 at, float radius)
    {
        Vector3 to = Hd2Flag.FeetOf(fighter);
        Vector3 from = to;
        // Too far for one step: a respawn or teleport.
        if (lastFeet.TryGetValue(fighter, out Vector3 last) && (last - to).sqrMagnitude < 9f)
            from = last;
        Vector3 step = to - from;
        float t = step.sqrMagnitude < 0.0001f ? 1f : Mathf.Clamp01(Vector3.Dot(at - from, step) / step.sqrMagnitude);
        Vector3 off = from + step * t - at;
        float height = off.y;
        off.y = 0f;
        return Mathf.Abs(height) < TouchHeight && off.sqrMagnitude < radius * radius;
    }

    void RememberFeet()
    {
        for (int i = 0; i < fighters.Length; i++)
        {
            if (fighters[i] != null)
                lastFeet[fighters[i]] = Hd2Flag.FeetOf(fighters[i]);
        }
    }

    /// <summary>Behind this team's own base shield, where a carried flag can't go.</summary>
    public static bool InSpawnRoomOf(Hd2Team team, Vector3 feet)
    {
        return Playing && current.InSpawnRoom(feet, team, out _);
    }

    // Behind this fighter's own base shield, and the nearest place just outside it.
    bool InSpawnRoom(Vector3 feet, Component body, out Vector3 outside)
    {
        return InSpawnRoom(feet, Hd2SpawnField.TeamOf(body), out outside);
    }

    // A shield only speaks for the strip straight behind its face. A room can have a door in
    // more than one wall (Roswell's base has three): standing in front of any of them is out
    // in the open, even where the plane of another door, far off, would count it behind.
    // Out by the nearest door.
    bool InSpawnRoom(Vector3 feet, Hd2Team side, out Vector3 outside)
    {
        outside = feet;
        bool inside = false;
        float nearest = float.MaxValue;
        for (int i = 0; i < shields.Length; i++)
        {
            Hd2SpawnField shield = shields[i];
            if (shield == null || shield.team != side)
                continue;
            Collider shape = ActiveShape(shield);
            if (shape == null)
                continue;
            Vector3 outward = shield.Outward;
            float depth = Vector3.Dot(feet - shield.transform.position, outward);
            Vector3 onShield = feet - outward * depth;
            Bounds face = shape.bounds;
            face.Expand(2f);
            if (!face.Contains(onShield))
                continue;
            if (!shield.IsInside(feet))
                return false;
            if (-depth >= nearest)
                continue;
            nearest = -depth;
            outside = onShield + outward * 1f;
            inside = true;
        }

        return inside;
    }

    /// <summary>Places just outside this team's base shields, for a carrier to go round by.</summary>
    public static void OutsideSpawnRoom(Hd2Team team, List<Vector3> into)
    {
        into.Clear();
        if (!Playing)
            return;
        for (int i = 0; i < current.shields.Length; i++)
        {
            Hd2SpawnField shield = current.shields[i];
            if (shield == null || shield.team != team || ActiveShape(shield) == null)
                continue;
            into.Add(shield.transform.position + shield.Outward * 3f);
            into.Add(shield.transform.position + shield.Outward * 6f);
        }
    }

    // A shield can keep a switched-off collider beside the working one, with no size to measure.
    static Collider ActiveShape(Hd2SpawnField shield)
    {
        foreach (Collider shape in shield.GetComponents<Collider>())
        {
            if (shape.enabled)
                return shape;
        }

        return null;
    }

    // ---------------------------------------------------------------- announcer

    static Hd2Team LocalTeam
    {
        get
        {
            Hd2Locomotion player = Hd2Locomotion.InScene;
            return player != null ? player.team : Hd2Team.None;
        }
    }

    void Announce(Hd2Flag flag, string what, bool good)
    {
        AudioClip line = Resources.Load<AudioClip>("Audio/" + (flag.team == Hd2Team.Red ? "RedFlag" : "BlueFlag") + what);
        if (line != null)
        {
            // Old news about the same flags isn't worth catching up on.
            if (lines.Count > 1)
                lines.RemoveAt(0);
            lines.Add(line);
            return;
        }

        AudioClip sound = good ? goodChime : badChime;
        if (chime != null && sound != null)
            chime.PlayOneShot(sound);
    }

    void PumpLines()
    {
        if (Decided)
            lines.Clear();
        else if (lines.Count > 0 && Say(lines[0]))
            lines.RemoveAt(0);
    }

    // ---------------------------------------------------------------- markers and HUD

    /// <summary>The line over the match clock, or null.</summary>
    public static string HudNote
    {
        get
        {
            if (!Playing || Decided)
                return null;
            Hd2Team side = LocalTeam;
            Hd2Flag ours = FlagOf(side);
            if (ours == null)
                return null;
            Hd2Flag theirs = FlagOf(Other(side));
            bool carrying = theirs.Carrier != null && theirs.Carrier.GetComponent<Hd2Locomotion>() != null;
            if (carrying)
                return ours.Now == Hd2Flag.State.Home ? "You have the flag" : "Get your flag back first";
            if (ours.Now == Hd2Flag.State.Carried)
                return "Your flag is taken";
            return ours.Now == Hd2Flag.State.Dropped ? "Your flag is down" : null;
        }
    }

    static Color ColorOf(Hd2Team team)
    {
        return team == Hd2Team.Red ? RedColor : BlueColor;
    }

    void PlaceMarkers()
    {
        Camera view = Camera.main;
        Transform eyes = view != null ? view.transform : null;
        Hd2Team side = LocalTeam;
        Hd2Flag ours = side == Hd2Team.Red ? red : side == Hd2Team.Blue ? blue : null;
        if (eyes == null || Decided || ours == null)
        {
            redMark.Hide();
            blueMark.Hide();
            standMark.Hide();
            return;
        }

        Hd2Flag theirs = ours == red ? blue : red;
        bool carrying = theirs.Carrier != null && theirs.Carrier.GetComponent<Hd2Locomotion>() != null;
        Mark(ours == red ? redMark : blueMark, ours, eyes, ours.Now != Hd2Flag.State.Home,
            ours.Now == Hd2Flag.State.Dropped ? "RETURN" : "KILL");
        Mark(ours == red ? blueMark : redMark, theirs, eyes, !carrying,
            theirs.Now == Hd2Flag.State.Carried ? "ESCORT" : "TAKE");
        standMark.Place(carrying && ours.Now == Hd2Flag.State.Home, eyes, ours.Home + Vector3.up * 2.4f, ColorOf(side), "SCORE", -1);
    }

    void Mark(Hd2WorldMarker mark, Hd2Flag flag, Transform eyes, bool show, string title)
    {
        int left = flag.Now == Hd2Flag.State.Dropped
            ? Mathf.Max(0, Mathf.CeilToInt(ReturnSeconds - (Time.time - flag.DroppedAt)))
            : -1;
        float height = flag.Now == Hd2Flag.State.Carried ? 3.1f : 2.6f;
        mark.Place(show, eyes, flag.Position + Vector3.up * height, ColorOf(flag.team), title, left);
    }

    // ---------------------------------------------------------------- ways across for bots

    // Looks along the line halfway between the stands for floors a bot can walk over on the
    // way from one stand to the other without a long detour.
    void FindCrossings()
    {
        crossings.Clear();
        if (!Hd2BotNav.Ready(gameObject.scene)
            || !Hd2BotNav.Snap(red.Home, out Vector3 from) || !Hd2BotNav.Snap(blue.Home, out Vector3 to))
            return;
        var path = new NavMeshPath();
        float direct = PathLength(path, from, to);
        if (direct <= 0f)
            return;

        Vector3 middle = (red.Home + blue.Home) * 0.5f;
        Vector3 across = Vector3.Cross(Vector3.up, blue.Home - red.Home);
        across.y = 0f;
        across.Normalize();
        for (float side = -40f; side <= 40f; side += 4f)
        {
            for (float up = -4f; up <= 8f; up += 2f)
            {
                Vector3 at = middle + across * side + Vector3.up * up;
                if (!NavMesh.SamplePosition(at, out NavMeshHit hit, 1.2f, NavMesh.AllAreas) || Near(hit.position))
                    continue;
                float first = PathLength(path, from, hit.position);
                float second = first > 0f ? PathLength(path, hit.position, to) : 0f;
                if (second > 0f && first + second < direct * 1.4f)
                    crossings.Add(hit.position);
            }
        }
    }

    bool Near(Vector3 point)
    {
        for (int i = 0; i < crossings.Count; i++)
        {
            if ((crossings[i] - point).sqrMagnitude < 25f)
                return true;
        }

        return false;
    }

    static float PathLength(NavMeshPath path, Vector3 from, Vector3 to)
    {
        if (!NavMesh.CalculatePath(from, to, NavMesh.AllAreas, path) || path.status != NavMeshPathStatus.PathComplete)
            return 0f;
        Vector3[] corners = path.corners;
        float length = 0f;
        for (int i = 1; i < corners.Length; i++)
            length += Vector3.Distance(corners[i - 1], corners[i]);
        return length;
    }
}
