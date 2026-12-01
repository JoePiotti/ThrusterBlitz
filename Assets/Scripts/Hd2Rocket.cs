using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Laser-guided rocket. It speeds up to a max speed and cannot turn tighter than its radius.
/// A live laser moves the aim point. Releasing the laser keeps the last point.
/// If the owner dies while the laser is still on, it wanders until it explodes.
/// </summary>
public class Hd2Rocket : MonoBehaviour
{
    public Hd2RocketLauncher source;
    public Transform owner;
    /// <summary>A replay of another player's online rocket (Hd2NetShots): it flies and bursts the same and deals no damage.</summary>
    public bool cosmetic;
    public Hd2Health ownerHealth;
    public Vector3 aimPoint;
    public bool homing = true;
    public bool damageOwner = true;
    public bool locked;

    public float launchSpeed = 16f;
    public float acceleration = 20f;
    public float accelerationGain = 30f;
    // Trying 80 m/s and a 12 m min radius (was 60 m/s and 6.67 m).
    public float maxSpeed = 80f;
    public float minTurnRadiusMeters = 12f;
    public float turnRadiusMeters = 20f;
    public float maxFlightSeconds = 6f;
    public float innerRadiusMeters = 1.5f;
    public float innerDamage = 60f;
    public float outerRadiusMeters = 3f;
    public float outerDamage = 36f;

    Vector3 velocity;
    readonly Vector3[] flight = new Vector3[96];
    int flightCount;
    float flightSpacing = 0.45f;
    float age;
    float traveled;
    bool wander;
    float wanderTimer;
    Vector3 wanderDir = Vector3.forward;
    bool exploded;
    bool nearMissPlayed;

    static readonly List<Hd2Rocket> active = new List<Hd2Rocket>();
    static readonly RaycastHit[] hits = new RaycastHit[24];

    public static void Guide(Hd2RocketLauncher launcher, Vector3 point, bool live)
    {
        for (int i = 0; i < active.Count; i++)
        {
            Hd2Rocket rocket = active[i];
            if (rocket.source != launcher || rocket.wander || rocket.locked)
                continue;
            if (live)
            {
                rocket.homing = true;
                rocket.aimPoint = point;
            }
            else if (rocket.homing)
                rocket.homing = false;
        }
    }

    public void Launch(Vector3 direction)
    {
        cosmetic = cosmetic || Hd2NetShots.Replaying;
        if (direction.sqrMagnitude < 0.0001f)
            direction = transform.forward;
        direction.Normalize();
        velocity = direction * Mathf.Max(0.1f, launchSpeed);
        transform.rotation = Quaternion.LookRotation(direction);
        flightCount = 0;
        flightSpacing = 0.45f;
        Remember(transform.position);
    }

    void Remember(Vector3 point)
    {
        if (flightCount > 0 && (point - flight[flightCount - 1]).sqrMagnitude < flightSpacing * flightSpacing)
            return;
        if (flightCount >= flight.Length)
            ThinFlight();
        flight[flightCount++] = point;
    }

    void ThinFlight()
    {
        int kept = 0;
        for (int i = 0; i < flightCount; i += 2)
            flight[kept++] = flight[i];
        if ((flightCount & 1) == 0)
            flight[kept++] = flight[flightCount - 1];
        flightCount = kept;
        flightSpacing *= 2f;
    }

    void RememberEnd(Vector3 point)
    {
        if (flightCount > 0 && (point - flight[flightCount - 1]).sqrMagnitude < 0.0004f)
            return;
        if (flightCount >= flight.Length)
            ThinFlight();
        flight[flightCount++] = point;
    }

    bool hissPlaying;

    void PlayHiss()
    {
        AudioClip hiss = Resources.Load<AudioClip>("Audio/RocketHiss");
        if (hiss == null)
            return;

        // One source is already at full volume, so a second voice doubles the hiss.
        for (int i = 0; i < 2; i++)
        {
            var source = gameObject.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.loop = true;
            source.spatialBlend = 1f;
            source.dopplerLevel = 0f;
            source.rolloffMode = AudioRolloffMode.Linear;
            source.volume = 1f;
            source.minDistance = 2f;
            source.maxDistance = 40f;
            source.clip = hiss;
            source.Play();
        }
    }

    public void BindOwner(Hd2Health health)
    {
        if (ownerHealth != null)
            ownerHealth.Changed -= OnOwnerHealth;
        ownerHealth = health;
        if (ownerHealth != null)
            ownerHealth.Changed += OnOwnerHealth;
    }

    void OnEnable()
    {
        active.Add(this);
    }

    void OnDisable()
    {
        if (ownerHealth != null)
            ownerHealth.Changed -= OnOwnerHealth;
        active.Remove(this);
    }

    void OnOwnerHealth(Hd2Health health)
    {
        if (health == null || !health.IsDead || locked)
            return;

        if (homing)
            wander = true;
        homing = false;
        locked = true;
    }

    void Update()
    {
        if (exploded)
            return;

        float dt = Time.deltaTime;
        age += dt;
        if (!hissPlaying && age >= 0.5f)
        {
            hissPlaying = true;
            PlayHiss();
        }
        if (age >= Mathf.Max(0.2f, maxFlightSeconds))
        {
            Explode(transform.position, false);
            return;
        }

        NoteDeath();
        Steer(dt);
        Vector3 from = transform.position;
        Vector3 next = from + velocity * dt;
        if (HitAlong(from, next, out Vector3 point, out bool struckPlayer))
        {
            if (!nearMissPlayed && Hd2NearMiss.TryPass(from, point, owner, struckPlayer))
                nearMissPlayed = true;
            Explode(point, true);
            return;
        }

        if (!nearMissPlayed && Hd2NearMiss.TryPass(from, next, owner, false))
            nearMissPlayed = true;

        traveled += Vector3.Distance(transform.position, next);
        transform.position = next;
        Remember(next);
    }

    void NoteDeath()
    {
        if (locked || wander || ownerHealth == null || !ownerHealth.IsDead)
            return;

        if (homing)
            wander = true;
        homing = false;
        locked = true;
    }

    void Steer(float dt)
    {
        float speed = velocity.magnitude;
        Vector3 direction = speed > 0.05f ? velocity / speed : transform.forward;
        Vector3 desired = direction;
        if (wander)
        {
            wanderTimer -= dt;
            if (wanderTimer <= 0f)
            {
                wanderDir = Random.onUnitSphere;
                if (wanderDir.sqrMagnitude < 0.0001f)
                    wanderDir = transform.forward;
                wanderTimer = Random.Range(0.25f, 0.7f);
            }

            desired = wanderDir;
        }
        else
        {
            Vector3 toAim = aimPoint - transform.position;
            if (toAim.sqrMagnitude > 0.04f)
                desired = toAim.normalized;
        }

        float speedT = Mathf.InverseLerp(launchSpeed, Mathf.Max(launchSpeed + 0.01f, maxSpeed), speed);
        float radius = Mathf.Lerp(minTurnRadiusMeters, turnRadiusMeters, speedT);
        radius = Mathf.Max(0.05f, radius);
        float maxRadians = speed / radius * dt;
        direction = Vector3.RotateTowards(direction, desired, maxRadians, 0f);
        float accel = acceleration + accelerationGain * age;
        speed = Mathf.MoveTowards(speed, Mathf.Max(launchSpeed, maxSpeed), Mathf.Max(0f, accel) * dt);
        velocity = direction * speed;
        if (direction.sqrMagnitude > 0.0001f)
            transform.rotation = Quaternion.LookRotation(direction);
    }

    bool HitAlong(Vector3 from, Vector3 to, out Vector3 point, out bool struckPlayer)
    {
        point = to;
        struckPlayer = false;
        Vector3 delta = to - from;
        float distance = delta.magnitude;
        if (distance < 0.0001f)
            return false;

        Vector3 direction = delta / distance;
        int count = Hd2PayloadShield.Cast(from, direction, hits, distance);
        float best = float.MaxValue;
        bool found = false;
        Collider struck = null;
        Hd2PayloadShield glass = null;
        Hd2ShootoutShield shootout = null;
        Vector3 glassNormal = Vector3.up;
        for (int i = 0; i < count; i++)
        {
            if (Hd2PayloadShield.SkipBackface(hits[i], direction))
                continue;
            Collider collider = hits[i].collider;
            if (collider == null || Skip(collider))
                continue;
            var field = collider.GetComponentInParent<Hd2SpawnField>();
            if (field != null && field.ShotPasses(from))
                continue;
            if (Hd2NoJump.Passes(collider))
                continue;
            if (hits[i].distance >= best)
                continue;
            best = hits[i].distance;
            point = hits[i].point;
            struck = collider;
            struckPlayer = Hd2NearMiss.HitsPlayer(collider);
            glass = collider.GetComponentInParent<Hd2PayloadShield>();
            shootout = collider.GetComponentInParent<Hd2ShootoutShield>();
            glassNormal = hits[i].normal;
            found = true;
        }

        if (glass != null)
            glass.PlayHit(point, glassNormal, direction);
        if (shootout != null)
            shootout.PlayHit(point, glassNormal, direction);
        if (struck != null)
        {
            Hd2DropShield drop = struck.GetComponentInParent<Hd2DropShield>();
            if (drop != null)
                drop.NoteImpact(struck, point, glassNormal, direction);
        }

        return found;
    }

    bool Skip(Collider collider)
    {
        if (collider.transform.IsChildOf(transform))
            return true;

        if (owner == null)
            return false;

        if (!collider.transform.IsChildOf(owner))
            return false;

        // The tube is in the owner's hand. Let it clear before the owner can stop it.
        return traveled < 0.6f;
    }

    void Explode(Vector3 point, bool impact)
    {
        if (exploded)
            return;

        exploded = true;
        RememberEnd(point);
        if (!cosmetic)
            Hd2DropShield.ApplyBlast(point, innerRadiusMeters, innerDamage, outerRadiusMeters, outerDamage);
        Transform thrust = transform.Find("Thrust");
        if (thrust != null)
        {
            thrust.SetParent(null, true);
            var particles = thrust.GetComponent<ParticleSystem>();
            if (particles != null)
                particles.Stop(false, ParticleSystemStopBehavior.StopEmitting);
            Destroy(thrust.gameObject, 1.2f);
        }
        var seen = new HashSet<Hd2Health>();
        Collider[] colliders = cosmetic ? System.Array.Empty<Collider>() : Physics.OverlapSphere(point, outerRadiusMeters, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < colliders.Length; i++)
        {
            if (colliders[i] == null)
                continue;

            Hd2Health health = colliders[i].GetComponentInParent<Hd2Health>();
            if (health == null || !seen.Add(health))
                continue;
            // Behind a drop shield, a base shield or a wall: no blast damage. Behind a sign
            // or other low cover: half.
            float exposure = Hd2BlastCover.Exposure(point, health.transform, transform);
            if (exposure <= 0f)
                continue;
            if (!damageOwner && ownerHealth != null && health == ownerHealth)
                continue;
            if (health.IsAlly(owner))
                continue;

            float distance = Vector3.Distance(colliders[i].ClosestPoint(point), point);
            float amount = 0f;
            if (distance <= innerRadiusMeters)
                amount = innerDamage;
            else if (distance <= outerRadiusMeters)
                amount = outerDamage;
            amount *= exposure;
            if (amount <= 0f)
                continue;

            if (owner != null)
                health.LastAttacker = owner;
            health.MarkHit(colliders[i].ClosestPoint(point));
            health.MarkBlast(point);
            if (health.Health > 0f && health.Health <= amount)
                health.MarkKillPath(flight, flightCount);
            health.ApplyHit(amount, false, true);
        }

        Hd2Health.ShoveRagdolls(point, innerRadiusMeters, outerRadiusMeters);
        Hd2Explosion.Rocket(point, impact);
        PlayExplosion(point, impact ? "Audio/RocketImpact" : "Audio/RocketAirExplosion");
        Destroy(gameObject);
    }

    static void PlayExplosion(Vector3 point, string clipPath)
    {
        AudioClip clip = Resources.Load<AudioClip>(clipPath);
        if (clip == null)
            return;

        var sound = new GameObject("RocketExplosion");
        sound.transform.position = point;
        var source = sound.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.loop = false;
        source.spatialBlend = 1f;
        source.dopplerLevel = 0f;
        source.rolloffMode = AudioRolloffMode.Linear;
        source.volume = 1f;
        source.minDistance = 4f;
        source.maxDistance = 45f;
        source.clip = clip;
        source.Play();
        Destroy(sound, clip.length + 0.1f);
    }
}
