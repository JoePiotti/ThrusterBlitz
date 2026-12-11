using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

/// <summary>
/// Player-only readout, low in the view. The controls menu puts it on the left, the right, or hides it.
/// K/D and the current life's kill streak sit under the microphone.
/// Health is a whole percent, such as 84%. Below 10 health that number turns red and blinks.
/// Thrust is whole charges out of the current maximum, such as 2/3 or 2/5.
/// The microphone is green while open and gray while closed, with an On or Off label beside the icon.
/// It follows the button mapped to the microphone.
/// During domination, A B C sit just above that stack. Each letter is white, blue, or red
/// with the matching point. The round score and match clock sit above those letters.
/// Control point shows the score and the clock, and leaves those letters off.
/// A shot flashes translucent red around the edges of this view. Left and right
/// follow the side the shot came from. The top strengthens from the front, the bottom from behind.
/// </summary>
public class Hd2Hud : MonoBehaviour
{
    public enum Side
    {
        Left,
        Right,
        None
    }
    const float CriticalHealth = 10f;
    static readonly Color healthGreen = new Color(0.35f, 1f, 0.45f, 1f);
    static readonly Color healthRed = new Color(1f, 0.18f, 0.16f, 1f);
    static readonly Color blitzColor = new Color(0.45f, 0.9f, 1f, 1f);
    static readonly Color micGreen = new Color(0.3f, 0.95f, 0.4f, 1f);
    static readonly Color micGray = new Color(0.42f, 0.44f, 0.46f, 1f);
    static readonly string[] percents = BuildPercents();
    static readonly string[] redLines = { "Red 0", "Red 1", "Red 2", "Red 3" };
    static readonly string[] blueLines = { "Blue 0", "Blue 1", "Blue 2", "Blue 3" };
    static readonly Color scoreRed = new Color(0.9f, 0.22f, 0.16f, 1f);
    static readonly Color scoreBlue = new Color(0.35f, 0.62f, 1f, 1f);
    static string[] clocks;

    Hd2Health health;
    Hd2ThrustMeter meter;
    Hd2ControlMap controls;
    Camera ownerCamera;
    Canvas canvas;
    Transform view;
    Hd2Text healthReadout;
    Hd2Text blitzReadout;
    Hd2Text micReadout;
    Hd2Text banner;
    Hd2Text scoreReadout;
    int kills;
    int deaths;
    int streak;
    int bestStreak;
    bool scoreDirty = true;
    string killText;
    string deathText;
    float killUntil;
    float deathUntil;
    Material micMaterial;
    bool shownMic;
    bool micReady;
    int shownPercent = -1;
    int shownCharges = -1;
    int shownMax = -1;
    bool shownCritical;
    bool blinkOn = true;
    bool dominationReady;
    Hd2Text pointA;
    Hd2Text pointB;
    Hd2Text pointC;
    Hd2TeamButton buttonA;
    Hd2TeamButton buttonB;
    Hd2TeamButton buttonC;
    int shownA = -1;
    int shownB = -1;
    int shownC = -1;
    Hd2Text redScore;
    Hd2Text blueScore;
    Hd2Text clockReadout;
    Hd2Text roundNote;
    Hd2Text deadNote;

    /// <summary>
    /// "YOU DIED" in the middle of the view, kept up until ShowDead(false), with
    /// "Killed By" and the killer's name under it, the name in the killer's color.
    /// </summary>
    public void ShowDead(bool on, string killer = null, Color killerColor = default)
    {
        if (!on)
        {
            if (deadNote != null && deadNote.gameObject.activeSelf)
                deadNote.gameObject.SetActive(false);
            return;
        }

        if (deadNote == null)
        {
            deadNote = MakeReadout(view != null ? view : transform, new Vector3(0f, 0.14f, 0.9f), new Color(1f, 0.25f, 0.2f, 1f), TextAnchor.MiddleCenter);
            deadNote.alignment = TextAlignment.Center;
            deadNote.fontStyle = FontStyle.Bold;
            deadNote.characterSize = 0.009f;
            deadNote.richText = true;
        }

        string line = string.IsNullOrEmpty(killer)
            ? ""
            : "\n<size=46>Killed By <color=#" + ColorUtility.ToHtmlStringRGB(killerColor) + ">" + killer + "</color></size>";
        deadNote.text = "YOU DIED" + line;

        if (!deadNote.gameObject.activeSelf)
            deadNote.gameObject.SetActive(true);
    }
    int shownRed = -1;
    int shownBlue = -1;
    int shownClock = -1;
    Side side = Side.Left;
    const float HitFadeSeconds = 0.45f;
    const float HitBaseAlpha = 0.2f;
    const float HitSideAlpha = 0.4f;
    Transform hitLeft;
    Transform hitRight;
    Transform hitTop;
    Transform hitBottom;
    Material hitMaterial;
    Texture2D hitFade;
    readonly MaterialPropertyBlock[] hitBlocks = new MaterialPropertyBlock[4];
    readonly Renderer[] hitRenderers = new Renderer[4];
    float hitStrength;
    float trackedHealth = -1f;
    bool watchingHealth;
    float fromLeft;
    float fromRight;
    float fromFront;
    float fromBack;

    public Side Placement
    {
        get { return side; }
        set
        {
            if (side == value)
                return;
            side = value;
            PlayerPrefs.SetInt(SideKey, (int)side);
            PlayerPrefs.Save();
            ApplyPlacement();
        }
    }

    const string SideKey = "Hd2HudSide";

    /// <summary>The HUD side saved on the headset, for menus outside a match (the start menu).</summary>
    public static Side SavedSide
    {
        get
        {
            int saved = PlayerPrefs.GetInt(SideKey, (int)Side.Left);
            return System.Enum.IsDefined(typeof(Side), saved) ? (Side)saved : Side.Left;
        }
        set
        {
            PlayerPrefs.SetInt(SideKey, (int)value);
            PlayerPrefs.Save();
        }
    }

    void Awake()
    {
        // The HUD side chosen in the menu is saved on the headset.
        if (PlayerPrefs.HasKey(SideKey))
        {
            int saved = PlayerPrefs.GetInt(SideKey);
            if (System.Enum.IsDefined(typeof(Side), saved))
                side = (Side)saved;
        }

        Build();
    }

    void Start()
    {
        Bind();
    }

    void Bind()
    {
        if (health == null)
            health = GetComponent<Hd2Health>();
        if (meter == null)
            meter = GetComponent<Hd2ThrustMeter>();
        if (controls == null)
            controls = GetComponent<Hd2ControlMap>();
        if (health != null && !watchingHealth)
        {
            health.Changed += OnDamaged;
            trackedHealth = health.Health;
            watchingHealth = true;
        }
    }

    void OnDestroy()
    {
        if (health != null && watchingHealth)
            health.Changed -= OnDamaged;
        if (micMaterial != null)
            Destroy(micMaterial);
        if (summaryBadgeMaterial != null)
            Destroy(summaryBadgeMaterial);
        if (summaryPanelMaterial != null)
            Destroy(summaryPanelMaterial);
        if (summaryTextMaterial != null)
            Destroy(summaryTextMaterial);
        if (hitMaterial != null)
            Destroy(hitMaterial);
        if (hitFade != null)
            Destroy(hitFade);
    }

    void OnEnable()
    {
        RenderPipelineManager.beginCameraRendering += CullToOwner;
        RenderPipelineManager.endCameraRendering += RestoreAfterCamera;
    }

    void OnDisable()
    {
        RenderPipelineManager.beginCameraRendering -= CullToOwner;
        RenderPipelineManager.endCameraRendering -= RestoreAfterCamera;
    }

    void LateUpdate()
    {
        Bind();
        RefreshHealth();
        RefreshBlitz();
        RefreshMic();
        RefreshDomination();
        RefreshMatch();
        RefreshBanner();
        RefreshKillFeed();
        RefreshSummary();
        RefreshHitFlash();
        RefreshScore();
        RefreshCountdown();
        RefreshAnnouncement();
    }

    // ---- Announcements: a big call-out for everyone (Elimination's Blitz Ace) ----
    const float AnnouncementSeconds = 3.5f;
    Hd2Text announcement;
    float announcementUntil;

    /// <summary>Shows a title and a name, high in the view, on every player's HUD.</summary>
    public static void Announce(string title, string name, Color titleColor, Color nameColor)
    {
        var huds = FindObjectsByType<Hd2Hud>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < huds.Length; i++)
            huds[i].ShowAnnouncement(title, name, titleColor, nameColor);
    }

    void ShowAnnouncement(string title, string name, Color titleColor, Color nameColor)
    {
        if (announcement == null)
        {
            // Above "YOU DIED" (0.14), so a dead player sees both.
            announcement = MakeReadout(view != null ? view : transform, new Vector3(0f, 0.27f, 0.9f), titleColor, TextAnchor.MiddleCenter);
            announcement.alignment = TextAlignment.Center;
            announcement.fontStyle = FontStyle.Bold;
            announcement.characterSize = 0.009f;
            announcement.richText = true;
        }

        announcement.color = titleColor;
        announcement.text = title + (string.IsNullOrEmpty(name)
            ? ""
            : "\n<size=46><color=#" + ColorUtility.ToHtmlStringRGB(nameColor) + ">" + name + "</color></size>");
        announcement.gameObject.SetActive(true);
        announcementUntil = Time.unscaledTime + AnnouncementSeconds;
    }

    void RefreshAnnouncement()
    {
        if (announcement != null && announcement.gameObject.activeSelf && Time.unscaledTime >= announcementUntil)
            announcement.gameObject.SetActive(false);
    }

    Hd2Text countdownNote;

    // Elimination and Payload Race: 3, 2, 1, then GO! dead center while everyone waits for the gates.
    void RefreshCountdown()
    {
        string text = Hd2Elimination.CountdownText ?? Hd2PayloadRace.CountdownText;
        if (string.IsNullOrEmpty(text))
        {
            if (countdownNote != null && countdownNote.gameObject.activeSelf)
                countdownNote.gameObject.SetActive(false);
            return;
        }

        if (countdownNote == null)
        {
            countdownNote = MakeReadout(view != null ? view : transform, new Vector3(0f, 0f, 0.9f), Color.white, TextAnchor.MiddleCenter);
            countdownNote.alignment = TextAlignment.Center;
            countdownNote.fontStyle = FontStyle.Bold;
            countdownNote.characterSize = 0.012f;
        }

        if (countdownNote.text != text)
            countdownNote.text = text;
        if (!countdownNote.gameObject.activeSelf)
            countdownNote.gameObject.SetActive(true);
    }

    public int BestKillStreak => bestStreak;

    public void AddKill()
    {
        kills++;
        streak++;
        if (streak > bestStreak)
            bestStreak = streak;
        scoreDirty = true;
        RefreshScore();
    }

    public void AddDeath()
    {
        deaths++;
        scoreDirty = true;
        RefreshScore();
    }

    public void BeginLife()
    {
        if (streak == 0)
            return;
        streak = 0;
        scoreDirty = true;
        RefreshScore();
    }

    void RefreshScore()
    {
        if (!scoreDirty || scoreReadout == null)
            return;
        scoreDirty = false;
        scoreReadout.text = "K/D " + kills + "/" + deaths + "\nKS " + streak;
    }

    // Kills now show in the kill feed at the bottom center (AddKill), in every mode.
    public void ShowKill(string enemyName)
    {
    }

    // ---- Match summary ----
    // At the end of a match: your score, the kill streak and game bonuses, and the total.
    const float SummarySeconds = 10f;
    /// <summary>Pause between the end of the match and the summary appearing.</summary>
    public const float SummaryDelay = 2f;
    Hd2Text summary;
    float summaryUntil;
    string pendingSummary;
    float pendingSummaryAt;
    bool pendingBadge;
    bool pendingLevelUp;

    public void ShowMatchSummary(int score, int streakBonus, int gameBonus, int total, string result, Hd2Progression.MatchXp? xp = null)
    {
        // Each bonus on its own line, between the score and the total.
        string game = string.IsNullOrEmpty(result)
            ? ""
            : "\n<size=50><color=#B8D8FF>" + result + " Bonus +" + gameBonus.ToString("N0") + "</color></size>";
        pendingSummary = "Score " + score.ToString("N0")
            + "\n<size=50><color=#B8D8FF>Kill Streak Bonus +" + streakBonus.ToString("N0") + "</color></size>"
            + game
            + "\n<b><color=#FFD75A>Total " + total.ToString("N0") + "</color></b>"
            + (xp.HasValue ? ExperienceLines(xp.Value) : "");
        pendingBadge = xp.HasValue;
        pendingLevelUp = xp.HasValue && xp.Value.LeveledUp;
        pendingSummaryAt = Time.unscaledTime + SummaryDelay;
    }

    void PresentSummary()
    {
        if (summary == null)
        {
            summary = MakeReadout(view != null ? view : transform, new Vector3(0f, -0.04f, 0.9f), Color.white, TextAnchor.MiddleCenter);
            summary.alignment = TextAlignment.Center;
            summary.richText = true;
            summary.characterSize = 0.005f;
        }

        summary.text = pendingSummary;
        pendingSummary = null;
        summary.gameObject.SetActive(true);
        summaryUntil = Time.unscaledTime + SummarySeconds;
        ShowSummaryBadge(pendingBadge);
        ShowSummaryPanel(true);
        if (pendingLevelUp)
            PlayLevelUp();
    }

    // ---- Summary toast: a dark panel behind the summary text and badge ----
    const float ToastOpacity = 0.85f;
    const float ToastPadding = 0.03f;
    Transform summaryPanel;
    Material summaryPanelMaterial;
    Material summaryTextMaterial;

    void ShowSummaryPanel(bool on)
    {
        if (!on)
        {
            if (summaryPanel != null)
                summaryPanel.gameObject.SetActive(false);
            return;
        }

        if (summaryPanel == null)
        {
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = "SummaryToast";
            Destroy(quad.GetComponent<Collider>());
            quad.transform.SetParent(view != null ? view : transform, false);
            summaryPanelMaterial = new Material(Shader.Find("Sprites/Default"));
            summaryPanelMaterial.color = new Color(0.05f, 0.06f, 0.09f, ToastOpacity);
            // Over the rest of the HUD (the win banner, overlay text at 4000), under the summary
            // text and badge.
            summaryPanelMaterial.renderQueue = 4005;
            if (summary != null)
            {
                summaryTextMaterial = summary.Tmp.fontMaterial;
                summaryTextMaterial.renderQueue = 4010;
            }
            if (summaryBadgeMaterial != null)
                summaryBadgeMaterial.renderQueue = 4010;
            var renderer = quad.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = summaryPanelMaterial;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            summaryPanel = quad.transform;
        }

        summaryPanel.gameObject.SetActive(true);
        FitSummaryPanel();
    }

    // Sized every frame to the text and badge (the text's size settles a frame after it changes).
    void FitSummaryPanel()
    {
        if (summaryPanel == null || summary == null)
            return;
        Transform space = summaryPanel.parent;
        bool any = false;
        Vector2 min = Vector2.zero, max = Vector2.zero;
        float depth = 0.9f;
        // From each mesh's own bounds: a text renderer's bounds miss lines in a smaller <size>.
        void Add(Renderer r)
        {
            if (r == null || !r.gameObject.activeInHierarchy)
                return;
            var filter = r.GetComponent<MeshFilter>();
            bool own = filter != null && filter.sharedMesh != null && filter.sharedMesh.vertexCount > 0;
            Bounds b = own ? filter.sharedMesh.bounds : r.bounds;
            for (int c = 0; c < 8; c++)
            {
                Vector3 corner = new Vector3((c & 1) == 0 ? b.min.x : b.max.x, (c & 2) == 0 ? b.min.y : b.max.y, (c & 4) == 0 ? b.min.z : b.max.z);
                Vector3 local = space.InverseTransformPoint(own ? r.transform.TransformPoint(corner) : corner);
                if (!any)
                {
                    min = max = local;
                    depth = local.z;
                    any = true;
                }
                else
                {
                    min = Vector2.Min(min, local);
                    max = Vector2.Max(max, local);
                    depth = Mathf.Max(depth, local.z);
                }
            }
        }

        Add(summary.Renderer);
        if (summaryBadge != null)
            Add(summaryBadge.GetComponent<Renderer>());
        if (!any)
            return;

        // Centred on the summary text, as wide on the right as the badge makes it on the left.
        float middle = space.InverseTransformPoint(summary.transform.position).x;
        float half = Mathf.Max(middle - min.x, max.x - middle);
        min.x = middle - half;
        max.x = middle + half;
        Vector2 size = max - min + Vector2.one * (ToastPadding * 2f);
        Vector2 center = (min + max) * 0.5f;
        summaryPanel.localPosition = new Vector3(center.x, center.y, depth + 0.01f);
        summaryPanel.localRotation = Quaternion.identity;
        summaryPanel.localScale = new Vector3(size.x, size.y, 1f);
    }

    // The cinematic impact as the level-up and badge are presented. Waits a moment so it
    // doesn't land on top of the match-end buzzer.
    const float LevelUpSoundDelay = 1f;
    AudioSource rewardSource;

    void PlayLevelUp()
    {
        AudioClip clip = Resources.Load<AudioClip>("Audio/LevelUpImpact");
        if (clip == null)
            return;
        if (rewardSource == null)
        {
            rewardSource = gameObject.AddComponent<AudioSource>();
            Hd2Audio.Route(rewardSource, Hd2Audio.Channel.Game);
            rewardSource.playOnAwake = false;
            rewardSource.spatialBlend = 0f;
        }

        rewardSource.clip = clip;
        rewardSource.PlayDelayed(LevelUpSoundDelay);
    }

    // Under the total: the XP earned, the level (LEVEL UP when it went up) and any unlocks.
    static string ExperienceLines(Hd2Progression.MatchXp xp)
    {
        string lines = "\n<size=50><color=#8CF5A0>+" + xp.Total.ToString("N0") + " XP</color></size>";
        if (xp.BotOnlyNoXp)
            lines += "\n<size=40><color=#B8B8B8>Bot-only matches give no XP from level " + Hd2Progression.BotOnlyLevelLimit + "</color></size>";
        else if (xp.FirstWin > 0)
            lines += "\n<size=40><color=#8CF5A0>First win of the day +" + xp.FirstWin.ToString("N0") + "</color></size>";

        int level = xp.LevelAfter;
        string tier = Hd2Progression.TierNames[Hd2Progression.TierOf(level)];
        if (xp.LeveledUp)
            lines += "\n<b><color=#FFD75A>LEVEL UP!  Level " + level + "  " + tier + "</color></b>";
        else
            lines += "\n<size=50>Level " + level + "  " + tier + "</size>";

        var unlocks = Hd2LevelRewards.Between(xp.LevelBefore, xp.LevelAfter);
        for (int i = 0; i < unlocks.Count; i++)
            lines += "\n<size=40><color=#FFD75A>Unlocked: " + unlocks[i].Name + "</color></size>";
        return lines;
    }

    Transform summaryBadge;
    Material summaryBadgeMaterial;

    // The player's tier badge to the left of the summary while it shows.
    void ShowSummaryBadge(bool on)
    {
        Texture2D badge = on ? Hd2Progression.Badge(Hd2Progression.Tier) : null;
        if (badge == null)
        {
            if (summaryBadge != null)
                summaryBadge.gameObject.SetActive(false);
            return;
        }

        if (summaryBadge == null)
        {
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = "SummaryBadge";
            Destroy(quad.GetComponent<Collider>());
            quad.transform.SetParent(view != null ? view : transform, false);
            quad.transform.localPosition = new Vector3(-0.3f, -0.02f, 0.9f);
            quad.transform.localScale = Vector3.one * 0.16f;
            summaryBadgeMaterial = new Material(Shader.Find("Sprites/Default"));
            var renderer = quad.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = summaryBadgeMaterial;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            summaryBadge = quad.transform;
        }

        summaryBadgeMaterial.mainTexture = badge;
        summaryBadge.gameObject.SetActive(true);
    }

    void RefreshSummary()
    {
        if (pendingSummary != null && Time.unscaledTime >= pendingSummaryAt)
            PresentSummary();

        if (summary != null && summary.gameObject.activeSelf)
        {
            if (Time.unscaledTime >= summaryUntil)
            {
                summary.gameObject.SetActive(false);
                if (summaryBadge != null)
                    summaryBadge.gameObject.SetActive(false);
                ShowSummaryPanel(false);
            }
            else
                FitSummaryPanel();
        }
    }

    // ---- Kill feed ----
    // "You Killed" and the victim's name near the bottom center for each kill, the name in
    // the victim's color. Multi-kills stack, newest at the bottom; each line goes after
    // KillLineSeconds.
    const float KillLineSeconds = 3f;
    const int KillLinesMax = 6;
    Hd2Text killFeed;
    readonly System.Collections.Generic.List<string> killLines = new System.Collections.Generic.List<string>();
    readonly System.Collections.Generic.List<float> killLineEnds = new System.Collections.Generic.List<float>();
    bool killFeedDirty;

    public void AddKill(string victim, Color color)
    {
        if (string.IsNullOrEmpty(victim))
            return;
        if (killLines.Count >= KillLinesMax)
        {
            killLines.RemoveAt(0);
            killLineEnds.RemoveAt(0);
        }

        killLines.Add("You Killed <color=#" + ColorUtility.ToHtmlStringRGB(color) + ">" + victim + "</color>");
        killLineEnds.Add(Time.unscaledTime + KillLineSeconds);
        killFeedDirty = true;
    }

    void RefreshKillFeed()
    {
        while (killLineEnds.Count > 0 && Time.unscaledTime >= killLineEnds[0])
        {
            killLines.RemoveAt(0);
            killLineEnds.RemoveAt(0);
            killFeedDirty = true;
        }

        // Shown even with the HUD set to None: the kill feed is separate from the HUD.
        bool show = killLines.Count > 0;
        if (!show)
        {
            if (killFeed != null && killFeed.gameObject.activeSelf)
                killFeed.gameObject.SetActive(false);
            return;
        }

        if (killFeed == null)
        {
            // Low in the view, bottom center; lines stack upward from here.
            killFeed = MakeReadout(view != null ? view : transform, new Vector3(0f, -0.44f, 0.9f), Color.white, TextAnchor.LowerCenter);
            killFeed.alignment = TextAlignment.Center;
            killFeed.richText = true;
            killFeed.characterSize = 0.0045f;
            killFeedDirty = true;
        }

        if (!killFeed.gameObject.activeSelf)
            killFeed.gameObject.SetActive(true);
        if (killFeedDirty)
        {
            killFeed.text = string.Join("\n", killLines);
            killFeedDirty = false;
        }
    }

    public void ShowDeath(string killerName)
    {
        deathText = string.IsNullOrEmpty(killerName) ? "You killed yourself" : "You were killed by " + killerName;
        deathUntil = Time.unscaledTime + 3.5f;
        RefreshBanner();
    }

    public void ShowSuicide()
    {
        ShowDeath(null);
    }

    void RefreshHealth()
    {
        if (health == null || healthReadout == null)
            return;

        float current = health.Health;
        int percent = Mathf.RoundToInt(100f * current / Mathf.Max(1f, health.maxHealth));
        percent = Mathf.Clamp(percent, 0, percents.Length - 1);
        if (percent != shownPercent)
        {
            shownPercent = percent;
            healthReadout.text = percents[percent];
        }

        bool critical = current < CriticalHealth;
        bool on = !critical || Mathf.Repeat(Time.unscaledTime, 0.5f) < 0.28f;
        if (critical == shownCritical && on == blinkOn)
            return;

        shownCritical = critical;
        blinkOn = on;
        if (!critical)
            healthReadout.color = healthGreen;
        else if (on)
            healthReadout.color = healthRed;
        else
            healthReadout.color = new Color(healthRed.r, healthRed.g, healthRed.b, 0f);
    }

    void RefreshBlitz()
    {
        if (meter == null || blitzReadout == null)
            return;

        int whole = Mathf.FloorToInt(meter.Charges + 0.0001f);
        int max = Mathf.Max(1, meter.MaxCharges);
        whole = Mathf.Clamp(whole, 0, max);
        if (whole == shownCharges && max == shownMax)
            return;

        shownCharges = whole;
        shownMax = max;
        blitzReadout.text = whole + "/" + max;
    }

    void RefreshMic()
    {
        if (controls == null)
            return;

        bool open = controls.MicOpen;
        if (micReady && open == shownMic)
            return;

        micReady = true;
        shownMic = open;
        Color tint = open ? micGreen : micGray;
        if (micMaterial != null)
            micMaterial.color = tint;
        if (micReadout != null)
        {
            micReadout.text = open ? "On" : "Off";
            micReadout.color = tint;
        }
    }

    void RefreshDomination()
    {
        // The Lobby's start button is no control point, and there is no score or clock.
        if (Hd2Lobby.Present)
            return;
        if (!dominationReady)
        {
            bool shootout = Hd2Shootout.Present;
            var all = Hd2TeamButton.All;
            for (int i = 0; i < all.Count; i++)
            {
                Hd2TeamButton point = all[i];
                if (point == null)
                    continue;
                if (point.Label == "A")
                    buttonA = point;
                else if (point.Label == "B")
                    buttonB = point;
                else if (point.Label == "C")
                    buttonC = point;
            }

            bool race = Hd2PayloadRace.Present;
            if (!shootout && !race && !Hd2KingOfTheHill.Playing && !Hd2CaptureTheFlag.Playing && buttonA == null && buttonB == null && buttonC == null)
                return;

            Transform parent = view != null ? view : transform;
            if (!shootout && !race && !Hd2ControlPoint.Present)
            {
                if (buttonA != null)
                    pointA = MakePoint(parent, new Vector3(-0.40f, -0.145f, 0.9f), "A");
                if (buttonB != null)
                    pointB = MakePoint(parent, new Vector3(-0.33f, -0.145f, 0.9f), "B");
                if (buttonC != null)
                    pointC = MakePoint(parent, new Vector3(-0.26f, -0.145f, 0.9f), "C");
            }
            EnsureClocks();
            redScore = MakeReadout(parent, new Vector3(-0.35f, -0.46f, 0.9f), scoreRed, TextAnchor.MiddleLeft);
            redScore.text = "0";
            blueScore = MakeReadout(parent, new Vector3(-0.18f, -0.46f, 0.9f), scoreBlue, TextAnchor.MiddleLeft);
            blueScore.text = "0";
            clockReadout = MakePoint(parent, new Vector3(-0.33f, -0.09f, 0.9f), "MatchClock");
            clockReadout.color = Color.white;
            clockReadout.characterSize = 0.0032f;
            clockReadout.text = clocks[Hd2Shootout.Present ? 600 : 900];
            dominationReady = true;
            ApplyPlacement();
        }

        PaintPoint(buttonA, pointA, ref shownA);
        PaintPoint(buttonB, pointB, ref shownB);
        PaintPoint(buttonC, pointC, ref shownC);
    }

    void RefreshMatch()
    {
        if (!dominationReady || clockReadout == null)
            return;

        if (Hd2PayloadRace.Present)
        {
            RefreshRace();
            return;
        }

        bool shootout = Hd2Shootout.Present;
        bool control = Hd2ControlPoint.Present;
        int red = shootout ? Hd2Shootout.RedKills : control ? Hd2ControlPoint.RedPoints : Hd2Domination.RedPoints;
        int blue = shootout ? Hd2Shootout.BlueKills : control ? Hd2ControlPoint.BluePoints : Hd2Domination.BluePoints;
        if (!shootout)
        {
            int cap = control ? Hd2ControlPoint.PointsToWin : 3;
            if (red < 0)
                red = 0;
            if (red > cap)
                red = cap;
            if (blue < 0)
                blue = 0;
            if (blue > cap)
                blue = cap;
        }
        float left = shootout ? Hd2Shootout.TimeLeft : control ? Hd2ControlPoint.TimeLeft : Hd2Domination.TimeLeft;
        int second = left <= 0f ? 0 : Mathf.CeilToInt(left);
        if (second > 900)
            second = 900;
        if (red != shownRed)
        {
            shownRed = red;
            redScore.text = red.ToString();
        }

        if (blue != shownBlue)
        {
            shownBlue = blue;
            blueScore.text = blue.ToString();
        }

        if (second != shownClock)
        {
            shownClock = second;
            clockReadout.text = clocks[second];
        }

        RefreshRoundNote();
    }

    // Payload Race: each cart's progress along its rail ("23.4%") and the 15-minute clock.
    void RefreshRace()
    {
        // Chevrons sit on the outer side of each percentage, on the same row, so the number
        // stays put by the centre line and nothing spills into the row below.
        int red = Mathf.FloorToInt(Hd2PayloadRace.Progress(Hd2Team.Red) * 10f) * 4 + Hd2PayloadRace.PushLevel(Hd2Team.Red);
        int blue = Mathf.FloorToInt(Hd2PayloadRace.Progress(Hd2Team.Blue) * 10f) * 4 + Hd2PayloadRace.PushLevel(Hd2Team.Blue);
        if (red != shownRed)
        {
            shownRed = red;
            redScore.text = Hd2PayloadRace.ProgressText(Hd2Team.Red);
        }

        if (blue != shownBlue)
        {
            shownBlue = blue;
            blueScore.text = Hd2PayloadRace.ProgressText(Hd2Team.Blue);
        }

        PlaceChevrons(redChevrons, redScore, Hd2PayloadRace.PushLevel(Hd2Team.Red), false);
        PlaceChevrons(blueChevrons, blueScore, Hd2PayloadRace.PushLevel(Hd2Team.Blue), true);

        float left = Hd2PayloadRace.TimeLeft;
        int second = Mathf.Clamp(left <= 0f ? 0 : Mathf.CeilToInt(left), 0, 900);
        if (second != shownClock)
        {
            shownClock = second;
            clockReadout.text = clocks[second];
        }
    }

    const float ChevronGap = 0.006f;
    readonly Transform[] redChevrons = new Transform[3];
    readonly Transform[] blueChevrons = new Transform[3];
    static Texture2D chevronTexture;

    // A team's push beside its percentage, drawn as chevron icons in the team color: one
    // pointing down when the cart is stopped, one to three pointing right for 1 to 3 riders.
    // Red's sit left of its number, Blue's right of it.
    void PlaceChevrons(Transform[] chevrons, Hd2Text score, int level, bool toRight)
    {
        if (score == null || view == null)
            return;
        var label = score.GetComponent<TMPro.TMP_Text>();
        if (label == null)
            label = score.GetComponentInChildren<TMPro.TMP_Text>();
        bool show = score.gameObject.activeInHierarchy && label != null;
        int count = level <= 0 ? 1 : level;

        Vector3 edge = Vector3.zero;
        float size = 0f;
        if (show)
        {
            Bounds box = label.textBounds;
            Transform t = label.transform;
            edge = view.InverseTransformPoint(t.TransformPoint(new Vector3(toRight ? box.max.x : box.min.x, box.center.y, 0f)));
            Vector3 top = view.InverseTransformPoint(t.TransformPoint(new Vector3(box.center.x, box.max.y, 0f)));
            Vector3 bottom = view.InverseTransformPoint(t.TransformPoint(new Vector3(box.center.x, box.min.y, 0f)));
            size = Mathf.Abs(top.y - bottom.y) * 0.8f;
            show = size > 0.0001f;
        }

        for (int i = 0; i < chevrons.Length; i++)
        {
            bool on = show && i < count;
            if (chevrons[i] == null)
            {
                if (!on)
                    continue;
                chevrons[i] = MakeChevron(score.color);
            }

            if (chevrons[i].gameObject.activeSelf != on)
                chevrons[i].gameObject.SetActive(on);
            if (!on)
                continue;

            // Stacked chevrons overlap a little, like >>> drawn as one mark.
            float step = size * 0.55f;
            float offset = ChevronGap + size * 0.5f + step * i;
            chevrons[i].localPosition = edge + new Vector3(toRight ? offset : -offset, 0f, 0f);
            chevrons[i].localRotation = Quaternion.Euler(0f, 0f, level <= 0 ? -90f : 0f);
            chevrons[i].localScale = Vector3.one * size;
        }
    }

    Transform MakeChevron(Color color)
    {
        var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
        quad.name = "PushChevron";
        Destroy(quad.GetComponent<Collider>());
        quad.transform.SetParent(view, false);
        var shared = Resources.Load<Material>("HealthHudIcon");
        var renderer = quad.GetComponent<MeshRenderer>();
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        if (shared != null)
        {
            var material = new Material(shared);
            material.mainTexture = ChevronTexture();
            material.color = color;
            renderer.sharedMaterial = material;
        }
        return quad.transform;
    }

    // A right-pointing chevron, black ink on white (the HUD icon shader draws the dark part).
    static Texture2D ChevronTexture()
    {
        if (chevronTexture != null)
            return chevronTexture;

        const int size = 64;
        chevronTexture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        chevronTexture.wrapMode = TextureWrapMode.Clamp;
        var pixels = new Color32[size * size];
        Vector2 a = new Vector2(0.3f, 0.12f);
        Vector2 tip = new Vector2(0.72f, 0.5f);
        Vector2 b = new Vector2(0.3f, 0.88f);
        const float half = 0.1f;
        const float soft = 1.5f / size;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                Vector2 p = new Vector2((x + 0.5f) / size, (y + 0.5f) / size);
                float d = Mathf.Min(SegmentDistance(p, a, tip), SegmentDistance(p, tip, b));
                float ink = Mathf.Clamp01((half + soft - d) / (2f * soft));
                byte shade = (byte)Mathf.RoundToInt(255f * (1f - ink));
                pixels[y * size + x] = new Color32(shade, shade, shade, 255);
            }
        }

        chevronTexture.SetPixels32(pixels);
        chevronTexture.Apply(false, true);
        return chevronTexture;
    }

    static float SegmentDistance(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
        return Vector2.Distance(p, a + ab * t);
    }

    // Elimination: DRAW (or another note) under the clock until the next round.
    void RefreshRoundNote()
    {
        string note = Hd2Elimination.Active ? Hd2Elimination.HudNote : Hd2CaptureTheFlag.HudNote;
        bool show = !string.IsNullOrEmpty(note) && side != Side.None;
        if (!show)
        {
            if (roundNote != null && roundNote.gameObject.activeSelf)
                roundNote.gameObject.SetActive(false);
            return;
        }

        if (roundNote == null)
        {
            roundNote = MakeReadout(clockReadout.transform.parent, clockReadout.transform.localPosition, Color.white, TextAnchor.MiddleCenter);
            roundNote.fontStyle = FontStyle.Bold;
        }

        roundNote.anchor = clockReadout.anchor;
        // Above the clock: the team scores sit just below it.
        roundNote.transform.localPosition = clockReadout.transform.localPosition + new Vector3(0f, 0.045f, 0f);
        roundNote.transform.localRotation = clockReadout.transform.localRotation;
        if (!roundNote.gameObject.activeSelf)
            roundNote.gameObject.SetActive(true);
        if (roundNote.text != note)
            roundNote.text = note;
    }

    static string[] controlRed;
    static string[] controlBlue;

    static string ControlLine(bool red, int score)
    {
        if (controlRed == null)
        {
            int count = Hd2ControlPoint.PointsToWin + 1;
            controlRed = new string[count];
            controlBlue = new string[count];
            for (int i = 0; i < count; i++)
            {
                string number = i.ToString();
                controlRed[i] = "Red " + number;
                controlBlue[i] = "Blue " + number;
            }
        }

        if (score < 0)
            score = 0;
        if (score >= controlRed.Length)
            score = controlRed.Length - 1;
        return red ? controlRed[score] : controlBlue[score];
    }

    static void EnsureClocks()
    {
        if (clocks != null)
            return;

        clocks = new string[901];
        for (int i = 0; i < clocks.Length; i++)
        {
            int minute = i / 60;
            int second = i % 60;
            clocks[i] = minute.ToString() + ":" + (second < 10 ? "0" : "") + second.ToString();
        }
    }

    static void PaintPoint(Hd2TeamButton point, Hd2Text text, ref int shown)
    {
        if (point == null || text == null)
            return;

        int id = (int)point.Owner;
        if (id == shown)
            return;

        shown = id;
        text.color = point.MarkerColor;
    }

    static Hd2Text MakePoint(Transform parent, Vector3 local, string letter)
    {
        Hd2Text text = MakeReadout(parent, local, Color.white, TextAnchor.MiddleCenter);
        text.gameObject.name = letter;
        text.text = letter;
        text.fontSize = 120;
        text.characterSize = 0.0045f;
        text.alignment = TextAlignment.Center;
        text.anchor = TextAnchor.MiddleCenter;
        return text;
    }

    static string[] BuildPercents()
    {
        var values = new string[101];
        for (int i = 0; i < values.Length; i++)
            values[i] = i + "%";
        return values;
    }

    void RefreshBanner()
    {
        if (side == Side.None)
        {
            if (banner != null && banner.gameObject.activeSelf)
                banner.gameObject.SetActive(false);
            return;
        }

        bool kill = !string.IsNullOrEmpty(killText) && Time.unscaledTime < killUntil;
        bool death = !string.IsNullOrEmpty(deathText) && Time.unscaledTime < deathUntil;
        if (!kill && !death)
        {
            if (banner != null)
                banner.gameObject.SetActive(false);
            return;
        }

        if (banner == null)
            banner = MakeReadout(view != null ? view : transform, new Vector3(0.36f, -0.2f, 0.9f), Color.white, TextAnchor.MiddleRight);
        banner.gameObject.SetActive(true);
        if (kill && death)
            banner.text = killText + "\n" + deathText;
        else
            banner.text = kill ? killText : deathText;
    }

    void Build()
    {
        ownerCamera = GetComponentInChildren<Camera>();
        view = ownerCamera != null ? ownerCamera.transform : transform;

        var root = new GameObject("Hud");
        root.transform.SetParent(view, false);
        root.transform.localPosition = new Vector3(-0.42f, -0.18f, 0.9f);
        root.transform.localRotation = Quaternion.identity;
        root.transform.localScale = Vector3.one * 0.001f;

        canvas = root.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.worldCamera = ownerCamera;
        var scaler = root.AddComponent<CanvasScaler>();
        scaler.dynamicPixelsPerUnit = 16f;

        var rect = root.GetComponent<RectTransform>();
        rect.pivot = new Vector2(0f, 1f);
        rect.sizeDelta = new Vector2(260f, 192f);

        AddIcon(rect, "Health", Resources.Load<Material>("HealthHudIcon"), 0f);
        AddIcon(rect, "Blitz", Resources.Load<Material>("BlitzHudIcon"), -64f);
        AddMic(rect, -128f);
        healthReadout = MakeReadout(view, new Vector3(-0.35f, -0.206f, 0.9f), healthGreen, TextAnchor.MiddleLeft);
        blitzReadout = MakeReadout(view, new Vector3(-0.35f, -0.27f, 0.9f), blitzColor, TextAnchor.MiddleLeft);
        micReadout = MakeReadout(view, new Vector3(-0.35f, -0.334f, 0.9f), micGray, TextAnchor.MiddleLeft);
        healthReadout.text = percents[100];
        blitzReadout.text = "3/3";
        micReadout.text = "Off";
        banner = MakeReadout(view, new Vector3(0.36f, -0.2f, 0.9f), Color.white, TextAnchor.MiddleRight);
        banner.gameObject.SetActive(false);
        scoreReadout = MakeReadout(view, new Vector3(-0.35f, -0.4f, 0.9f), Color.white, TextAnchor.MiddleLeft);
        scoreReadout.text = "K/D 0/0\nKS 0";
        BuildHitFrame();
        ApplyPlacement();
    }

    void ApplyPlacement()
    {
        bool show = side != Side.None;
        if (canvas != null)
            canvas.gameObject.SetActive(show);
        SetShown(healthReadout, show);
        SetShown(blitzReadout, show);
        SetShown(micReadout, show);
        SetShown(scoreReadout, show);
        SetShown(pointA, show);
        SetShown(pointB, show);
        SetShown(pointC, show);
        SetShown(redScore, show);
        SetShown(blueScore, show);
        SetShown(clockReadout, show);
        if (!show)
        {
            if (banner != null && banner.gameObject.activeSelf)
                banner.gameObject.SetActive(false);
            return;
        }

        bool right = side == Side.Right;
        if (canvas != null)
            canvas.transform.localPosition = right
                ? new Vector3(0.368f, -0.18f, 0.9f)
                : new Vector3(-0.42f, -0.18f, 0.9f);

        TextAnchor valueAnchor = right ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft;
        float valueX = right ? 0.35f : -0.35f;
        PlaceReadout(healthReadout, new Vector3(valueX, -0.206f, 0.9f), valueAnchor);
        PlaceReadout(blitzReadout, new Vector3(valueX, -0.27f, 0.9f), valueAnchor);
        PlaceReadout(micReadout, new Vector3(valueX, -0.334f, 0.9f), valueAnchor);
        // K/D over KS, lined up with the outer edge of the icons above.
        PlaceReadout(scoreReadout, new Vector3(right ? 0.42f : -0.42f, -0.378f, 0.9f),
            right ? TextAnchor.UpperRight : TextAnchor.UpperLeft);
        if (scoreReadout != null)
            scoreReadout.alignment = right ? TextAlignment.Right : TextAlignment.Left;
        PlacePoint(pointA, 0);
        PlacePoint(pointB, 1);
        PlacePoint(pointC, 2);
        PlaceMatch();
        PlaceBanner();
    }

    void PlaceMatch()
    {
        float center = side == Side.Right ? 0.33f : -0.33f;
        bool right = side == Side.Right;
        float scoreX = right ? 0.35f : -0.35f;
        TextAnchor scoreAnchor = right ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft;
        float shift = right ? -0.16f : 0.16f;
        // Team scores: just the two numbers, red left of blue, between the clock and the
        // health row. (Rome domination keeps them at the bottom; its A B C sit up there.)
        bool pointsRow = pointA != null || pointB != null || pointC != null;
        if (pointsRow)
        {
            PlaceReadout(redScore, new Vector3(right ? scoreX + shift : scoreX, -0.46f, 0.9f), scoreAnchor);
            PlaceReadout(blueScore, new Vector3(right ? scoreX : scoreX + shift, -0.46f, 0.9f), scoreAnchor);
        }
        else
        {
            PlaceReadout(redScore, new Vector3(center - 0.014f, -0.148f, 0.9f), TextAnchor.MiddleRight);
            PlaceReadout(blueScore, new Vector3(center + 0.014f, -0.148f, 0.9f), TextAnchor.MiddleLeft);
        }

        float scoreSize = pointsRow ? 0.0023f : 0.0034f;
        if (redScore != null)
        {
            redScore.characterSize = scoreSize;
            redScore.fontStyle = FontStyle.Bold;
        }
        if (blueScore != null)
        {
            blueScore.characterSize = scoreSize;
            blueScore.fontStyle = FontStyle.Bold;
        }
        PlaceReadout(clockReadout, new Vector3(center, -0.09f, 0.9f), TextAnchor.MiddleCenter);
        if (redScore != null)
            redScore.color = scoreRed;
        if (blueScore != null)
            blueScore.color = scoreBlue;
    }

    void PlacePoint(Hd2Text text, int index)
    {
        if (text == null)
            return;
        float x = side == Side.Right ? 0.26f + 0.07f * index : -0.40f + 0.07f * index;
        text.transform.localPosition = new Vector3(x, -0.145f, 0.9f);
    }

    void PlaceBanner()
    {
        if (banner == null || side == Side.None)
            return;
        bool right = side == Side.Right;
        PlaceReadout(banner,
            new Vector3(right ? -0.36f : 0.36f, -0.2f, 0.9f),
            right ? TextAnchor.MiddleLeft : TextAnchor.MiddleRight);
    }

    static void SetShown(Hd2Text text, bool show)
    {
        if (text != null && text.gameObject.activeSelf != show)
            text.gameObject.SetActive(show);
    }

    static void PlaceReadout(Hd2Text text, Vector3 local, TextAnchor anchor)
    {
        if (text == null)
            return;
        text.transform.localPosition = local;
        text.anchor = anchor;
        if (anchor == TextAnchor.MiddleLeft)
            text.alignment = TextAlignment.Left;
        else if (anchor == TextAnchor.MiddleRight)
            text.alignment = TextAlignment.Right;
        else
            text.alignment = TextAlignment.Center;
    }

    static Hd2Text MakeReadout(Transform parent, Vector3 local, Color color, TextAnchor anchor)
    {
        bool bannerStyle = anchor != TextAnchor.MiddleLeft;
        var readout = new GameObject(bannerStyle ? "Banner" : "Value");
        readout.transform.SetParent(parent, false);
        readout.transform.localPosition = local;
        readout.transform.localRotation = Quaternion.identity;
        readout.transform.localScale = Vector3.one;
        // TextMeshPro (Hd2Text), drawn over the world like the old font material.
        var text = Hd2Text.On(readout, true);
        text.fontSize = bannerStyle ? 72 : 96;
        text.characterSize = bannerStyle ? 0.006f : 0.0023f;
        text.anchor = anchor;
        text.alignment = anchor == TextAnchor.MiddleLeft ? TextAlignment.Left : TextAlignment.Right;
        text.color = color;
        return text;
    }

    void AddMic(RectTransform parent, float y)
    {
        var shared = Resources.Load<Material>("MicHudIcon");
        var iconObject = new GameObject("Mic");
        var iconRect = iconObject.AddComponent<RectTransform>();
        iconRect.SetParent(parent, false);
        iconRect.anchorMin = iconRect.anchorMax = new Vector2(0f, 1f);
        iconRect.pivot = new Vector2(0f, 1f);
        iconRect.anchoredPosition = new Vector2(0f, y);
        iconRect.sizeDelta = new Vector2(52f, 52f);
        var image = iconObject.AddComponent<RawImage>();
        image.raycastTarget = false;
        image.color = Color.white;
        if (shared == null)
            return;

        micMaterial = new Material(shared);
        image.texture = shared.mainTexture;
        image.material = micMaterial;
        micMaterial.color = micGray;
    }

    static void AddIcon(RectTransform parent, string rowName, Material iconMaterial, float y)
    {
        var iconObject = new GameObject(rowName + "Icon");
        var iconRect = iconObject.AddComponent<RectTransform>();
        iconRect.SetParent(parent, false);
        iconRect.anchorMin = iconRect.anchorMax = new Vector2(0f, 1f);
        iconRect.pivot = new Vector2(0f, 1f);
        iconRect.anchoredPosition = new Vector2(0f, y);
        iconRect.sizeDelta = new Vector2(52f, 52f);
        var image = iconObject.AddComponent<RawImage>();
        image.raycastTarget = false;
        image.color = Color.white;
        if (iconMaterial != null)
        {
            image.texture = iconMaterial.mainTexture;
            image.material = iconMaterial;
        }
    }

    void OnDamaged(Hd2Health current)
    {
        float now = current.Health;
        bool shot = trackedHealth >= 0f && now < trackedHealth && Time.time - current.KillLineTime <= 0.05f;
        trackedHealth = now;
        if (!shot || view == null)
            return;

        Vector3 local = view.InverseTransformPoint(current.LastShotOrigin);
        Vector2 flat = new Vector2(local.x, local.z);
        if (flat.sqrMagnitude < 0.0004f)
        {
            fromLeft = 0f;
            fromRight = 0f;
            fromFront = 0f;
            fromBack = 0f;
        }
        else
        {
            flat.Normalize();
            fromLeft = Mathf.Clamp01(-flat.x);
            fromRight = Mathf.Clamp01(flat.x);
            fromFront = Mathf.Clamp01(flat.y);
            fromBack = Mathf.Clamp01(-flat.y);
        }

        hitStrength = 1f;
    }

    void BuildHitFrame()
    {
        hitFade = new Texture2D(64, 4, TextureFormat.RGBA32, false);
        hitFade.name = "HitEdge";
        hitFade.wrapMode = TextureWrapMode.Clamp;
        hitFade.filterMode = FilterMode.Bilinear;
        var pixels = new Color[64 * 4];
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                float falloff = 1f - x / 63f;
                pixels[y * 64 + x] = new Color(1f, 1f, 1f, falloff * falloff);
            }
        }

        hitFade.SetPixels(pixels);
        hitFade.Apply(false, true);

        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null)
            shader = Shader.Find("Unlit/Transparent");
        hitMaterial = new Material(shader);
        hitMaterial.SetTexture("_BaseMap", hitFade);
        hitMaterial.SetTexture("_MainTex", hitFade);
        hitMaterial.SetFloat("_Surface", 1f);
        hitMaterial.SetOverrideTag("RenderType", "Transparent");
        hitMaterial.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
        hitMaterial.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
        hitMaterial.SetInt("_ZWrite", 0);
        hitMaterial.SetInt("_Cull", (int)CullMode.Off);
        hitMaterial.renderQueue = 4000;

        hitLeft = MakeHitEdge("HitLeft", 0);
        hitRight = MakeHitEdge("HitRight", 1);
        hitTop = MakeHitEdge("HitTop", 2);
        hitBottom = MakeHitEdge("HitBottom", 3);
        PlaceHitFrame();
    }

    Transform MakeHitEdge(string edgeName, int index)
    {
        var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
        quad.name = edgeName;
        quad.transform.SetParent(view, false);
        var collider = quad.GetComponent<Collider>();
        if (collider != null)
            Destroy(collider);
        var renderer = quad.GetComponent<Renderer>();
        renderer.sharedMaterial = hitMaterial;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.enabled = false;
        hitRenderers[index] = renderer;
        return quad.transform;
    }

    void PlaceHitFrame()
    {
        const float dist = 0.18f;
        float halfH = 0.16f;
        float halfW = 0.2f;
        if (ownerCamera != null && ownerCamera.fieldOfView > 20f)
        {
            halfH = Mathf.Tan(ownerCamera.fieldOfView * 0.5f * Mathf.Deg2Rad) * dist;
            float aspect = ownerCamera.aspect > 0.5f ? ownerCamera.aspect : 1f;
            halfW = halfH * aspect;
        }

        halfH *= 1.08f;
        halfW *= 1.08f;
        float thickX = halfW * 0.46f;
        float thickY = halfH * 0.46f;
        PlaceHitEdge(hitLeft, new Vector3(-(halfW - thickX * 0.5f), 0f, dist), new Vector3(thickX, halfH * 2f, 1f), Quaternion.identity);
        PlaceHitEdge(hitRight, new Vector3(halfW - thickX * 0.5f, 0f, dist), new Vector3(-thickX, halfH * 2f, 1f), Quaternion.identity);
        PlaceHitEdge(hitTop, new Vector3(0f, halfH - thickY * 0.5f, dist), new Vector3(thickY, halfW * 2f, 1f), Quaternion.Euler(0f, 0f, 90f));
        PlaceHitEdge(hitBottom, new Vector3(0f, -(halfH - thickY * 0.5f), dist), new Vector3(thickY, halfW * 2f, 1f), Quaternion.Euler(0f, 0f, -90f));
    }

    static void PlaceHitEdge(Transform edge, Vector3 local, Vector3 scale, Quaternion rotation)
    {
        if (edge == null)
            return;
        edge.localPosition = local;
        edge.localRotation = rotation;
        edge.localScale = scale;
    }

    void RefreshHitFlash()
    {
        if (hitLeft == null)
            return;
        if (hitStrength <= 0.001f)
        {
            hitStrength = 0f;
            SetHitVisible(false);
            return;
        }

        PlaceHitFrame();
        hitStrength = Mathf.MoveTowards(hitStrength, 0f, Time.deltaTime / HitFadeSeconds);
        SetHitVisible(true);
        PaintHitEdge(0, fromLeft);
        PaintHitEdge(1, fromRight);
        PaintHitEdge(2, fromFront);
        PaintHitEdge(3, fromBack);
    }

    void PaintHitEdge(int index, float side)
    {
        Renderer renderer = hitRenderers[index];
        if (renderer == null)
            return;
        if (hitBlocks[index] == null)
            hitBlocks[index] = new MaterialPropertyBlock();
        float alpha = hitStrength * (HitBaseAlpha + HitSideAlpha * side);
        var color = new Color(0.92f, 0.04f, 0.03f, alpha);
        hitBlocks[index].SetColor("_BaseColor", color);
        hitBlocks[index].SetColor("_Color", color);
        renderer.SetPropertyBlock(hitBlocks[index]);
    }

    void SetHitVisible(bool show)
    {
        for (int i = 0; i < hitRenderers.Length; i++)
        {
            Renderer renderer = hitRenderers[i];
            if (renderer != null && renderer.enabled != show)
                renderer.enabled = show;
        }
    }

    void CullToOwner(ScriptableRenderContext context, Camera camera)
    {
        bool mine = ownerCamera == null || camera == ownerCamera;
        if (canvas != null)
            canvas.enabled = mine;
        SetHitVisible(mine && hitStrength > 0.001f);
    }

    void RestoreAfterCamera(ScriptableRenderContext context, Camera camera)
    {
        if (canvas != null)
            canvas.enabled = true;
        SetHitVisible(hitStrength > 0.001f);
    }
}
