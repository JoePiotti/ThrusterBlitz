using Fusion;
using UnityEngine;

/// <summary>
/// The online match state everyone follows. The server spawns one per room
/// (Hd2Session) and its Elimination writes the round number, phase, time left in that
/// phase, both teams' points and the last round's winner here. Every client's
/// Elimination follows it instead of running its own rounds: it resets and arms its
/// player when the round number changes, opens the gates when the phase goes live, and
/// announces the result the server decided. Late joiners get the current state.
/// </summary>
public class Hd2NetMatch : NetworkBehaviour
{
    /// <summary>The room's match, while online.</summary>
    public static Hd2NetMatch Current { get; private set; }

    /// <summary>This game is the server and runs the match.</summary>
    public static bool Serving => Current != null && Current.Ready && Current.Object.HasStateAuthority;

    /// <summary>This game is a client and follows the server's match.</summary>
    public static bool Following => Current != null && Current.Ready && !Current.Object.HasStateAuthority;

    [Networked] public int Round { get; private set; }
    [Networked] public byte Phase { get; private set; }
    [Networked] public byte Winner { get; private set; }
    [Networked] public byte Red { get; private set; }
    [Networked] public byte Blue { get; private set; }
    [Networked] TickTimer PhaseTimer { get; set; }

    /// <summary>The server rolled Night Mode for this room, so every player sees the same sky.</summary>
    [Networked] public NetworkBool Night { get; private set; }

    bool Ready => Object != null && Object.IsValid;

    /// <summary>Seconds left in the server's current phase.</summary>
    public float SecondsLeft
    {
        get
        {
            if (!Ready)
                return 0f;
            float? left = PhaseTimer.RemainingTime(Runner);
            return left.HasValue ? Mathf.Max(0f, left.Value) : 0f;
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        Current = null;
    }

    public override void Spawned()
    {
        Current = this;
        if (Object.HasStateAuthority)
            Night = Random.value < Hd2NightMode.Chance;
    }

    /// <summary>The server's Night Mode roll, once this game has the room's match state.</summary>
    public static bool TryGetNight(out bool night)
    {
        night = false;
        if (Current == null || !Current.Ready)
            return false;
        night = Current.Night;
        return true;
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        if (Current == this)
            Current = null;
    }

    /// <summary>The server's Elimination publishes each phase change. Ignored elsewhere.</summary>
    public void Publish(int round, byte phase, float seconds, int red, int blue, Hd2Team winner)
    {
        if (!Ready || !Object.HasStateAuthority)
            return;
        Round = round;
        Phase = phase;
        PhaseTimer = TickTimer.CreateFromSeconds(Runner, Mathf.Max(0f, seconds));
        Red = (byte)Mathf.Clamp(red, 0, 255);
        Blue = (byte)Mathf.Clamp(blue, 0, 255);
        Winner = (byte)winner;
    }
}
