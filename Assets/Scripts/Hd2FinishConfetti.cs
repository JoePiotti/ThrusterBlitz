using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Confetti in the winning team's colours falling from the Payload Race FINISH banner.
/// Sits on map/Finish Banner (added by Tools > HD2 > Add Storybook Medieval Decor). Every
/// client decides the race itself (Hd2PayloadRace.End), which calls Celebrate; a draw shows
/// nothing. The pieces flutter down and shrink away as they reach the ground.
/// </summary>
public class Hd2FinishConfetti : MonoBehaviour
{
    static readonly List<Hd2FinishConfetti> all = new List<Hd2FinishConfetti>();

    [Tooltip("Width of the banner the confetti falls from, in metres.")]
    public float width = 11.4f;

    [Tooltip("Height above this object's origin (the ground) where the confetti starts.")]
    public float height = 5f;

    const float EmitSeconds = 5f;

    ParticleSystem particles;

    void OnEnable()
    {
        all.Add(this);
    }

    void OnDisable()
    {
        all.Remove(this);
    }

    /// <summary>Starts the confetti on every finish banner for the winner; a draw (None) does nothing.</summary>
    public static void Celebrate(Hd2Team winner)
    {
        if (winner != Hd2Team.Red && winner != Hd2Team.Blue)
            return;
        for (int i = 0; i < all.Count; i++)
        {
            if (all[i] != null)
                all[i].Play(winner);
        }
    }

    void Play(Hd2Team winner)
    {
        if (particles == null)
            particles = Build();
        if (particles == null)
            return;

        var main = particles.main;
        main.startColor = winner == Hd2Team.Red
            ? Shades(new Color(0.83f, 0.24f, 0.2f), new Color(0.56f, 0.13f, 0.13f), new Color(1f, 0.54f, 0.46f))
            : Shades(new Color(0.18f, 0.39f, 0.79f), new Color(0.12f, 0.25f, 0.54f), new Color(0.5f, 0.69f, 1f));
        particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        particles.Play(true);
    }

    // A gradient read at random, so each piece gets one of the team's three shades.
    static ParticleSystem.MinMaxGradient Shades(Color main, Color dark, Color light)
    {
        var g = new Gradient();
        g.mode = GradientMode.Fixed;
        g.SetKeys(
            new[] { new GradientColorKey(dark, 0.25f), new GradientColorKey(main, 0.7f), new GradientColorKey(light, 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
        return new ParticleSystem.MinMaxGradient(g) { mode = ParticleSystemGradientMode.RandomColor };
    }

    ParticleSystem Build()
    {
        var material = Resources.Load<Material>("Confetti");
        if (material == null)
            return null;

        var go = new GameObject("Confetti");
        go.transform.SetParent(transform, false);
        go.transform.localPosition = new Vector3(0f, height, 0f);
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = ps.main;
        main.playOnAwake = false;
        main.loop = false;
        main.duration = EmitSeconds;
        main.startLifetime = new ParticleSystem.MinMaxCurve(6.5f, 8f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.2f, 1.2f);
        main.startSize3D = true;
        main.startSizeX = new ParticleSystem.MinMaxCurve(0.14f, 0.22f);
        main.startSizeY = new ParticleSystem.MinMaxCurve(0.08f, 0.12f);
        main.startSizeZ = 1f;
        main.startRotation3D = true;
        main.startRotationX = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.startRotationY = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.startRotationZ = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.gravityModifier = 0.12f;
        main.maxParticles = 2000;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.scalingMode = ParticleSystemScalingMode.Hierarchy;

        var emission = ps.emission;
        emission.rateOverTime = new ParticleSystem.MinMaxCurve(230f, AnimationCurve.Linear(0f, 1f, 1f, 0.3f));
        emission.SetBursts(new[] { new ParticleSystem.Burst(0f, 350) });

        // a slab just above the banner, spreading in front of and behind it
        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Box;
        shape.scale = new Vector3(width + 1f, 0.8f, 2.5f);

        // fall slowly, as paper does, drifting and tumbling; about 1 m/s, so the pieces reach
        // the ground near the end of their life and shrink away there (no collision needed)
        var limit = ps.limitVelocityOverLifetime;
        limit.enabled = true;
        limit.limit = 1.1f;
        limit.dampen = 0.25f;
        var noise = ps.noise;
        noise.enabled = true;
        noise.strength = 0.6f;
        noise.frequency = 0.35f;
        noise.scrollSpeed = 0.3f;
        noise.quality = ParticleSystemNoiseQuality.Low;
        var spin = ps.rotationOverLifetime;
        spin.enabled = true;
        spin.separateAxes = true;
        spin.x = new ParticleSystem.MinMaxCurve(-6f, 6f);
        spin.y = new ParticleSystem.MinMaxCurve(-4f, 4f);
        spin.z = new ParticleSystem.MinMaxCurve(-3f, 3f);

        var size = ps.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(0.8f, 1f), new Keyframe(1f, 0f)));

        var renderer = go.GetComponent<ParticleSystemRenderer>();
        renderer.renderMode = ParticleSystemRenderMode.Mesh;
        renderer.mesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
        renderer.alignment = ParticleSystemRenderSpace.Local;
        renderer.sharedMaterial = material;
        renderer.enableGPUInstancing = true;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        return ps;
    }
}
