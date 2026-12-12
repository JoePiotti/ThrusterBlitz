using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// The Lobby scene: where the players of one server vote for their next match.
///
/// The first vote starts a 30 second timer. Votes can be changed until it ends; then the mode
/// with the most votes wins (a draw is decided at random), the start button rises out of the
/// floor, and when someone presses it the ship jumps (Hd2Warp) and the match begins. A player who leaves takes their vote
/// along, and with no votes left the timer stops.
///
/// Online the server counts (Hd2NetLobby carries the state to everyone and the votes back).
/// Offline the same rules run here for one player.
///
/// Nobody can be hurt here (Hd2Health), and weapons only exist inside a player's own practice
/// base (Hd2LobbyBase): walking out empties both hands.
/// </summary>
[DefaultExecutionOrder(600)]
public class Hd2Lobby : MonoBehaviour
{
    public const string SceneName = "Lobby";
    public const float VoteSeconds = 15f;
    const float RiseSeconds = 2.2f;

    public enum Phase : byte
    {
        Waiting,
        Voting,
        Decided,
        /// <summary>The button was pressed: the ship is jumping, and the match loads at the end.</summary>
        Jumping
    }

    /// <summary>One cell of the voting screen: a game mode on a map.</summary>
    public sealed class Option
    {
        public int Column;
        public string Label;
        public Hd2GameMode.Mode Mode;
        /// <summary>The map's scene, or null while the mode has not been made for it.</summary>
        public string Scene;
        /// <summary>The match is shared between players, so a server may run it.</summary>
        public bool Online;

        public bool Playable(bool online)
        {
            return Scene != null && (Online || !online);
        }
    }

    public static readonly string[] Columns = { "Arena", "Fortress", "Crash Site" };

    /// <summary>
    /// Every cell, top to bottom within its column. To switch a mode on online, set Online once
    /// its match follows the server; until then the screen shows it as coming soon. The title's
    /// practice list is made from the same table.
    /// </summary>
    public static readonly Option[] Options =
    {
        new Option { Column = 0, Label = "Control Point", Mode = Hd2GameMode.Mode.ControlPoint, Scene = "Shootout" },
        new Option { Column = 0, Label = "Team Death Match", Mode = Hd2GameMode.Mode.TeamDeathmatch, Scene = "Shootout", Online = true },
        new Option { Column = 0, Label = "Elimination", Mode = Hd2GameMode.Mode.Elimination, Scene = "Shootout", Online = true },

        new Option { Column = 1, Label = "Team Death Match", Mode = Hd2GameMode.Mode.TeamDeathmatch },
        new Option { Column = 1, Label = "Control Point", Mode = Hd2GameMode.Mode.ControlPoint },
        new Option { Column = 1, Label = "King of the Hill", Mode = Hd2GameMode.Mode.KingOfTheHill, Scene = "Fortress" },
        new Option { Column = 1, Label = "Capture the Flag", Mode = Hd2GameMode.Mode.CaptureTheFlag, Scene = "Fortress" },
        new Option { Column = 1, Label = "Payload Race", Mode = Hd2GameMode.Mode.TeamDeathmatch, Scene = "PayloadRace" },
        new Option { Column = 1, Label = "Domination" },

        new Option { Column = 2, Label = "Team Death Match", Mode = Hd2GameMode.Mode.TeamDeathmatch, Scene = "Roswell" },
        new Option { Column = 2, Label = "Control Point", Mode = Hd2GameMode.Mode.ControlPoint, Scene = "Roswell" },
        new Option { Column = 2, Label = "King of the Hill", Mode = Hd2GameMode.Mode.KingOfTheHill, Scene = "Roswell" },
        new Option { Column = 2, Label = "Capture the Flag", Mode = Hd2GameMode.Mode.CaptureTheFlag, Scene = "Roswell" },
    };

    /// <summary>The Lobby is the loaded scene.</summary>
    public static bool Present => Live != null;
    public static Hd2Lobby Live { get; private set; }

    /// <summary>Offline: this match was picked in the practice Lobby, so it ends back there.</summary>
    public static bool PracticeHome;

    [Tooltip("The button in the middle. It waits under the floor until a mode is chosen.")]
    public Hd2TeamButton startButton;
    [Tooltip("How far under the floor the button waits.")]
    public float buttonDepth = 1.35f;
    [Tooltip("The two halves of the hatch over the button. They slide apart along their own right axis.")]
    public Transform[] hatch = new Transform[0];
    public float hatchSlide = 0.62f;
    [Tooltip("Sound of the button rising.")]
    public AudioClip riseSound;

    public Phase State { get; private set; }
    public float SecondsLeft { get; private set; }
    /// <summary>The chosen option once decided, or -1.</summary>
    public int Winner { get; private set; } = -1;
    /// <summary>This player's own vote, or -1.</summary>
    public int MyVote { get; private set; } = -1;

    readonly int[] counts = new int[Options.Length];
    // The voters and what they picked, kept by whoever counts: the server, or this game offline.
    readonly Dictionary<int, int> votes = new Dictionary<int, int>();
    float endsAt;
    float risen;
    bool started;
    float jumpAt;
    bool jumpShown;
    Hd2Warp warp;
    bool rising;
    float nextStartAsk;
    Vector3 buttonUp;
    Vector3[] hatchShut;
    AudioSource voice;
    AudioClip click;
    Hd2PlayerDeath arms;
    bool hasWeapons;

    static bool Online => Hd2Session.Online;
    /// <summary>This game counts the votes.</summary>
    static bool Counting => !Online || Hd2Session.Hosting;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        Live = null;
        PracticeHome = false;
    }

    public int Votes(int option)
    {
        return option >= 0 && option < counts.Length ? counts[option] : 0;
    }

    public static bool CanVote(int option)
    {
        return option >= 0 && option < Options.Length && Options[option].Playable(Online);
    }

    void Awake()
    {
        Live = this;
        gameObject.AddComponent<Hd2FistBump>();
        if (startButton != null)
        {
            buttonUp = startButton.transform.localPosition;
            startButton.transform.localPosition = buttonUp + Vector3.down * buttonDepth;
            // Off while hidden: it can't be pressed through the floor, and shows no beam.
            startButton.gameObject.SetActive(false);
        }

        // An invisible lid on the shaft at floor height: with the hatch open, players walk over the
        // gap around the button instead of dropping down beside it. The hatch slides as far as the
        // hole is wide.
        if (startButton != null && hatch.Length > 0)
        {
            var lid = new GameObject("Shaft Lid");
            lid.transform.SetParent(startButton.transform.parent, false);
            lid.transform.localPosition = new Vector3(buttonUp.x, -0.05f, buttonUp.z);
            lid.AddComponent<BoxCollider>().size = new Vector3(hatchSlide * 2f, 0.1f, hatchSlide * 2f);
        }

        hatchShut = new Vector3[hatch.Length];
        for (int i = 0; i < hatch.Length; i++)
            hatchShut[i] = hatch[i] != null ? hatch[i].localPosition : Vector3.zero;
        click = Resources.Load<AudioClip>("Audio/ButtonClick");
        voice = gameObject.AddComponent<AudioSource>();
        voice.playOnAwake = false;
        voice.spatialBlend = 0f;
    }

    void Start()
    {
        PracticeHome = false;
        Hd2SpawnField.SetLocked(false);
    }

    void OnDestroy()
    {
        if (Live == this)
            Live = null;
    }

    void Update()
    {
        if (Counting)
            Count();
        else
            Follow();
        RaiseButton();
        WatchButton();
        ShowJump();
    }

    void LateUpdate()
    {
        WatchArms();
    }

    // ---------------------------------------------------------------- voting

    /// <summary>The local player picks an option on the screen.</summary>
    public void Vote(int option)
    {
        if (State >= Phase.Decided || !CanVote(option) || option == MyVote)
            return;
        MyVote = option;
        if (click != null)
            voice.PlayOneShot(click, 0.7f);
        if (!Online)
            TakeVote(0, option);
        else if (Hd2NetLobby.Current != null)
            Hd2NetLobby.Current.SendVote(option);
    }

    /// <summary>Whoever counts: a player votes, or moves their vote.</summary>
    public void TakeVote(int voter, int option)
    {
        if (!Counting || State >= Phase.Decided || !CanVote(option))
            return;
        votes[voter] = option;
        if (State == Phase.Waiting)
        {
            State = Phase.Voting;
            endsAt = Time.unscaledTime + VoteSeconds;
        }

        Tally();
    }

    /// <summary>Whoever counts: a player left, and their vote goes with them.</summary>
    public void DropVoter(int voter, int playersLeft)
    {
        if (!Counting)
            return;
        bool had = votes.Remove(voter);
        if (State == Phase.Voting && had)
        {
            Tally();
            if (votes.Count == 0)
                StartOver();
        }
        else if (State >= Phase.Decided && playersLeft <= 0)
            StartOver();
    }

    void StartOver()
    {
        votes.Clear();
        started = false;
        State = Phase.Waiting;
        Winner = -1;
        MyVote = -1;
        Tally();
    }

    void Tally()
    {
        System.Array.Clear(counts, 0, counts.Length);
        foreach (int option in votes.Values)
            counts[option]++;
    }

    void Count()
    {
        SecondsLeft = State == Phase.Voting ? Mathf.Max(0f, endsAt - Time.unscaledTime) : 0f;
        if (State == Phase.Voting && SecondsLeft <= 0f)
        {
            Winner = Leader();
            State = Phase.Decided;
            Debug.Log("Hd2 lobby chose " + Columns[Options[Winner].Column] + " " + Options[Winner].Label);
        }

        if (State == Phase.Jumping && Time.unscaledTime >= jumpAt)
            Arrive();

        if (Online && Hd2NetLobby.Current != null)
            Hd2NetLobby.Current.Publish(State, SecondsLeft, Winner, counts);
    }

    // The most votes; between equals, any of them.
    int Leader()
    {
        int best = 0;
        for (int i = 0; i < counts.Length; i++)
            best = Mathf.Max(best, counts[i]);
        int ties = 0;
        int pick = 0;
        for (int i = 0; i < counts.Length; i++)
        {
            if (counts[i] != best || !CanVote(i))
                continue;
            ties++;
            if (Random.Range(0, ties) == 0)
                pick = i;
        }

        return pick;
    }

    void Follow()
    {
        Hd2NetLobby net = Hd2NetLobby.Current;
        if (net == null)
            return;
        Phase now = net.State;
        if (now == Phase.Waiting && State != Phase.Waiting)
            MyVote = -1;
        State = now;
        SecondsLeft = net.SecondsLeft;
        Winner = net.Winner;
        for (int i = 0; i < counts.Length; i++)
            counts[i] = net.VotesFor(i);
    }

    // ---------------------------------------------------------------- the button

    void RaiseButton()
    {
        if (startButton == null)
            return;
        bool up = State >= Phase.Decided;
        if (up && !rising && riseSound != null)
            AudioSource.PlayClipAtPoint(riseSound, transform.TransformPoint(buttonUp), 0.8f);
        rising = up;
        float before = risen;
        risen = Mathf.MoveTowards(risen, up ? 1f : 0f, Time.deltaTime / RiseSeconds);
        if (Mathf.Approximately(before, risen))
            return;

        // The hatch opens in the first third, then the button comes up through it.
        float open = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(risen * 3f));
        float lift = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((risen - 0.3f) / 0.7f));
        for (int i = 0; i < hatch.Length; i++)
        {
            if (hatch[i] != null)
                hatch[i].localPosition = hatchShut[i] + hatch[i].localRotation * Vector3.right * (hatchSlide * open);
        }

        startButton.transform.localPosition = buttonUp + Vector3.down * (buttonDepth * (1f - lift));
        bool shown = risen > 0f;
        if (startButton.gameObject.activeSelf != shown)
            startButton.gameObject.SetActive(shown);
        if (!up && risen <= 0f)
            startButton.ResetClaim();
    }

    void WatchButton()
    {
        if (started || startButton == null || State != Phase.Decided || risen < 1f || startButton.Owner == Hd2Team.None)
            return;
        if (Online)
        {
            // The server starts the match; ask again if it did not hear.
            if (!Hd2Session.Hosting && Hd2NetLobby.Current != null && Time.unscaledTime >= nextStartAsk)
            {
                nextStartAsk = Time.unscaledTime + 1f;
                Hd2NetLobby.Current.SendStart();
            }

            return;
        }

        StartMatch();
    }

    /// <summary>Whoever counts: the button was pressed, so the ship jumps. Ignored until a mode is chosen.</summary>
    public void StartMatch()
    {
        if (!Counting || started || State != Phase.Decided || Winner < 0)
            return;
        started = true;
        State = Phase.Jumping;
        jumpAt = Time.unscaledTime + Hd2Warp.Seconds;
        Debug.Log("Hd2 lobby jumps to " + Columns[Options[Winner].Column] + " " + Options[Winner].Label);
    }

    // Whoever counts: the jump is over, so the match begins.
    void Arrive()
    {
        if (!started)
            return;
        started = false;
        Option option = Options[Winner];
        if (Online)
        {
            Hd2Session.StartMatch(option);
            return;
        }

        PracticeHome = true;
        Hd2GameMode.Selected = option.Mode;
        SceneManager.LoadScene(option.Scene);
    }

    // Everyone sees and hears the jump, the server's game too when it has a screen.
    void ShowJump()
    {
        bool jumping = State == Phase.Jumping;
        if (jumping == jumpShown)
            return;
        jumpShown = jumping;
        if (jumping)
            warp = Hd2Warp.Begin();
        else if (warp != null)
        {
            warp.Stop();
            warp = null;
        }
    }

    // ---------------------------------------------------------------- weapons

    /// <summary>In the Lobby, a player outside their own practice base carries no weapons.</summary>
    public static bool Unarmed(Hd2Locomotion player)
    {
        return Present && player != null && !Hd2LobbyBase.Holds(player);
    }

    void WatchArms()
    {
        Hd2Locomotion player = Hd2Locomotion.InScene;
        if (player == null)
            return;
        if (arms == null || arms.gameObject != player.gameObject)
        {
            arms = player.GetComponent<Hd2PlayerDeath>();
            hasWeapons = true;
        }

        if (arms == null)
            return;
        bool should = !Unarmed(player);
        if (should == hasWeapons)
            return;
        hasWeapons = should;
        if (should)
            arms.Rearm();
        else
            arms.Disarm();
    }
}
