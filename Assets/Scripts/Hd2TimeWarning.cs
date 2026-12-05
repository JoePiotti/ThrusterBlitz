using UnityEngine;

/// <summary>
/// "30 seconds remain": the announcer line, played once as a timed match clock
/// crosses 30 seconds left (Team Deathmatch, Payload Race).
/// </summary>
public static class Hd2TimeWarning
{
    public const float Seconds = 30f;
    static AudioClip clip;

    /// <summary>
    /// Call every frame the clock runs. Pass the flag back in; it comes out true once the line
    /// has played, and false again if the clock is reset above 30 seconds.
    /// </summary>
    public static bool Tick(bool played, float timeLeft)
    {
        if (timeLeft > Seconds + 1f)
            return false;
        if (played || timeLeft > Seconds || timeLeft <= 1f)
            return played || timeLeft <= 1f;

        Play();
        return true;
    }

    static void Play()
    {
        if (clip == null)
            clip = Resources.Load<AudioClip>("Audio/ThirtySecondsRemain");
        if (clip == null)
            return;

        var speaker = new GameObject("ThirtySecondsRemain");
        var source = speaker.AddComponent<AudioSource>();
        Hd2Audio.Route(source, Hd2Audio.Channel.Announcer);
        source.playOnAwake = false;
        source.loop = false;
        source.spatialBlend = 0f;
        source.dopplerLevel = 0f;
        source.clip = clip;
        source.Play();
        Object.Destroy(speaker, clip.length + 0.2f);
    }
}
