using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Health for a player or bot. A normal pistol shot is 10 damage. Head hits count triple.
/// At 0 health the body respawns where it started.
/// </summary>
public class Hd2Health : MonoBehaviour
{
    public float maxHealth = 60f;
    public bool autoRespawn = true;

    public event System.Action<Hd2Health> Changed;

    float health;
    Vector3 spawnPosition;
    Quaternion spawnRotation;
    bool hasSpawn;

    public float Health => health;
    public bool IsDead => health <= 0f;

    void Awake()
    {
        health = maxHealth;
        RememberSpawn();
    }

    public void RememberSpawn()
    {
        spawnPosition = transform.position;
        spawnRotation = transform.rotation;
        hasSpawn = true;
    }

    public void Configure(float maximum, bool fill)
    {
        maxHealth = Mathf.Max(1f, maximum);
        if (fill || health > maxHealth)
            health = maxHealth;
    }

    public bool HealToFull()
    {
        if (health >= maxHealth)
            return false;

        float before = health;
        health = maxHealth;
        NoteCritical(before);
        Changed?.Invoke(this);
        return true;
    }

    public void Heal(float amount)
    {
        if (amount <= 0f || health <= 0f || health >= maxHealth)
            return;

        float before = health;
        health = Mathf.Min(maxHealth, health + amount);
        NoteCritical(before);
        Changed?.Invoke(this);
    }

    /// <summary>
    /// Same team, and not this body. Team None can still hurt anyone.
    /// </summary>
    public bool IsAlly(Component attacker)
    {
        if (attacker == null)
            return false;

        Transform them = attacker.transform;
        if (them == transform || them.IsChildOf(transform) || transform.IsChildOf(them))
            return false;

        Hd2Team mine = Hd2SpawnField.TeamOf(this);
        Hd2Team theirs = Hd2SpawnField.TeamOf(attacker);
        return mine != Hd2Team.None && mine == theirs;
    }

    public void ApplyHit(float amount, bool headshot, bool playerShot = false)
    {
        if (amount <= 0f || health <= 0f)
            return;

        // Nobody is hurt in the Lobby, only its practice dummies.
        if (Hd2Lobby.Present && GetComponent<Hd2PracticeBot>() == null)
        {
            LastAttacker = null;
            blastArmed = false;
            pendingHeadHit = false;
            return;
        }

        if (playerShot && IsAlly(LastAttacker))
        {
            LastAttacker = null;
            blastArmed = false;
            killPathCount = 0;
            KillLineTime = -1f;
            return;
        }

        bool headHit = headshot || pendingHeadHit;
        pendingHeadHit = false;
        if (headshot)
            amount *= 3f;

        float before = health;
        health = Mathf.Max(0f, health - amount);
        Hd2MatchStats.NoteDamage(this, LastAttacker, before - health);
        if (health <= 0f)
            KilledByHeadshot = headHit;
        if (health <= 0f && blastArmed)
        {
            KilledByBlast = true;
            BlastOrigin = armedBlast;
            BlastScale = armedBlastScale;
        }

        bool blast = blastArmed;
        blastArmed = false;
        if (playerShot)
            PlayPlayerHit();
        NoteCritical(before);
        if (health > 0f)
            NoteHitBy(LastAttacker);
        Changed?.Invoke(this);
        Hd2Team killerTeam = Hd2SpawnField.TeamOf(LastAttacker);
        Transform hitter = LastAttacker;
        if (health <= 0f)
        {
            var killer = LastAttacker;
            LastAttacker = null;
            NoteScore(killer);
            if (killer != null)
            {
                var meter = killer.GetComponent<Hd2ThrustMeter>();
                if (meter != null)
                    meter.AddCharge();
            }

            if (autoRespawn)
                Respawn();
        }

        Hd2NetPlayer net = GetComponent<Hd2NetPlayer>();
        if (net != null)
            net.RelayHit(amount, killerTeam, hitter, LastHitPoint, blast, armedBlast);
    }

    public Transform LastAttacker { get; set; }
    public Vector3 LastHitPoint { get; private set; }
    public Vector3 LastShotOrigin { get; private set; }
    public float KillLineTime { get; private set; }
    readonly Vector3[] killPath = new Vector3[96];
    int killPathCount;
    public int KillPathCount => killPathCount;

    public Vector3 KillPathPoint(int index)
    {
        return killPath[index];
    }
    public bool KilledByBlast { get; private set; }
    /// <summary>The killing hit was a headshot: the head pops off (Hd2HeadPop).</summary>
    public bool KilledByHeadshot { get; private set; }
    bool pendingHeadHit;

    /// <summary>
    /// The next ApplyHit landed on the head. For weapons that work out headshot damage
    /// themselves and pass headshot = false, so the head still pops on a kill.
    /// </summary>
    public void MarkHeadHit(bool head)
    {
        pendingHeadHit = head;
    }
    public Vector3 BlastOrigin { get; private set; }
    /// <summary>Share of a full explosion's throw for the killing blast.</summary>
    public float BlastScale { get; private set; } = 1f;
    float armedBlastScale = 1f;
    bool blastArmed;
    Vector3 armedBlast;

    void NoteScore(Transform killer)
    {
        Hd2MatchStats.NoteDeath(this, killer);
        Hd2Locomotion victim = GetComponent<Hd2Locomotion>();
        if (victim != null)
        {
            Hd2Hud hud = victim.GetComponent<Hd2Hud>();
            if (hud != null)
                hud.AddDeath();
        }

        if (killer == null)
            return;

        Hd2Team victimSide = Hd2SpawnField.TeamOf(this);
        Hd2Team killerSide = Hd2SpawnField.TeamOf(killer);
        // Another body online (a player or a bot): the real one's death is what counts.
        bool netBody = GetComponent<Hd2NetPlayer>() != null;
        if (Hd2Shootout.Present && !netBody && killerSide != Hd2Team.None && killerSide != victimSide)
            Hd2Shootout.NoteKill(killerSide);

        if (killer.GetComponentInParent<Hd2EnemyBot>() != null)
            return;

        Hd2Locomotion player = killer.GetComponentInParent<Hd2Locomotion>();
        if (player == null || player == victim)
            return;

        Hd2Team side = Hd2SpawnField.TeamOf(this);
        if (side != Hd2Team.None && player.team != Hd2Team.None && side == player.team)
            return;

        Hd2Hud killerHud = player.GetComponent<Hd2Hud>();
        if (killerHud != null)
            killerHud.AddKill();
        PlayKillWhack();
        Hd2HitSounds.NoteKill();
        Hd2KillStreak.NoteKill();
    }

    // The local player hurt an enemy (bot or human) without killing it: the hit thunk.
    void NoteHitBy(Transform attacker)
    {
        if (attacker == null || attacker.GetComponentInParent<Hd2EnemyBot>() != null)
            return;
        Hd2Locomotion player = attacker.GetComponentInParent<Hd2Locomotion>();
        if (player == null || player == GetComponent<Hd2Locomotion>())
            return;
        Hd2Team side = Hd2SpawnField.TeamOf(this);
        if (side != Hd2Team.None && player.team != Hd2Team.None && side == player.team)
            return;
        Hd2HitSounds.NoteHit();
    }

    /// <summary>
    /// The next hit is a blast from origin: if it kills, the body is thrown away from it.
    /// throwScale is the share of a full explosion's throw (a shotgun's is a quarter).
    /// </summary>
    public void MarkBlast(Vector3 origin, float throwScale = 1f)
    {
        blastArmed = true;
        armedBlast = origin;
        armedBlastScale = throwScale;
    }

    /// <summary>
    /// Gives a fresh ragdoll one shove away from a killing blast.
    /// </summary>
    // How hard a killing blast throws the body: triple the old 5.5 m/s launch speed.
    public const float BlastThrowSpeed = 16.5f;
    // Bodies already down at the edge of a blast get this share of the full throw.
    const float BlastEdgeShare = 0.35f;

    public static void ThrowFromBlast(List<Rigidbody> bodies, Vector3 origin, Vector3 bodyPosition, float scale = 1f)
    {
        Throw(bodies, origin, bodyPosition, BlastThrowSpeed * scale);
    }

    static void Throw(List<Rigidbody> bodies, Vector3 origin, Vector3 bodyPosition, float speed)
    {
        if (bodies == null)
            return;

        Vector3 away = bodyPosition + Vector3.up - origin;
        if (away.sqrMagnitude < 0.04f)
            away = Vector3.up;
        away.y = Mathf.Max(away.y, 0.2f);
        away.Normalize();
        Vector3 velocity = away * speed;
        for (int i = 0; i < bodies.Count; i++)
        {
            Rigidbody rigidbody = bodies[i];
            if (rigidbody == null || rigidbody.isKinematic)
                continue;
            rigidbody.linearVelocity = velocity;
        }
    }

    class Ragdoll
    {
        public List<Rigidbody> bodies;
        public Transform root;
        public int frame;
    }

    static readonly List<Ragdoll> ragdolls = new List<Ragdoll>();

    /// <summary>A ragdoll that later explosions should throw. Call when it goes limp.</summary>
    public static void RegisterRagdoll(List<Rigidbody> bodies, Transform root)
    {
        if (bodies == null || root == null)
            return;
        for (int i = 0; i < ragdolls.Count; i++)
        {
            if (ragdolls[i].bodies == bodies)
            {
                ragdolls[i].root = root;
                ragdolls[i].frame = Time.frameCount;
                return;
            }
        }

        ragdolls.Add(new Ragdoll { bodies = bodies, root = root, frame = Time.frameCount });
    }

    /// <summary>
    /// Throws bodies that are already down: full force inside the inner radius, fading to
    /// BlastEdgeShare at the outer radius. Bodies that just died from this blast were
    /// thrown already and are skipped. Drop shields still block it.
    /// </summary>
    public static void ShoveRagdolls(Vector3 origin, float innerRadius, float outerRadius)
    {
        for (int i = ragdolls.Count - 1; i >= 0; i--)
        {
            Ragdoll ragdoll = ragdolls[i];
            Rigidbody center = Center(ragdoll.bodies);
            if (ragdoll.root == null || center == null)
            {
                if (ragdoll.root == null || ragdoll.bodies.Count == 0)
                    ragdolls.RemoveAt(i);
                continue;
            }

            if (ragdoll.frame == Time.frameCount)
                continue;

            float distance = Vector3.Distance(center.worldCenterOfMass, origin);
            if (distance > outerRadius)
                continue;
            float reach = Hd2BlastCover.Reach(origin, center.worldCenterOfMass, ragdoll.root);
            if (reach <= 0f)
                continue;

            float share = distance <= innerRadius
                ? 1f
                : Mathf.Lerp(1f, BlastEdgeShare, Mathf.InverseLerp(innerRadius, outerRadius, distance));
            share *= reach;
            Throw(ragdoll.bodies, origin, center.worldCenterOfMass - Vector3.up, BlastThrowSpeed * share);
        }
    }

    static Rigidbody Center(List<Rigidbody> bodies)
    {
        for (int i = 0; i < bodies.Count; i++)
        {
            if (bodies[i] != null && !bodies[i].isKinematic)
                return bodies[i];
        }

        return null;
    }

    public void MarkHit(Vector3 point)
    {
        LastHitPoint = point;
    }

    public void MarkKillLine(Vector3 origin, Vector3 point)
    {
        killPathCount = 0;
        LastShotOrigin = origin;
        LastHitPoint = point;
        KillLineTime = Time.time;
    }

    public void MarkKillPath(Vector3[] source, int count)
    {
        killPathCount = 0;
        if (source == null || count < 2)
            return;

        int n = Mathf.Min(count, killPath.Length);
        if (count <= killPath.Length)
        {
            for (int i = 0; i < count; i++)
                killPath[i] = source[i];
            killPathCount = count;
        }
        else
        {
            for (int i = 0; i < n; i++)
            {
                int index = i * (count - 1) / (n - 1);
                killPath[i] = source[index];
            }

            killPathCount = n;
        }

        LastShotOrigin = killPath[0];
        LastHitPoint = killPath[killPathCount - 1];
        KillLineTime = Time.time;
    }

    public void PinSpawn(Vector3 position, Quaternion rotation)
    {
        spawnPosition = position;
        spawnRotation = rotation;
        hasSpawn = true;
        pinSpawn = true;
    }

    public bool TryPinnedSpawn(out Vector3 position, out Quaternion rotation)
    {
        position = spawnPosition;
        rotation = spawnRotation;
        return hasSpawn && pinSpawn;
    }

    bool pinSpawn;

    /// <summary>
    /// Brings this player or bot back with full health. pickTeamPoint is for a respawn
    /// after a death during play: on a Game Modes map it goes to the team point farthest
    /// from enemies. Round and match resets leave it false and use the fixed seat.
    /// Returns true when a team point was picked.
    /// </summary>
    public bool Respawn(bool pickTeamPoint = false)
    {
        StopCritical();
        health = maxHealth;
        KilledByBlast = false;
        KilledByHeadshot = false;
        killPathCount = 0;
        if (!hasSpawn)
            RememberSpawn();

        var locomotion = GetComponent<Hd2Locomotion>();
        if (locomotion != null)
            locomotion.HaltTravel();

        var meter = GetComponent<Hd2ThrustMeter>();
        if (meter != null)
            meter.ResetToBase();

        Vector3 pos = spawnPosition;
        Quaternion rot = spawnRotation;
        // A team base stays pinned. Clearing it made the next death use a
        // deathmatch point, which put a switched player back on the old side.
        bool picked = false;
        Hd2Team side = Hd2SpawnField.TeamOf(this);
        if (pickTeamPoint && Hd2GameMode.InUse && side != Hd2Team.None)
        {
            Transform point = Hd2SpawnDirector.PickFarthestForTeam(side, transform);
            if (point != null)
            {
                pos = point.position;
                rot = point.rotation;
                picked = true;
            }
        }

        if (!picked && !pinSpawn && Hd2SpawnDirector.Instance != null)
        {
            var farthest = Hd2SpawnDirector.Instance.PickFarthest(transform);
            if (farthest != null)
            {
                pos = farthest.position;
                rot = farthest.rotation;
            }
        }

        transform.SetPositionAndRotation(pos, rot);
        if (locomotion != null)
        {
            // Whatever way the player turned (in the room or with the stick), the view
            // comes back looking the way the spawn point faces.
            locomotion.FaceSpawn(rot);
            // A spawn marker a little below or above the floor must not drop the player
            // through it: stand on the floor surface nearest the marker.
            locomotion.SettleOnFloor();
            Hd2TeleportArrive.Play(transform.position);
        }

        return picked;
    }

    static AudioClip playerHitClip;
    static AudioSource playerHitSource;

    void PlayPlayerHit()
    {
        if (GetComponent<Hd2Locomotion>() == null)
            return;

        if (playerHitClip == null)
            playerHitClip = Resources.Load<AudioClip>("Audio/PlayerHit");
        if (playerHitClip == null)
            return;

        if (playerHitSource == null)
        {
            var speaker = new GameObject("PlayerHit");
            speaker.hideFlags = HideFlags.HideAndDontSave;
            Object.DontDestroyOnLoad(speaker);
            playerHitSource = speaker.AddComponent<AudioSource>();
            playerHitSource.playOnAwake = false;
            playerHitSource.spatialBlend = 0f;
            playerHitSource.dopplerLevel = 0f;
        }

        playerHitSource.PlayOneShot(playerHitClip, 2f);
    }

    static AudioClip killWhackClip;
    static AudioSource killWhackSource;

    static void PlayKillWhack()
    {
        if (killWhackClip == null)
            killWhackClip = Resources.Load<AudioClip>("Audio/Whack");
        if (killWhackClip == null)
            return;

        if (killWhackSource == null)
        {
            var speaker = new GameObject("KillWhack");
            speaker.hideFlags = HideFlags.HideAndDontSave;
            Object.DontDestroyOnLoad(speaker);
            killWhackSource = speaker.AddComponent<AudioSource>();
            killWhackSource.playOnAwake = false;
            killWhackSource.spatialBlend = 0f;
            killWhackSource.dopplerLevel = 0f;
        }

        killWhackSource.PlayOneShot(killWhackClip);
    }

    const float CriticalHealth = 10f;
    static AudioClip criticalClip;
    static AudioSource criticalSource;

    void NoteCritical(float before)
    {
        if (GetComponent<Hd2Locomotion>() == null)
            return;

        if (health <= 0f || health > before)
        {
            StopCritical();
            if (health <= 0f)
                PlayDeath();
            return;
        }

        if (before > CriticalHealth && health <= CriticalHealth)
            PlayCritical();
    }

    static void PlayCritical()
    {
        if (criticalClip == null)
            criticalClip = Resources.Load<AudioClip>("Audio/CriticalDamage");
        if (criticalClip == null)
            return;

        if (criticalSource == null)
        {
            var speaker = new GameObject("CriticalDamage");
            speaker.hideFlags = HideFlags.HideAndDontSave;
            Object.DontDestroyOnLoad(speaker);
            criticalSource = speaker.AddComponent<AudioSource>();
            criticalSource.playOnAwake = false;
            criticalSource.spatialBlend = 0f;
            criticalSource.dopplerLevel = 0f;
        }

        criticalSource.Stop();
        criticalSource.clip = criticalClip;
        criticalSource.Play();
    }

    static void StopCritical()
    {
        if (criticalSource != null && criticalSource.isPlaying)
            criticalSource.Stop();
    }

    static AudioClip deathClip;
    static AudioSource deathSource;

    static void PlayDeath()
    {
        if (deathClip == null)
            deathClip = Resources.Load<AudioClip>("Audio/RobotDeath");
        if (deathClip == null)
            return;

        if (deathSource == null)
        {
            var speaker = new GameObject("RobotDeath");
            speaker.hideFlags = HideFlags.HideAndDontSave;
            Object.DontDestroyOnLoad(speaker);
            deathSource = speaker.AddComponent<AudioSource>();
            deathSource.playOnAwake = false;
            deathSource.spatialBlend = 0f;
            deathSource.dopplerLevel = 0f;
        }

        deathSource.Stop();
        deathSource.clip = deathClip;
        deathSource.Play();
    }
}

/// <summary>
/// Kills chained within a second of each other. One second after the chain stops,
/// the matching call plays in the player's ears.
/// </summary>
public class Hd2KillStreak : MonoBehaviour
{
    const float ChainSeconds = 1f;
    static Hd2KillStreak ear;
    AudioSource voice;
    AudioClip[] clips;
    int streak;
    float lastKill = -10f;
    float playAt = -1f;

    public static void NoteKill()
    {
        Ear().CountKill();
    }

    static Hd2KillStreak Ear()
    {
        if (ear != null)
            return ear;

        var speaker = new GameObject("KillStreak");
        speaker.hideFlags = HideFlags.HideAndDontSave;
        DontDestroyOnLoad(speaker);
        ear = speaker.AddComponent<Hd2KillStreak>();
        return ear;
    }

    void Awake()
    {
        voice = gameObject.AddComponent<AudioSource>();
        Hd2Audio.Route(voice, Hd2Audio.Channel.Announcer);
        voice.playOnAwake = false;
        voice.spatialBlend = 0f;
        voice.dopplerLevel = 0f;
        voice.loop = false;
        clips = new AudioClip[6];
        clips[2] = Resources.Load<AudioClip>("Audio/2Kills");
        clips[3] = Resources.Load<AudioClip>("Audio/3Kills");
        clips[4] = Resources.Load<AudioClip>("Audio/4Kills");
        clips[5] = Resources.Load<AudioClip>("Audio/5Kills");
    }

    void CountKill()
    {
        float now = Time.time;
        if (playAt >= 0f && now - lastKill > ChainSeconds)
            PlayPending();

        if (now - lastKill <= ChainSeconds)
            streak++;
        else
            streak = 1;
        lastKill = now;
        playAt = streak >= 2 ? now + ChainSeconds : -1f;
    }

    void LateUpdate()
    {
        if (playAt < 0f || Time.time < playAt)
            return;

        PlayPending();
    }

    void PlayPending()
    {
        int count = streak;
        playAt = -1f;
        if (count < 2 || voice == null)
            return;
        if (count > 5)
            count = 5;
        AudioClip clip = clips[count];
        if (clip != null)
            voice.PlayOneShot(clip);
    }
}
