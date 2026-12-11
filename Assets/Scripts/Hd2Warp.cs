using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// The Lobby's jump to the match (Hd2Lobby makes one on every player's game when the start
/// button is pressed): the engines spool up, the stars outside stretch into streaks and rush
/// past the windows, the starry sky fades away, and a white flash covers the change of scene.
///
/// Only the outside moves; the hall stays still around the player, so it is easy on a headset.
/// The streaks fly in lanes that miss the hall and the practice bases, so none pass through a
/// room.
/// </summary>
public class Hd2Warp : MonoBehaviour
{
    /// <summary>From the press of the button to the match.</summary>
    public const float Seconds = 4.5f;

    // Streaks fly toward the back of the ship (-Z), from Far to Near, at full speed Cruise.
    const float Cruise = 400f;
    const float Far = 420f;
    const float Near = -300f;
    const int Count = 1100;
    // Still stars until StretchFrom, full speed at StretchTo, the flash from FlashFrom.
    const float StretchFrom = 1.3f;
    const float StretchTo = 2.9f;
    const float FlashFrom = Seconds - 0.45f;
    const float StreakLength = 0.06f;

    ParticleSystem streaks;
    ParticleSystemRenderer look;
    AudioSource engines;
    Material skyBefore;
    Material sky;
    float skyExposure = 1f;
    Material flashMaterial;
    GameObject flash;
    float startedAt;
    float owed;

    /// <summary>Starts the jump on this game. Null where nothing is drawn (a server with no screen).</summary>
    public static Hd2Warp Begin()
    {
        if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            return null;
        var warp = new GameObject("Warp").AddComponent<Hd2Warp>();
        warp.Build();
        return warp;
    }

    /// <summary>The jump was called off: everything goes back as it was.</summary>
    public void Stop()
    {
        Destroy(gameObject);
    }

    void Build()
    {
        startedAt = Time.unscaledTime;
        BuildStreaks();
        // Stars along the whole lane to begin with: at first they hang still, like the sky.
        for (int i = 0; i < Count; i++)
            Emit(Random.Range(Near, Far));

        skyBefore = RenderSettings.skybox;
        if (skyBefore != null)
        {
            sky = new Material(skyBefore);
            if (sky.HasProperty("_Exposure"))
                skyExposure = sky.GetFloat("_Exposure");
            RenderSettings.skybox = sky;
        }

        var clip = Resources.Load<AudioClip>("Audio/WarpJump");
        if (clip != null)
        {
            engines = gameObject.AddComponent<AudioSource>();
            engines.clip = clip;
            engines.spatialBlend = 0f;
            engines.volume = 0.9f;
            engines.Play();
        }
    }

    void BuildStreaks()
    {
        streaks = gameObject.AddComponent<ParticleSystem>();
        streaks.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        ParticleSystem.MainModule main = streaks.main;
        main.loop = false;
        main.playOnAwake = false;
        main.maxParticles = Count * 2;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.useUnscaledTime = true;
        main.simulationSpeed = 0.001f;
        ParticleSystem.EmissionModule emission = streaks.emission;
        emission.enabled = false;
        ParticleSystem.ShapeModule shape = streaks.shape;
        shape.enabled = false;

        look = GetComponent<ParticleSystemRenderer>();
        look.renderMode = ParticleSystemRenderMode.Stretch;
        look.lengthScale = 1f;
        look.velocityScale = 0f;
        look.cameraVelocityScale = 0f;
        look.shadowCastingMode = ShadowCastingMode.Off;
        look.receiveShadows = false;
        look.sharedMaterial = Hd2Shot.ParticleMaterial();
        streaks.Play();
    }

    // One star at this depth, in a lane that misses the ship's rooms.
    void Emit(float z)
    {
        Vector2 at;
        do
        {
            float angle = Random.Range(0f, Mathf.PI * 2f);
            float reach = 24f + 140f * Mathf.Pow(Random.value, 1.6f);
            at = new Vector2(Mathf.Cos(angle) * reach, 5f + Mathf.Sin(angle) * reach);
        }
        while (Mathf.Abs(at.x) < 24f && at.y > -7f && at.y < 17f
               || Mathf.Abs(at.x) < 48f && at.y > -4f && at.y < 9f);

        float bright = Random.Range(0.35f, 1f);
        var star = new ParticleSystem.EmitParams
        {
            position = new Vector3(at.x, at.y, z),
            velocity = new Vector3(0f, 0f, -Cruise),
            startSize = 0.18f + at.magnitude * 0.004f,
            startLifetime = (z - Near) / Cruise,
            startColor = new Color(0.78f * bright, 0.86f * bright, bright, 1f),
            applyShapeToPosition = false
        };
        streaks.Emit(star, 1);
    }

    void Update()
    {
        float t = Time.unscaledTime - startedAt;
        float speed = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(StretchFrom, StretchTo, t));
        float run = Mathf.Max(0.002f, speed);
        ParticleSystem.MainModule main = streaks.main;
        main.simulationSpeed = run;
        look.velocityScale = StreakLength * speed;

        // New stars ahead, as many as have flown past: the lane stays as full.
        owed += Count * Cruise / (Far - Near) * run * Time.unscaledDeltaTime;
        for (; owed >= 1f; owed -= 1f)
            Emit(Far);

        if (sky != null && sky.HasProperty("_Exposure"))
            sky.SetFloat("_Exposure", skyExposure * Mathf.Lerp(1f, 0.04f, speed));

        float white = Mathf.InverseLerp(FlashFrom, Seconds, t);
        if (white > 0f)
            ShowFlash(white * white);
    }

    // A white sheet just in front of the eyes. It stays white if the match takes longer to load.
    void ShowFlash(float amount)
    {
        Camera eyes = Camera.main;
        if (eyes == null)
            return;
        if (flash == null)
        {
            flash = GameObject.CreatePrimitive(PrimitiveType.Quad);
            flash.name = "Warp Flash";
            Destroy(flash.GetComponent<Collider>());
            var filter = flash.GetComponent<MeshFilter>();
            Mesh mesh = Instantiate(filter.sharedMesh);
            mesh.colors = new[] { Color.white, Color.white, Color.white, Color.white };
            filter.sharedMesh = mesh;
            flashMaterial = new Material(Hd2Shot.ParticleMaterial());
            var renderer = flash.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = flashMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            flash.transform.SetParent(eyes.transform, false);
            flash.transform.localPosition = new Vector3(0f, 0f, Mathf.Max(eyes.nearClipPlane * 1.5f, 0.1f));
            flash.transform.localRotation = Quaternion.identity;
            flash.transform.localScale = Vector3.one * 4f;
        }

        if (flashMaterial.HasProperty("_BaseColor"))
            flashMaterial.SetColor("_BaseColor", new Color(amount, amount, amount, 1f));
    }

    void OnDestroy()
    {
        if (sky != null && RenderSettings.skybox == sky)
            RenderSettings.skybox = skyBefore;
        if (sky != null)
            Destroy(sky);
        if (flash != null)
            Destroy(flash);
        if (flashMaterial != null)
            Destroy(flashMaterial);
    }
}
