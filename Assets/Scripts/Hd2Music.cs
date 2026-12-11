using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Background music during a match, from the map's Hd2MusicPlaylist.
/// When the map loads, the playlist is shuffled into a running order at least as long as
/// the mode's time limit, so no track repeats back to back (unless every other track has
/// been disliked). Skip moves to the next track; when the order runs out, a new shuffle
/// starts. Music that stops for any reason (the track ended, or the sound output changed)
/// is followed by the next track. Dislike skips the track and never plays it again (saved on the headset).
/// The player can turn background music off in the Controls tab (Hd2Settings).
/// </summary>
public class Hd2Music : MonoBehaviour
{
    const string PlaylistFolder = "Music";
    const string DislikedKey = "Hd2MusicDisliked";
    const float Volume = 0.7f;
    // Longest time limit (Payload Race, Control Point): used when the mode is not known.
    const float DefaultMatchSeconds = 900f;
    // Quiet this long means the track is over, not just starting or resuming.
    const float QuietSeconds = 0.5f;
    // A track that hasn't loaded by now is passed over.
    const float LoadSeconds = 5f;

    /// <summary>The music playing on this map, if any.</summary>
    public static Hd2Music Current { get; private set; }

    /// <summary>Raised when the track changes or stops.</summary>
    public static event System.Action Changed;

    static HashSet<string> disliked;

    Hd2MusicPlaylist playlist;
    AudioSource source;
    readonly List<AudioClip> order = new List<AudioClip>();
    int index = -1;
    AudioClip last;
    float quietFor;

    /// <summary>The track playing now, or null.</summary>
    public AudioClip Track => index >= 0 && index < order.Count ? order[index] : null;

    public static string TrackName(AudioClip clip)
    {
        return clip != null ? clip.name : "";
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        Current = null;
        Changed = null;
        disliked = null;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Hook()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
        OnSceneLoaded(SceneManager.GetActiveScene(), LoadSceneMode.Single);
    }

    static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (mode != LoadSceneMode.Single || Application.isBatchMode)
            return;
        Hd2MusicPlaylist found = PlaylistFor(scene.name);
        if (found == null)
            return;
        var go = new GameObject("Hd2Music");
        SceneManager.MoveGameObjectToScene(go, scene);
        var music = go.AddComponent<Hd2Music>();
        music.playlist = found;
    }

    static Hd2MusicPlaylist PlaylistFor(string sceneName)
    {
        foreach (var p in Resources.LoadAll<Hd2MusicPlaylist>(PlaylistFolder))
            if (p.scenes != null && System.Array.IndexOf(p.scenes, sceneName) >= 0)
                return p;
        return null;
    }

    // The mode's time limit, so one shuffle lasts the whole match.
    static float MatchSeconds()
    {
        if (Object.FindAnyObjectByType<Hd2PayloadRace>() != null)
            return Hd2PayloadRace.MatchSeconds;
        switch (Hd2GameMode.Selected)
        {
            case Hd2GameMode.Mode.TeamDeathmatch: return Hd2Deathmatch.MatchSeconds;
            case Hd2GameMode.Mode.CaptureTheFlag: return Hd2CaptureTheFlag.FlagMatchSeconds;
            case Hd2GameMode.Mode.ControlPoint: return Hd2ControlPoint.MatchSeconds;
            case Hd2GameMode.Mode.KingOfTheHill: return Hd2KingOfTheHill.HillMatchSeconds;
            default: return DefaultMatchSeconds;
        }
    }

    // ---------------------------------------------------------------- dislikes

    static HashSet<string> Disliked
    {
        get
        {
            if (disliked == null)
            {
                disliked = new HashSet<string>();
                string saved = PlayerPrefs.GetString(DislikedKey, "");
                foreach (string name in saved.Split('|'))
                    if (name.Length > 0)
                        disliked.Add(name);
            }
            return disliked;
        }
    }

    public static bool IsDisliked(AudioClip clip)
    {
        return clip != null && Disliked.Contains(clip.name);
    }

    // ---------------------------------------------------------------- playback

    void Awake()
    {
        Current = this;
        source = gameObject.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.loop = false;
        source.spatialBlend = 0f;
        source.dopplerLevel = 0f;
        source.volume = Volume;
        Hd2Audio.Route(source, Hd2Audio.Channel.Music);
        Hd2Settings.Changed += OnSettingsChanged;
    }

    void Start()
    {
        Shuffle(MatchSeconds());
        if (Hd2Settings.BackgroundMusic)
            PlayNext();
    }

    void OnDestroy()
    {
        Hd2Settings.Changed -= OnSettingsChanged;
        if (Current == this)
        {
            Current = null;
            Changed?.Invoke();
        }
    }

    void Update()
    {
        if (!Hd2Settings.BackgroundMusic)
            return;
        // Playing, or nothing to play (every track disliked).
        if (Track == null || source.isPlaying)
        {
            quietFor = 0f;
            return;
        }

        // Not while the headset is away from the game: it picks the track up again on return.
        if (!Application.isFocused && !Application.isEditor)
        {
            quietFor = 0f;
            return;
        }

        quietFor += Time.unscaledDeltaTime;
        bool loading = source.clip != null && source.clip.loadState == AudioDataLoadState.Loading;
        if (quietFor >= (loading ? LoadSeconds : QuietSeconds))
            PlayNext();
    }

    void OnSettingsChanged()
    {
        if (!Hd2Settings.BackgroundMusic)
        {
            if (source.isPlaying || Track != null)
            {
                source.Stop();
                Changed?.Invoke();
            }
        }
        else if (!source.isPlaying)
        {
            // Back on: carry on from the next track.
            PlayNext();
        }
    }

    /// <summary>Skips to the next track in the running order.</summary>
    public void Skip()
    {
        if (Hd2Settings.BackgroundMusic)
            PlayNext();
    }

    /// <summary>Never plays the current track again, and moves on.</summary>
    public void DislikeCurrent()
    {
        AudioClip clip = Track;
        if (clip == null)
            return;
        Disliked.Add(clip.name);
        PlayerPrefs.SetString(DislikedKey, string.Join("|", Disliked));
        PlayerPrefs.Save();

        // Reshuffle what is left of the match without it.
        float left = 0f;
        for (int i = index + 1; i < order.Count; i++)
            left += order[i].length;
        last = clip;
        Shuffle(Mathf.Max(left, 1f));
        if (Hd2Settings.BackgroundMusic)
            PlayNext();
        else
            Changed?.Invoke();
    }

    void PlayNext()
    {
        index++;
        if (index >= order.Count)
            Shuffle(MatchSeconds());
        index = Mathf.Max(index, 0);
        if (index >= order.Count)
        {
            // Nothing left to play: every track disliked.
            source.Stop();
            Changed?.Invoke();
            return;
        }

        AudioClip clip = order[index];
        last = clip;
        source.clip = clip;
        source.Play();
        quietFor = 0f;
        Changed?.Invoke();
    }

    // A new running order, at least seconds long, made of shuffled passes over the liked
    // tracks; a track never follows itself unless it is the only one left.
    void Shuffle(float seconds)
    {
        order.Clear();
        index = -1;
        var pool = new List<AudioClip>();
        if (playlist.tracks != null)
            foreach (var clip in playlist.tracks)
                if (clip != null && !IsDisliked(clip) && !pool.Contains(clip))
                    pool.Add(clip);
        if (pool.Count == 0)
            return;

        float total = 0f;
        AudioClip previous = last;
        while (total < seconds || order.Count == 0)
        {
            for (int i = pool.Count - 1; i > 0; i--)
            {
                int j = Random.Range(0, i + 1);
                (pool[i], pool[j]) = (pool[j], pool[i]);
            }
            if (pool.Count > 1 && pool[0] == previous)
                (pool[0], pool[pool.Count - 1]) = (pool[pool.Count - 1], pool[0]);
            foreach (var clip in pool)
            {
                order.Add(clip);
                total += Mathf.Max(1f, clip.length);
            }
            previous = order[order.Count - 1];
        }
    }
}
