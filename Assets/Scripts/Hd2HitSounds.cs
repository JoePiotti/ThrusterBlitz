using UnityEngine;

/// <summary>
/// The hit confirm heard by the player who landed it, in their ears (not placed in the world).
/// Any damage the local player deals to an enemy, bot or human, from any weapon (bullets,
/// pellets, rocket and shock splash), plays a thunk; a kill plays the whack (Hd2Health)
/// instead. Hits are gathered over the frame, so a shotgun blast is one thunk, and a blast
/// that also kills is only the whack.
/// </summary>
public class Hd2HitSounds : MonoBehaviour
{
    // The clip is a quiet recording: this brings it up to the guns.
    const float ThunkVolume = 2.56f;
    // It rings for over a second. Rapid fire reuses these in turn, so a long burst can't
    // pile up and crowd out other sounds.
    const int Voices = 4;

    static Hd2HitSounds instance;
    static AudioClip thunk;
    static int thunkFrame = -1;
    static int whackFrame = -1;

    readonly AudioSource[] sources = new AudioSource[Voices];
    int voice;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        instance = null;
        thunk = null;
        thunkFrame = -1;
        whackFrame = -1;
    }

    /// <summary>The local player hit an enemy without killing it.</summary>
    public static void NoteHit()
    {
        thunkFrame = Time.frameCount;
        Ensure();
    }

    /// <summary>The local player killed an enemy: this frame's thunk is dropped for the whack.</summary>
    public static void NoteKill()
    {
        whackFrame = Time.frameCount;
    }

    /// <summary>
    /// The thunk out in the world at a point, for everyone near it to hear (a fist bump),
    /// not in the ears of the player who landed a hit.
    /// </summary>
    public static void PlayAt(Vector3 at)
    {
        if (thunk == null)
            thunk = Resources.Load<AudioClip>("Audio/HitThunk");
        if (thunk == null)
            return;
        var speaker = new GameObject("Thunk");
        speaker.transform.position = at;
        AudioSource source = speaker.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.spatialBlend = 1f;
        source.dopplerLevel = 0f;
        source.minDistance = 1.5f;
        source.maxDistance = 25f;
        source.rolloffMode = AudioRolloffMode.Linear;
        source.PlayOneShot(thunk, ThunkVolume);
        Destroy(speaker, thunk.length + 0.1f);
    }

    static void Ensure()
    {
        if (instance != null)
            return;
        var speaker = new GameObject("HitThunk");
        speaker.hideFlags = HideFlags.HideAndDontSave;
        DontDestroyOnLoad(speaker);
        instance = speaker.AddComponent<Hd2HitSounds>();
        for (int i = 0; i < Voices; i++)
        {
            AudioSource source = speaker.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.spatialBlend = 0f;
            source.dopplerLevel = 0f;
            instance.sources[i] = source;
        }
    }

    void LateUpdate()
    {
        if (thunkFrame < 0)
            return;
        bool killed = whackFrame == thunkFrame;
        thunkFrame = -1;
        if (killed)
            return;
        if (thunk == null)
            thunk = Resources.Load<AudioClip>("Audio/HitThunk");
        if (thunk == null)
            return;
        AudioSource next = sources[voice];
        voice = (voice + 1) % Voices;
        next.Stop();
        next.PlayOneShot(thunk, ThunkVolume);
    }
}
