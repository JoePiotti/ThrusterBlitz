using System.Collections;
using Fusion;
using UnityEngine;

/// <summary>
/// Loads an online room's maps. A client waits with each map until the server has said which
/// game mode it plays there (Hd2Session.KnowsStage), because the map sets itself up for the
/// mode the moment it loads.
/// </summary>
public class Hd2RoomScenes : NetworkSceneManagerDefault
{
    const float Patience = 15f;

    protected override IEnumerator LoadSceneCoroutine(SceneRef sceneRef, NetworkLoadSceneParameters sceneParams)
    {
        var session = GetComponent<Hd2Session>();
        float until = Time.unscaledTime + Patience;
        while (session != null && sceneRef.IsIndex && !session.KnowsStage(sceneRef.AsIndex))
        {
            if (Time.unscaledTime > until)
            {
                Debug.LogWarning("Hd2 never heard which game mode to load.");
                break;
            }

            yield return null;
        }

        IEnumerator load = base.LoadSceneCoroutine(sceneRef, sceneParams);
        while (load.MoveNext())
            yield return load.Current;
    }
}
