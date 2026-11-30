using System.Collections.Generic;
using Fusion;
using Fusion.Editor;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Builds the test capsule and a Windows dedicated server player.
/// </summary>
public static class Hd2NetSetup
{
    const string PlayerPath = "Assets/Resources/Hd2NetPlayer.prefab";
    const string PlayAsServerKey = "Hd2PlayAsServer";

    [MenuItem("HD2/Create Net Player")]
    public static void CreatePlayer()
    {
        var body = GameObject.CreatePrimitive(PrimitiveType.Capsule);
        body.name = "Hd2NetPlayer";
        var shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader != null)
            body.GetComponent<Renderer>().sharedMaterial = new Material(shader);
        body.AddComponent<NetworkObject>();
        body.AddComponent<NetworkTransform>();
        body.AddComponent<Hd2NetPlayer>();

        if (!AssetDatabase.IsValidFolder("Assets/Resources"))
            AssetDatabase.CreateFolder("Assets", "Resources");

        PrefabUtility.SaveAsPrefabAsset(body, PlayerPath);
        Object.DestroyImmediate(body);
        NetworkProjectConfigUtilities.RebuildPrefabTable();
        Debug.Log("Hd2 net player saved.");
    }

    const string MatchPath = "Assets/Resources/Hd2NetMatch.prefab";

    /// <summary>The online match state object the server spawns in each room (Hd2NetMatch).</summary>
    [MenuItem("HD2/Create Net Match")]
    public static void CreateMatch()
    {
        var match = new GameObject("Hd2NetMatch");
        match.AddComponent<NetworkObject>();
        match.AddComponent<Hd2NetMatch>();
        PrefabUtility.SaveAsPrefabAsset(match, MatchPath);
        Object.DestroyImmediate(match);
        NetworkProjectConfigUtilities.RebuildPrefabTable();
        Debug.Log("Hd2 net match saved.");
    }

    [MenuItem("HD2/Server Room/Elimination")]
    static void RoomElimination() => SessionState.SetString(Hd2Session.ServerRoomKey, "hd2-elimination");

    [MenuItem("HD2/Server Room/Elimination", true)]
    static bool RoomEliminationCheck() => Check("HD2/Server Room/Elimination", "hd2-elimination");

    [MenuItem("HD2/Server Room/Team Deathmatch")]
    static void RoomDeathmatch() => SessionState.SetString(Hd2Session.ServerRoomKey, "hd2-deathmatch");

    [MenuItem("HD2/Server Room/Team Deathmatch", true)]
    static bool RoomDeathmatchCheck() => Check("HD2/Server Room/Team Deathmatch", "hd2-deathmatch");

    static bool Check(string path, string room)
    {
        string chosen = SessionState.GetString(Hd2Session.ServerRoomKey, Hd2Session.Rooms[0].Name);
        Menu.SetChecked(path, chosen == room);
        return true;
    }

    /// <summary>Plays this Editor as the server of the room chosen under HD2 > Server Room.</summary>
    [MenuItem("HD2/Play As Server")]
    public static void PlayAsServer()
    {
        SessionState.SetBool(PlayAsServerKey, true);
        EditorApplication.EnterPlaymode();
    }

    [MenuItem("HD2/Build Test Server")]
    public static void BuildServer()
    {
        var scenes = new List<string>();
        foreach (EditorBuildSettingsScene scene in EditorBuildSettings.scenes)
        {
            if (scene.enabled)
                scenes.Add(scene.path);
        }

        var options = new BuildPlayerOptions
        {
            scenes = scenes.ToArray(),
            locationPathName = "Builds/Hd2Server/Hd2Server.exe",
            target = BuildTarget.StandaloneWindows64,
            subtarget = (int)StandaloneBuildSubtarget.Server,
            options = BuildOptions.Development
        };
        var report = BuildPipeline.BuildPlayer(options);
        Debug.Log("Hd2 server build " + report.summary.result + " " + report.summary.totalErrors);
    }
}
