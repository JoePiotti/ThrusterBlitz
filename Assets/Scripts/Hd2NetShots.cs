using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A gun that can replay a shot another player fired online. The replay is cosmetic:
/// the bolt, rocket, orb or beam, its flash and its sound, with no damage. Damage reaches
/// the victim once the server approves the hit the shooter's headset reports (Hd2HitCheck).
/// </summary>
public interface IHd2NetGun
{
    /// <summary>
    /// Fire a cosmetic copy of a remote shot. origin and direction are where the shooter's
    /// muzzle was. aim is the rocket's target point. pattern is the shotgun's pellet pattern.
    /// </summary>
    void NetReplay(Vector3 origin, Vector3 direction, bool charged, Vector3 aim, byte pattern);
}

/// <summary>
/// Online shots. Each gun calls Fired when the local player shoots; the local
/// Hd2NetPlayer sends that to everyone, and on their headsets the shooter's copy of the
/// gun replays it (IHd2NetGun) with Replaying set, so every shot, rocket, orb and beam it
/// makes is cosmetic. Offline and for bots Fired does nothing.
/// </summary>
public static class Hd2NetShots
{
    /// <summary>True while a remote shot is being replayed: what it spawns deals no damage.</summary>
    public static bool Replaying { get; private set; }

    struct Timed
    {
        public Renderer view;
        public float offAt;
    }

    static readonly List<Timed> timed = new List<Timed>(8);
    static Ticker ticker;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        Replaying = false;
        timed.Clear();
        ticker = null;
    }

    /// <summary>The local player fired. Offline, while replaying, or for a bot's gun this does nothing.</summary>
    public static void Fired(Component gun, Vector3 origin, Vector3 direction, bool charged)
    {
        Fired(gun, origin, direction, charged, Vector3.zero, 0);
    }

    public static void Fired(Component gun, Vector3 origin, Vector3 direction, bool charged, Vector3 aim, byte pattern)
    {
        if (Replaying || gun == null)
            return;
        // The server's bots: their bodies replay the shot on every headset.
        if (Hd2Session.Hosting)
        {
            Hd2NetPlayer body = Hd2NetPlayer.BodyOf(gun.GetComponentInParent<Hd2EnemyBot>());
            if (body != null)
                body.SendBotShot(gun, origin, direction, charged, aim, pattern);
            return;
        }

        Hd2NetPlayer local = Hd2NetPlayer.Mine;
        if (local == null)
            return;
        local.SendShot(gun, origin, direction, charged, aim, pattern);
    }

    /// <summary>
    /// Gives a remote player's gun model (a grip prefab, which has no gun script) the gun
    /// script that gun has in their hands, switched off, so it can replay their shots: its
    /// Awake finds the muzzle and loads the sounds, with the same defaults the pickups use.
    /// id is Hd2NetPlayer's gun id. The ammo readout it builds is hidden.
    /// </summary>
    public static void AddReplayGun(GameObject gun, int id)
    {
        if (gun == null || gun.GetComponentInChildren<IHd2NetGun>(true) != null)
            return;

        MonoBehaviour added;
        switch (id)
        {
            case 1: added = gun.AddComponent<Hd2Pistol>(); break;
            case 2: added = gun.AddComponent<Hd2Smg>(); break;
            case 3: added = gun.AddComponent<Hd2Shotgun>(); break;
            case 4: added = gun.AddComponent<Hd2LaserPistol>(); break;
            case 5: added = gun.AddComponent<Hd2Shocks>(); break;
            case 6: added = gun.AddComponent<Hd2RocketLauncher>(); break;
            case 7: added = gun.AddComponent<Hd2BurstPistol>(); break;
            default: return;
        }

        if (added == null)
            return;
        added.enabled = false;
        Transform[] parts = gun.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] != null && parts[i].name == "AmmoReadout")
                parts[i].gameObject.SetActive(false);
        }
    }

    /// <summary>Runs a remote shot's replay with Replaying set.</summary>
    public static void Replay(IHd2NetGun gun, Vector3 origin, Vector3 direction, bool charged, Vector3 aim, byte pattern)
    {
        if (gun == null || Replaying)
            return;
        if (direction.sqrMagnitude < 0.0001f)
            return;
        Replaying = true;
        try
        {
            gun.NetReplay(origin, direction.normalized, charged, aim, pattern);
        }
        finally
        {
            Replaying = false;
        }
    }

    /// <summary>
    /// Turns a replayed beam back off after seconds. The remote gun's own Update is off,
    /// so nothing else would.
    /// </summary>
    public static void HideAfter(Renderer view, float seconds)
    {
        if (view == null)
            return;
        EnsureTicker();
        timed.Add(new Timed { view = view, offAt = Time.time + Mathf.Max(0.02f, seconds) });
    }

    static void EnsureTicker()
    {
        if (ticker != null)
            return;
        var go = new GameObject("Hd2NetShots");
        go.hideFlags = HideFlags.DontSave;
        Object.DontDestroyOnLoad(go);
        ticker = go.AddComponent<Ticker>();
    }

    sealed class Ticker : MonoBehaviour
    {
        void Update()
        {
            float now = Time.time;
            for (int i = timed.Count - 1; i >= 0; i--)
            {
                if (now < timed[i].offAt)
                    continue;
                if (timed[i].view != null)
                    timed[i].view.enabled = false;
                timed.RemoveAt(i);
            }
        }
    }
}
