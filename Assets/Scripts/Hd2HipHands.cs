using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.XR;

/// <summary>
/// A controller that is switched off, lost, or left somewhere more than FarAway from the
/// headset no longer drags the arm out to it: that hand hangs at the hip, gun pointing down,
/// until the controller is back. The hand itself is moved, so the arm, the gun and what other
/// players see all follow. Added to the local player by Hd2Locomotion. Does nothing without a headset.
/// </summary>
[DefaultExecutionOrder(150)] // after Hd2Locomotion (100) moved the player, before Hd2Body (200) poses the arms
public class Hd2HipHands : MonoBehaviour
{
    public const float FarAway = 2f;
    // Closer than this again before the hand goes back to the controller.
    const float BackWithin = 1.8f;
    // A controller can drop out for a moment; don't snatch the arm away for that.
    const float LostFor = 0.5f;

    static readonly List<XRDisplaySubsystem> displays = new List<XRDisplaySubsystem>();

    class Side
    {
        public Transform hand;
        public UnityEngine.InputSystem.XR.TrackedPoseDriver driver;
        public float sign;
        public float lostAt = -1f;
        public bool resting;
    }

    Hd2Locomotion player;
    Hd2Body body;
    readonly Side left = new Side { sign = -1f };
    readonly Side right = new Side { sign = 1f };

    /// <summary>Is this hand at the hip because its controller is off or far away?</summary>
    public bool Resting(bool leftSide) => (leftSide ? left : right).resting;

    void Awake()
    {
        player = GetComponent<Hd2Locomotion>();
        body = GetComponent<Hd2Body>();
    }

    void LateUpdate()
    {
        if (player == null || player.head == null)
            return;
        bool headset = HeadsetRunning();
        Tick(left, player.leftHand, UnityEngine.InputSystem.XR.XRController.leftHand, headset);
        Tick(right, player.rightHand, UnityEngine.InputSystem.XR.XRController.rightHand, headset);
    }

    void OnDisable()
    {
        Release(left);
        Release(right);
    }

    void Tick(Side side, Transform hand, UnityEngine.InputSystem.XR.XRController controller, bool headset)
    {
        if (hand == null)
            return;
        if (side.hand != hand)
        {
            side.hand = hand;
            side.driver = hand.GetComponent<UnityEngine.InputSystem.XR.TrackedPoseDriver>();
        }

        if (!headset || side.driver == null)
        {
            Release(side);
            return;
        }

        bool away = Lost(controller);
        if (away)
        {
            if (side.lostAt < 0f)
                side.lostAt = Time.unscaledTime;
            away = side.resting || Time.unscaledTime - side.lostAt >= LostFor;
        }
        else
        {
            side.lostAt = -1f;
            away = HeadDistance(controller) > (side.resting ? BackWithin : FarAway);
        }

        if (!away)
        {
            Release(side);
            return;
        }

        side.resting = true;
        // It would put the hand back on the controller twice a frame.
        side.driver.enabled = false;
        Hang(side);
    }

    static void Release(Side side)
    {
        if (!side.resting)
            return;
        side.resting = false;
        side.lostAt = -1f;
        if (side.driver != null)
            side.driver.enabled = true;
    }

    static bool Lost(UnityEngine.InputSystem.XR.XRController controller)
    {
        if (controller == null || !controller.added)
            return true;
        return (controller.trackingState.ReadValue() & (int)InputTrackingState.Position) == 0;
    }

    // Both read in the headset's own space, so nothing in the game changes the distance.
    static float HeadDistance(UnityEngine.InputSystem.XR.XRController controller)
    {
        var hmd = InputSystem.GetDevice<XRHMD>();
        if (hmd == null)
            return 0f;
        return Vector3.Distance(controller.devicePosition.ReadValue(), hmd.centerEyePosition.ReadValue());
    }

    void Hang(Side side)
    {
        Hang(player, body, side.hand, side.sign);
    }

    /// <summary>Puts this hand (sign -1 left, 1 right) beside the hip with its gun aiming down.</summary>
    public static void Hang(Hd2Locomotion player, Hd2Body body, Transform hand, float sign)
    {
        Vector3 eyes = player.head.position;
        float feet = player.transform.position.y;
        Quaternion facing = body != null ? body.Facing : Quaternion.LookRotation(Vector3.ProjectOnPlane(player.transform.forward, Vector3.up));
        float tall = Mathf.Max(0.8f, eyes.y - feet);
        Vector3 hip = new Vector3(eyes.x, feet + tall * 0.5f, eyes.z) + facing * new Vector3(sign * 0.3f, 0f, -0.06f);

        Vector3 down = facing * new Vector3(sign * 0.08f, -1f, 0.22f).normalized;
        Quaternion aim = Quaternion.LookRotation(down, facing * Vector3.forward);
        Transform muzzle = Hd2Body.MuzzleInHand(hand);
        Quaternion gunInHand = muzzle != null ? Quaternion.Inverse(hand.rotation) * muzzle.rotation : Quaternion.identity;
        hand.SetPositionAndRotation(hip, aim * Quaternion.Inverse(gunInHand));
    }

    static bool HeadsetRunning()
    {
        displays.Clear();
        SubsystemManager.GetSubsystems(displays);
        for (int i = 0; i < displays.Count; i++)
        {
            if (displays[i].running)
                return true;
        }

        return false;
    }
}
