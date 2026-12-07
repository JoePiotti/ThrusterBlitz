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
    const float ThunkVolume = 1.8f;

    static Hd2HitSounds instance;
    static AudioClip thunk;
    static int thunkFrame = -1;
    static int whackFrame = -1;

    AudioSource source;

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

    static void Ensure()
    {
        if (instance != null)
            return;
        var speaker = new GameObject("HitThunk");
        speaker.hideFlags = HideFlags.HideAndDontSave;
        DontDestroyOnLoad(speaker);
        instance = speaker.AddComponent<Hd2HitSounds>();
        instance.source = speaker.AddComponent<AudioSource>();
        instance.source.playOnAwake = false;
        instance.source.spatialBlend = 0f;
        instance.source.dopplerLevel = 0f;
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
        if (thunk != null)
            source.PlayOneShot(thunk, ThunkVolume);
    }
}
