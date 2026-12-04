using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Payload Race: each team pushes its own cart (Hd2Payload with that team) along its own rail.
/// A cart moves while its team stands on it (faster with 2, fastest with 3) and stops while any
/// enemy stands on it.
///
/// Scene layout (made by the Blue/Red mirror): "Blue Side" and "Red Side" each hold the team's
/// cart, a "Base" and a "Base2" with spawn points, and a "CheckPoint" object across the track.
/// The match starts at Base: Base2's spawn points are off. Teams are filled to five as in Team
/// Death Match, then a 3, 2, 1 countdown (shields shut, carts still) opens the gates. When a
/// team's cart reaches its CheckPoint, that team respawns at Base2 from then on.
///
/// The HUD shows each cart's progress along its rail (23.4%). The first cart to 100% wins; when
/// the 15-minute clock runs out the cart further along wins, and an exact tie is a draw.
///
/// Bots play the race themselves (Hd2EnemyBot.TickRace).
/// </summary>
[DefaultExecutionOrder(100)]
public class Hd2PayloadRace : MonoBehaviour
{
    public const float CountdownSeconds = 3f;
    const float GoShownSeconds = 1f;
    public const float MatchSeconds = 900f;

    /// <summary>True while a Payload Race runs in the loaded map.</summary>
    public static bool Present { get; private set; }

    static Hd2PayloadRace live;

    /// <summary>Seconds left on the match clock.</summary>
    public static float TimeLeft { get; private set; } = MatchSeconds;

    /// <summary>True once the race has a result (a win or a draw); the carts stop.</summary>
    public static bool Decided { get; private set; }

    class Side
    {
        public Hd2Team team;
        public Transform root;
        public readonly List<Hd2SpawnPoint> firstBase = new List<Hd2SpawnPoint>();
        public readonly List<Hd2SpawnPoint> secondBase = new List<Hd2SpawnPoint>();
        public Transform checkpoint;
        public float checkpointDistance = -1f;
        public bool reachedCheckpoint;
        public float startDistance = -1f;
    }

    readonly Side blue = new Side { team = Hd2Team.Blue };
    readonly Side red = new Side { team = Hd2Team.Red };

    AudioSource voice;
    AudioClip countdownClip;
    AudioClip buzzer;
    float matchEndsAt;
    Hd2Text banner;
    bool gatesOpen;
    float gatesOpenAt;
    float goShownUntil;

    /// <summary>"3", "2", "1" before the start, then "GO!" briefly. Null otherwise.</summary>
    public static string CountdownText
    {
        get
        {
            if (live == null)
                return null;
            if (!live.gatesOpen)
                return Mathf.Clamp(Mathf.CeilToInt(live.gatesOpenAt - Time.time), 1, Mathf.CeilToInt(CountdownSeconds)).ToString();
            if (Time.time < live.goShownUntil)
                return "GO!";
            return null;
        }
    }

    /// <summary>
    /// How far the team's cart has come, 0 to 100, from where it started to the rail's end.
    /// </summary>
    public static float Progress(Hd2Team team)
    {
        if (live == null)
            return 0f;
        Side side = team == Hd2Team.Red ? live.red : team == Hd2Team.Blue ? live.blue : null;
        Hd2Payload cart = Hd2Payload.ForTeam(team);
        if (side == null || cart == null || cart.rail == null || side.startDistance < 0f)
            return 0f;
        if (cart.AtEnd)
            return 100f;
        float start = side.startDistance;
        float run = cart.rail.length - start;
        if (run <= 0.01f)
            return 0f;
        return Mathf.Clamp(100f * (cart.FrontDistance - start) / run, 0f, 100f);
    }

    /// <summary>Progress as the HUD shows it: "23.4%" (rounded down, so 100.0% means there).</summary>
    public static string ProgressText(Hd2Team team)
    {
        return (Mathf.Floor(Progress(team) * 10f) / 10f).ToString("F1") + "%";
    }

    /// <summary>True once the given team's cart has passed its checkpoint.</summary>
    public static bool ReachedCheckpoint(Hd2Team team)
    {
        if (live == null)
            return false;
        return team == Hd2Team.Red ? live.red.reachedCheckpoint : team == Hd2Team.Blue && live.blue.reachedCheckpoint;
    }

    void Awake()
    {
        Present = true;
        live = this;
        Decided = false;
        TimeLeft = MatchSeconds;
        voice = gameObject.AddComponent<AudioSource>();
        Hd2Audio.Route(voice, Hd2Audio.Channel.Announcer);
        voice.playOnAwake = false;
        voice.loop = false;
        voice.spatialBlend = 0f;
        voice.dopplerLevel = 0f;
        countdownClip = Resources.Load<AudioClip>("Audio/CountdownGo");
        buzzer = Resources.Load<AudioClip>("Audio/Buzzer");

        FindSide(blue, "Blue Side");
        FindSide(red, "Red Side");
        // Start at the first base: the second base's spawn points wait for the checkpoint.
        SetActive(blue.secondBase, false);
        SetActive(red.secondBase, false);
    }

    void OnDestroy()
    {
        if (live == this)
        {
            live = null;
            Present = false;
            Decided = false;
        }
    }

    void Start()
    {
        Hd2Shootout.SetUpTeams();
        Hd2SpawnField.SetLocked(true);
        gatesOpen = false;
        gatesOpenAt = Time.time + CountdownSeconds;
        matchEndsAt = gatesOpenAt + MatchSeconds;
        TimeLeft = MatchSeconds;
        if (voice != null && countdownClip != null)
        {
            voice.clip = countdownClip;
            voice.Play();
        }

        var players = FindObjectsByType<Hd2Locomotion>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < players.Length; i++)
        {
            if (players[i] != null)
                players[i].ReturnToBase();
        }

        var bots = FindObjectsByType<Hd2EnemyBot>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < bots.Length; i++)
        {
            if (bots[i] != null)
                bots[i].ReturnToBase();
        }

        MeasureCheckpoint(blue);
        MeasureCheckpoint(red);
    }

    void Update()
    {
        if (!gatesOpen && Time.time >= gatesOpenAt)
        {
            gatesOpen = true;
            goShownUntil = Time.time + GoShownSeconds;
            Hd2SpawnField.SetLocked(false);
            MeasureStart(blue);
            MeasureStart(red);
        }

        CheckCheckpoint(blue);
        CheckCheckpoint(red);
        CheckFinish();
    }

    // The clock runs from GO. First cart to the end of its rail wins; at time-out the cart
    // further along wins, and an exact tie is a draw.
    void CheckFinish()
    {
        if (Decided)
            return;
        if (gatesOpen)
            TimeLeft = Mathf.Max(0f, matchEndsAt - Time.time);

        Hd2Payload blueCart = Hd2Payload.ForTeam(Hd2Team.Blue);
        Hd2Payload redCart = Hd2Payload.ForTeam(Hd2Team.Red);
        bool blueDone = blueCart != null && blueCart.AtEnd;
        bool redDone = redCart != null && redCart.AtEnd;
        if (blueDone || redDone)
        {
            End(blueDone && redDone ? Hd2Team.None : blueDone ? Hd2Team.Blue : Hd2Team.Red);
            return;
        }

        if (gatesOpen && TimeLeft <= 0f)
        {
            float bluePct = Progress(Hd2Team.Blue);
            float redPct = Progress(Hd2Team.Red);
            End(bluePct > redPct ? Hd2Team.Blue : redPct > bluePct ? Hd2Team.Red : Hd2Team.None);
        }
    }

    void End(Hd2Team winner)
    {
        Decided = true;
        Hd2MatchStats.AwardMatchEnd(winner);
        if (voice != null)
        {
            voice.Stop();
            if (buzzer != null)
            {
                voice.clip = buzzer;
                voice.Play();
            }
        }

        ShowBanner(winner);
        Debug.Log("Payload Race over: " + (winner == Hd2Team.None ? "draw" : winner + " wins") + ".");
    }

    // "You win" / "You lose" / "Draw" in front of the player's view, as in Team Death Match.
    void ShowBanner(Hd2Team winner)
    {
        Camera view = Camera.main;
        if (view == null)
        {
            var player = FindFirstObjectByType<Hd2Locomotion>();
            if (player != null)
                view = player.GetComponentInChildren<Camera>();
        }
        if (view == null)
            return;

        var bannerObject = new GameObject("RaceResult");
        bannerObject.transform.SetParent(view.transform, false);
        bannerObject.transform.localPosition = new Vector3(0f, -0.08f, 2f);
        bannerObject.transform.localRotation = Quaternion.identity;
        banner = Hd2Text.On(bannerObject, true);
        banner.fontSize = 64;
        banner.characterSize = 0.045f;
        banner.anchor = TextAnchor.MiddleCenter;
        banner.alignment = TextAlignment.Center;

        Hd2Locomotion me = view.GetComponentInParent<Hd2Locomotion>();
        Color tint = winner == Hd2Team.Red ? Hd2Locomotion.RedArmor : Hd2Locomotion.BlueArmor;
        if (winner == Hd2Team.None)
        {
            banner.color = Color.white;
            banner.text = "Draw";
        }
        else if (me != null)
        {
            banner.color = tint;
            banner.text = me.team == winner ? "You win" : "You lose";
        }
        else
        {
            banner.color = tint;
            banner.text = winner == Hd2Team.Red ? "Red wins" : "Blue wins";
        }
    }

    void FindSide(Side side, string rootName)
    {
        side.root = FindNamed(rootName);
        if (side.root == null)
        {
            Debug.LogWarning("Payload Race: no '" + rootName + "' in the scene.");
            return;
        }

        Transform first = Child(side.root, "Base");
        Transform second = Child(side.root, "Base2");
        Collect(first, side.team, side.firstBase);
        Collect(second, side.team, side.secondBase);
        side.checkpoint = Child(side.root, "CheckPoint");
        if (side.checkpoint != null)
        {
            // A marker across the track, not a wall: nothing should bump into it.
            foreach (Collider collider in side.checkpoint.GetComponentsInChildren<Collider>(true))
                collider.enabled = false;
        }
    }

    void MeasureCheckpoint(Side side)
    {
        Hd2Payload cart = Hd2Payload.ForTeam(side.team);
        if (cart == null || cart.rail == null)
            return;
        if (side.checkpoint == null)
            return;
        side.checkpointDistance = cart.rail.DistanceAlong(side.checkpoint.position);
    }

    // Progress counts from where the cart sits at GO (it is posed on its rail by then).
    void MeasureStart(Side side)
    {
        Hd2Payload cart = Hd2Payload.ForTeam(side.team);
        if (cart != null)
            side.startDistance = cart.FrontDistance;
    }

    /// <summary>The team cart's push as the HUD shows it: "V" stopped, ">" to ">>>" for 1 to 3 riders.</summary>
    public static string PushText(Hd2Team team)
    {
        Hd2Payload cart = Hd2Payload.ForTeam(team);
        int level = cart != null ? cart.PushLevel : 0;
        return level <= 0 ? "V" : level == 1 ? ">" : level == 2 ? ">>" : ">>>";
    }

    void CheckCheckpoint(Side side)
    {
        if (side.reachedCheckpoint || side.checkpointDistance < 0f)
            return;
        Hd2Payload cart = Hd2Payload.ForTeam(side.team);
        if (cart == null || cart.FrontDistance < side.checkpointDistance)
            return;

        side.reachedCheckpoint = true;
        MoveSpawnsToSecondBase(side);
    }

    // The team's spawn moves up: the second base's points turn on, the first base's turn off,
    // and every fighter on the team is re-seated there for their next respawn.
    void MoveSpawnsToSecondBase(Side side)
    {
        if (side.secondBase.Count == 0)
            return;
        SetActive(side.secondBase, true);
        SetActive(side.firstBase, false);

        var points = new List<Hd2SpawnPoint>(side.secondBase);
        points.Sort((a, b) => a.index.CompareTo(b.index));
        int seat = 0;

        var players = FindObjectsByType<Hd2Locomotion>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < players.Length; i++)
        {
            if (players[i] == null || players[i].team != side.team)
                continue;
            Transform spot = points[seat++ % points.Count].transform;
            var life = players[i].GetComponent<Hd2Health>();
            if (life != null)
                life.PinSpawn(spot.position, spot.rotation);
        }

        var bots = FindObjectsByType<Hd2EnemyBot>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < bots.Length; i++)
        {
            if (bots[i] == null || bots[i].team != side.team)
                continue;
            bots[i].MoveHome(points[seat++ % points.Count].transform);
        }

        Debug.Log("Payload Race: " + side.team + " cart passed its checkpoint; " + side.team + " now spawns at the second base.");
    }

    static void Collect(Transform root, Hd2Team team, List<Hd2SpawnPoint> into)
    {
        if (root == null)
            return;
        foreach (Hd2SpawnPoint point in root.GetComponentsInChildren<Hd2SpawnPoint>(true))
        {
            if (point != null && point.team == team)
                into.Add(point);
        }
    }

    static void SetActive(List<Hd2SpawnPoint> points, bool on)
    {
        for (int i = 0; i < points.Count; i++)
        {
            if (points[i] != null && points[i].gameObject.activeSelf != on)
                points[i].gameObject.SetActive(on);
        }
    }

    static Transform Child(Transform root, string name)
    {
        for (int i = 0; i < root.childCount; i++)
        {
            if (root.GetChild(i).name == name)
                return root.GetChild(i);
        }

        return null;
    }

    Transform FindNamed(string name)
    {
        foreach (GameObject root in gameObject.scene.GetRootGameObjects())
        {
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == name)
                    return t;
            }
        }

        return null;
    }
}
