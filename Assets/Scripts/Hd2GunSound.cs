using UnityEngine;

/// <summary>
/// How gun sounds fade with distance. Full volume in the shooter's own hands,
/// then faster than a straight line, so far-off fights stay in the background.
/// </summary>
public static class Hd2GunSound
{
    const float Near = 2f;
    const float Steepness = 0.6f; // 1 = like real sound, which would make 10 m very quiet
    const int Steps = 24;

    public static void Fade(AudioSource source, float silentAt = 36f)
    {
        source.minDistance = Near;
        source.maxDistance = silentAt;
        source.rolloffMode = AudioRolloffMode.Custom;
        source.SetCustomCurve(AudioSourceCurveType.CustomRolloff, Curve(silentAt));
    }

    public static float Loudness(float distance, float silentAt = 36f)
    {
        if (distance <= Near)
            return 1f;
        float far = Mathf.InverseLerp(Near, silentAt, distance);
        return Mathf.Pow(Near / distance, Steepness) * (1f - far * far);
    }

    static AnimationCurve Curve(float silentAt)
    {
        // Straight lines between points, closer together near the gun where it changes most.
        var keys = new Keyframe[Steps + 2];
        keys[0] = new Keyframe(0f, 1f);
        for (int i = 0; i <= Steps; i++)
        {
            float distance = Near * Mathf.Pow(silentAt / Near, i / (float)Steps);
            keys[i + 1] = new Keyframe(distance / silentAt, Loudness(distance, silentAt));
        }

        for (int i = 0; i < keys.Length; i++)
        {
            if (i > 0)
                keys[i].inTangent = Slope(keys[i - 1], keys[i]);
            if (i < keys.Length - 1)
                keys[i].outTangent = Slope(keys[i], keys[i + 1]);
        }

        return new AnimationCurve(keys);
    }

    static float Slope(Keyframe a, Keyframe b)
    {
        return (b.value - a.value) / (b.time - a.time);
    }
}
