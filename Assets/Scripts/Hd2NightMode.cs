using UnityEngine;

/// <summary>
/// Night Mode for a map: some matches are played at night, with a starry sky, dim blue
/// moonlight and torches on the walls. Online, the server rolls it once per room
/// (Hd2NetMatch.Night) so every player sees the same thing; offline it is rolled here.
/// The torches are built by "HD2/Night Mode/Place Torches" and stay switched off by day.
/// </summary>
public class Hd2NightMode : MonoBehaviour
{
    /// <summary>Chance a match is played at night. 1 while testing; 0.3 when done.</summary>
    public const float Chance = 1f;

    /// <summary>True while the loaded map is at night.</summary>
    public static bool IsNight { get; private set; }

    [Header("Sky")]
    public Material nightSky;
    public Light sun;
    public Color moonlight = new Color(0.55f, 0.66f, 1f);
    public float moonlightIntensity = 0.35f;
    public Vector3 moonlightAngles = new Vector3(38f, 150f, 0f);

    [Header("Ambient (trilight)")]
    public Color ambientSky = new Color(0.16f, 0.2f, 0.36f);
    public Color ambientEquator = new Color(0.11f, 0.12f, 0.2f);
    public Color ambientGround = new Color(0.05f, 0.05f, 0.08f);
    public float reflections = 0.2f;

    [Header("Torches")]
    public GameObject torches;
    public float torchLight = 6f;

    bool decided;
    Light[] torchLights;
    Renderer[][] torchGlows;
    float[] torchSeeds;
    MaterialPropertyBlock block;
    static readonly int FlickerId = Shader.PropertyToID("_Flicker");

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        IsNight = false;
    }

    void Awake()
    {
        IsNight = false;
        if (torches != null)
            torches.SetActive(false);
    }

    void OnDestroy()
    {
        IsNight = false;
    }

    void Update()
    {
        if (!decided)
        {
            bool night;
            if (Hd2Session.Online)
            {
                // Wait for the server's roll.
                if (!Hd2NetMatch.TryGetNight(out night))
                    return;
            }
            else
            {
                night = Random.value < Chance;
            }

            decided = true;
            if (night)
                MakeNight();
            else
                enabled = false;
            return;
        }

        Flicker();
    }

    void MakeNight()
    {
        IsNight = true;

        // A copy, so pointing its moon at the light doesn't change the asset.
        Material sky = nightSky != null ? new Material(nightSky) : null;
        if (sky != null)
            RenderSettings.skybox = sky;
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = ambientSky;
        RenderSettings.ambientEquatorColor = ambientEquator;
        RenderSettings.ambientGroundColor = ambientGround;
        RenderSettings.reflectionIntensity = reflections;

        if (sun != null)
        {
            sun.color = moonlight;
            sun.intensity = moonlightIntensity;
            sun.transform.rotation = Quaternion.Euler(moonlightAngles);
            if (sky != null)
                sky.SetVector("_MoonDir", -sun.transform.forward);
        }

        if (torches == null)
            return;
        torches.SetActive(true);
        int count = torches.transform.childCount;
        torchLights = new Light[count];
        torchGlows = new Renderer[count][];
        torchSeeds = new float[count];
        for (int i = 0; i < count; i++)
        {
            Transform torch = torches.transform.GetChild(i);
            torchLights[i] = torch.GetComponentInChildren<Light>(true);
            var glows = new System.Collections.Generic.List<Renderer>();
            foreach (var r in torch.GetComponentsInChildren<Renderer>(true))
                if (r.sharedMaterial != null && r.sharedMaterial.HasProperty(FlickerId))
                    glows.Add(r);
            torchGlows[i] = glows.ToArray();
            torchSeeds[i] = i * 7.31f;
        }
        block = new MaterialPropertyBlock();
    }

    // Each torch's light and glows pulse together, each torch on its own rhythm.
    void Flicker()
    {
        if (torchLights == null)
            return;
        float t = Time.time;
        for (int i = 0; i < torchLights.Length; i++)
        {
            float s = torchSeeds[i];
            float f = 0.82f + 0.12f * Mathf.PerlinNoise(t * 3.1f, s) + 0.08f * Mathf.PerlinNoise(t * 11f, s + 3f);
            if (torchLights[i] != null)
                torchLights[i].intensity = torchLight * f;
            block.SetFloat(FlickerId, f);
            Renderer[] glows = torchGlows[i];
            for (int g = 0; g < glows.Length; g++)
                glows[g].SetPropertyBlock(block);
        }
    }
}
