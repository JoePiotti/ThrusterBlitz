using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Team deathmatch. First team to 50 kills wins. The clock is 10 minutes.
/// At zero the leader wins, or the match is a draw.
/// When a score passes the other team, and that other score is already
/// above zero, that team's lead line plays in the ear. The line waits until
/// the current announcer clip finishes. A tie plays nothing.
///
/// Online (Hd2Session) the server keeps the score and the clock: the victim's headset
/// reports each kill (Hd2NetPlayer), and the server publishes both scores, the time left
/// and the result on Hd2NetMatch. Clients show those instead of counting their own. The
/// clock waits at 10:00 until a player is in the room. The server runs the bots.
/// </summary>
[DefaultExecutionOrder(100)]
public class Hd2Shootout : MonoBehaviour
{
    public const int KillsToWin = 50;
    public const int RosterSize = 5;
    public const float MatchSeconds = 600f;
    public const float GateSeconds = 5.5f;

    public static bool Present { get; private set; }

    /// <summary>
    /// Elimination (Hd2Elimination) runs on top of this when it is the selected game mode
    /// (Hd2GameMode): teams, spawns, HUD score, clock and the end banner are shared, and
    /// Elimination drives the score, clock and gates itself.
    /// </summary>
    public static bool EliminationMode => Hd2GameMode.Selected == Hd2GameMode.Mode.Elimination;
    public static bool Decided { get; private set; }
    public static int RedKills { get; private set; }
    public static int BlueKills { get; private set; }
    public static float TimeLeft { get; private set; } = MatchSeconds;

    static Hd2Shootout live;

    Hd2Text banner;
    Transform bannerAnchor;
    AudioSource voice;
    AudioClip buzzer;
    AudioClip matchBegins;
    AudioClip redLead;
    AudioClip blueLead;
    AudioClip queuedLead;
    bool gatesOpen;
    float gatesOpenAt;
    float matchEndsAt;
    bool warned;
    bool finalWarned;
    bool bannerPending;
    Hd2Team bannerWinner;

    // ---- Online (Team Deathmatch; Elimination publishes its own) ----
    const byte NetLive = 1;
    const byte NetOver = 2;
    bool botsPulled;
    int publishedRed = -1;
    int publishedBlue = -1;
    float nextPublish;

    void Awake()
    {
        Present = true;
        live = this;
        if (EliminationMode)
            gameObject.AddComponent<Hd2Elimination>();
        voice = gameObject.AddComponent<AudioSource>();
        Hd2Audio.Route(voice, Hd2Audio.Channel.Announcer);
        voice.playOnAwake = false;
        voice.loop = false;
        voice.spatialBlend = 0f;
        voice.dopplerLevel = 0f;
        buzzer = Resources.Load<AudioClip>("Audio/Buzzer");
        matchBegins = Resources.Load<AudioClip>("Audio/MatchBegins");
        redLead = Resources.Load<AudioClip>("Audio/RedHasTakenTheLead");
        blueLead = Resources.Load<AudioClip>("Audio/BlueHasTakenTheLead");
    }

    void OnDestroy()
    {
        if (live == this)
            live = null;
        if (Present)
            Present = false;
        // A finished match must not carry into the next map: bots stand still and guns
        // stay quiet while Decided is set, even in modes without a Shootout.
        Decided = false;
    }

    void Start()
    {
        Decided = false;
        RedKills = 0;
        BlueKills = 0;
        queuedLead = null;
        SetUpTeams();
        matchEndsAt = Time.time + MatchSeconds;
        TimeLeft = MatchSeconds;
        Hd2SpawnField.SetLocked(true);
        gatesOpen = false;
        gatesOpenAt = Time.time + GateSeconds;
        if (voice != null && matchBegins != null)
        {
            voice.clip = matchBegins;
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
    }

    void LateUpdate()
    {
        if (Hd2Elimination.Active)
        {
            if (bannerPending && banner == null)
                ShowBanner(bannerWinner);
            PlaceBanner();
            return;
        }

        if (Hd2Session.Online && OnlineUpdate())
        {
            if (bannerPending && banner == null)
                ShowBanner(bannerWinner);
            PlaceBanner();
            return;
        }

        if (!Decided)
        {
            TimeLeft = matchEndsAt - Time.time;
            if (TimeLeft <= 0f)
            {
                TimeLeft = 0f;
                FinishByClock();
            }
            else
            {
                PumpLead();
                warned = Hd2TimeWarning.Tick(warned, TimeLeft);
                finalWarned = Hd2TimeWarning.TickFinal(finalWarned, TimeLeft);
            }
        }

        if (!gatesOpen && Time.time >= gatesOpenAt)
        {
            gatesOpen = true;
            Hd2SpawnField.SetLocked(false);
        }

        if (bannerPending && banner == null)
            ShowBanner(bannerWinner);
        PlaceBanner();
    }

    // Online Team Deathmatch. Returns true when this frame is handled (client following).
    bool OnlineUpdate()
    {
        if (!botsPulled && !Hd2Session.Hosting)
        {
            // The server runs the bots: a client's own copies leave the match.
            botsPulled = true;
            var bots = FindObjectsByType<Hd2EnemyBot>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            for (int i = 0; i < bots.Length; i++)
            {
                if (bots[i] != null)
                    bots[i].PullFromMatch();
            }
        }

        if (Hd2Session.Hosting)
        {
            // The clock waits until a player is in the room.
            if (!Decided && !Hd2Elimination.RoomReady())
                matchEndsAt = Time.time + MatchSeconds;
            if (!Hd2NetMatch.Serving)
                return false;
            bool changed = RedKills != publishedRed || BlueKills != publishedBlue;
            if (Decided)
            {
                if (changed || publishedRed >= 0 && Hd2NetMatch.Current.Phase != NetOver)
                    PublishScore(NetOver, 0f);
            }
            else if (changed || Time.unscaledTime >= nextPublish)
                PublishScore(NetLive, Mathf.Max(0f, matchEndsAt - Time.time));
            return false;
        }

        if (!Hd2NetMatch.Following)
            return true;
        Hd2NetMatch match = Hd2NetMatch.Current;
        if (match.Phase != NetLive && match.Phase != NetOver)
            return true;
        int red = match.Red;
        int blue = match.Blue;
        if (!Decided && (red != RedKills || blue != BlueKills))
        {
            bool redTook = red > blue && RedKills <= BlueKills && BlueKills > 0;
            bool blueTook = blue > red && BlueKills <= RedKills && RedKills > 0;
            RedKills = red;
            BlueKills = blue;
            if (redTook)
                QueueLead(Hd2Team.Red);
            else if (blueTook)
                QueueLead(Hd2Team.Blue);
        }

        if (!Decided)
        {
            TimeLeft = match.SecondsLeft;
            PumpLead();
            if (match.Phase == NetLive)
            {
                warned = Hd2TimeWarning.Tick(warned, TimeLeft);
                finalWarned = Hd2TimeWarning.TickFinal(finalWarned, TimeLeft);
            }
            if (match.Phase == NetOver)
                End((Hd2Team)match.Winner);
        }

        if (!gatesOpen && Time.time >= gatesOpenAt)
        {
            gatesOpen = true;
            Hd2SpawnField.SetLocked(false);
        }

        return true;
    }

    void PublishScore(byte phase, float seconds)
    {
        publishedRed = RedKills;
        publishedBlue = BlueKills;
        nextPublish = Time.unscaledTime + 5f;
        Hd2Team winner = Hd2Team.None;
        if (RedKills > BlueKills)
            winner = Hd2Team.Red;
        else if (BlueKills > RedKills)
            winner = Hd2Team.Blue;
        Hd2NetMatch.Current.Publish(0, phase, seconds, RedKills, BlueKills, winner);
    }

    /// <summary>
    /// Fills each team to five with bots (two hard, two medium, one easy), splits the
    /// players between the teams, and puts everyone on their team's spawn points. Used by
    /// every team mode on a map (Team Death Match, Elimination, Control Point).
    /// </summary>
    public static void SetUpTeams()
    {
        FillRosters();
        BalanceTeams();
    }

    static void BalanceTeams()
    {
        var players = new List<Hd2Locomotion>();
        var foundPlayers = FindObjectsByType<Hd2Locomotion>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < foundPlayers.Length; i++)
        {
            if (foundPlayers[i] != null)
                players.Add(foundPlayers[i]);
        }

        for (int i = players.Count - 1; i > 0; i--)
        {
            int swap = Random.Range(0, i + 1);
            Hd2Locomotion hold = players[i];
            players[i] = players[swap];
            players[swap] = hold;
        }

        int redHumans = 0;
        int blueHumans = 0;
        for (int i = 0; i < players.Count; i++)
        {
            Hd2Team side;
            if (redHumans < blueHumans)
                side = Hd2Team.Red;
            else if (blueHumans < redHumans)
                side = Hd2Team.Blue;
            else
                side = Random.value < 0.5f ? Hd2Team.Red : Hd2Team.Blue;

            players[i].team = side;
            players[i].teamColor = Hd2Locomotion.ArmorOf(side);
            if (side == Hd2Team.Red)
                redHumans++;
            else
                blueHumans++;
        }

        for (int i = 0; i < players.Count; i++)
            ReplaceEasiestOnTeam(players[i].team);

        Hd2Locomotion.PaintTeamRoster();
        var spawns = FindObjectsByType<Hd2SpawnPoint>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        var bots = new List<Hd2EnemyBot>();
        var foundBots = FindObjectsByType<Hd2EnemyBot>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < foundBots.Length; i++)
        {
            if (foundBots[i] != null)
                bots.Add(foundBots[i]);
        }

        PlaceSide(Hd2Team.Red, players, bots, spawns);
        PlaceSide(Hd2Team.Blue, players, bots, spawns);
    }

    // Each team's bots: two hard, two medium, one easy.
    static readonly Hd2BotDifficulty[] FullRoster =
    {
        Hd2BotDifficulty.Hard,
        Hd2BotDifficulty.Hard,
        Hd2BotDifficulty.Medium,
        Hd2BotDifficulty.Medium,
        Hd2BotDifficulty.Easy
    };

    static void FillRosters()
    {
        var found = FindObjectsByType<Hd2EnemyBot>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        var red = new List<Hd2EnemyBot>();
        var blue = new List<Hd2EnemyBot>();
        for (int i = 0; i < found.Length; i++)
        {
            if (found[i] == null)
                continue;
            if (found[i].team == Hd2Team.Red)
                red.Add(found[i]);
            else if (found[i].team == Hd2Team.Blue)
                blue.Add(found[i]);
        }

        FillTeam(Hd2Team.Red, red);
        FillTeam(Hd2Team.Blue, blue);
    }

    static void FillTeam(Hd2Team side, List<Hd2EnemyBot> mine)
    {
        if (mine.Count == 0)
            return;
        Hd2EnemyBot sample = mine[0];
        for (int i = 0; i < FullRoster.Length; i++)
            AddUntil(side, FullRoster[i], Wanted(FullRoster[i]), sample, mine);
    }

    static int Wanted(Hd2BotDifficulty level)
    {
        int count = 0;
        for (int i = 0; i < FullRoster.Length; i++)
        {
            if (FullRoster[i] == level)
                count++;
        }

        return count;
    }

    static void AddUntil(Hd2Team side, Hd2BotDifficulty level, int want, Hd2EnemyBot sample, List<Hd2EnemyBot> mine)
    {
        int have = 0;
        for (int i = 0; i < mine.Count; i++)
        {
            if (mine[i] != null && mine[i].difficulty == level)
                have++;
        }

        for (int i = have; i < want; i++)
            mine.Add(SpawnBot(sample, side, level, mine.Count + 1));
    }

    static Hd2EnemyBot SpawnBot(Hd2EnemyBot sample, Hd2Team side, Hd2BotDifficulty level, int number)
    {
        string teamName = side == Hd2Team.Red ? "Red" : "Blue";
        var go = new GameObject(teamName + " bot " + number);
        go.transform.SetParent(sample.transform.parent, false);
        go.transform.SetPositionAndRotation(sample.transform.position, sample.transform.rotation);
        var bot = go.AddComponent<Hd2EnemyBot>();
        bot.robotPrefab = sample.robotPrefab;
        bot.pistolModel = sample.pistolModel;
        bot.team = side;
        bot.difficulty = level;
        bot.useBodyColor = sample.useBodyColor;
        bot.bodyColor = sample.bodyColor;
        bot.Boot();
        return bot;
    }

    /// <summary>
    /// Online, on the server: each team is RosterSize fighters, players first. A team with
    /// too many bots loses its easiest one; one short of bots gets a pulled bot back. One
    /// bot per team per call (Hd2Session calls this once a second).
    /// </summary>
    public static void BalanceOnline(int redPlayers, int bluePlayers)
    {
        BalanceSide(Hd2Team.Red, Mathf.Max(0, RosterSize - redPlayers));
        BalanceSide(Hd2Team.Blue, Mathf.Max(0, RosterSize - bluePlayers));
    }

    static void BalanceSide(Hd2Team side, int wanted)
    {
        var bots = FindObjectsByType<Hd2EnemyBot>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        int active = 0;
        Hd2EnemyBot spare = null;
        for (int i = 0; i < bots.Length; i++)
        {
            Hd2EnemyBot bot = bots[i];
            if (bot == null || bot.team != side || bot.gameObject.scene.buildIndex < 0)
                continue;
            if (bot.gameObject.activeInHierarchy)
                active++;
            else if (spare == null)
                spare = bot;
        }

        if (active > wanted)
            ReplaceEasiestOnTeam(side);
        else if (active < wanted && spare != null)
        {
            spare.gameObject.SetActive(true);
            spare.ReturnToBase();
        }
    }

    static void ReplaceEasiestOnTeam(Hd2Team side)
    {
        if (side != Hd2Team.Red && side != Hd2Team.Blue)
            return;

        var bots = FindObjectsByType<Hd2EnemyBot>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        Hd2EnemyBot easiest = null;
        for (int i = 0; i < bots.Length; i++)
        {
            Hd2EnemyBot bot = bots[i];
            if (bot == null || bot.team != side || !bot.gameObject.activeInHierarchy)
                continue;
            if (easiest == null || Easier(bot, easiest))
                easiest = bot;
        }

        if (easiest != null)
            easiest.PullFromMatch();
    }

    static void PlaceSide(Hd2Team side, List<Hd2Locomotion> players, List<Hd2EnemyBot> bots, Hd2SpawnPoint[] spawns)
    {
        var points = new List<Hd2SpawnPoint>();
        for (int i = 0; i < spawns.Length; i++)
        {
            if (spawns[i] != null && spawns[i].team == side)
                points.Add(spawns[i]);
        }

        points.Sort((a, b) => a.index.CompareTo(b.index));
        int seats = points.Count < RosterSize ? points.Count : RosterSize;
        var humans = new List<Hd2Locomotion>();
        for (int i = 0; i < players.Count; i++)
        {
            if (players[i] != null && players[i].team == side)
                humans.Add(players[i]);
        }

        int humanSeats = humans.Count < seats ? humans.Count : seats;
        for (int i = 0; i < humanSeats; i++)
            StandHuman(humans[i], points[i].transform);

        var mine = new List<Hd2EnemyBot>();
        for (int i = 0; i < bots.Count; i++)
        {
            Hd2EnemyBot bot = bots[i];
            if (bot != null && bot.team == side && bot.gameObject.activeInHierarchy)
                mine.Add(bot);
        }

        int room = seats - humanSeats;
        int place = mine.Count < room ? mine.Count : room;
        for (int i = 0; i < place; i++)
        {
            int rank = humanSeats + i;
            Transform spot = points[rank].transform;
            Hd2EnemyBot bot = mine[i];
            Color color = side == Hd2Team.Red ? Hd2Locomotion.RedShade(rank) : Hd2Locomotion.BlueShade(rank);
            bot.TakePlace(side, color, rank, spot);
        }
    }

    /// <summary>
    /// A player who joins the room takes a Shootout slot. The easiest bot still
    /// fighting is disabled. Easy goes first, then medium, then hard. The same
    /// difficulty drops red before blue. The player already in the map does not
    /// take a slot, so all five bots start the match.
    /// </summary>
    public static bool ReplaceEasiestBot()
    {
        if (!Present && FindFirstObjectByType<Hd2Shootout>(FindObjectsInactive.Include) == null)
            return false;

        var bots = FindObjectsByType<Hd2EnemyBot>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        Hd2EnemyBot easiest = null;
        for (int i = 0; i < bots.Length; i++)
        {
            Hd2EnemyBot bot = bots[i];
            if (bot == null || !bot.gameObject.activeInHierarchy)
                continue;
            if (easiest == null || Easier(bot, easiest))
                easiest = bot;
        }

        if (easiest == null)
            return false;

        easiest.PullFromMatch();
        return true;
    }

    static bool Easier(Hd2EnemyBot candidate, Hd2EnemyBot current)
    {
        int rank = candidate.ReplaceRank.CompareTo(current.ReplaceRank);
        if (rank != 0)
            return rank < 0;
        int team = ((int)candidate.team).CompareTo((int)current.team);
        if (team != 0)
            return team < 0;
        return string.CompareOrdinal(candidate.name, current.name) < 0;
    }

    static void StandHuman(Hd2Locomotion player, Transform spot)
    {
        if (player == null || spot == null)
            return;

        player.transform.SetPositionAndRotation(spot.position, spot.rotation);
        Hd2Health life = player.GetComponent<Hd2Health>();
        if (life != null)
            life.PinSpawn(spot.position, spot.rotation);
    }

    public static void NoteKill(Hd2Team team)
    {
        if (!Present || Decided || team == Hd2Team.None || Hd2Elimination.Active)
            return;
        // Online the server keeps the score; clients show what it publishes.
        if (Hd2Session.Online && !Hd2Session.Hosting)
            return;

        int redBefore = RedKills;
        int blueBefore = BlueKills;
        if (team == Hd2Team.Red)
            RedKills++;
        else
            BlueKills++;

        bool tookLead = team == Hd2Team.Red
            ? RedKills > BlueKills && redBefore <= blueBefore && blueBefore > 0
            : BlueKills > RedKills && blueBefore <= redBefore && redBefore > 0;
        if (tookLead && live != null)
            live.QueueLead(team);

        if (RedKills >= KillsToWin)
            Finish(Hd2Team.Red);
        else if (BlueKills >= KillsToWin)
            Finish(Hd2Team.Blue);
    }

    void QueueLead(Hd2Team team)
    {
        AudioClip clip = team == Hd2Team.Red ? redLead : blueLead;
        if (voice == null || clip == null || Decided)
            return;

        if (voice.isPlaying || Hd2TimeWarning.Speaking)
        {
            queuedLead = clip;
            return;
        }

        queuedLead = null;
        voice.clip = clip;
        voice.Play();
    }

    void PumpLead()
    {
        if (queuedLead == null || voice == null || voice.isPlaying || Hd2TimeWarning.Speaking)
            return;

        AudioClip clip = queuedLead;
        queuedLead = null;
        voice.clip = clip;
        voice.Play();
    }

    static void FinishByClock()
    {
        Hd2Team winner = Hd2Team.None;
        if (RedKills > BlueKills)
            winner = Hd2Team.Red;
        else if (BlueKills > RedKills)
            winner = Hd2Team.Blue;
        Finish(winner);
    }

    /// <summary>Elimination: team points and round clock shown on the HUD and scoreboard.</summary>
    public static void ShowRound(int red, int blue, float timeLeft)
    {
        RedKills = red;
        BlueKills = blue;
        TimeLeft = Mathf.Max(0f, timeLeft);
    }

    /// <summary>Elimination: the match is over; buzzer, end-of-match bonus and banner.</summary>
    public static void DeclareWinner(Hd2Team winner)
    {
        Finish(winner);
    }

    static void Finish(Hd2Team winner)
    {
        Hd2Shootout match = FindFirstObjectByType<Hd2Shootout>();
        if (match == null)
            return;
        match.End(winner);
    }

    public void StopMatch()
    {
        if (Decided)
            return;

        Decided = true;
        TimeLeft = Mathf.Max(0f, TimeLeft);
        queuedLead = null;
        if (voice != null)
            voice.Stop();
    }

    void End(Hd2Team winner)
    {
        if (Decided)
            return;

        Decided = true;
        Hd2MatchStats.AwardMatchEnd(winner);
        TimeLeft = Mathf.Max(0f, TimeLeft);
        queuedLead = null;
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
    }

    Camera PlayerView()
    {
        var players = FindObjectsByType<Hd2Locomotion>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        Camera view = null;
        for (int i = 0; i < players.Length; i++)
        {
            if (players[i] == null)
                continue;
            Camera cam = players[i].GetComponentInChildren<Camera>();
            if (cam == null || !cam.isActiveAndEnabled)
                continue;
            if (cam.CompareTag("MainCamera"))
                return cam;
            if (view == null)
                view = cam;
        }

        return view;
    }

    void ShowBanner(Hd2Team winner)
    {
        bannerWinner = winner;
        bannerPending = true;
        Camera view = PlayerView();
        if (view == null)
            return;

        bannerPending = false;

        bannerAnchor = view.transform;
        var bannerObject = new GameObject("ShootoutResult");
        bannerObject.transform.SetParent(bannerAnchor, false);
        bannerObject.transform.localPosition = new Vector3(0f, -0.08f, 2f);
        bannerObject.transform.localRotation = Quaternion.identity;
        // TextMeshPro (Hd2Text), drawn over the world like the old font material.
        banner = Hd2Text.On(bannerObject, true);
        banner.fontSize = 64;
        banner.characterSize = 0.045f;
        banner.anchor = TextAnchor.MiddleCenter;
        banner.alignment = TextAlignment.Center;

        Hd2Locomotion player = view.GetComponentInParent<Hd2Locomotion>();
        if (winner == Hd2Team.None)
        {
            banner.color = Color.white;
            banner.text = "Draw";
        }
        else if (player != null && player.team == winner)
        {
            banner.color = winner == Hd2Team.Red ? Hd2Locomotion.RedArmor : Hd2Locomotion.BlueArmor;
            banner.text = "You win";
        }
        else if (player != null)
        {
            banner.color = winner == Hd2Team.Red ? Hd2Locomotion.RedArmor : Hd2Locomotion.BlueArmor;
            banner.text = "You lose";
        }
        else if (winner == Hd2Team.Red)
        {
            banner.color = Hd2Locomotion.RedArmor;
            banner.text = "Red wins";
        }
        else
        {
            banner.color = Hd2Locomotion.BlueArmor;
            banner.text = "Blue wins";
        }

    }

    void PlaceBanner()
    {
        if (banner == null || bannerAnchor == null)
            return;
        banner.transform.localPosition = new Vector3(0f, -0.08f, 2f);
        banner.transform.localRotation = Quaternion.identity;
    }
}
