using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The Lobby's big voting screen: one column per map, a square picture on top and a cell per
/// game mode under it (Hd2Lobby.Options), with the timer above. Sits on a world-space canvas
/// whose contents are built when the scene starts; place, turn and scale the canvas in the
/// scene and the screen follows.
///
/// A player within Range who aims a hand at it gets the in-game menu's pointer, one per hand,
/// and votes with that hand's trigger.
/// </summary>
public class Hd2VoteScreen : MonoBehaviour
{
    public const float Range = 30f;

    /// <summary>The canvas in pixels (1 cm each at the scene's scale): the screen, and the timer above it.</summary>
    public const float PixelsWide = 1230f;
    public const float ScreenHigh = 840f;
    public const float TimerHigh = 150f;
    const float ColumnWide = 360f;
    const float ColumnGap = 35f;
    const float Edge = 40f;
    const float CellHigh = 62f;
    const float CellStep = 70f;

    static readonly Color BackColor = new Color(0.035f, 0.05f, 0.085f, 1f);
    static readonly Color CellColor = new Color(0.12f, 0.17f, 0.26f, 1f);
    static readonly Color HoverColor = new Color(0.2f, 0.3f, 0.44f, 1f);
    static readonly Color MineColor = new Color(0.16f, 0.46f, 0.72f, 1f);
    static readonly Color OffColor = new Color(0.07f, 0.085f, 0.12f, 1f);
    static readonly Color WinColor = new Color(0.86f, 0.62f, 0.2f, 1f);
    static readonly Color Gold = new Color(1f, 0.8f, 0.42f, 1f);
    static readonly Color Dim = new Color(0.5f, 0.56f, 0.66f, 1f);

    [Tooltip("One picture per column, in the order of Hd2Lobby.Columns.")]
    public Texture2D[] pictures = new Texture2D[0];

    sealed class Cell
    {
        public int option;
        public RectTransform rect;
        public Image back;
        public GameObject badge;
        public TMP_Text badgeText;
        public int shownVotes = -1;
    }

    sealed class Pointer
    {
        public LineRenderer line;
        public Transform dot;
    }

    readonly List<Cell> cells = new List<Cell>();
    readonly Pointer[] pointers = new Pointer[2];
    readonly int[] hovered = { -1, -1 };
    TMP_Text timer;
    TMP_Text hint;
    int shownSecond = -2;
    Hd2Lobby.Phase shownPhase;
    static Sprite white;
    static Sprite disc;

    void Awake()
    {
        var rect = (RectTransform)transform;
        rect.sizeDelta = new Vector2(PixelsWide, ScreenHigh + TimerHigh);
        Build(rect);
    }

    // ---------------------------------------------------------------- what is on it

    void Build(RectTransform root)
    {
        timer = Label(root, "", 92, Gold);
        timer.fontStyle = FontStyles.Bold;
        Place(timer.rectTransform, 0f, 0f, PixelsWide, 88f);
        hint = Label(root, "", 34, Color.white);
        Place(hint.rectTransform, 0f, 82f, PixelsWide, 42f);

        Image back = Panel(root, BackColor);
        Place(back.rectTransform, 0f, TimerHigh, PixelsWide, ScreenHigh);

        int[] rows = new int[Hd2Lobby.Columns.Length];
        for (int c = 0; c < Hd2Lobby.Columns.Length; c++)
        {
            float x = Edge + c * (ColumnWide + ColumnGap);
            Image frame = Panel(back.rectTransform, Gold);
            Place(frame.rectTransform, x - 3f, Edge - 15f, ColumnWide + 6f, ColumnWide + 6f);
            var go = new GameObject("Picture");
            var picture = go.AddComponent<RectTransform>();
            picture.SetParent(back.rectTransform, false);
            Place(picture, x, Edge - 12f, ColumnWide, ColumnWide);
            var raw = go.AddComponent<RawImage>();
            raw.raycastTarget = false;
            raw.texture = c < pictures.Length ? pictures[c] : null;
            raw.color = raw.texture != null ? Color.white : CellColor;
            Image strip = Panel(picture, new Color(0.02f, 0.03f, 0.06f, 0.72f));
            Place(strip.rectTransform, 0f, ColumnWide - 84f, ColumnWide, 84f);
            TMP_Text title = Label(strip.rectTransform, Hd2Lobby.Columns[c], 56, Color.white);
            title.fontStyle = FontStyles.Bold | FontStyles.SmallCaps;
            Place(title.rectTransform, 0f, 0f, ColumnWide, 80f);
        }

        for (int i = 0; i < Hd2Lobby.Options.Length; i++)
        {
            Hd2Lobby.Option option = Hd2Lobby.Options[i];
            float x = Edge + option.Column * (ColumnWide + ColumnGap);
            float y = Edge + ColumnWide + rows[option.Column] * CellStep;
            rows[option.Column]++;
            cells.Add(MakeCell(back.rectTransform, i, x, y));
        }
    }

    Cell MakeCell(RectTransform parent, int index, float x, float y)
    {
        bool open = Hd2Lobby.CanVote(index);
        var cell = new Cell { option = index, back = Panel(parent, open ? CellColor : OffColor) };
        cell.rect = cell.back.rectTransform;
        Place(cell.rect, x, y, ColumnWide, CellHigh);

        TMP_Text name = Label(cell.rect, Hd2Lobby.Options[index].Label, open ? 32 : 26, open ? Color.white : Dim);
        name.alignment = TextAlignmentOptions.Left;
        Place(name.rectTransform, 18f, open ? 0f : 2f, ColumnWide - 80f, open ? CellHigh : 36f);
        if (!open)
        {
            TMP_Text soon = Label(cell.rect, "Coming soon", 20, new Color(Gold.r, Gold.g, Gold.b, 0.6f));
            soon.alignment = TextAlignmentOptions.Left;
            Place(soon.rectTransform, 18f, 34f, ColumnWide - 80f, 24f);
        }

        Image badge = Panel(cell.rect, Gold);
        badge.sprite = Disc();
        Place(badge.rectTransform, ColumnWide - 58f, 6f, 50f, 50f);
        cell.badge = badge.gameObject;
        cell.badgeText = Label(badge.rectTransform, "", 34, new Color(0.08f, 0.06f, 0.02f, 1f));
        cell.badgeText.fontStyle = FontStyles.Bold;
        Place(cell.badgeText.rectTransform, 0f, 0f, 50f, 50f);
        cell.badge.SetActive(false);
        return cell;
    }

    static void Place(RectTransform rect, float x, float down, float w, float h)
    {
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = new Vector2(x, -down);
        rect.sizeDelta = new Vector2(w, h);
    }

    static Image Panel(RectTransform parent, Color color)
    {
        var go = new GameObject("Panel");
        go.AddComponent<RectTransform>().SetParent(parent, false);
        var image = go.AddComponent<Image>();
        image.sprite = White();
        image.color = color;
        image.raycastTarget = false;
        return image;
    }

    static TMP_Text Label(RectTransform parent, string value, int size, Color color)
    {
        var go = new GameObject("Label");
        go.AddComponent<RectTransform>().SetParent(parent, false);
        var text = go.AddComponent<TextMeshProUGUI>();
        if (TMP_Settings.defaultFontAsset != null)
            text.font = TMP_Settings.defaultFontAsset;
        text.text = value;
        text.fontSize = size;
        text.color = color;
        text.alignment = TextAlignmentOptions.Center;
        text.raycastTarget = false;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        return text;
    }

    static Sprite White()
    {
        if (white == null)
            white = Sprite.Create(Texture2D.whiteTexture, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f));
        return white;
    }

    // A filled circle, for the vote badges and the pointer's dot.
    static Sprite Disc()
    {
        if (disc != null)
            return disc;
        const int size = 64;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, true);
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float away = new Vector2(x - 31.5f, y - 31.5f).magnitude;
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)(255f * Mathf.Clamp01(31.5f - away)));
            }
        }

        tex.SetPixels32(pixels);
        tex.Apply();
        disc = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        return disc;
    }

    // ---------------------------------------------------------------- following the vote

    void LateUpdate()
    {
        Hd2Lobby lobby = Hd2Lobby.Live;
        if (lobby == null)
            return;
        Point(lobby);
        ShowTimer(lobby);

        for (int i = 0; i < cells.Count; i++)
        {
            Cell cell = cells[i];
            int votes = lobby.Votes(cell.option);
            if (votes != cell.shownVotes)
            {
                cell.shownVotes = votes;
                cell.badge.SetActive(votes > 0);
                cell.badgeText.text = votes.ToString();
            }

            Color color = Hd2Lobby.CanVote(cell.option) ? CellColor : OffColor;
            if (lobby.State >= Hd2Lobby.Phase.Decided)
            {
                if (cell.option == lobby.Winner)
                    color = Color.Lerp(WinColor, WinColor * 0.7f, 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 4f));
            }
            else if (cell.option == lobby.MyVote)
                color = MineColor;
            else if (cell.option == hovered[0] || cell.option == hovered[1])
                color = HoverColor;
            color.a = 1f;
            if (cell.back.color != color)
                cell.back.color = color;
        }
    }

    void ShowTimer(Hd2Lobby lobby)
    {
        int second = Mathf.CeilToInt(lobby.SecondsLeft);
        if (lobby.State == shownPhase && second == shownSecond)
            return;
        shownPhase = lobby.State;
        shownSecond = second;
        switch (lobby.State)
        {
            case Hd2Lobby.Phase.Waiting:
                timer.text = "Vote";
                hint.text = "Point at a game mode and pull the trigger";
                break;
            case Hd2Lobby.Phase.Voting:
                timer.text = "0:" + second.ToString("00");
                hint.text = "You can change your vote until the timer ends";
                break;
            default:
                Hd2Lobby.Option won = Hd2Lobby.Options[Mathf.Clamp(lobby.Winner, 0, Hd2Lobby.Options.Length - 1)];
                timer.text = Hd2Lobby.Columns[won.Column] + ": " + won.Label;
                hint.text = lobby.State == Hd2Lobby.Phase.Jumping ? "Jumping to the match"
                    : "Press the button in the middle of the room to start";
                break;
        }

        timer.color = lobby.State == Hd2Lobby.Phase.Voting && second <= 5 ? new Color(1f, 0.45f, 0.35f, 1f) : Gold;
    }

    // ---------------------------------------------------------------- pointing at it

    void Point(Hd2Lobby lobby)
    {
        hovered[0] = hovered[1] = -1;
        Hd2Locomotion player = Hd2Locomotion.InScene;
        Hd2ControlMap controls = player != null ? player.GetComponent<Hd2ControlMap>() : null;
        // A hand with a weapon shoots; the pointer is for empty hands, outside the practice base.
        bool may = controls != null && !controls.MenuOpen && !player.Spectating && Hd2Lobby.Unarmed(player);
        Aim(0, may ? player.Hand(true) : null, controls, Hd2ControlMap.Button.LeftTrigger, lobby);
        Aim(1, may ? player.Hand(false) : null, controls, Hd2ControlMap.Button.RightTrigger, lobby);
#if UNITY_EDITOR
        // Without a headset: click the screen with the mouse.
        var mouse = UnityEngine.InputSystem.Mouse.current;
        if (mouse != null && mouse.leftButton.wasPressedThisFrame && Camera.main != null && !UnityEngine.XR.XRSettings.isDeviceActive
            && Reach(Camera.main.ScreenPointToRay(mouse.position.ReadValue()), out Vector3 spot))
        {
            int at = OptionAt(spot);
            if (at >= 0)
                lobby.Vote(at);
        }
#endif
    }

    void Aim(int which, Transform hand, Hd2ControlMap controls, Hd2ControlMap.Button trigger, Hd2Lobby lobby)
    {
        Vector3 point = Vector3.zero;
        bool on = hand != null && Reach(new Ray(hand.position, Hd2UserMenu.HandPointer(hand)), out point);
        ShowPointer(which, on, on ? hand.position : Vector3.zero, point);
        if (!on)
            return;
        int option = OptionAt(point);
        if (option >= 0 && Hd2Lobby.CanVote(option))
            hovered[which] = option;
        if (!controls.ButtonPressed(trigger))
            return;
        controls.Consume(trigger);
        if (hovered[which] >= 0)
            lobby.Vote(option);
    }

    /// <summary>Where a ray meets the front of the screen, within Range.</summary>
    public bool Reach(Ray ray, out Vector3 point)
    {
        point = Vector3.zero;
        // The canvas shows its picture toward -forward.
        if (Vector3.Dot(ray.direction, transform.forward) <= 0.01f)
            return false;
        if (!new Plane(transform.forward, transform.position).Raycast(ray, out float distance) || distance > Range)
            return false;
        point = ray.GetPoint(distance);
        Rect area = ((RectTransform)transform).rect;
        area.yMax -= TimerHigh;
        return area.Contains((Vector2)transform.InverseTransformPoint(point));
    }

    int OptionAt(Vector3 point)
    {
        for (int i = 0; i < cells.Count; i++)
        {
            if (cells[i].rect.rect.Contains((Vector2)cells[i].rect.InverseTransformPoint(point)))
                return cells[i].option;
        }

        return -1;
    }

    void ShowPointer(int which, bool on, Vector3 from, Vector3 to)
    {
        Pointer pointer = pointers[which];
        if (pointer == null)
        {
            if (!on)
                return;
            pointer = pointers[which] = MakePointer(which);
        }

        if (pointer.line.enabled != on)
        {
            pointer.line.enabled = on;
            pointer.dot.gameObject.SetActive(on);
        }

        if (!on)
            return;
        pointer.line.SetPosition(0, from);
        pointer.line.SetPosition(1, to);
        // The far end and the dot grow with distance, so they stay visible across the hall.
        float away = Vector3.Distance(from, to);
        pointer.line.startWidth = 0.004f;
        pointer.line.endWidth = Mathf.Max(0.004f, away * 0.0015f);
        pointer.dot.SetPositionAndRotation(to - transform.forward * 0.02f, transform.rotation);
        pointer.dot.localScale = Vector3.one * Mathf.Max(0.02f, away * 0.012f) / 0.64f;
    }

    Pointer MakePointer(int which)
    {
        // Not under the canvas: its scale would shrink the line.
        var go = new GameObject(which == 0 ? "LeftVotePointer" : "RightVotePointer");
        var line = go.AddComponent<LineRenderer>();
        line.positionCount = 2;
        line.useWorldSpace = true;
        line.numCapVertices = 4;
        line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        line.receiveShadows = false;
        line.enabled = false;
        var color = new Color(0.45f, 0.8f, 1f, 1f);
        Shader shader = Shader.Find("Sprites/Default");
        if (shader != null)
            line.material = new Material(shader) { color = color };

        var dotObject = new GameObject("Dot");
        dotObject.transform.SetParent(go.transform, false);
        var dot = dotObject.AddComponent<SpriteRenderer>();
        dot.sprite = Disc();
        dot.color = color;
        dot.sortingOrder = 5;
        return new Pointer { line = line, dot = dotObject.transform };
    }
}
