using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

/// <summary>
/// Fist bumps in the Lobby: when empty hands of two different players meet, the hit thunk
/// sounds there with a burst of sparks and a flash, and a bumping player's controller buzzes.
///
/// Every game checks every pair of hands from what it already shows (its own player's
/// controllers, everyone else's last pose report), so nothing extra goes over the network
/// and onlookers see bumps between other players too. A pair has to come apart before it
/// can bump again, so fists resting together go off only once.
/// </summary>
public class Hd2FistBump : MonoBehaviour
{
    // Controller centres this close: the fists are touching.
    const float Touch = 0.16f;
    // And they must have been this far apart since the pair last bumped.
    const float Apart = 0.3f;

    struct Hand
    {
        public Hd2NetPlayer who;
        public bool left;
        public Vector3 at;
        public ulong id;
    }

    readonly List<Hand> hands = new List<Hand>(20);
    readonly HashSet<ulong> armed = new HashSet<ulong>();
    readonly List<InputDevice> hapticDevices = new List<InputDevice>();
    static Material sparkMaterial;

    void Update()
    {
        hands.Clear();
        var players = Hd2NetPlayer.All;
        for (int i = 0; i < players.Count; i++)
        {
            Hd2NetPlayer player = players[i];
            if (player == null || player.Object == null || !player.Object.IsValid)
                continue;
            for (int side = 0; side < 2; side++)
            {
                bool left = side == 0;
                if (!player.TryGetHand(left, out Vector3 at, out bool empty) || !empty)
                    continue;
                hands.Add(new Hand { who = player, left = left, at = at, id = player.Object.Id.Raw * 2ul + (ulong)side });
            }
        }

        for (int i = 0; i < hands.Count; i++)
        for (int j = i + 1; j < hands.Count; j++)
        {
            Hand a = hands[i];
            Hand b = hands[j];
            if (a.who == b.who)
                continue;
            ulong key = a.id < b.id ? (a.id << 32) | b.id : (b.id << 32) | a.id;
            float distance = Vector3.Distance(a.at, b.at);
            if (distance > Apart)
                armed.Add(key);
            else if (distance < Touch && armed.Remove(key))
                Bump(a, b);
        }
    }

    void Bump(Hand a, Hand b)
    {
        Vector3 at = (a.at + b.at) * 0.5f;
        Hd2HitSounds.PlayAt(at);
        Burst(at);
        foreach (Hand hand in new[] { a, b })
            if (hand.who.Object.HasInputAuthority)
                Buzz(hand.left);
    }

    void Buzz(bool left)
    {
        InputDevices.GetDevicesAtXRNode(left ? XRNode.LeftHand : XRNode.RightHand, hapticDevices);
        for (int i = 0; i < hapticDevices.Count; i++)
            if (hapticDevices[i].TryGetHapticCapabilities(out HapticCapabilities caps) && caps.supportsImpulse)
                hapticDevices[i].SendHapticImpulse(0, 0.8f, 0.12f);
    }

    // Gold and blue sparks flying out, a star flash at the knuckles, and a quick light.
    static void Burst(Vector3 at)
    {
        var go = new GameObject("Fist Bump");
        go.transform.position = at;

        ParticleSystem sparks = Particles(go.transform, "Sparks");
        var main = sparks.main;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.35f, 0.7f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(1.6f, 4f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.09f, 0.16f);
        main.gravityModifier = 0.5f;
        main.startColor = Colors(new Color(1f, 0.8f, 0.3f), new Color(0.35f, 0.75f, 1f), Color.white);
        var emission = sparks.emission;
        emission.SetBursts(new[] { new ParticleSystem.Burst(0f, 60) });
        var shape = sparks.shape;
        shape.enabled = true;
        shape.shapeType = ParticleSystemShapeType.Sphere;
        shape.radius = 0.03f;
        var drag = sparks.limitVelocityOverLifetime;
        drag.enabled = true;
        drag.drag = 3f;
        Shrink(sparks, 1f, 0f);
        // Streaks along their flight, like struck sparks.
        var streak = sparks.GetComponent<ParticleSystemRenderer>();
        streak.renderMode = ParticleSystemRenderMode.Stretch;
        streak.velocityScale = 0.05f;
        streak.lengthScale = 1f;
        sparks.Play();

        ParticleSystem star = Particles(go.transform, "Star");
        var starMain = star.main;
        starMain.startLifetime = 0.22f;
        starMain.startSpeed = 0f;
        starMain.startSize = 1f;
        starMain.startColor = new Color(1f, 0.92f, 0.7f);
        var starEmission = star.emission;
        starEmission.SetBursts(new[] { new ParticleSystem.Burst(0f, 1) });
        var starShape = star.shape;
        starShape.enabled = false;
        Shrink(star, 0.35f, 1f);
        var fade = star.colorOverLifetime;
        fade.enabled = true;
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) });
        fade.color = g;
        star.Play();

        var light = go.AddComponent<Light>();
        light.type = LightType.Point;
        light.color = new Color(1f, 0.85f, 0.6f);
        light.range = 2.5f;
        light.intensity = 8f;
        light.shadows = LightShadows.None;
        go.AddComponent<FadeLight>();

        Destroy(go, 1.2f);
    }

    static ParticleSystem Particles(Transform parent, string name)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.loop = false;
        main.playOnAwake = false;
        main.duration = 0.3f;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 80;
        var emission = ps.emission;
        emission.rateOverTime = 0f;
        var renderer = go.GetComponent<ParticleSystemRenderer>();
        renderer.sharedMaterial = SparkMaterial();
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        return ps;
    }

    static void Shrink(ParticleSystem ps, float from, float to)
    {
        var size = ps.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, from, 1f, to));
    }

    static ParticleSystem.MinMaxGradient Colors(Color a, Color b, Color c)
    {
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(a, 0f), new GradientColorKey(b, 0.5f), new GradientColorKey(c, 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
        g.mode = GradientMode.Fixed;
        return new ParticleSystem.MinMaxGradient(g) { mode = ParticleSystemGradientMode.RandomColor };
    }

    // The same additive spark the Shocks charge uses.
    static Material SparkMaterial()
    {
        if (sparkMaterial != null)
            return sparkMaterial;
        sparkMaterial = Resources.Load<Material>("ChargeSpark");
        if (sparkMaterial == null)
        {
            Shader shader = Shader.Find("HD2/ChargeSpark");
            if (shader == null)
                shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            if (shader != null)
                sparkMaterial = new Material(shader);
        }
        return sparkMaterial;
    }

    // The flash dies away over a fifth of a second.
    class FadeLight : MonoBehaviour
    {
        Light glow;
        float start;
        float peak;

        void Start()
        {
            glow = GetComponent<Light>();
            start = Time.time;
            peak = glow.intensity;
        }

        void Update()
        {
            float t = (Time.time - start) / 0.2f;
            glow.intensity = peak * Mathf.Clamp01(1f - t);
            if (t >= 1f)
                glow.enabled = false;
        }
    }
}
