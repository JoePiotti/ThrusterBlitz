using System;
using System.Collections.Generic;
using Fusion;
using Fusion.Sockets;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.SceneManagement;

/// <summary>
/// Online rooms. Each room is one Fusion server that its players stay on: it starts in the
/// Lobby, where they vote for a match (Hd2Lobby), plays it, and takes everyone back to the
/// Lobby. A server process runs one room, named with -hd2Room on its command line (or
/// HD2 > Server Room in the Editor); run one server per room, each on its own port
/// (-hd2Port). The title lists every room that is running (Hd2ServerList) and clients join one
/// by name. A body is spawned only after the client has loaded the map, and a player keeps
/// their team for as long as they stay.
///
/// Before each map change the server tells everyone which game mode comes next (StageKey), and
/// a client holds its own loading until it knows (Hd2RoomScenes), so both sides set the map up
/// for the same mode.
/// </summary>
public class Hd2Session : MonoBehaviour, INetworkRunnerCallbacks
{
    /// <summary>An online room: its session name and the name players see.</summary>
    public sealed class Room
    {
        public string Name;
        public string Label;
    }

    /// <summary>The usual rooms. A server may be given any other name; the title shows that name.</summary>
    public static readonly Room[] Rooms =
    {
        new Room { Name = "hd2-1", Label = "Thruster Blitz 1" },
        new Room { Name = "hd2-2", Label = "Thruster Blitz 2" },
        new Room { Name = "hd2-3", Label = "Thruster Blitz 3" }
    };

    /// <summary>The most players in a room.</summary>
    public const int MaxPlayers = 10;

    // What a server tells the title's list about itself.
    public const string LabelProperty = "label";
    public const string StageProperty = "stage";
    public const string PlayersProperty = "players";

    public const string JoinFailMessage = "Could not join the room";
    public const string JoiningMessage = "Joining the room";
    const string PlayerResource = "Hd2NetPlayer";
    const string MatchResource = "Hd2NetMatch";
    const string LobbyResource = "Hd2NetLobby";
    const string PlayAsServerKey = "Hd2PlayAsServer";
    /// <summary>Editor: the room HD2 > Play As Server opens (SessionState).</summary>
    public const string ServerRoomKey = "Hd2ServerRoom";
    const float JoinTimeout = 30f;
    const int ReadyResends = 8;
    const int MaxShownPlayers = MaxPlayers;

    Room room;
    string[] countLabels;
    string lostLabel;

    static readonly ReliableKey ReadyKey = ReliableKey.FromInts(0x48443201, 0, 0, 0);
    static readonly ReliableKey StageKey = ReliableKey.FromInts(0x48443202, 0, 0, 0);

    // What the room is doing: the map, its game mode, and a number that goes up with every
    // change. A client's Ready carries the number, so one meant for the last map is ignored.
    byte stage;
    int stageScene = -1;
    Hd2GameMode.Mode stageMode;
    string stageLabel = "Lobby";
    bool listDirty;
    float nextList;

    static Hd2Session active;
    static bool hostPending;
    static int serverAttempts;
    static bool quitting;
    static string pendingTitleNote;

    NetworkRunner runner;
    NetworkObject playerPrefab;
    GameMode mode;
    bool sceneReady;
    bool live;
    bool closing;
    bool ending;
    bool returnToTitle;
    bool returned;
    bool anchored;
    bool keptOpen;
    int anchorTries;
    int readySends;
    float giveUpAt;
    float nextReadyAt;
    Hd2Text roomLabel;
    readonly List<PlayerRef> members = new List<PlayerRef>(8);
    readonly List<PlayerRef> waiting = new List<PlayerRef>(8);
    readonly List<PlayerRef> ready = new List<PlayerRef>(8);
    readonly List<PlayerRef> spawnedPlayers = new List<PlayerRef>(8);
    readonly List<SpawnedBody> bodies = new List<SpawnedBody>(8);

    // Server: which team each player is on, for as long as they stay, and their place in it here.
    readonly Dictionary<int, Hd2Team> sides = new Dictionary<int, Hd2Team>();
    readonly Dictionary<int, int> seats = new Dictionary<int, int>();

    struct SpawnedBody
    {
        public int playerId;
        public NetworkObject body;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        active = null;
        hostPending = false;
        serverAttempts = 0;
        quitting = false;
        pendingTitleNote = null;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
        if (quitting || active != null)
            return;

#if UNITY_EDITOR
        if (UnityEditor.SessionState.GetBool(PlayAsServerKey, false))
        {
            UnityEditor.SessionState.SetBool(PlayAsServerKey, false);
            hostPending = true;
            Begin(GameMode.Server, ServerRoom());
            return;
        }
#endif
        if (hostPending)
        {
            Debug.Log("Hd2 server restarted after the title unloaded.");
            Begin(GameMode.Server, ServerRoom());
            return;
        }

        if (IsServerProcess())
        {
            hostPending = true;
            Begin(GameMode.Server, ServerRoom());
        }
    }

    public static void Join(Room room)
    {
        if (room == null)
            return;
        if (active != null && active.mode == GameMode.Server)
            return;
        if (active != null)
            active.Retire();
        Begin(GameMode.Client, room);
    }

    /// <summary>The room this game is in or joining, or null offline.</summary>
    public static Room Current => active != null ? active.room : null;

    /// <summary>The room a server process runs: -hd2Room name, or the Editor's choice, else the first of the usual ones.</summary>
    static Room ServerRoom()
    {
        string wanted = ArgAfter("-hd2Room");
#if UNITY_EDITOR
        if (string.IsNullOrEmpty(wanted))
            wanted = UnityEditor.SessionState.GetString(ServerRoomKey, "");
#endif
        if (string.IsNullOrEmpty(wanted))
            return Rooms[0];
        for (int i = 0; i < Rooms.Length; i++)
        {
            if (Rooms[i].Name == wanted)
                return Rooms[i];
        }

        return new Room { Name = wanted, Label = wanted };
    }

    static string ArgAfter(string flag)
    {
        string[] args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == flag)
                return args[i + 1];
        }

        return null;
    }

    /// <summary>True while this game is in an online room, as the server or a client.</summary>
    public static bool Online => active != null && active.runner != null && active.runner.IsRunning;

    /// <summary>True on the server of an online room: it runs the match for everyone.</summary>
    public static bool Hosting => Online && active.runner.IsServer;

    public static void NoteLocalBody()
    {
        if (active != null)
            active.live = true;
    }

    public static string TakeTitleNote()
    {
        string note = pendingTitleNote;
        pendingTitleNote = null;
        return note;
    }

    static bool IsServerProcess()
    {
#if UNITY_SERVER
        return true;
#else
        string[] args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "-batchmode" || args[i] == "-hd2Server")
                return true;
        }

        return false;
#endif
    }

    static void Begin(GameMode mode, Room room)
    {
        if (active != null)
            return;
        if (mode != GameMode.Client && mode != GameMode.Server)
            return;
        if (mode == GameMode.Server)
        {
            serverAttempts++;
            if (serverAttempts > 2)
            {
                hostPending = false;
                Debug.LogError("Hd2 server stopped before the Lobby loaded.");
                return;
            }
        }

        var host = new GameObject("Hd2Session");
        DontDestroyOnLoad(host);
        var session = host.AddComponent<Hd2Session>();
        session.mode = mode;
        session.room = room;
        session.countLabels = new string[MaxShownPlayers + 1];
        for (int i = 0; i <= MaxShownPlayers; i++)
            session.countLabels[i] = room.Label + "\n" + i + (i == 1 ? " player" : " players");
        session.lostLabel = room.Label + "\nconnection lost";
        session.StartSession();
    }

    void Awake()
    {
        if (active != null && active != this)
        {
            Destroy(gameObject);
            return;
        }

        active = this;
        DontDestroyOnLoad(gameObject);
    }

    void OnApplicationQuit()
    {
        quitting = true;
        hostPending = false;
    }

    void OnDestroy()
    {
        if (active == this)
            active = null;
    }

    void Retire()
    {
        closing = true;
        returnToTitle = false;
        if (runner != null && runner.IsRunning)
            runner.Shutdown(false, ShutdownReason.Ok, false);
        if (active == this)
            active = null;
        Destroy(gameObject);
    }

    async void StartSession()
    {
        DontDestroyOnLoad(gameObject);
        if (mode == GameMode.Client)
            giveUpAt = Time.unscaledTime + JoinTimeout;

        playerPrefab = Resources.Load<NetworkObject>(PlayerResource);
        if (playerPrefab == null)
            Debug.LogError("Hd2 is missing Resources/Hd2NetPlayer.");

        runner = gameObject.AddComponent<NetworkRunner>();
        runner.ProvideInput = false;
        var sceneManager = gameObject.AddComponent<Hd2RoomScenes>();
        runner.AddCallbacks(this);
        DontDestroyOnLoad(gameObject);

        var args = new StartGameArgs
        {
            GameMode = mode,
            SessionName = room.Name,
            SceneManager = sceneManager
        };

        if (mode == GameMode.Server)
        {
            // Several rooms on one machine each need their own port.
            if (ushort.TryParse(ArgAfter("-hd2Port"), out ushort port))
                args.Address = NetAddress.Any(port);
            int index = BuildIndex(Hd2Lobby.SceneName);
            if (index < 0)
            {
                Debug.LogError("Hd2 " + Hd2Lobby.SceneName + " is not in the build.");
                hostPending = false;
                return;
            }

            stage = 1;
            stageScene = index;
            var scene = new NetworkSceneInfo();
            scene.AddSceneRef(SceneRef.FromIndex(index), LoadSceneMode.Single);
            args.PlayerCount = MaxPlayers;
            args.SessionProperties = ListProperties();
            args.Scene = scene;
        }

        try
        {
            StartGameResult result = await runner.StartGame(args);
            if (result.Ok)
            {
                Debug.Log("Hd2 session " + mode + " " + room.Name);
                return;
            }

            Debug.LogError("Hd2 session failed " + result.ShutdownReason + " " + result.ErrorMessage);
            if (mode == GameMode.Client)
                GiveUp();
        }
        catch (Exception error)
        {
            Debug.LogError("Hd2 session failed " + error.Message);
            if (mode == GameMode.Client)
                GiveUp();
        }
    }

    static int BuildIndex(string scene)
    {
        return SceneUtility.GetBuildIndexByScenePath("Assets/Scenes/" + scene + ".unity");
    }

    Dictionary<string, SessionProperty> ListProperties()
    {
        return new Dictionary<string, SessionProperty>
        {
            { LabelProperty, room.Label },
            { StageProperty, stageLabel },
            { PlayersProperty, members.Count }
        };
    }

    // Server: the title's list shows what the room is doing and who is in it. At most once a
    // second, so a burst of joins is one update.
    void KeepListed()
    {
        if (!listDirty || Time.unscaledTime < nextList || runner.SessionInfo == null || !runner.SessionInfo.IsValid)
            return;
        listDirty = false;
        nextList = Time.unscaledTime + 1f;
        runner.SessionInfo.UpdateCustomProperties(ListProperties());
    }

    void Update()
    {
        if (returnToTitle)
        {
            ReturnToTitle();
            return;
        }

        if (mode == GameMode.Server && runner != null && runner.IsRunning)
        {
            KeepListed();
            if (sceneReady)
                SpawnBotBodies();
        }

        if (mode != GameMode.Client || runner == null || !runner.IsRunning)
            return;

        if (!sceneReady)
        {
            if (giveUpAt > 0f && Time.unscaledTime >= giveUpAt)
                GiveUp();
            return;
        }

        if (readySends < ReadyResends && Time.unscaledTime >= nextReadyAt)
        {
            nextReadyAt = Time.unscaledTime + 1f;
            readySends++;
            runner.SendReliableDataToServer(ReadyKey, new[] { stage });
        }
    }

    void LateUpdate()
    {
        if (anchored)
            return;

        anchorTries++;
        if (gameObject.scene.buildIndex < 0 || anchorTries > 5)
        {
            anchored = true;
            return;
        }

        DontDestroyOnLoad(gameObject);
    }

    void GiveUp()
    {
        if (ending || mode == GameMode.Server)
            return;
        ending = true;
        giveUpAt = 0f;
        Debug.LogError("Hd2 join timed out");
        if (runner != null && runner.IsRunning)
            runner.Shutdown(false, ShutdownReason.Ok, false);
        else
            returnToTitle = true;
    }

    void ReturnToTitle()
    {
        if (returned)
            return;
        returned = true;
        returnToTitle = false;
        bool onTitle = SceneManager.GetActiveScene().name == "Title";
        if (onTitle)
        {
            pendingTitleNote = null;
            Hd2MainMenu title = FindFirstObjectByType<Hd2MainMenu>();
            if (title != null)
                title.CancelJoin();
        }
        else
        {
            pendingTitleNote = JoinFailMessage;
            SceneManager.LoadScene("Title");
        }

        if (active == this)
            active = null;
        Destroy(gameObject);
    }

    void Remember(PlayerRef player)
    {
        if (Listed(members, player))
            return;
        members.Add(player);
        listDirty = true;
        ApplyLabel();
    }

    void ForgetMember(PlayerRef player)
    {
        int id = player.PlayerId;
        for (int i = members.Count - 1; i >= 0; i--)
        {
            if (members[i].PlayerId != id)
                continue;
            members.RemoveAt(i);
            listDirty = true;
            ApplyLabel();
            return;
        }
    }

    static bool Listed(List<PlayerRef> list, PlayerRef player)
    {
        int id = player.PlayerId;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].PlayerId == id)
                return true;
        }

        return false;
    }

    static void Forget(List<PlayerRef> list, PlayerRef player)
    {
        int id = player.PlayerId;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            if (list[i].PlayerId == id)
                list.RemoveAt(i);
        }
    }

    void SeatAndSpawn(PlayerRef player)
    {
        if (!sceneReady || !RoomSceneLoaded() || playerPrefab == null || runner == null)
            return;
        if (!runner.IsPlayerValid(player) || Listed(spawnedPlayers, player))
            return;

        spawnedPlayers.Add(player);
        Forget(waiting, player);

        Hd2Team side = SideOf(player.PlayerId);
        int seat = SeatOf(player.PlayerId, side);
        Vector3 position = new Vector3(seat * 1.5f, 2.5f, side == Hd2Team.Red ? 1.5f : 0f);
        Quaternion rotation = Quaternion.identity;
        if (TryTeamSpawn(side, seat, out Vector3 spawnPosition, out Quaternion spawnRotation))
        {
            position = spawnPosition;
            rotation = spawnRotation;
        }

        NetworkObject body = runner.Spawn(playerPrefab, position, rotation, player);
        if (body == null)
        {
            Forget(spawnedPlayers, player);
            Debug.LogError("Hd2 could not spawn a player body.");
            return;
        }

        var spawned = new SpawnedBody();
        spawned.playerId = player.PlayerId;
        spawned.body = body;
        bodies.Add(spawned);
        Debug.Log("Hd2 player joined " + player.PlayerId + " at " + position.x);
    }

    // The team a player has had since they joined; a new player joins the smaller team.
    Hd2Team SideOf(int playerId)
    {
        if (sides.TryGetValue(playerId, out Hd2Team side))
            return side;
        int red = 0;
        int blue = 0;
        foreach (Hd2Team taken in sides.Values)
        {
            if (taken == Hd2Team.Red)
                red++;
            else
                blue++;
        }

        side = red < blue ? Hd2Team.Red : Hd2Team.Blue;
        sides[playerId] = side;
        return side;
    }

    // The lowest place on this map that no teammate has.
    int SeatOf(int playerId, Hd2Team side)
    {
        if (seats.TryGetValue(playerId, out int mine))
            return mine;
        for (int seat = 0; ; seat++)
        {
            bool taken = false;
            foreach (KeyValuePair<int, int> other in seats)
            {
                if (other.Value == seat && sides.TryGetValue(other.Key, out Hd2Team theirs) && theirs == side)
                    taken = true;
            }

            if (taken)
                continue;
            seats[playerId] = seat;
            return seat;
        }
    }

    static bool TryTeamSpawn(Hd2Team side, int seat, out Vector3 position, out Quaternion rotation)
    {
        position = Vector3.zero;
        rotation = Quaternion.identity;
        var points = new List<Hd2SpawnPoint>();
        foreach (Hd2SpawnPoint point in FindObjectsByType<Hd2SpawnPoint>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (point != null && point.team == side)
                points.Add(point);
        }

        if (points.Count == 0)
            return false;
        points.Sort((a, b) => a.index != b.index ? a.index.CompareTo(b.index) : string.CompareOrdinal(a.name, b.name));
        Transform spot = points[seat % points.Count].transform;
        position = spot.position;
        rotation = spot.rotation;
        return true;
    }

    void DespawnBody(PlayerRef player)
    {
        if (runner == null)
            return;
        int id = player.PlayerId;
        for (int i = bodies.Count - 1; i >= 0; i--)
        {
            if (bodies[i].playerId != id)
                continue;
            NetworkObject body = bodies[i].body;
            bodies.RemoveAt(i);
            if (body != null)
                runner.Despawn(body);
        }
    }

    static void StandDownLocalRig()
    {
        var rigs = FindObjectsByType<Hd2Locomotion>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < rigs.Length; i++)
        {
            if (rigs[i] != null)
                rigs[i].gameObject.SetActive(false);
        }
    }

    // The server runs the bots; each gets a body every headset sees (Hd2NetPlayer.IsBot).
    // Checked once a second, so bots added to the rosters later get one too.
    float nextBotCheck;
    readonly List<NetworkObject> botBodies = new List<NetworkObject>(16);

    void SpawnBotBodies()
    {
        if (Time.unscaledTime < nextBotCheck || playerPrefab == null || !RoomSceneLoaded())
            return;
        nextBotCheck = Time.unscaledTime + 1f;

        // Players take bots' places on their own team, and bots come back when players leave.
        int red = 0;
        int blue = 0;
        var net = Hd2NetPlayer.All;
        for (int i = 0; i < net.Count; i++)
        {
            if (net[i] == null || net[i].IsBot)
                continue;
            if (net[i].team == Hd2Team.Red)
                red++;
            else if (net[i].team == Hd2Team.Blue)
                blue++;
        }

        if (Hd2Shootout.Present)
            Hd2Shootout.BalanceOnline(red, blue);

        // A bot out of the match loses its body, so it leaves every scoreboard too.
        for (int i = botBodies.Count - 1; i >= 0; i--)
        {
            NetworkObject body = botBodies[i];
            Hd2NetPlayer shown = body != null ? body.GetComponent<Hd2NetPlayer>() : null;
            if (shown != null && shown.Bot != null && shown.Bot.gameObject.activeInHierarchy)
                continue;
            botBodies.RemoveAt(i);
            if (body != null)
                runner.Despawn(body);
        }

        var bots = FindObjectsByType<Hd2EnemyBot>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < bots.Length; i++)
        {
            Hd2EnemyBot bot = bots[i];
            if (bot == null || bot.team == Hd2Team.None || Hd2NetPlayer.BodyOf(bot) != null)
                continue;
            NetworkObject body = runner.Spawn(playerPrefab, bot.transform.position, bot.transform.rotation, PlayerRef.None,
                (r, spawned) => spawned.GetComponent<Hd2NetPlayer>().SetUpBot(bot));
            if (body != null)
                botBodies.Add(body);
        }
    }

    // What everyone follows here: the votes in the Lobby (Hd2NetLobby), the match elsewhere (Hd2NetMatch).
    void SpawnState()
    {
        bool lobby = Hd2Lobby.Present;
        if (runner == null || (lobby ? Hd2NetLobby.Current != null : Hd2NetMatch.Current != null))
            return;
        string resource = lobby ? LobbyResource : MatchResource;
        var prefab = Resources.Load<NetworkObject>(resource);
        if (prefab == null)
        {
            Debug.LogError("Hd2 is missing Resources/" + resource + ".");
            return;
        }

        runner.Spawn(prefab, Vector3.zero, Quaternion.identity);
    }

    void EnsureView()
    {
        if (Camera.main != null)
            return;

        var view = new GameObject("Hd2NetView");
        view.tag = "MainCamera";
        var camera = view.AddComponent<Camera>();
        camera.nearClipPlane = 0.05f;
        camera.allowHDR = false;
        view.AddComponent<AudioListener>();
        view.transform.position = new Vector3(0f, 1.6f, -4f);
        view.transform.rotation = Quaternion.LookRotation(new Vector3(0f, -0.15f, 1f));

#if !UNITY_SERVER
        if (UnityEngine.XR.XRSettings.isDeviceActive)
        {
            var driver = view.AddComponent<TrackedPoseDriver>();
            var position = new InputAction("Hd2EyePos", InputActionType.Value, "<XRHMD>/centerEyePosition", expectedControlType: "Vector3");
            var rotation = new InputAction("Hd2EyeRot", InputActionType.Value, "<XRHMD>/centerEyeRotation", expectedControlType: "Quaternion");
            position.Enable();
            rotation.Enable();
            driver.positionInput = new InputActionProperty(position);
            driver.rotationInput = new InputActionProperty(rotation);
            driver.trackingType = TrackedPoseDriver.TrackingType.RotationAndPosition;
            driver.updateType = TrackedPoseDriver.UpdateType.UpdateAndBeforeRender;
        }
#endif
    }

    void ShowRoomLabel()
    {
        if (roomLabel != null)
            return;

        var labelObject = new GameObject("Hd2RoomLabel");
        Camera view = Camera.main;
        if (view != null)
        {
            labelObject.transform.SetParent(view.transform, false);
            labelObject.transform.localPosition = new Vector3(0f, -0.22f, 1.25f);
            labelObject.transform.localRotation = Quaternion.identity;
        }
        else
        {
            labelObject.transform.position = new Vector3(0f, 2.2f, 3f);
            labelObject.transform.rotation = Quaternion.identity;
        }

        var text = Hd2Text.On(labelObject, true);
        text.fontSize = 64;
        text.characterSize = 0.018f;
        text.anchor = TextAnchor.MiddleCenter;
        text.alignment = TextAlignment.Center;
        text.color = new Color(0.55f, 1f, 0.7f, 1f);

        roomLabel = text;
        ApplyLabel();
    }

    void ApplyLabel()
    {
        if (roomLabel == null)
            return;
        int count = members.Count;
        if (count < 0)
            count = 0;
        if (count >= countLabels.Length)
            count = countLabels.Length - 1;
        string next = countLabels[count];
        if (roomLabel.text == next)
            return;
        roomLabel.text = next;
    }

    void ShowLostLabel()
    {
        if (roomLabel == null)
            return;
        if (roomLabel.text == lostLabel)
            return;
        roomLabel.text = lostLabel;
    }

    public void OnPlayerJoined(NetworkRunner runner, PlayerRef player)
    {
        Remember(player);
        if (runner == null || !runner.IsServer)
            return;
        TellStage(player);
        if (Listed(ready, player) || Listed(spawnedPlayers, player))
            SeatAndSpawn(player);
        else if (!Listed(waiting, player))
            waiting.Add(player);
    }

    bool RoomSceneLoaded()
    {
        Scene scene = SceneManager.GetActiveScene();
        return scene.IsValid() && scene.buildIndex == stageScene;
    }

    public void OnPlayerLeft(NetworkRunner runner, PlayerRef player)
    {
        Debug.Log("Hd2 player left " + player.PlayerId);
        ForgetMember(player);
        Forget(waiting, player);
        Forget(ready, player);
        Forget(spawnedPlayers, player);
        if (runner != null && runner.IsServer)
        {
            DespawnBody(player);
            sides.Remove(player.PlayerId);
            seats.Remove(player.PlayerId);
            if (Hd2Lobby.Live != null)
                Hd2Lobby.Live.DropVoter(player.PlayerId, members.Count);
            if (!keptOpen)
            {
                keptOpen = true;
                Debug.Log("Hd2 room " + room.Name + " stays open");
            }
        }
    }

    public static void CloseRoom()
    {
        var session = FindFirstObjectByType<Hd2Session>();
        if (session != null)
            session.Close();
        else if (!IsServerProcess())
            SceneManager.LoadScene(Hd2Lobby.PracticeHome ? Hd2Lobby.SceneName : "Title");
    }

    public void Close()
    {
        // The room outlives its matches.
        if (mode == GameMode.Server)
        {
            GoTo(Hd2Lobby.SceneName, stageMode, "Lobby");
            return;
        }

        if (closing)
            return;
        closing = true;
        if (runner != null && runner.IsRunning)
            runner.Shutdown(false, ShutdownReason.Ok, false);
        if (IsServerProcess())
        {
#if !UNITY_EDITOR
            Application.Quit();
#endif
            return;
        }

        SceneManager.LoadScene("Title");
    }

    /// <summary>Server: the Lobby's vote is decided and someone pressed the button.</summary>
    public static void StartMatch(Hd2Lobby.Option option)
    {
        if (Hosting)
            active.GoTo(option.Scene, option.Mode, Hd2Lobby.Columns[option.Column] + "|" + option.Label);
    }

    // Server: tells this player which map and game mode the room is on or going to.
    void TellStage(PlayerRef player)
    {
        runner.SendReliableDataToPlayer(player, StageKey, new[] { stage, (byte)stageScene, (byte)stageMode });
    }

    /// <summary>Client: false until the server has named the game mode of this map; then it is selected.</summary>
    public bool KnowsStage(int buildIndex)
    {
        if (mode != GameMode.Client)
            return true;
        if (stageScene != buildIndex)
            return false;
        Hd2GameMode.Selected = stageMode;
        return true;
    }

    // Server: takes the whole room to another map, the Lobby or a match. Everyone stays connected
    // and gets a new body once their map is ready, as does anyone who joins in the meantime.
    void GoTo(string map, Hd2GameMode.Mode next, string label)
    {
        if (!sceneReady || runner == null || !runner.IsRunning)
            return;
        int index = BuildIndex(map);
        if (index < 0)
        {
            Debug.LogError("Hd2 " + map + " is not in the build.");
            return;
        }

        stage++;
        stageScene = index;
        stageMode = next;
        stageLabel = label;
        listDirty = true;
        Hd2GameMode.Selected = next;
        for (int i = 0; i < members.Count; i++)
            TellStage(members[i]);

        sceneReady = false;
        for (int i = 0; i < bodies.Count; i++)
        {
            if (bodies[i].body != null)
                runner.Despawn(bodies[i].body);
        }

        for (int i = 0; i < botBodies.Count; i++)
        {
            if (botBodies[i] != null)
                runner.Despawn(botBodies[i]);
        }

        if (Hd2NetMatch.Current != null)
            runner.Despawn(Hd2NetMatch.Current.Object);
        if (Hd2NetLobby.Current != null)
            runner.Despawn(Hd2NetLobby.Current.Object);
        bodies.Clear();
        botBodies.Clear();
        spawnedPlayers.Clear();
        ready.Clear();
        seats.Clear();
        Debug.Log("Hd2 room " + room.Name + " goes to " + label);
        runner.LoadScene(SceneRef.FromIndex(index), LoadSceneMode.Single);
    }

    public void OnSceneLoadDone(NetworkRunner runner)
    {
        sceneReady = true;
        if (gameObject.scene.buildIndex >= 0)
            DontDestroyOnLoad(gameObject);

        if (runner != null && runner.IsServer)
        {
            hostPending = false;
            // The server is not a fighter: its copy of the scene's player rig would count as a
            // living player in every round. A plain camera watches instead.
            StandDownLocalRig();
            EnsureView();
            SpawnState();
            ShowRoomLabel();
            ApplyLabel();
            for (int i = 0; i < ready.Count; i++)
                SeatAndSpawn(ready[i]);
        }
        else
        {
            EnsureView();
            ShowRoomLabel();
            ApplyLabel();
            giveUpAt = 0f;
            nextReadyAt = Time.unscaledTime;
            readySends = 0;
        }

        Debug.Log("Hd2 scene ready");
    }

    public void OnConnectedToServer(NetworkRunner runner)
    {
        Debug.Log("Hd2 connected to " + room.Name);
    }

    public void OnShutdown(NetworkRunner runner, ShutdownReason shutdownReason)
    {
        Debug.Log("Hd2 shutdown " + shutdownReason);
        if (mode == GameMode.Server || closing)
            return;
        if (live)
        {
            ShowLostLabel();
            return;
        }

        returnToTitle = true;
        if (SceneManager.GetActiveScene().name != "Title")
            return;

        Hd2MainMenu title = FindFirstObjectByType<Hd2MainMenu>();
        if (title != null)
            title.CancelJoin();
    }

    public void OnDisconnectedFromServer(NetworkRunner runner, NetDisconnectReason reason)
    {
        Debug.Log("Hd2 disconnected " + reason);
    }

    public void OnConnectFailed(NetworkRunner runner, NetAddress remoteAddress, NetConnectFailedReason reason)
    {
        Debug.LogError("Hd2 connect failed " + reason);
    }

    public void OnObjectExitAOI(NetworkRunner runner, NetworkObject obj, PlayerRef player) { }
    public void OnObjectEnterAOI(NetworkRunner runner, NetworkObject obj, PlayerRef player) { }
    public void OnConnectRequest(NetworkRunner runner, NetworkRunnerCallbackArgs.ConnectRequest request, byte[] token) { }
    public void OnUserSimulationMessage(NetworkRunner runner, SimulationMessagePtr message) { }
    public void OnReliableDataReceived(NetworkRunner runner, PlayerRef player, ReliableKey key, ReadOnlySpan<byte> data)
    {
        if (runner == null)
            return;
        if (key == StageKey && !runner.IsServer && data.Length >= 3)
        {
            stage = data[0];
            stageScene = data[1];
            stageMode = (Hd2GameMode.Mode)data[2];
            return;
        }

        if (!runner.IsServer || key != ReadyKey || data.Length < 1 || data[0] != stage)
            return;
        if (!Listed(ready, player))
            ready.Add(player);
        SeatAndSpawn(player);
    }

    public void OnReliableDataProgress(NetworkRunner runner, PlayerRef player, ReliableKey key, float progress) { }
    public void OnInput(NetworkRunner runner, NetworkInput input) { }
    public void OnInputMissing(NetworkRunner runner, PlayerRef player, NetworkInput input) { }
    public void OnSessionListUpdated(NetworkRunner runner, List<SessionInfo> sessionList) { }
    public void OnCustomAuthenticationResponse(NetworkRunner runner, Dictionary<string, object> data) { }
    public void OnHostMigration(NetworkRunner runner, HostMigrationToken hostMigrationToken) { }
    public void OnSceneLoadStart(NetworkRunner runner)
    {
        // Also when the server starts a new match: ask for a body only once the map is back.
        sceneReady = false;
    }
}
