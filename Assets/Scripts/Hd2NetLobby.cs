using Fusion;
using UnityEngine;

/// <summary>
/// The Lobby's state online. The server spawns one while its room is in the Lobby
/// (Hd2Session); Hd2Lobby there counts the votes and writes the phase, the time left, the
/// winner and every mode's votes here, and everyone else's Hd2Lobby shows them. Players send
/// their vote, and the press of the start button, back through it.
/// </summary>
public class Hd2NetLobby : NetworkBehaviour
{
    const int MaxOptions = 20;

    public static Hd2NetLobby Current { get; private set; }

    [Networked] byte NetPhase { get; set; }
    [Networked] sbyte NetWinner { get; set; }
    [Networked] TickTimer Timer { get; set; }
    [Networked, Capacity(MaxOptions)] NetworkArray<byte> NetVotes => default;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        Current = null;
    }

    public override void Spawned()
    {
        if (Object.HasStateAuthority)
            NetWinner = -1;
        Current = this;
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        if (Current == this)
            Current = null;
    }

    public Hd2Lobby.Phase State => (Hd2Lobby.Phase)NetPhase;
    public int Winner => NetWinner;
    public int VotesFor(int option) => option >= 0 && option < MaxOptions ? NetVotes[option] : 0;

    public float SecondsLeft
    {
        get
        {
            float? left = Timer.RemainingTime(Runner);
            return State == Hd2Lobby.Phase.Voting && left.HasValue ? Mathf.Max(0f, left.Value) : 0f;
        }
    }

    /// <summary>Server: the Lobby's current state, for everyone.</summary>
    public void Publish(Hd2Lobby.Phase phase, float seconds, int winner, int[] votes)
    {
        if (!Object.HasStateAuthority)
            return;
        if (State != phase)
        {
            if (phase == Hd2Lobby.Phase.Voting)
                Timer = TickTimer.CreateFromSeconds(Runner, seconds);
            NetPhase = (byte)phase;
            NetWinner = (sbyte)winner;
        }

        for (int i = 0; i < votes.Length && i < MaxOptions; i++)
        {
            byte count = (byte)Mathf.Clamp(votes[i], 0, 255);
            if (NetVotes[i] != count)
                NetVotes.Set(i, count);
        }
    }

    public void SendVote(int option) => RPC_Vote((byte)option);
    public void SendStart() => RPC_Start();

    [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
    void RPC_Vote(byte option, RpcInfo info = default)
    {
        if (Hd2Lobby.Live != null && info.Source.IsRealPlayer)
            Hd2Lobby.Live.TakeVote(info.Source.PlayerId, option);
    }

    [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
    void RPC_Start(RpcInfo info = default)
    {
        if (Hd2Lobby.Live != null)
            Hd2Lobby.Live.StartMatch();
    }
}
