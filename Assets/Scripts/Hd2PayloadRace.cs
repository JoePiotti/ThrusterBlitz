using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Payload Race: each team pushes its own cart (Hd2Payload with that team) along its own rail.
/// A cart moves while its team stands on it (faster with 2, fastest with 3) and stops while any
/// enemy stands on it.
///
/// Each team's track loops back so its finish is near its base. Teams are filled to five as in
/// Team Death Match, then a 3, 2, 1 countdown (shields shut, carts still) opens the gates.
///
/// The HUD and each cart's own screen show its progress along its rail (23.4%). The first cart to 100% wins; when
/// the 15-minute clock runs out the cart further along wins, and an exact tie is a draw.
///
/// Bots play the race themselves (Hd2EnemyBot.TickRace).
/// </summary>
[DefaultExecutionOrder(100)]
public class Hd2PayloadRace : MonoBehaviour
{
    public const float CountdownSeconds = 3f;
    const float GoShownSeconds = 1f;
    public const float MatchSeconds = 900f;

    /// <summary>True while a Payload Race runs in the loaded map.</summary>
    public static bool Present { get; private set; }

    static Hd2PayloadRace live;

    /// <summary>Seconds left on the match clock.</summary>
    public static float TimeLeft { get; private set; } = MatchSeconds;

    /// <summary>True once the race has a result (a win or a draw); the carts stop.</summary>
    public static bool Decided { get; private set; }

    class Side
    {
        public Hd2Team team;
        public float startDistance = -1f;
    }

    readonly Side blue = new Side { team = Hd2Team.Blue };
    readonly Side red = new Side { team = Hd2Team.Red };

    AudioSource voice;
    AudioClip countdownClip;
    AudioClip buzzer;
    AudioClip redLead;
    AudioClip blueLead;
    AudioClip queuedLead;
    // The team whose cart is ahead, once one has pulled clear (None before that).
    Hd2Team leader = Hd2Team.None;
    // A cart must be this many percent ahead to take the lead, so a neck-and-neck race
    // doesn't flip the call back and forth.
    const float LeadMargin = 0.5f;
    float matchEndsAt;
    bool warned;
    bool finalWarned;
    Hd2Text banner;
    bool gatesOpen;
    float gatesOpenAt;
    float goShownUntil;

    /// <summary>"3", "2", "1" before the start, then "GO!" briefly. Null otherwise.</summary>
    public static string CountdownText
    {
        get
        {
            if (live == null)
                return null;
            if (!live.gatesOpen)
                return Mathf.Clamp(Mathf.CeilToInt(live.gatesOpenAt - Time.time), 1, Mathf.CeilToInt(CountdownSeconds)).ToString();
            if (Time.time < live.goShownUntil)
                return "GO!";
            return null;
        }
    }

    /// <summary>
    /// How far the team's cart has come, 0 to 100, from where it started to the rail's end.
    /// </summary>
    public static float Progress(Hd2Team team)
    {
        if (live == null)
            return 0f;
        Side side = team == Hd2Team.Red ? live.red : team == Hd2Team.Blue ? live.blue : null;
        Hd2Payload cart = Hd2Payload.ForTeam(team);
        if (side == null || cart == null || cart.rail == null || side.startDistance < 0f)
            return 0f;
        if (cart.AtEnd)
            return 100f;
        float start = side.startDistance;
        float run = cart.rail.length - start;
        if (run <= 0.01f)
            return 0f;
        return Mathf.Clamp(100f * (cart.FrontDistance - start) / run, 0f, 100f);
    }

    /// <summary>Progress as the HUD shows it: "23.4%" (rounded down, so 100.0% means there).</summary>
    public static string ProgressText(Hd2Team team)
    {
        return (Mathf.Floor(Progress(team) * 10f) / 10f).ToString("F1") + "%";
    }

    void Awake()
    {
        Present = true;
        live = this;
        Decided = false;
        TimeLeft = MatchSeconds;
        voice = gameObject.AddComponent<AudioSource>();
        Hd2Audio.Route(voice, Hd2Audio.Channel.Announcer);
        voice.playOnAwake = false;
        voice.loop = false;
        voice.spatialBlend = 0f;
        voice.dopplerLevel = 0f;
        countdownClip = Resources.Load<AudioClip>("Audio/CountdownGo");
        buzzer = Resources.Load<AudioClip>("Audio/Buzzer");
        redLead = Resources.Load<AudioClip>("Audio/RedHasTakenTheLead");
        blueLead = Resources.Load<AudioClip>("Audio/BlueHasTakenTheLead");
    }

    void OnDestroy()
    {
        if (live == this)
        {
            live = null;
            Present = false;
            Decided = false;
        }
    }

    void Start()
    {
        Hd2Shootout.SetUpTeams();
        Hd2SpawnField.SetLocked(true);
        gatesOpen = false;
        gatesOpenAt = Time.time + CountdownSeconds;
        matchEndsAt = gatesOpenAt + MatchSeconds;
        TimeLeft = MatchSeconds;
        if (voice != null && countdownClip != null)
        {
            voice.clip = countdownClip;
            voice.Play();
        }

        var players = FindObjectsByType<Hd2Locomotion>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < players.Length; i++)
        {
            if (players[i] != null)
                players[i].ReturnToBase();
        }

        Hd2PayloadDisplay.AttachTo(Hd2Payload.ForTeam(Hd2Team.Blue));
        Hd2PayloadDisplay.AttachTo(Hd2Payload.ForTeam(Hd2Team.Red));

        var bots = FindObjectsByType<Hd2EnemyBot>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < bots.Length; i++)
        {
            if (bots[i] != null)
                bots[i].ReturnToBase();
        }
    }

    void Update()
    {
        if (!gatesOpen && Time.time >= gatesOpenAt)
        {
            gatesOpen = true;
            goShownUntil = Time.time + GoShownSeconds;
            Hd2SpawnField.SetLocked(false);
            MeasureStart(blue);
            MeasureStart(red);
        }

        CheckFinish();
        UpdateLead();
        PumpLead();
    }

    // As in Control Point: when one cart passes the other, "Red/Blue has taken the lead".
    // The first cart to pull ahead after GO is not announced; only a pass is.
    void UpdateLead()
    {
        if (!gatesOpen || Decided)
            return;
        float bluePct = Progress(Hd2Team.Blue);
        float redPct = Progress(Hd2Team.Red);
        Hd2Team now = leader;
        if (bluePct > redPct + LeadMargin)
            now = Hd2Team.Blue;
        else if (redPct > bluePct + LeadMargin)
            now = Hd2Team.Red;
        if (now == leader)
            return;
        Hd2Team previous = leader;
        leader = now;
        if (previous != Hd2Team.None)
            QueueLead(now);
    }

    void QueueLead(Hd2Team team)
    {
        AudioClip clip = team == Hd2Team.Red ? redLead : blueLead;
        if (clip == null || Decided)
            return;
        // A newer pass replaces one still waiting.
        queuedLead = clip;
        PumpLead();
    }

    // The lead line waits for the announcer clip already playing.
    void PumpLead()
    {
        if (queuedLead == null || voice == null)
            return;
        if (Decided)
        {
            queuedLead = null;
            return;
        }
        if (voice.isPlaying || Hd2TimeWarning.Speaking)
            return;
        voice.clip = queuedLead;
        queuedLead = null;
        voice.Play();
    }

    // The clock runs from GO. First cart to the end of its rail wins; at time-out the cart
    // further along wins, and an exact tie is a draw.
    void CheckFinish()
    {
        if (Decided)
            return;
        if (gatesOpen)
        {
            TimeLeft = Mathf.Max(0f, matchEndsAt - Time.time);
            warned = Hd2TimeWarning.Tick(warned, TimeLeft);
            finalWarned = Hd2TimeWarning.TickFinal(finalWarned, TimeLeft);
        }

        Hd2Payload blueCart = Hd2Payload.ForTeam(Hd2Team.Blue);
        Hd2Payload redCart = Hd2Payload.ForTeam(Hd2Team.Red);
        bool blueDone = blueCart != null && blueCart.AtEnd;
        bool redDone = redCart != null && redCart.AtEnd;
        if (blueDone || redDone)
        {
            End(blueDone && redDone ? Hd2Team.None : blueDone ? Hd2Team.Blue : Hd2Team.Red);
            return;
        }

        if (gatesOpen && TimeLeft <= 0f)
        {
            float bluePct = Progress(Hd2Team.Blue);
            float redPct = Progress(Hd2Team.Red);
            End(bluePct > redPct ? Hd2Team.Blue : redPct > bluePct ? Hd2Team.Red : Hd2Team.None);
        }
    }

    void End(Hd2Team winner)
    {
        Decided = true;
        Hd2MatchStats.AwardMatchEnd(winner);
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
        Hd2FinishConfetti.Celebrate(winner);
        Debug.Log("Payload Race over: " + (winner == Hd2Team.None ? "draw" : winner + " wins") + ".");
    }

    // "You win" / "You lose" / "Draw" in front of the player's view, as in Team Death Match.
    void ShowBanner(Hd2Team winner)
    {
        Camera view = Camera.main;
        if (view == null)
        {
            var player = FindFirstObjectByType<Hd2Locomotion>();
            if (player != null)
                view = player.GetComponentInChildren<Camera>();
        }
        if (view == null)
            return;

        var bannerObject = new GameObject("RaceResult");
        bannerObject.transform.SetParent(view.transform, false);
        bannerObject.transform.localPosition = new Vector3(0f, -0.08f, 2f);
        bannerObject.transform.localRotation = Quaternion.identity;
        banner = Hd2Text.On(bannerObject, true);
        banner.fontSize = 64;
        banner.characterSize = 0.045f;
        banner.anchor = TextAnchor.MiddleCenter;
        banner.alignment = TextAlignment.Center;

        Hd2Locomotion me = view.GetComponentInParent<Hd2Locomotion>();
        Color tint = winner == Hd2Team.Red ? Hd2Locomotion.RedArmor : Hd2Locomotion.BlueArmor;
        if (winner == Hd2Team.None)
        {
            banner.color = Color.white;
            banner.text = "Draw";
        }
        else if (me != null)
        {
            banner.color = tint;
            banner.text = me.team == winner ? "You win" : "You lose";
        }
        else
        {
            banner.color = tint;
            banner.text = winner == Hd2Team.Red ? "Red wins" : "Blue wins";
        }
    }

    // Progress counts from where the cart sits at GO (it is posed on its rail by then).
    void MeasureStart(Side side)
    {
        Hd2Payload cart = Hd2Payload.ForTeam(side.team);
        if (cart != null)
            side.startDistance = cart.FrontDistance;
    }

    /// <summary>The team cart's push: 0 stopped, 1 to 3 for that many riders.</summary>
    public static int PushLevel(Hd2Team team)
    {
        Hd2Payload cart = Hd2Payload.ForTeam(team);
        return cart != null ? cart.PushLevel : 0;
    }
}
