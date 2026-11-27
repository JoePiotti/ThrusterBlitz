using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR.ARFoundation;

/// <summary>Logs, once a few seconds after the menu opens, whether passthrough is running.</summary>
public class Hd2PassthroughProbe : MonoBehaviour
{
    float at;

    void Start()
    {
        at = Time.unscaledTime + 4f;
    }

    void Update()
    {
        if (at <= 0f || Time.unscaledTime < at)
            return;
        at = 0f;
        var cam = GetComponent<Camera>();
        var manager = GetComponent<ARCameraManager>();
        var sub = manager != null ? manager.subsystem : null;
        var data = GetComponent<UniversalAdditionalCameraData>();
        Debug.Log("Hd2Passthrough: after 4 s. ARSession.state=" + ARSession.state
            + " cameraManager=" + (manager != null ? (manager.enabled ? "enabled" : "disabled") : "missing")
            + " subsystem=" + (sub != null ? (sub.running ? "running" : "stopped") + " (" + sub.subsystemDescriptor.id + ")" : "none")
            + " clear=" + (cam != null ? cam.clearFlags + " " + cam.backgroundColor : "?")
            + " postFx=" + (data != null && data.renderPostProcessing)
            + " targetTexture=" + (cam != null && cam.targetTexture != null)
            + " stereo=" + (cam != null ? cam.stereoTargetEye.ToString() : "?"));
    }
}
