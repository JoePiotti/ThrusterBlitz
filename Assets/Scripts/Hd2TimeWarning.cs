using UnityEngine;

/// <summary>
/// The announcer's warnings as a timed match clock runs out, each played once:
///  - "30 seconds remain" (Tick): Team Deathmatch and Payload Race.
///  - "10 seconds remain" (TickFinal): every mode with a match clock. Not Elimination, whose
///    rounds are too short for it.
/// </summary>
public static class Hd2TimeWarning
{
    public const float Seconds = 30f;
    public const float FinalSeconds = 10f;

    // Someone joining an online match after the moment has passed doesn't hear it late.
    const float Late = 1.5f;

    static AudioClip clip;
    static AudioClip finalClip;
    static float speaksUntil;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        speaksUntil = 0f;
    }

    /// <summary>True while a warning is being spoken: other announcer lines should wait.</summary>
    public static bool Speaking => Time.unscaledTime < speaksUntil;

    /// <summary>
    /// Call every frame the clock runs. Pass the flag back in; it comes out true once the line
    /// has played, and false again if the clock is reset above its time.
    /// </summary>
    public static bool Tick(bool played, float timeLeft)
    {
        return Cross(played, timeLeft, Seconds, ref clip, "Audio/ThirtySecondsRemain");
    }

    /// <summary>The same for "10 seconds remain", with its own flag.</summary>
    public static bool TickFinal(bool played, float timeLeft)
    {
        return Cross(played, timeLeft, FinalSeconds, ref finalClip, "Audio/TenSecondsRemain");
    }

    static bool Cross(bool played, float timeLeft, float seconds, ref AudioClip line, string path)
    {
        if (timeLeft > seconds + 1f)
            return false;
        if (played || timeLeft > seconds)
            return played;
        if (timeLeft > seconds - Late)
        {
            if (line == null)
                line = Resources.Load<AudioClip>(path);
            Play(line);
        }

        return true;
    }

    static void Play(AudioClip line)
    {
        if (line == null)
            return;

        var speaker = new GameObject(line.name);
        var source = speaker.AddComponent<AudioSource>();
        Hd2Audio.Route(source, Hd2Audio.Channel.Announcer);
        source.playOnAwake = false;
        source.loop = false;
        source.spatialBlend = 0f;
        source.dopplerLevel = 0f;
        source.clip = line;
        source.Play();
        speaksUntil = Time.unscaledTime + line.length;
        Object.Destroy(speaker, line.length + 0.2f);
    }
}
