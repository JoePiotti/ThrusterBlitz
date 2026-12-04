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
/// Bots play the race themselves (Hd2EnemyBot.TickRace).
/// </summary>
[DefaultExecutionOrder(100)]
public class Hd2PayloadRace : MonoBehaviour
{
    public const float CountdownSeconds = 3f;
    const float GoShownSeconds = 1f;

    /// <summary>True while a Payload Race runs in the loaded map.</summary>
    public static bool Present { get; private set; }

    static Hd2PayloadRace live;

    class Side
    {
        public Hd2Team team;
        public Transform root;
        public readonly List<Hd2SpawnPoint> firstBase = new List<Hd2SpawnPoint>();
        public readonly List<Hd2SpawnPoint> secondBase = new List<Hd2SpawnPoint>();
        public Transform checkpoint;
        public float checkpointDistance = -1f;
        public bool reachedCheckpoint;
    }

    readonly Side blue = new Side { team = Hd2Team.Blue };
    readonly Side red = new Side { team = Hd2Team.Red };

    AudioSource voice;
    AudioClip countdownClip;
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
        voice = gameObject.AddComponent<AudioSource>();
        Hd2Audio.Route(voice, Hd2Audio.Channel.Announcer);
        voice.playOnAwake = false;
        voice.loop = false;
        voice.spatialBlend = 0f;
        voice.dopplerLevel = 0f;
        countdownClip = Resources.Load<AudioClip>("Audio/CountdownGo");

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
        }
    }

    void Start()
    {
        Hd2Shootout.SetUpTeams();
        Hd2SpawnField.SetLocked(true);
        gatesOpen = false;
        gatesOpenAt = Time.time + CountdownSeconds;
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
        }

        CheckCheckpoint(blue);
        CheckCheckpoint(red);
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
        if (cart == null || cart.rail == null || side.checkpoint == null)
            return;
        side.checkpointDistance = cart.rail.DistanceAlong(side.checkpoint.position);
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
