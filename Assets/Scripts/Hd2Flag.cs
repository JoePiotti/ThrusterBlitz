using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// One team's flag in Capture the Flag (Hd2CaptureTheFlag runs the rules; this is the flag
/// itself). Put it on the part that should move: the pole and cloth, standing on its stand.
/// Where it stands in the scene is its home. In other modes it just stands there.
///  - Carried: it is in one of the carrier's hands. That hand's gun is put away, and comes
///    back by itself when the flag leaves the hand. A player who fires with that hand lets go.
///  - Dropped: it falls straight down and stands where it lands. Landing in water or lava, or
///    off the map, makes it Lost, and the rules send it home.
/// </summary>
[DefaultExecutionOrder(250)]
public class Hd2Flag : MonoBehaviour
{
    public enum State
    {
        Home,
        Carried,
        Dropped
    }

    public Hd2Team team;

    const float FallGravity = 15f;
    const float FallReach = 60f;

    const float HandReach = 0.35f;
    const float PoleHeight = 2.4f;
    const float HoldHeight = 0.85f;
    // In Hd2GripFingers order: three bones a finger, from the knuckle out.
    const int IndexBone = 3;
    const int PinkyBone = 12;

    static readonly RaycastHit[] hits = new RaycastHit[32];
    static readonly List<Hd2Flag> all = new List<Hd2Flag>();
    static readonly List<IHd2NetGun> guns = new List<IHd2NetGun>();
    static readonly List<Renderer> parts = new List<Renderer>();

    readonly List<Behaviour> stowed = new List<Behaviour>();
    readonly List<Renderer> hidden = new List<Renderer>();
    // By side, left then right.
    readonly bool[] mustLeave = new bool[2];
    readonly bool[] handSeen = new bool[2];
    readonly Vector3[] handWas = new Vector3[2];

    Vector3 homePosition;
    Quaternion homeRotation;
    Hd2Health carrier;
    Transform hand;
    bool left;
    Hd2Body body;
    Hd2EnemyBot bot;
    float fallSpeed;
    float floorY;
    bool landsInWater;
    bool landsNowhere;

    public State Now { get; private set; }
    /// <summary>Who has it (null unless carried).</summary>
    public Hd2Health Carrier => Now == State.Carried ? carrier : null;
    public float DroppedAt { get; private set; }
    /// <summary>Dropped somewhere nobody can fetch it from.</summary>
    public bool Lost { get; private set; }
    /// <summary>The foot of the pole on its stand.</summary>
    public Vector3 Home => homePosition;
    /// <summary>Where to go to touch it: the foot of the pole, or the carrier's feet.</summary>
    public Vector3 Position => Now == State.Carried && carrier != null ? FeetOf(carrier) : transform.position;
    /// <summary>Counts every change of hands, so bots can plan again at once.</summary>
    public int Changes { get; private set; }

    /// <summary>The carrier died or let go: the flag fell where they were.</summary>
    public event System.Action<Hd2Flag> Fell;

    void Awake()
    {
        homePosition = transform.position;
        homeRotation = transform.rotation;
        gameObject.AddComponent<Hd2FlagTrigger>().flag = this;
    }

    void OnEnable()
    {
        all.Add(this);
    }

    void OnDisable()
    {
        all.Remove(this);
    }

    void OnDestroy()
    {
        Unhook();
    }

    /// <summary>Puts it in this hand ("LeftHand" or "RightHand" of a player or a bot).</summary>
    public void Take(Hd2Health by, Transform inHand)
    {
        Unhook();
        carrier = by;
        carrier.Changed += OnCarrierChanged;
        hand = inHand;
        left = inHand != null && inHand.name == "LeftHand";
        body = by.GetComponent<Hd2Body>();
        bot = by.GetComponent<Hd2EnemyBot>();
        Now = State.Carried;
        Lost = false;
        Changes++;
        StowGuns();
        PoseInHand();
    }

    public void GoHome()
    {
        Unhook();
        Now = State.Home;
        Lost = false;
        Changes++;
        transform.SetPositionAndRotation(homePosition, homeRotation);
    }

    /// <summary>Lets go of it above these feet.</summary>
    public void Drop(Vector3 feet)
    {
        Unhook();
        Now = State.Dropped;
        DroppedAt = Time.time;
        Lost = false;
        Changes++;
        fallSpeed = 0f;
        FindFloor(feet + Vector3.up);
        transform.SetPositionAndRotation(feet, Quaternion.Euler(0f, transform.eulerAngles.y, 0f));
    }

    // The health reports a death before the body is moved to its spawn point.
    void OnCarrierChanged(Hd2Health health)
    {
        if (health == null || !health.IsDead)
            return;
        Drop(FeetOf(health));
        Fell?.Invoke(this);
    }

    void Unhook()
    {
        if (carrier != null)
            carrier.Changed -= OnCarrierChanged;
        ReturnGuns();
        carrier = null;
        hand = null;
        body = null;
        bot = null;
        mustLeave[0] = mustLeave[1] = false;
        handSeen[0] = handSeen[1] = false;
    }

    void LateUpdate()
    {
        if (Now == State.Carried)
        {
            StowGuns();
            PoseInHand();
        }
        else if (Now == State.Dropped && !Lost)
            Fall();
    }

    // ---------------------------------------------------------------- in the hand

    // The pole runs through the fist, up along the knuckles like the grip of a gun.
    void PoseInHand()
    {
        if (carrier == null || hand == null)
            return;

        Vector3 palm = hand.position;
        Vector3 up = hand.up;
        Hd2GripHand fist = Fist();
        if (fist != null)
        {
            if (fist.TryGripCenter(out Vector3 center))
                palm = center;
            Transform index = fist.Bone(IndexBone);
            Transform pinky = fist.Bone(PinkyBone);
            if (index != null && pinky != null)
                up = index.position - pinky.position;
        }

        if (up.sqrMagnitude < 0.000001f)
            up = Vector3.up;
        up.Normalize();
        // A bot's arms swing about more than it looks right for a tall pole.
        if (bot != null)
            up = Vector3.Slerp(up, Vector3.up, 0.6f);

        // Where the put-away gun would point.
        Transform muzzle = bot == null ? Hd2Body.MuzzleInHand(hand) : null;
        Vector3 forward = bot != null ? bot.transform.forward : muzzle != null ? muzzle.forward : hand.forward;
        Vector3 side = Vector3.Cross(up, forward) * (left ? -1f : 1f);
        // The cloth streams back and outward, clear of the carrier's own view.
        Vector3 stream = Vector3.ProjectOnPlane(side * 0.8f - forward * 0.6f, up);
        if (stream.sqrMagnitude < 0.0001f)
            stream = Vector3.ProjectOnPlane(transform.forward, up);

        Vector3 foot = palm - up * HoldHeight;
        // A low hand slides up the pole instead of pushing it through the floor.
        float under = FeetOf(carrier).y + 0.05f - foot.y;
        if (under > 0f && up.y > 0.5f)
            foot += up * Mathf.Min(under / up.y, HoldHeight - 0.1f);
        transform.SetPositionAndRotation(foot, Quaternion.LookRotation(stream, up));
    }

    Hd2GripHand Fist()
    {
        if (bot != null)
            return bot.FistOf(left);
        return body != null ? body.GripHand(!left) : null;
    }

    // The gun in this hand is out of sight and can't fire until the flag leaves the hand.
    // Looked at every frame: a bot's dropped shield brings back a gun of its own accord.
    void StowGuns()
    {
        if (hand == null)
            return;
        hand.GetComponentsInChildren(false, guns);
        for (int i = 0; i < guns.Count; i++)
        {
            var gun = guns[i] as Behaviour;
            if (gun == null || !gun.enabled)
                continue;
            gun.enabled = false;
            stowed.Add(gun);
            gun.GetComponentsInChildren(false, parts);
            for (int p = 0; p < parts.Count; p++)
            {
                if (!parts[p].enabled)
                    continue;
                parts[p].enabled = false;
                hidden.Add(parts[p]);
            }
        }
    }

    void ReturnGuns()
    {
        for (int i = 0; i < hidden.Count; i++)
        {
            if (hidden[i] != null)
                hidden[i].enabled = true;
        }

        for (int i = 0; i < stowed.Count; i++)
        {
            // A gun that fell from the hand at death stays switched off.
            if (stowed[i] != null && hand != null && stowed[i].transform.IsChildOf(hand))
                stowed[i].enabled = true;
        }

        hidden.Clear();
        stowed.Clear();
    }

    /// <summary>Firing with the hand that holds the flag lets go of it. Called before the guns
    /// read the trigger, so the same pull works the gun that comes back.</summary>
    public void TickTrigger()
    {
        if (Now != State.Carried || bot != null || hand == null || carrier == null)
            return;
        var map = hand.GetComponentInParent<Hd2ControlMap>();
        if (map == null || map.MenuOpen)
            return;
        if (map.Pressed(left ? Hd2ControlMap.Action.FireLeft : Hd2ControlMap.Action.FireRight))
            LetGo();
    }

    /// <summary>The carrier opens the hand: the flag falls from it and the gun comes back.</summary>
    public void LetGo()
    {
        if (Now != State.Carried || carrier == null)
            return;
        Vector3 feet = FeetOf(carrier);
        Vector3 at = hand != null ? new Vector3(hand.position.x, feet.y, hand.position.z) : feet;
        // A hand can reach through a wall; the flag doesn't follow it there.
        if (WallBetween(feet + Vector3.up, at + Vector3.up))
            at = feet;
        Drop(at);
        mustLeave[0] = mustLeave[1] = true;
        Fell?.Invoke(this);
    }

    /// <summary>
    /// Is this player's hand taking the flag? The same rule as a weapon pickup: touching it, with
    /// the Reload button held if that setting is on. Not while that hand fires, and after
    /// letting go the hand has to leave the flag (or the button come up) first.
    /// </summary>
    public bool WantedBy(Transform reaching, bool leftHand)
    {
        if (reaching == null)
            return false;
        Vector3 to = reaching.position;
        int side = leftHand ? 0 : 1;
        Vector3 from = handSeen[side] && (handWas[side] - to).sqrMagnitude < 9f ? handWas[side] : to;
        handWas[side] = to;
        handSeen[side] = true;

        bool near = Near(from, to);
        var map = reaching.GetComponentInParent<Hd2ControlMap>();
        bool wants = Hd2ControlMap.WantsPickup(reaching, true);
        if (mustLeave[side])
        {
            if ((!near || !wants) && Time.time - DroppedAt > 0.5f)
                mustLeave[side] = false;
            return false;
        }

        if (!near || !wants)
            return false;
        if (map != null && (map.MenuOpen || map.Held(leftHand ? Hd2ControlMap.Action.FireLeft : Hd2ControlMap.Action.FireRight)))
            return false;
        // A held drop shield already fills this hand.
        var shield = reaching.GetComponentInChildren<Hd2DropShield>(false);
        return shield == null || !shield.IsHeld;
    }

    // Did the hand come within reach of the pole on its way? A blitz covers metres in a frame.
    bool Near(Vector3 from, Vector3 to)
    {
        int steps = Mathf.Clamp(Mathf.CeilToInt((to - from).magnitude / 0.2f), 1, 16);
        for (int i = 1; i <= steps; i++)
        {
            Vector3 off = Vector3.Lerp(from, to, i / (float)steps) - transform.position;
            Vector3 up = transform.up;
            off -= up * Mathf.Clamp(Vector3.Dot(off, up), 0f, PoleHeight);
            if (off.sqrMagnitude < HandReach * HandReach)
                return true;
        }

        return false;
    }

    /// <summary>Is a flag in this hand? It has no room for a weapon then.</summary>
    public static bool InHand(Transform holder)
    {
        if (holder == null)
            return false;
        for (int i = 0; i < all.Count; i++)
        {
            if (all[i] != null && all[i].Now == State.Carried && all[i].hand == holder)
                return true;
        }

        return false;
    }

    /// <summary>The floor under a fighter. A player's head can be well away from the middle of
    /// their play space.</summary>
    public static Vector3 FeetOf(Hd2Health fighter)
    {
        Vector3 feet = fighter.transform.position;
        if (fighter.TryGetComponent(out Hd2Locomotion player) && player.head != null)
        {
            feet.x = player.head.position.x;
            feet.z = player.head.position.z;
        }

        return feet;
    }

    static bool WallBetween(Vector3 from, Vector3 to)
    {
        Vector3 way = to - from;
        if (way.sqrMagnitude < 0.0001f)
            return false;
        int count = Physics.RaycastNonAlloc(from, way.normalized, hits, way.magnitude + 0.1f, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            if (hits[i].collider != null && IsGround(hits[i].collider))
                return true;
        }

        return false;
    }

    void Fall()
    {
        Vector3 at = transform.position;
        if (at.y <= floorY + 0.001f && !landsNowhere)
        {
            at.y = floorY;
            transform.position = at;
            fallSpeed = 0f;
            Landed();
            return;
        }

        fallSpeed += FallGravity * Time.deltaTime;
        at.y -= fallSpeed * Time.deltaTime;
        if (landsNowhere)
        {
            transform.position = at;
            if (Time.time - DroppedAt > 1f)
                Lost = true;
            return;
        }

        at.y = Mathf.Max(at.y, floorY);
        transform.position = at;
    }

    void Landed()
    {
        if (!landsInWater || Lost)
            return;
        Lost = true;
        Hd2Water.Splash(transform.position, false);
    }

    // The ground under a point, looking past bodies, guns, pickups and shields.
    void FindFloor(Vector3 from)
    {
        landsInWater = false;
        landsNowhere = true;
        floorY = from.y - FallReach;
        int count = Physics.RaycastNonAlloc(from, Vector3.down, hits, FallReach, ~0, QueryTriggerInteraction.Collide);
        float nearest = float.MaxValue;
        for (int i = 0; i < count; i++)
        {
            Collider collider = hits[i].collider;
            if (collider == null || hits[i].distance >= nearest)
                continue;
            bool water = collider.GetComponentInParent<Hd2Water>() != null;
            if (!water && (collider.isTrigger || !IsGround(collider)))
                continue;
            nearest = hits[i].distance;
            floorY = hits[i].point.y;
            landsInWater = water;
            landsNowhere = OffMap(collider);
        }
    }

    static bool IsGround(Collider collider)
    {
        return collider.attachedRigidbody == null
            && !(collider is CharacterController)
            && collider.GetComponentInParent<Hd2Health>() == null
            && collider.GetComponentInParent<Hd2SpawnField>() == null
            && collider.GetComponentInParent<Hd2DropShield>() == null
            && collider.GetComponentInParent<IHd2Pickup>() == null;
    }

    // The walls round a map sit under an object named Boundary: the top of one is out of bounds.
    static bool OffMap(Collider collider)
    {
        Transform above = collider.transform.parent;
        return above != null && above.name == "Boundary";
    }
}

/// <summary>Lets a flag see the trigger after the controls are read (-100) and before the guns
/// (0) and bots (-50) act on it.</summary>
[DefaultExecutionOrder(-60)]
public class Hd2FlagTrigger : MonoBehaviour
{
    [System.NonSerialized] public Hd2Flag flag;

    void Update()
    {
        if (flag != null)
            flag.TickTrigger();
    }
}
