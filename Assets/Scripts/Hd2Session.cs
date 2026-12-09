using System;
using System.Collections.Generic;
using Fusion;
using Fusion.Sockets;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.SceneManagement;

/// <summary>
/// Online rooms. Each room is one Fusion server playing one game mode on one map (Rooms).
/// A server process runs one room, picked with -hd2Room name on its command line (or
/// HD2 > Server Room in the Editor); run one server per room, each on its own port
/// (-hd2Port). The server loads the room's map and stays there, reloading it for a fresh
/// match each time one ends; clients join a room by name from the title. A body is
/// spawned only after the client has loaded the map.
/// </summary>
public class Hd2Session : MonoBehaviour, INetworkRunnerCallbacks
{
    /// <summary>An online room: its session name, title-screen name, game mode and map.</summary>
    public sealed class Room
    {
        public string Name;
        public string Label;
        public Hd2GameMode.Mode Mode;
        public string Scene;
    }

    /// <summary>Every online room. The game modes here are the ones the server runs for everyone.</summary>
    public static readonly Room[] Rooms =
    {
        new Room { Name = "hd2-elimination", Label = "Elimination (online)", Mode = Hd2GameMode.Mode.Elimination, Scene = "Shootout" },
        new Room { Name = "hd2-deathmatch", Label = "Team Deathmatch (online)", Mode = Hd2GameMode.Mode.TeamDeathmatch, Scene = "Shootout" }
    };

    public const string JoinFailMessage = "Could not join the room";
    public const string JoiningMessage = "Joining the room";
    const string PlayerResource = "Hd2NetPlayer";
    const string MatchResource = "Hd2NetMatch";
    const string PlayAsServerKey = "Hd2PlayAsServer";
    /// <summary>Editor: the room HD2 > Play As Server opens (SessionState).</summary>
    public const string ServerRoomKey = "Hd2ServerRoom";
    const float JoinTimeout = 30f;
    const int ReadyResends = 8;
    const int MaxShownPlayers = 10;

    Room room;
    string[] countLabels;
    string lostLabel;

    static readonly ReliableKey ReadyKey = ReliableKey.FromInts(0x48443201, 0, 0, 0);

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
    int spawnCount;
    int readySends;
    float giveUpAt;
    float nextReadyAt;
    Hd2Text roomLabel;
    readonly List<PlayerRef> members = new List<PlayerRef>(8);
    readonly List<PlayerRef> waiting = new List<PlayerRef>(8);
    readonly List<PlayerRef> ready = new List<PlayerRef>(8);
    readonly List<PlayerRef> spawnedPlayers = new List<PlayerRef>(8);
    readonly List<SpawnedBody> bodies = new List<SpawnedBody>(8);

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

    /// <summary>The room a server process runs: -hd2Room name, or the Editor's choice, else the first.</summary>
    static Room ServerRoom()
    {
        string wanted = ArgAfter("-hd2Room");
#if UNITY_EDITOR
        if (string.IsNullOrEmpty(wanted))
            wanted = UnityEditor.SessionState.GetString(ServerRoomKey, "");
#endif
        for (int i = 0; i < Rooms.Length; i++)
        {
            if (Rooms[i].Name == wanted)
                return Rooms[i];
        }

        if (!string.IsNullOrEmpty(wanted))
            Debug.LogWarning("Hd2 has no room " + wanted + "; running " + Rooms[0].Name);
        return Rooms[0];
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
                Debug.LogError("Hd2 server stopped before Shootout loaded.");
                return;
            }
        }

        Hd2GameMode.Selected = room.Mode;
        var host = new GameObject("Hd2Session");
        DontDestroyOnLoad(host);
        var session = host.AddComponent<Hd2Session>();
        session.mode = mode;
        session.room = room;
        session.countLabels = new string[MaxShownPlayers + 1];
        for (int i = 0; i <= MaxShownPlayers; i++)
            session.countLabels[i] = room.Name + "\n" + i + (i == 1 ? " player" : " players");
        session.lostLabel = room.Name + "\nconnection lost";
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
        var sceneManager = gameObject.AddComponent<NetworkSceneManagerDefault>();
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
            int index = SceneUtility.GetBuildIndexByScenePath("Assets/Scenes/" + room.Scene + ".unity");
            if (index < 0)
            {
                Debug.LogError("Hd2 " + room.Scene + " is not in the build.");
                hostPending = false;
                return;
            }

            var scene = new NetworkSceneInfo();
            scene.AddSceneRef(SceneRef.FromIndex(index), LoadSceneMode.Single);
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

    void Update()
    {
        if (returnToTitle)
        {
            ReturnToTitle();
            return;
        }

        if (mode == GameMode.Server && sceneReady && runner != null && runner.IsRunning)
            SpawnBotBodies();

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
            runner.SendReliableDataToServer(ReadyKey, ReadOnlySpan<byte>.Empty);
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

        int nth = spawnCount;
        spawnCount++;
        Vector3 position = new Vector3(nth * 1.5f, 2.5f, 0f);
        Quaternion rotation = Quaternion.identity;
        if (TryTeamSpawn(nth, out Vector3 spawnPosition, out Quaternion spawnRotation))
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

    static bool TryTeamSpawn(int nth, out Vector3 position, out Quaternion rotation)
    {
        position = Vector3.zero;
        rotation = Quaternion.identity;
        Hd2Team side = (nth % 2) == 0 ? Hd2Team.Blue : Hd2Team.Red;
        int slot = nth / 2;
        var points = UnityEngine.Object.FindObjectsByType<Hd2SpawnPoint>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        int matches = 0;
        for (int i = 0; i < points.Length; i++)
        {
            if (points[i] != null && points[i].team == side)
                matches++;
        }

        if (matches == 0)
            return false;

        int want = slot % matches;
        int seen = 0;
        for (int i = 0; i < points.Length; i++)
        {
            if (points[i] == null || points[i].team != side)
                continue;
            if (seen == want)
            {
                position = points[i].transform.position;
                rotation = points[i].transform.rotation;
                return true;
            }

            seen++;
        }

        return false;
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

    // The match state everyone follows (Hd2NetMatch), one per room.
    void SpawnMatch()
    {
        if (runner == null || Hd2NetMatch.Current != null)
            return;
        var prefab = Resources.Load<NetworkObject>(MatchResource);
        if (prefab == null)
        {
            Debug.LogError("Hd2 is missing Resources/Hd2NetMatch.");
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
        if (Listed(ready, player) || Listed(spawnedPlayers, player))
            SeatAndSpawn(player);
        else if (!Listed(waiting, player))
            waiting.Add(player);
    }

    bool RoomSceneLoaded()
    {
        Scene scene = SceneManager.GetActiveScene();
        return scene.IsValid() && scene.name == room.Scene;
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
            SceneManager.LoadScene("Title");
    }

    public void Close()
    {
        // The room outlives its matches.
        if (mode == GameMode.Server)
        {
            NextMatch();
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

    // Server: the match is over and its players have gone back to their ships. Loads the map
    // again, which resets the score, bots, pickups and night roll. Anyone who joined in
    // the meantime reloads with it, and gets a new body once their map is ready.
    void NextMatch()
    {
        if (!sceneReady || runner == null || !runner.IsRunning)
            return;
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
        bodies.Clear();
        botBodies.Clear();
        spawnedPlayers.Clear();
        ready.Clear();
        spawnCount = 0;
        Debug.Log("Hd2 room " + room.Name + " starts a new match");
        runner.LoadScene(SceneRef.FromIndex(SceneManager.GetActiveScene().buildIndex), LoadSceneMode.Single);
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
            SpawnMatch();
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
        if (runner == null || !runner.IsServer || key != ReadyKey)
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
