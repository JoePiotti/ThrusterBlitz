using System;
using System.Collections.Generic;
using Fusion;
using Fusion.Sockets;
using UnityEngine;

/// <summary>
/// The title's live list of running servers: what each one is doing and how many players it
/// has (Hd2Session publishes both). Listens only while the Multiplayer page is open, and stops
/// before a server is joined.
/// </summary>
public class Hd2ServerList : MonoBehaviour, INetworkRunnerCallbacks
{
    public struct Row
    {
        public string Name;
        public string Label;
        public string Map;
        public string Mode;
        public int Players;
        public int Capacity;
    }

    const float RetrySeconds = 10f;

    static Hd2ServerList current;

    readonly List<Row> rows = new List<Row>();
    NetworkRunner runner;
    float retryAt;
    bool closed;

    /// <summary>The servers found, by name.</summary>
    public IReadOnlyList<Row> Rows => rows;
    /// <summary>The first answer is in, so an empty list means no servers.</summary>
    public bool Answered { get; private set; }
    public bool Failed { get; private set; }
    /// <summary>Goes up with every change.</summary>
    public int Version { get; private set; }

    public static Hd2ServerList Open()
    {
        if (current == null)
            current = new GameObject("Hd2ServerList").AddComponent<Hd2ServerList>();
        return current;
    }

    public static void Close()
    {
        if (current == null)
            return;
        current.Stop();
        Destroy(current.gameObject);
        current = null;
    }

    void Update()
    {
        if (runner == null && !closed && Time.unscaledTime >= retryAt)
            Listen();
    }

    async void Listen()
    {
        retryAt = Time.unscaledTime + RetrySeconds;
        // Its own object: a runner that has shut down takes its object with it.
        var host = new GameObject("Hd2ServerListRunner");
        host.transform.SetParent(transform, false);
        NetworkRunner mine = runner = host.AddComponent<NetworkRunner>();
        mine.ProvideInput = false;
        mine.AddCallbacks(this);
        bool ok = false;
        string why = "";
        try
        {
            StartGameResult result = await mine.JoinSessionLobby(SessionLobby.ClientServer);
            ok = result.Ok;
            why = result.ShutdownReason.ToString();
        }
        catch (Exception error)
        {
            why = error.Message;
        }

        if (closed || ok)
            return;
        Debug.LogWarning("Hd2 server list failed: " + why);
        Lose();
    }

    void Lose()
    {
        if (closed)
            return;
        Failed = true;
        rows.Clear();
        Version++;
        retryAt = Time.unscaledTime + RetrySeconds;
        NetworkRunner old = runner;
        runner = null;
        if (old != null)
            Destroy(old.gameObject);
    }

    void Stop()
    {
        closed = true;
        if (runner != null)
            runner.Shutdown(false, ShutdownReason.Ok, false);
    }

    void OnDestroy()
    {
        if (!closed)
            Stop();
        if (current == this)
            current = null;
    }

    public void OnSessionListUpdated(NetworkRunner from, List<SessionInfo> sessions)
    {
        if (from != runner)
            return;
        rows.Clear();
        foreach (SessionInfo session in sessions)
        {
            if (session == null || !session.IsValid || !session.IsOpen || !session.IsVisible)
                continue;
            string stage = Text(session, Hd2Session.StageProperty, "");
            // Rooms from before the Lobby don't say what they are doing, and can't be joined.
            if (stage.Length == 0)
                continue;
            int bar = stage.IndexOf('|');
            rows.Add(new Row
            {
                Name = session.Name,
                Label = Text(session, Hd2Session.LabelProperty, session.Name),
                Map = bar > 0 ? stage.Substring(0, bar) : stage,
                Mode = bar > 0 ? stage.Substring(bar + 1) : "Voting",
                Players = Number(session, Hd2Session.PlayersProperty),
                Capacity = Hd2Session.MaxPlayers
            });
        }

        rows.Sort((a, b) => string.CompareOrdinal(a.Label, b.Label));
        Answered = true;
        Failed = false;
        Version++;
    }

    static string Text(SessionInfo session, string key, string fallback)
    {
        return session.Properties != null && session.Properties.TryGetValue(key, out SessionProperty value) && value.IsString
            ? (string)value : fallback;
    }

    static int Number(SessionInfo session, string key)
    {
        return session.Properties != null && session.Properties.TryGetValue(key, out SessionProperty value) && value.IsInt
            ? (int)value : 0;
    }

    public void OnShutdown(NetworkRunner from, ShutdownReason reason)
    {
        if (from == runner)
            Lose();
    }

    public void OnPlayerJoined(NetworkRunner runner, PlayerRef player) { }
    public void OnPlayerLeft(NetworkRunner runner, PlayerRef player) { }
    public void OnConnectedToServer(NetworkRunner runner) { }
    public void OnDisconnectedFromServer(NetworkRunner runner, NetDisconnectReason reason) { }
    public void OnConnectFailed(NetworkRunner runner, NetAddress address, NetConnectFailedReason reason) { }
    public void OnObjectExitAOI(NetworkRunner runner, NetworkObject obj, PlayerRef player) { }
    public void OnObjectEnterAOI(NetworkRunner runner, NetworkObject obj, PlayerRef player) { }
    public void OnConnectRequest(NetworkRunner runner, NetworkRunnerCallbackArgs.ConnectRequest request, byte[] token) { }
    public void OnUserSimulationMessage(NetworkRunner runner, SimulationMessagePtr message) { }
    public void OnReliableDataReceived(NetworkRunner runner, PlayerRef player, ReliableKey key, ReadOnlySpan<byte> data) { }
    public void OnReliableDataProgress(NetworkRunner runner, PlayerRef player, ReliableKey key, float progress) { }
    public void OnInput(NetworkRunner runner, NetworkInput input) { }
    public void OnInputMissing(NetworkRunner runner, PlayerRef player, NetworkInput input) { }
    public void OnCustomAuthenticationResponse(NetworkRunner runner, Dictionary<string, object> data) { }
    public void OnHostMigration(NetworkRunner runner, HostMigrationToken hostMigrationToken) { }
    public void OnSceneLoadStart(NetworkRunner runner) { }
    public void OnSceneLoadDone(NetworkRunner runner) { }
}
