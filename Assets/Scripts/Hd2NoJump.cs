using UnityEngine;

/// <summary>
/// Solid for players and the jump pointer. Gun fire and rockets pass through.
/// </summary>
public class Hd2NoJump : MonoBehaviour
{
    [Tooltip("Only keeps bodies away from a wall just behind it. Hands may reach past and still shoot or thrust.")]
    public bool handsPass;

    public static bool Passes(Collider collider)
    {
        return collider != null && collider.GetComponentInParent<Hd2NoJump>() != null;
    }
}
