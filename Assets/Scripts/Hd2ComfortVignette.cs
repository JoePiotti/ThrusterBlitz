using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Comfort option (Hd2Settings.ThrustVignette, off by default): darkens the edge of the
/// player's view during a blitz and a jump's thruster burn, then clears quickly.
/// Hd2Locomotion adds it to the local player. Only the headset camera draws it, so view
/// screens and other cameras stay clear.
/// </summary>
public class Hd2ComfortVignette : MonoBehaviour
{
    const float FadeInSeconds = 0.08f;
    const float FadeOutSeconds = 0.25f;
    const int Segments = 48;
    // The cone starts inside the clear circle and ends past the corner of any headset's view.
    const float InnerAngle = 20f;
    const float OuterAngle = 80f;

    static readonly int StrengthId = Shader.PropertyToID("_Strength");
    static Mesh cone;

    Hd2Locomotion player;
    Camera view;
    Material material;
    float strength;

    /// <summary>How dark the edge is now, 0 to 1.</summary>
    public float Strength => strength;

    void Awake()
    {
        player = GetComponent<Hd2Locomotion>();
    }

    void OnDisable()
    {
        strength = 0f;
    }

    void OnDestroy()
    {
        if (material != null)
            Destroy(material);
    }

    void LateUpdate()
    {
        bool on = Hd2Settings.ThrustVignette && player != null && player.isActiveAndEnabled
            && (player.IsThrusting || player.IsJumpThrusting);
        strength = Mathf.MoveTowards(strength, on ? 1f : 0f, Time.deltaTime / (on ? FadeInSeconds : FadeOutSeconds));
        if (strength <= 0f || !Ready())
            return;

        material.SetFloat(StrengthId, strength);
        var look = new RenderParams(material)
        {
            camera = view,
            layer = gameObject.layer,
            shadowCastingMode = ShadowCastingMode.Off,
            receiveShadows = false,
            worldBounds = new Bounds(view.transform.position, Vector3.one * 10f)
        };
        Graphics.RenderMesh(look, Cone(), 0, Matrix4x4.Translate(view.transform.position));
    }

    bool Ready()
    {
        if (view == null && player.head != null)
            view = player.head.GetComponent<Camera>();
        if (view == null)
            view = Camera.main;
        if (material == null)
        {
            var source = Resources.Load<Material>("ComfortVignette");
            if (source != null)
                material = new Material(source);
        }

        return view != null && material != null;
    }

    // Two rings of unit directions around +z; the shader places them in view space.
    static Mesh Cone()
    {
        if (cone != null)
            return cone;

        var points = new Vector3[Segments * 2];
        var triangles = new int[Segments * 6];
        for (int i = 0; i < Segments; i++)
        {
            float turn = i * Mathf.PI * 2f / Segments;
            var around = new Vector3(Mathf.Cos(turn), Mathf.Sin(turn), 0f);
            points[i * 2] = around * Mathf.Sin(InnerAngle * Mathf.Deg2Rad) + Vector3.forward * Mathf.Cos(InnerAngle * Mathf.Deg2Rad);
            // Scaled out so the far ring stays clear of the near plane.
            points[i * 2 + 1] = (around * Mathf.Sin(OuterAngle * Mathf.Deg2Rad) + Vector3.forward * Mathf.Cos(OuterAngle * Mathf.Deg2Rad)) * 4f;
            int next = (i + 1) % Segments;
            int t = i * 6;
            triangles[t] = i * 2;
            triangles[t + 1] = i * 2 + 1;
            triangles[t + 2] = next * 2;
            triangles[t + 3] = next * 2;
            triangles[t + 4] = i * 2 + 1;
            triangles[t + 5] = next * 2 + 1;
        }

        cone = new Mesh { name = "ComfortVignette", hideFlags = HideFlags.HideAndDontSave };
        cone.vertices = points;
        cone.triangles = triangles;
        cone.bounds = new Bounds(Vector3.zero, Vector3.one * 10f);
        return cone;
    }
}
