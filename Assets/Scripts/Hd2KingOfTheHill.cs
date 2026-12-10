using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// King of the Hill: Control Point with a moving area instead of a button. The match, clock,
/// base gates, lead lines and winner all come from Hd2ControlPoint.
///  - A team scores one point each second while it is the only one with living fighters inside
///    the hill. With both teams inside nobody scores.
///  - The hill moves every HillSeconds. For the last WarnSeconds its walls throb, and the next
///    hill shows faintly with a marker.
///  - Catching up: when a team is BehindBy points or more behind as the next hill is chosen,
///    and that hill is on the leaders' side of the map, the trailing team's catch-up hill is
///    used in its place.
///  - The walls (Hd2Hill) only mark the area: bodies and shots pass through. Amber when empty,
///    the team's color when held, swinging between both while contested.
///  - The announcer calls "Contested" when both teams are in the hill, not for a brief brush at
///    the edge and not again and again during one fight.
///  - "Hill moved" plays at each move, ahead of any "taken control" for the new hill.
///  - A marker over the hill shows through walls with the distance, for anyone outside it.
/// Offline only so far: online rooms don't share the hill or the score.
/// </summary>
[DefaultExecutionOrder(100)]
public class Hd2KingOfTheHill : Hd2ControlPoint
{
    public const int HillGoal = 200;
    public const float HillMatchSeconds = 600f;
    public const float HillSeconds = 60f;
    public const float WarnSeconds = 10f;
    public const int BehindBy = 40;
    // Walls of the hill to come. Below the throbbing walls at their dimmest (0.2), so the two
    // can't be mixed up.
    const float PreviewStrength = 0.12f;

    // "Contested": both teams inside this long, after the hill was clear of a contest this long,
    // and never sooner than this after the last call.
    const float ContestHold = 0.4f;
    const float ContestClear = 2f;
    const float ContestGap = 10f;

    // "Hill moved" waits this long for another line to finish, then is dropped as old news.
    const float MovedWait = 4f;

    static readonly Color Empty = new Color(1f, 0.72f, 0.2f);
    static readonly Color RedHeld = new Color(1f, 0.16f, 0.12f);
    static readonly Color BlueHeld = new Color(0.16f, 0.45f, 1f);

    static Hd2KingOfTheHill current;

    public static bool Playing => current != null && current.isActiveAndEnabled;
    /// <summary>The hill in play (null outside this mode).</summary>
    public static Hd2Hill Hill => Playing ? current.hill : null;
    /// <summary>The hill after this one, known for the last WarnSeconds only.</summary>
    public static Hd2Hill Next => Playing ? current.next : null;
    public static float SecondsLeft => Playing ? Mathf.Max(0f, current.movesAt - Time.time) : 0f;
    /// <summary>The only team inside the hill (None: empty or contested).</summary>
    public static Hd2Team Holder => Playing ? current.holder : Hd2Team.None;
    public static bool Contested => Playing && current.redInside > 0 && current.blueInside > 0;

    readonly List<Hd2Hill> rotation = new List<Hd2Hill>();
    readonly List<Hd2Hill> catchUps = new List<Hd2Hill>();
    Hd2Health[] fighters = new Hd2Health[0];
    float fightersAt;
    Hd2Hill hill;
    Hd2Hill next;
    int turn;
    float movesAt;
    bool started;
    int redInside;
    int blueInside;
    Hd2Team holder;
    Hd2Team lastHolder;
    AudioSource chime;
    AudioClip movedLine;
    float movedUntil;
    float movedEndsAt;
    AudioClip contestedLine;
    float contestedFor;
    float clearFor;
    bool contestCalled;
    float contestCalledAt = -100f;
    Marker hillMark;
    Marker nextMark;

    protected override int GoalPoints => HillGoal;
    protected override float LengthSeconds => HillMatchSeconds;
    protected override Hd2Team ScoringTeam() => holder;
    // Nobody is announced while "Hill moved" is waiting or playing: the call comes right after it.
    protected override Hd2Team AnnouncedTeam() =>
        Time.time < movedUntil || Time.time < movedEndsAt ? Hd2Team.None : lastHolder;

    protected override void PayHolders(Hd2Team owner)
    {
        for (int i = 0; i < fighters.Length; i++)
        {
            if (Inside(fighters[i]) && Hd2SpawnField.TeamOf(fighters[i]) == owner)
                Hd2MatchStats.AddScore(fighters[i], Hd2MatchStats.HillPoints);
        }
    }

    void Update()
    {
        if (current != this)
            SetUp();
        if (hill == null)
            return;

        if (!GatesOpen)
            movesAt = Time.time + HillSeconds;
        else if (!started)
            started = true;

        if (!Decided)
        {
            CountInside();
            if (started)
            {
                MoveOn();
                CallMoved();
                CallContest();
            }
        }

        PaintHills();
        PlaceMarkers();
    }

    void SetUp()
    {
        current = this;
        rotation.Clear();
        catchUps.Clear();
        var all = GetComponentsInChildren<Hd2Hill>(true);
        for (int i = 0; i < all.Length; i++)
            (all[i].catchUp ? catchUps : rotation).Add(all[i]);
        if (rotation.Count == 0)
        {
            Debug.LogWarning("King of the Hill: no Hd2Hill under " + name);
            return;
        }

        turn = 0;
        hill = rotation[0];
        movesAt = Time.time + HillSeconds;
        chime = gameObject.AddComponent<AudioSource>();
        Hd2Audio.Route(chime, Hd2Audio.Channel.Announcer);
        chime.playOnAwake = false;
        chime.spatialBlend = 0f;
        chime.clip = Resources.Load<AudioClip>("Audio/LevelUpImpact");
        movedLine = Resources.Load<AudioClip>("Audio/HillMoved");
        contestedLine = Resources.Load<AudioClip>("Audio/Contested");
        hillMark = new Marker("Hill Marker");
        nextMark = new Marker("Next Hill Marker");
    }

    void MoveOn()
    {
        float left = movesAt - Time.time;
        // No preview of a hill the match won't last long enough to reach.
        if (next == null && left <= WarnSeconds && left < TimeLeft)
            next = PickNext();
        if (left > 0f)
            return;

        turn = (turn + 1) % rotation.Count;
        Hd2Hill old = hill;
        hill = next != null ? next : rotation[turn];
        next = null;
        if (old != hill)
            old.Paint(Empty, 0f);
        movesAt = Time.time + HillSeconds;
        lastHolder = Hd2Team.None;
        // A fight over the new hill is a new contest.
        contestCalled = false;
        contestedFor = 0f;
        CountInside();
        if (movedLine != null)
            movedUntil = Time.time + MovedWait;
        if (chime != null && chime.clip != null)
            chime.Play();
    }

    // Chosen as the warning starts, so the hill shown ahead is the one that comes.
    Hd2Hill PickNext()
    {
        Hd2Hill pick = rotation[(turn + 1) % rotation.Count];
        int lead = RedPoints - BluePoints;
        if (Mathf.Abs(lead) < BehindBy)
            return pick;

        Hd2Team leaders = lead > 0 ? Hd2Team.Red : Hd2Team.Blue;
        if (pick.side != leaders)
            return pick;
        for (int i = 0; i < catchUps.Count; i++)
        {
            if (catchUps[i].side != Hd2Team.None && catchUps[i].side != leaders)
                return catchUps[i];
        }

        return pick;
    }

    bool Inside(Hd2Health fighter)
    {
        return fighter != null && fighter.isActiveAndEnabled && !fighter.IsDead && hill.Contains(fighter.transform.position);
    }

    void CountInside()
    {
        if (Time.time >= fightersAt)
        {
            fightersAt = Time.time + 0.5f;
            fighters = FindObjectsByType<Hd2Health>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        }

        redInside = 0;
        blueInside = 0;
        for (int i = 0; i < fighters.Length; i++)
        {
            if (!Inside(fighters[i]))
                continue;
            Hd2Team side = Hd2SpawnField.TeamOf(fighters[i]);
            if (side == Hd2Team.Red)
                redInside++;
            else if (side == Hd2Team.Blue)
                blueInside++;
        }

        holder = redInside > 0 && blueInside == 0 ? Hd2Team.Red
            : blueInside > 0 && redInside == 0 ? Hd2Team.Blue
            : Hd2Team.None;
        if (holder != Hd2Team.None)
            lastHolder = holder;
    }

    void CallMoved()
    {
        if (Time.time >= movedUntil || !Say(movedLine))
            return;
        movedUntil = 0f;
        movedEndsAt = Time.time + movedLine.length;
    }

    // Waits for another line to finish, as long as the hill is still contested by then.
    void CallContest()
    {
        if (redInside == 0 || blueInside == 0)
        {
            contestedFor = 0f;
            clearFor += Time.deltaTime;
            if (clearFor >= ContestClear)
                contestCalled = false;
            return;
        }

        clearFor = 0f;
        contestedFor += Time.deltaTime;
        if (contestCalled || contestedFor < ContestHold || Time.time - contestCalledAt < ContestGap)
            return;
        if (!Say(contestedLine))
            return;
        contestCalled = true;
        contestCalledAt = Time.time;
    }

    // ---------------------------------------------------------------- looks

    static Color TeamColor(Hd2Team team)
    {
        return team == Hd2Team.Red ? RedHeld : team == Hd2Team.Blue ? BlueHeld : Empty;
    }

    Color HillColor()
    {
        if (redInside > 0 && blueInside > 0)
            return Color.Lerp(RedHeld, BlueHeld, 0.5f + 0.5f * Mathf.Sin(Time.time * 5f));
        return TeamColor(holder);
    }

    void PaintHills()
    {
        float strength = 1f;
        if (next != null && !Decided)
            strength = 0.6f + 0.4f * Mathf.Sin(Time.time * 7f);
        hill.Paint(HillColor(), strength);
        if (next != null && next != hill)
            next.Paint(Empty, PreviewStrength);
    }

    void PlaceMarkers()
    {
        Camera view = Camera.main;
        Transform eyes = view != null ? view.transform : null;
        bool show = eyes != null && !Decided;
        // Inside the hill you don't need pointing at it.
        bool inside = show && hill.Contains(eyes.position, 0f);
        hillMark.Place(show && !inside, eyes, hill.Top, HillColor(), "HILL", -1);
        if (next != null)
            nextMark.Place(show, eyes, next.Top, Empty, "NEXT", Mathf.CeilToInt(SecondsLeft));
        else
            nextMark.Place(false, eyes, Vector3.zero, Empty, "", -1);
    }

    /// <summary>A label over a hill, the same size at any distance and drawn over the world.</summary>
    class Marker
    {
        const float SizePerMeter = 0.0055f;
        readonly Hd2Text label;
        int shownMeters = -1;
        int shownSeconds = -1;

        public Marker(string name)
        {
            label = Hd2Text.On(new GameObject(name), true);
            label.fontSize = 48;
            label.characterSize = 1f;
            label.anchor = TextAnchor.LowerCenter;
            label.alignment = TextAlignment.Center;
        }

        public void Place(bool show, Transform eyes, Vector3 at, Color color, string title, int seconds)
        {
            if (label == null)
                return;
            if (label.gameObject.activeSelf != show)
                label.gameObject.SetActive(show);
            if (!show)
                return;

            at += Vector3.up * 0.6f;
            Vector3 to = at - eyes.position;
            float distance = to.magnitude;
            if (distance < 0.5f)
                return;
            label.transform.SetPositionAndRotation(at, Quaternion.LookRotation(to));
            label.transform.localScale = Vector3.one * (Mathf.Max(6f, distance) * SizePerMeter);
            label.color = Color.Lerp(color, Color.white, 0.35f);

            int meters = Mathf.RoundToInt(distance);
            if (meters == shownMeters && seconds == shownSeconds)
                return;
            shownMeters = meters;
            shownSeconds = seconds;
            label.text = seconds >= 0 ? title + " " + seconds + "\n" + meters + " m" : title + "\n" + meters + " m";
        }
    }
}
