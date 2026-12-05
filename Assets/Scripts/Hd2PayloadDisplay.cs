using UnityEngine;

/// <summary>
/// The screen on a Payload Race cart ("scale/other/Display"): the cart's progress (23.4%), the
/// match time left, and a 3-bar speed meter in the team's color. One bar lights per rider up to
/// three; unlit bars stay faintly visible so it is clear there are three. All bars go dark while
/// the cart is stopped (no riders, or an enemy on it). Drawn on the side facing the deck.
/// </summary>
public class Hd2PayloadDisplay : MonoBehaviour
{
    const float UnlitMix = 0.3f;
    // Kept inside the cart's front corner posts, which hide the screen's edges from the deck.
    const float Margin = 0.17f;
    static readonly Color screenTone = new Color(0.1f, 0.36f, 0.46f, 1f);
    static readonly Color red = new Color(0.9f, 0.22f, 0.16f, 1f);
    static readonly Color blue = new Color(0.35f, 0.62f, 1f, 1f);

    Hd2Payload cart;
    Hd2Text progress;
    Hd2Text clock;
    readonly Material[] bars = new Material[3];
    Color lit;
    Color unlit;
    int shownTenths = -1;
    int shownSeconds = -1;
    int shownLevel = -1;

    public static void AttachTo(Hd2Payload cart)
    {
        if (cart == null || cart.GetComponent<Hd2PayloadDisplay>() != null)
            return;
        Transform screen = cart.transform.Find("scale/other/Display");
        if (screen == null)
        {
            Debug.LogWarning("Payload Race: " + cart.name + " has no scale/other/Display.");
            return;
        }

        cart.gameObject.AddComponent<Hd2PayloadDisplay>().Build(cart, screen);
    }

    void Build(Hd2Payload owner, Transform screen)
    {
        cart = owner;
        lit = cart.team == Hd2Team.Red ? red : blue;
        unlit = Color.Lerp(screenTone, lit, UnlitMix);

        // A uniform-scale face just behind the screen's back (deck side), kept under "other".
        // The screen mesh has its own size and pivot, so measure it from the mesh bounds.
        Bounds mesh = new Bounds(Vector3.zero, Vector3.one);
        var filter = screen.GetComponent<MeshFilter>();
        if (filter != null && filter.sharedMesh != null)
            mesh = filter.sharedMesh.bounds;
        Vector3 size = Vector3.Scale(mesh.size, screen.lossyScale);
        Vector3 center = screen.TransformPoint(mesh.center);
        var face = new GameObject("DisplayFace").transform;
        face.SetParent(screen.parent, false);
        face.SetPositionAndRotation(center - screen.forward * (size.z * 0.5f + 0.01f), screen.rotation);
        Vector3 parentScale = screen.parent.lossyScale;
        face.localScale = new Vector3(1f / parentScale.x, 1f / parentScale.y, 1f / parentScale.z);

        float width = size.x;
        float height = size.y;
        float left = -width * 0.5f + width * Margin;
        progress = MakeText(face, "Progress", new Vector3(left, height * 0.14f, 0f), height * 0.34f, lit);
        clock = MakeText(face, "TimeLeft", new Vector3(left, -height * 0.22f, 0f), height * 0.22f, new Color(0.85f, 0.88f, 0.92f, 1f));

        // Three bars rising left to right, like a signal meter, at the right of the screen.
        float barWidth = width * 0.05f;
        float gap = width * 0.025f;
        float right = width * 0.5f - width * Margin;
        float bottom = -height * 0.34f;
        for (int i = 0; i < 3; i++)
        {
            float barHeight = height * (0.24f + 0.18f * i);
            float x = right - (2 - i) * (barWidth + gap) - barWidth * 0.5f;
            bars[i] = MakeBar(face, i, new Vector3(x, bottom + barHeight * 0.5f, 0f), new Vector2(barWidth, barHeight));
        }

        Refresh();
    }

    void LateUpdate()
    {
        Refresh();
    }

    void Refresh()
    {
        if (cart == null)
            return;

        float percent = Hd2PayloadRace.Progress(cart.team);
        int tenths = Mathf.FloorToInt(percent * 10f);
        if (tenths != shownTenths)
        {
            shownTenths = tenths;
            progress.text = Hd2PayloadRace.ProgressText(cart.team);
        }

        int seconds = Mathf.CeilToInt(Hd2PayloadRace.TimeLeft);
        if (seconds != shownSeconds)
        {
            shownSeconds = seconds;
            clock.text = (seconds / 60) + ":" + (seconds % 60).ToString("00");
        }

        int level = cart.PushLevel;
        if (level != shownLevel)
        {
            shownLevel = level;
            for (int i = 0; i < bars.Length; i++)
            {
                if (bars[i] != null)
                    bars[i].color = i < level ? lit : unlit;
            }
        }
    }

    static Hd2Text MakeText(Transform face, string name, Vector3 position, float lineHeight, Color color)
    {
        var holder = new GameObject(name);
        holder.transform.SetParent(face, false);
        holder.transform.localPosition = position;
        holder.transform.localRotation = Quaternion.identity;
        var text = Hd2Text.On(holder, false);
        text.fontSize = 10;
        text.characterSize = lineHeight;
        text.anchor = TextAnchor.MiddleLeft;
        text.alignment = TextAlignment.Left;
        text.fontStyle = FontStyle.Bold;
        text.color = color;
        return text;
    }

    static Material MakeBar(Transform face, int index, Vector3 position, Vector2 size)
    {
        var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
        quad.name = "SpeedBar" + (index + 1);
        Destroy(quad.GetComponent<Collider>());
        quad.transform.SetParent(face, false);
        quad.transform.localPosition = position;
        quad.transform.localRotation = Quaternion.identity;
        quad.transform.localScale = new Vector3(size.x, size.y, 1f);
        var renderer = quad.GetComponent<MeshRenderer>();
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;

        // The HUD icon shader is unlit and draws the dark part of its texture in _Color.
        var shared = Resources.Load<Material>("HealthHudIcon");
        if (shared == null)
            return null;
        var material = new Material(shared);
        material.mainTexture = Texture2D.blackTexture;
        renderer.sharedMaterial = material;
        return material;
    }
}
