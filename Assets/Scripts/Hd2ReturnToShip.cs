using UnityEngine;

/// <summary>
/// After any match ends, waits while the end-of-match summary is on screen, then leaves the
/// match and returns to the spaceship cabin (Title) so a new game can be picked. A match
/// picked in the practice Lobby ends back there.
/// Hd2MatchStats starts it when the end-of-match bonus is paid. Online the server waits a
/// little longer, until everyone has seen the summary, then takes the whole room back to the
/// Lobby; the players only leave on their own if that never comes.
/// </summary>
public class Hd2ReturnToShip : MonoBehaviour
{
    /// <summary>The HUD's pause before the end-of-match summary, plus the 10 s it stays up.</summary>
    public const float DelaySeconds = Hd2Hud.SummaryDelay + 10f;

    const float ServerExtraSeconds = 2f;
    const float PlayerPatience = 20f;

    float leaveAt;

    public static void Begin()
    {
        if (FindFirstObjectByType<Hd2ReturnToShip>() != null)
            return;
        var go = new GameObject("ReturnToShip");
        go.AddComponent<Hd2ReturnToShip>().leaveAt = Time.unscaledTime + DelaySeconds + (Hd2Session.Hosting ? ServerExtraSeconds : Hd2Session.Online ? PlayerPatience : 0f);
    }

    void Update()
    {
        if (Time.unscaledTime < leaveAt)
            return;
        enabled = false;
        // Stops the match, shuts down the network session and loads Title. On a server: the Lobby.
        Hd2Locomotion.EndMatch();
    }
}
