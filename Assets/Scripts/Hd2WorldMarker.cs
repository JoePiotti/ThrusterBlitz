using UnityEngine;

/// <summary>
/// A label over something in the world with its distance in meters: the same size at any
/// distance, facing the viewer and drawn over walls. King of the Hill and Capture the Flag
/// place these every frame.
/// </summary>
public sealed class Hd2WorldMarker
{
    const float SizePerMeter = 0.0055f;
    readonly Hd2Text label;
    string shownTitle;
    int shownMeters = -1;
    int shownSeconds = -1;

    public Hd2WorldMarker(string name)
    {
        label = Hd2Text.On(new GameObject(name), true);
        label.fontSize = 48;
        label.characterSize = 1f;
        label.anchor = TextAnchor.LowerCenter;
        label.alignment = TextAlignment.Center;
    }

    public void Hide()
    {
        if (label != null && label.gameObject.activeSelf)
            label.gameObject.SetActive(false);
    }

    /// <summary>Seconds below zero leaves the countdown out.</summary>
    public void Place(bool show, Transform eyes, Vector3 at, Color color, string title, int seconds)
    {
        if (label == null)
            return;
        if (label.gameObject.activeSelf != show)
            label.gameObject.SetActive(show);
        if (!show)
            return;

        at += Vector3.up * 0.6f;
        Vector3 to = at - eyes.position;
        float distance = to.magnitude;
        if (distance < 0.5f)
            return;
        label.transform.SetPositionAndRotation(at, Quaternion.LookRotation(to));
        label.transform.localScale = Vector3.one * (Mathf.Max(6f, distance) * SizePerMeter);
        label.color = Color.Lerp(color, Color.white, 0.35f);

        int meters = Mathf.RoundToInt(distance);
        if (meters == shownMeters && seconds == shownSeconds && title == shownTitle)
            return;
        shownMeters = meters;
        shownSeconds = seconds;
        shownTitle = title;
        label.text = seconds >= 0 ? title + " " + seconds + "\n" + meters + " m" : title + "\n" + meters + " m";
    }
}
