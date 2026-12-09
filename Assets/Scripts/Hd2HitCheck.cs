using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The server's check on hits a headset reports. Headsets still find their own hits, so a
/// shot that looked like a hit counts, but no damage is dealt until the server agrees.
///
/// Each player's body on the server (Hd2NetPlayer) keeps one of these. It remembers the last
/// second or so of where that player was, and the shots they fired. A reported hit counts
/// only when one of those shots explains it:
///  - the gun had time to fire that shot (no faster than the gun allows),
///  - it left from near the shooter, not from the far side of a wall,
///  - it flew far enough in that time, along its line (bounces included), with no wall in the way,
///  - the victim was there when the shooter saw them (the server looks back by the shooter's lag),
///  - the damage is no more than that gun does at that distance, and the shot has hits left.
/// The slack values allow for network jitter; tighten them only after testing on real lag.
/// </summary>
public sealed class Hd2HitCheck
{
    const int SampleCount = 64;
    const int ShotCount = 64;

    // How far a hit point may be from the middle of the victim: arms and lag included.
    const float BodyReach = 1.25f;
    // A shot may leave this far from the shooter's middle: an arm, a gun, and 0.05 s of blitz.
    const float MuzzleReach = 3f;
    // A hit this far above the feet can be a headshot. (Feet are sent as the eyes less 1.6 m.)
    const float HeadHeight = 1.15f;
    const float BodyHeight = 1.9f;
    const float EyeHeight = 1.5f;
    const float LineSlack = 0.3f;
    const float BounceSlack = 0.5f;
    const float WallSlack = 0.15f;
    const float TimeSlack = 0.2f;
    // Looking back: the shooter's round trip (capped, so faking lag gains little) plus this.
    const float MaxRtt = 0.35f;
    const float ViewSlack = 0.35f;
    const float TeleportStep = 4f;

    struct Sample
    {
        public float time;
        public Vector3 feet;
    }

    sealed class Shot
    {
        public float time;
        public Vector3 origin;
        public Vector3 direction;
        public Rule rule;
        public int hitsLeft;
        public bool originGood;
        public readonly List<uint> victims = new List<uint>(8);
    }

    /// <summary>What one shot of a gun can do, read from the gun itself.</summary>
    struct Rule
    {
        public float interval;
        public float burst;
        public float speed; // 0 = a beam
        public float life;
        public float range;
        public float coneDegrees;
        public int hits;
        public int bounces;
        public float body;
        public float head;
        // Shotgun: less past far, flat past flatFrom. Burst pistol: less every fallStep.
        public float far;
        public float farShare;
        public float flatFrom;
        public float flatBody;
        public float flatHead;
        public float fallStep;
        public float fallLoss;
        public float fallMin;
        // Explosions. Homing: steered, so it has no line to check.
        public bool blast;
        public bool homing;
        public float innerRadius;
        public float innerDamage;
        public float outerRadius;
        public float outerDamage;
    }

    readonly Sample[] samples = new Sample[SampleCount];
    int sampleNext;
    int sampleUsed;
    readonly Shot[] shots = new Shot[ShotCount];
    int shotNext;
    // Shots each gun may still fire right now, per hand, gun and charge. Refills at the gun's rate.
    readonly Dictionary<int, Vector2> ready = new Dictionary<int, Vector2>();
    static readonly RaycastHit[] hits = new RaycastHit[64];

    static bool Finite(Vector3 v)
    {
        float sum = v.x + v.y + v.z;
        return !float.IsNaN(sum) && !float.IsInfinity(sum);
    }

    /// <summary>Server: this body stands here now.</summary>
    public void NotePose(Vector3 feet, float now)
    {
        if (!Finite(feet))
            return;
        samples[sampleNext] = new Sample { time = now, feet = feet };
        sampleNext = (sampleNext + 1) % SampleCount;
        sampleUsed = Mathf.Min(sampleUsed + 1, SampleCount);
    }

    /// <summary>Server: this player fired. False when the gun could not have fired yet.</summary>
    public bool NoteShot(byte side, byte gunId, IHd2NetGun gun, bool charged, Vector3 origin, Vector3 direction, float now)
    {
        if (!Finite(origin) || !Finite(direction) || direction.sqrMagnitude < 0.0001f)
            return false;
        if (!TryRule(gun, ref charged, out Rule rule))
            return false;

        int key = (side & 1) + gunId * 4 + (charged ? 2 : 0);
        if (!ready.TryGetValue(key, out Vector2 store))
            store = new Vector2(rule.burst, now);
        float left = Mathf.Min(rule.burst, store.x + (now - store.y) * 1.1f / rule.interval);
        bool allowed = left >= 1f;
        ready[key] = new Vector2(allowed ? left - 1f : left, now);
        if (!allowed)
            return false;

        Shot shot = shots[shotNext];
        if (shot == null)
            shot = shots[shotNext] = new Shot();
        shotNext = (shotNext + 1) % ShotCount;
        shot.time = now;
        shot.origin = origin;
        shot.direction = direction.normalized;
        shot.rule = rule;
        shot.hitsLeft = rule.hits;
        shot.originGood = false;
        shot.victims.Clear();
        return true;
    }

    /// <summary>
    /// Server: does one of this player's shots explain this hit? at is where it landed on the
    /// victim, center is where it exploded (blast only). from is where the shot was fired.
    /// </summary>
    public bool Approve(Hd2HitCheck victim, uint victimId, Transform victimBody, float amount, Vector3 at, bool blast, Vector3 center, float rtt, float now, out Vector3 from, out string why)
    {
        from = Vector3.zero;
        why = "no shot fired";
        if (!(amount > 0f) || float.IsInfinity(amount) || !Finite(at) || blast && !Finite(center))
        {
            why = "bad numbers";
            return false;
        }

        float back = Mathf.Clamp(rtt, 0f, MaxRtt) + ViewSlack;
        if (!victim.WasNear(at, now - back, now, BodyReach, out Vector3 feet, out float lowest))
        {
            why = "victim was not there";
            return false;
        }

        for (int i = 1; i <= ShotCount; i++)
        {
            Shot shot = shots[(shotNext - i + ShotCount) % ShotCount];
            if (shot == null)
                break;
            string reason = Explain(shot, victimId, victimBody, feet, lowest, amount, at, blast, center, now);
            if (reason == null)
            {
                shot.hitsLeft--;
                shot.victims.Add(victimId);
                from = shot.origin;
                return true;
            }

            // Keep the reason that got furthest: most shots in the log are simply other shots.
            if (reason != "shot is over" || why == "no shot fired")
                why = reason;
        }

        return false;
    }

    // Null when shot explains the hit, else why not.
    string Explain(Shot shot, uint victimId, Transform victimBody, Vector3 feet, float lowest, float amount, Vector3 at, bool blast, Vector3 center, float now)
    {
        Rule rule = shot.rule;
        float age = now - shot.time;
        if (shot.hitsLeft <= 0 || age > rule.life + MaxRtt + TimeSlack)
            return "shot is over";

        Vector3 end = rule.blast ? center : at;
        if (rule.blast)
        {
            // One blast hurts each fighter once.
            if (!blast || shot.victims.Contains(victimId))
                return "shot is over";
            float reach = Vector3.Distance(center, at);
            if (!(reach <= rule.outerRadius + WallSlack))
                return "outside the blast";
            if (!(amount <= (reach <= rule.innerRadius + WallSlack ? rule.innerDamage : rule.outerDamage) + 0.01f))
                return "too much damage";
        }

        float distance;
        if (rule.homing)
            distance = Vector3.Distance(shot.origin, center);
        else if (!OnPath(shot, end, out distance))
            return "not on the shot's path";

        if (!(distance <= rule.range + 1f))
            return "out of range";
        if (rule.speed > 0f && distance > rule.speed * (age + TimeSlack) + 1f)
            return "too soon to have landed";
        if (!rule.blast && !(amount <= MostDamage(rule, distance, at.y - lowest >= HeadHeight) + 0.01f))
            return "too much damage";
        if (rule.blast
            && Hd2BlastCover.Reach(center, feet + Vector3.up * 0.9f, victimBody) <= 0f
            && Hd2BlastCover.Reach(center, feet + Vector3.up * EyeHeight, victimBody) <= 0f)
            return "behind cover";
        if (!shot.originGood)
            shot.originGood = FiredFromBody(shot);
        return shot.originGood ? null : "not fired from the shooter";
    }

    static float MostDamage(Rule rule, float distance, bool head)
    {
        float most = head ? rule.head : rule.body;
        // Half a metre early on each step, as the client measures from the same muzzle.
        float near = Mathf.Max(0f, distance - 0.5f);
        if (rule.flatFrom > 0f && near > rule.flatFrom)
            return head ? rule.flatHead : rule.flatBody;
        if (rule.fallStep > 0f)
        {
            float scale = head && rule.body > 0f ? rule.head / rule.body : 1f;
            return Mathf.Max(rule.fallMin * scale, most - rule.fallLoss * scale * Mathf.Floor(near / rule.fallStep));
        }

        return rule.far > 0f && near > rule.far ? most * rule.farShare : most;
    }

    // Follows the shot through the map, bounces included, to see whether it passes point.
    static bool OnPath(Shot shot, Vector3 point, out float distance)
    {
        distance = 0f;
        Rule rule = shot.rule;
        Vector3 from = shot.origin;
        Vector3 direction = shot.direction;
        if (rule.coneDegrees > 0f)
        {
            Vector3 toward = point - from;
            if (toward.sqrMagnitude > 0.25f)
            {
                if (Vector3.Angle(direction, toward) > rule.coneDegrees * 0.5f + 2f)
                    return false;
                direction = toward.normalized;
            }
        }

        float left = rule.range + 1f;
        for (int leg = 0; leg <= rule.bounces && left > 0f; leg++)
        {
            bool wall = FirstWall(from, direction, left, out RaycastHit hit);
            float length = wall ? hit.distance : left;
            float along = Vector3.Dot(point - from, direction);
            float miss = Vector3.Distance(point, from + direction * along);
            if (along >= -LineSlack && along <= length + WallSlack && miss <= (leg == 0 ? LineSlack : BounceSlack))
            {
                distance += Mathf.Max(0f, along);
                return true;
            }

            if (!wall)
                return false;
            distance += length;
            left -= length;
            direction = Vector3.Reflect(direction, hit.normal);
            from = hit.point + hit.normal * 0.04f;
        }

        return false;
    }

    // The first thing that stops a shot (the rules Hd2Shot uses), leaving out what moves:
    // fighters, loose things, and drop shields, which each headset has its own copy of.
    static bool FirstWall(Vector3 from, Vector3 direction, float distance, out RaycastHit closest)
    {
        closest = default;
        float best = float.MaxValue;
        bool found = false;
        int count = Hd2PayloadShield.Cast(from, direction, hits, distance);
        for (int i = 0; i < count; i++)
        {
            Collider collider = hits[i].collider;
            if (collider == null || hits[i].distance >= best || Hd2PayloadShield.SkipBackface(hits[i], direction))
                continue;
            if (collider.attachedRigidbody != null && !collider.attachedRigidbody.isKinematic)
                continue;
            if (Hd2NoJump.Passes(collider)
                || collider.GetComponentInParent<Hd2Health>() != null
                || collider.GetComponentInParent<Hd2DropShield>() != null)
                continue;
            Hd2SpawnField field = collider.GetComponentInParent<Hd2SpawnField>();
            if (field != null && field.ShotPasses(from))
                continue;
            best = hits[i].distance;
            closest = hits[i];
            found = true;
        }

        return found;
    }

    // Was the gun in reach of the shooter, with no wall between them?
    bool FiredFromBody(Shot shot)
    {
        for (int i = 1; i <= sampleUsed; i++)
        {
            Sample sample = samples[(sampleNext - i + SampleCount) % SampleCount];
            if (sample.time > shot.time + 0.3f)
                continue;
            if (sample.time < shot.time - 0.6f)
                return false;
            if (AxisGap(sample.feet, shot.origin) > MuzzleReach)
                continue;
            Vector3 eyes = sample.feet + Vector3.up * EyeHeight;
            Vector3 to = shot.origin - eyes;
            float distance = to.magnitude;
            if (distance < 0.05f || !FirstWall(eyes, to / distance, distance, out _))
                return true;
        }

        return false;
    }

    // Was this body within reach of point at any time in the window? feet is where it was then,
    // and lowest the lowest it stood within reach: a rising or falling head is judged from there.
    // The spaces between samples count too: headsets glide a body from one to the next.
    bool WasNear(Vector3 point, float since, float until, float reach, out Vector3 feet, out float lowest)
    {
        feet = Vector3.zero;
        lowest = float.MaxValue;
        float best = reach;
        bool found = false;
        bool hasNewer = false;
        Vector3 newer = Vector3.zero;
        for (int i = 1; i <= sampleUsed; i++)
        {
            Sample sample = samples[(sampleNext - i + SampleCount) % SampleCount];
            if (sample.time > until)
                continue;
            int steps = hasNewer && (newer - sample.feet).sqrMagnitude < TeleportStep * TeleportStep ? 4 : 1;
            for (int s = 0; s < steps; s++)
            {
                Vector3 stood = steps == 1 ? sample.feet : Vector3.Lerp(sample.feet, newer, s / (float)steps);
                float gap = AxisGap(stood, point);
                if (gap <= reach)
                    lowest = Mathf.Min(lowest, stood.y);
                if (gap > best)
                    continue;
                best = gap;
                feet = stood;
                found = true;
            }

            // The one just before the window still shows until the next arrives.
            if (sample.time < since)
                break;
            newer = sample.feet;
            hasNewer = true;
        }

        return found;
    }

    static float AxisGap(Vector3 feet, Vector3 point)
    {
        Vector3 on = feet;
        on.y = Mathf.Clamp(point.y, feet.y, feet.y + BodyHeight);
        return Vector3.Distance(on, point);
    }

    static bool TryRule(IHd2NetGun gun, ref bool charged, out Rule rule)
    {
        rule = new Rule { hits = 1 };
        switch (gun)
        {
            case Hd2Pistol pistol:
            {
                float share = charged ? pistol.chargedAmmoCost : 1f;
                rule.body = pistol.normalDamage * share;
                rule.head = rule.body * 3f;
                rule.speed = pistol.shotSpeed * (charged ? pistol.chargedSpeedMultiplier : 1f);
                rule.life = pistol.shotLifetime;
                rule.bounces = charged ? pistol.chargedBounces : 0;
                // It fires on every release; nobody pulls a trigger faster than this.
                rule.interval = charged ? pistol.chargeHoldTime : 1f / 14f;
                rule.burst = charged ? 2f : 8f;
                break;
            }
            case Hd2Smg smg:
                charged = false;
                rule.body = smg.bodyDamage;
                rule.head = smg.headDamage;
                rule.speed = smg.bulletSpeed;
                rule.life = smg.shotLifetime;
                rule.interval = 1f / Mathf.Max(0.01f, smg.shotsPerSecond);
                rule.burst = 8f;
                break;
            case Hd2BurstPistol burst:
                charged = false;
                rule.body = burst.bodyDamage;
                rule.head = burst.headDamage;
                rule.fallStep = burst.falloffStepMeters;
                rule.fallLoss = burst.falloffBodyLoss;
                rule.fallMin = burst.falloffMinBody;
                rule.speed = burst.bulletSpeed;
                rule.life = burst.shotLifetime;
                rule.interval = 1f / Mathf.Max(0.01f, burst.shotsPerSecond);
                rule.burst = 8f;
                break;
            case Hd2Shotgun shotgun:
                charged = false;
                rule.body = shotgun.closeBodyDamage;
                rule.head = shotgun.closeHeadDamage;
                rule.far = shotgun.closeRangeMeters;
                rule.farShare = shotgun.farDamageMultiplier;
                rule.flatFrom = shotgun.longRangeMeters;
                rule.flatBody = shotgun.longBodyDamage;
                rule.flatHead = shotgun.longHeadDamage;
                rule.speed = shotgun.pelletSpeed;
                rule.range = shotgun.maxRangeMeters;
                rule.life = rule.range / Mathf.Max(1f, rule.speed) + 0.05f;
                rule.coneDegrees = shotgun.spreadAngle;
                rule.hits = shotgun.pelletsPerShot;
                // Both shells at once, then a reload.
                rule.interval = shotgun.reloadSeconds / Mathf.Max(1, shotgun.rounds);
                rule.burst = shotgun.rounds + 1f;
                break;
            case Hd2LaserPistol laser:
                charged = false;
                rule.body = laser.damage;
                rule.head = laser.damage;
                rule.range = laser.reach;
                rule.interval = laser.chargeSeconds + laser.beamSeconds + laser.cooldownSeconds;
                rule.burst = 2f;
                break;
            case Hd2Shocks shocks when charged:
                SetBlast(ref rule, shocks.innerRadius, shocks.innerDamage, shocks.outerRadius, shocks.outerDamage);
                rule.speed = shocks.orbSpeed;
                rule.life = 3f; // Hd2ShockOrb.lifetime
                rule.interval = shocks.chargeHoldTime;
                rule.burst = 2f;
                break;
            case Hd2Shocks shocks:
                rule.body = shocks.boltDamage;
                rule.head = shocks.boltDamage * 1.5f;
                rule.speed = shocks.boltSpeed;
                rule.life = 1.6f;
                rule.interval = 1f / Mathf.Max(0.01f, shocks.shotsPerSecond);
                rule.burst = 4f;
                break;
            case Hd2RocketLauncher launcher:
                charged = false;
                SetBlast(ref rule, launcher.innerRadiusMeters, launcher.innerDamage, launcher.outerRadiusMeters, launcher.outerDamage);
                rule.homing = true;
                rule.speed = launcher.maxSpeed;
                rule.life = launcher.maxFlightSeconds;
                rule.interval = launcher.shotInterval;
                rule.burst = 2f;
                break;
            default:
                return false;
        }

        if (rule.range <= 0f)
            rule.range = rule.speed * rule.life;
        rule.interval = Mathf.Max(0.01f, rule.interval);
        return true;
    }

    static void SetBlast(ref Rule rule, float innerRadius, float innerDamage, float outerRadius, float outerDamage)
    {
        rule.blast = true;
        rule.hits = 16;
        rule.innerRadius = innerRadius;
        rule.innerDamage = innerDamage;
        rule.outerRadius = outerRadius;
        rule.outerDamage = outerDamage;
    }
}
