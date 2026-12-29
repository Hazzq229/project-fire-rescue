using System.Collections.Generic;
using HPhysic;
using HPlayer;
using UnityEngine;

namespace TA.AdaptiveAnimation
{
    // The demo presents a rounded sleeve over the existing joint chain. No changes
    // to rigidbodies, colliders, nozzle direction, pressure or player movement.
    [DefaultExecutionOrder(500)]
    public sealed class DemoHosePresentation : MonoBehaviour
    {
        private CooperativeFireHose hose;
        private PhysicCable cable;
        private CooperativeHoseGrip front, rear;
        private AnimationClip hold;
        private readonly Operator frontPose = new Operator(), rearPose = new Operator();
        private readonly Dictionary<Transform, (CooperativeHoseGrip grip, int side)> approaches = new();
        private RoundedHoseTube tube;

        internal void Bind(CooperativeFireHose owner, PhysicCable source, CooperativeHoseGrip a, CooperativeHoseGrip b)
        {
            hose = owner;
            cable = source;
            front = a;
            rear = b;
            front.Presentation = rear.Presentation = this;
            hold = Resources.Load<AnimationClip>("DemoHoseHold");
        }

        private static float LateralOffset(CooperativeHoseGrip grip, Transform player)
        {
            // Interpolated render transforms can still show the previous turn.
            var body = player.GetComponent<Rigidbody>();
            Vector3 pos = grip.Rigidbody ? grip.Rigidbody.position : grip.transform.position;
            return body ? Vector3.Dot(pos - body.position, body.rotation * Vector3.right)
                        : Vector3.Dot(pos - player.position, player.right);
        }

        internal int PickupSide(CooperativeHoseGrip grip, Transform player)
        {
            float x = LateralOffset(grip, player);
            if (Mathf.Abs(x) > .015f) return x < 0f ? -1 : 1;
            if (approaches.TryGetValue(player, out var approach) && approach.grip == grip)
                return approach.side;
            // An exactly centred grab has no lateral signal. Use the hose's
            // approach direction instead of assigning a side by player or role.
            Vector3 along = grip == front ? -front.transform.forward : front.transform.position - grip.transform.position;
            return Vector3.Dot(along, player.right) < 0f ? -1 : 1;
        }

        internal void Observe(CooperativeHoseGrip grip, Transform player)
        {
            float x = LateralOffset(grip, player);
            if (Mathf.Abs(x) > .015f) approaches[player] = (grip, x < 0f ? -1 : 1);
        }

        internal static readonly Vector3 FrontMount = new(HoseGripProvider.ShoulderCenter, .19f, .54f);

        internal static Vector3 HandleCenter(CooperativeHoseGrip grip, float reach)
        {
            Transform t = grip.transform;
            return t.position + t.up * Mathf.Lerp(.082f, .115f, reach) - t.forward * Mathf.Lerp(.264f, .169f, reach);
        }

        internal bool GetWristTargets(CooperativeHoseGrip grip, out Vector3 left, out Vector3 right)
        {
            Transform player = grip.Holder.transform;
            int side = grip.PickupSide;
            if (grip == front)
            {
                Vector3 center = HandleCenter(front, frontPose.Reach);
                // The underlying animation rig is shorter than the visible arms.
                // Give it the approach pose, then seat the palms on the visible rig.
                Vector3 approach = front.transform.forward * Mathf.Lerp(.08f, .15f, frontPose.Reach);
                left = frontPose.FrontWrist(front, center, -1) - approach;
                right = frontPose.FrontWrist(front, center, 1) - approach;
                return true;
            }
            Vector3 wrist = new Vector3(HoseGripProvider.ShoulderCenter + side * .296f, .346f, .078f);
            Vector3 support = new Vector3(HoseGripProvider.ShoulderCenter + side * .008f, .36f, .144f);
            left = player.position + player.rotation * (side < 0 ? wrist : support);
            right = player.position + player.rotation * (side > 0 ? wrist : support);
            return true;
        }

        private void Update()
        {
            frontPose.Bind(front.Holder, hold);
            rearPose.Bind(rear.Holder, hold);
        }

        private void LateUpdate()
        {
            if (!hose || !hose.isActiveAndEnabled || (!front.Holder && !rear.Holder))
            {
                tube?.Hide();
                return;
            }
            if (cable.Points == null || cable.Points.Count < 6) return;
            if (tube == null) tube = new RoundedHoseTube(cable, rear);
            tube.Draw(front, rear, rearPose.ShoulderTravel(), frontPose.Reach);
            frontPose.Apply(front, tube);
            rearPose.Apply(rear, tube);
        }

        private void OnDisable()
        {
            tube?.Hide();
            frontPose.Bind(null, null);
            rearPose.Bind(null, null);
        }

        private void OnDestroy()
        {
            if (front) front.Presentation = null;
            if (rear) rear.Presentation = null;
            tube?.Dispose();
        }

        private sealed class Operator
        {
            private InteractionController actor;
            private Animator animator;
            private AnimatorOverrideController overrides;
            private AnimationClip previous;
            private HeldObjectGripController ik;
            private Transform spine, chest, neck, left, right;
            private SkinnedMeshRenderer gloves;
            private Mesh originalHands;
            public float Reach { get; private set; }
            private int layer;

            public void Bind(InteractionController next, AnimationClip clip)
            {
                if (actor == next) return;
                if (gloves)
                {
                    gloves.SetBlendShapeWeight(0, 0f);
                    gloves.sharedMesh = originalHands;
                    gloves = null;
                }
                if (overrides) overrides["Using_Fire_Hose"] = previous;
                overrides = null;
                actor = next;
                if (!actor) return;
                animator = actor.GetComponent<Animator>();
                layer = animator.GetLayerIndex("Hose Layer");
                ik = actor.GetComponentInChildren<HeldObjectGripController>();
                // SurvivorCarryAnimation owns this player's private override controller.
                overrides = animator.runtimeAnimatorController as AnimatorOverrideController;
                if (overrides && clip)
                {
                    previous = overrides["Using_Fire_Hose"];
                    overrides["Using_Fire_Hose"] = clip;
                }
                spine = chest = neck = left = right = null;
                var slot = actor.GetComponent<CharacterModelSlot>();
                if (!slot || !slot.generatedVisuals) return;
                // These copies share the source bind poses, weights and topology.
                // Only the demo operator gets the Blender finger morph.
                foreach (var skin in slot.generatedVisuals.GetComponentsInChildren<SkinnedMeshRenderer>())
                {
                    if (!skin.enabled || !skin.sharedMesh) continue;
                    string model = skin.name == "Tangan" ? "Fox"
                        : skin.name == "Kucing Rig | Lengan dan telapak" ? "Cat" : null;
                    if (model == null) continue;
                    var curled = Resources.Load<Mesh>("DemoHose" + model);
                    if (!curled || curled.vertexCount != skin.sharedMesh.vertexCount ||
                        curled.GetBlendShapeIndex("HoseGrip") != 0) continue;
                    gloves = skin;
                    originalHands = skin.sharedMesh;
                    skin.sharedMesh = curled;
                    break;
                }
                foreach (var t in slot.generatedVisuals.GetComponentsInChildren<Transform>())
                {
                    if (t.name == "spine.001") spine = t;
                    if (t.name == "spine.003") chest = t;
                    if (t.name == "spine.004") neck = t;
                    if (t.name == "hand.L") left = t;
                    if (t.name == "hand.R") right = t;
                }
                // Calibrate between the two demo armatures by their actual
                // arm lengths, independent of player number and station.
                if (left)
                {
                    Transform elbow = left.parent;
                    float length = Vector3.Distance(elbow.parent.position, elbow.position)
                        + Vector3.Distance(elbow.position, left.position);
                    Reach = Mathf.InverseLerp(.255f, .30f, length);
                }
            }

            // Sample the mirrored walk before adding the grip pose. Let the
            // supported section move with the shoulders, even during a turn.
            public Vector3 ShoulderTravel()
            {
                if (!actor || !left || !right) return Vector3.zero;
                Transform player = actor.transform;
                Vector3 shoulders = (left.parent.parent.position + right.parent.parent.position) * .5f;
                float forward = Vector3.Dot(shoulders - player.position, player.forward);
                // The shorter rig supports the hose lower, below its muzzle.
                return player.forward * (Mathf.Clamp(forward, 0f, .12f) + Mathf.Lerp(-.018f, .028f, Reach))
                    - player.up * (.04f * (1f - Reach));
            }

            // Roll the short rig's fingers over the bar, pivoting the wrist
            // around the same contact point as the palm.
            private Quaternion GripRoll => Quaternion.AngleAxis(16f * (1f - Reach), Vector3.right);

            public Vector3 FrontWrist(CooperativeHoseGrip grip, Vector3 center, int sign)
            {
                bool primary = sign == grip.PickupSide;
                Vector3 seat = new Vector3(sign * (primary ? .174f : .16f),
                    Mathf.Lerp(.097f, .026f, Reach), -.066f);
                return center + grip.transform.rotation * GripRoll * seat;
            }

            public void Apply(CooperativeHoseGrip grip, RoundedHoseTube tube)
            {
                if (!actor || actor != grip.Holder || !ik || !ik.isActiveAndEnabled || layer < 0) return;
                int side = grip.PickupSide;
                float weight = animator.GetLayerWeight(layer);
                if (gloves) gloves.SetBlendShapeWeight(0, weight * 100f);
                // Decelerate the reach at contact. Both roles share the same layer clock.
                weight = 1f - (1f - weight) * (1f - weight);
                bool under = grip.Role == CarryRole.Back;
                Transform player = actor.transform;
                Vector3 support = tube.Contact(under, true);
                Vector3 delta = support - player.position - player.right * HoseGripProvider.ShoulderCenter;
                float limit = tube.RearTurn == Quaternion.identity ? 55f : 78f;
                float yaw = Mathf.Clamp(Vector3.SignedAngle(player.forward,
                    Vector3.ProjectOnPlane(delta, Vector3.up), Vector3.up), -limit, limit);
                if (!under) yaw = side * 5f;
                // Layer rotations over the fresh mirrored gait. Share the turn across
                // the back so the far shoulder travels with its hand.
                Quaternion twist = Quaternion.AngleAxis(yaw, Vector3.up)
                    * Quaternion.AngleAxis(6f, player.right) * Quaternion.AngleAxis(-side * 6f, player.forward);
                if (spine) spine.rotation = Quaternion.Slerp(Quaternion.identity, twist, .45f * weight) * spine.rotation;
                if (chest) chest.rotation = Quaternion.Slerp(Quaternion.identity, twist, .55f * weight) * chest.rotation;
                if (neck)
                    neck.rotation = Quaternion.AngleAxis(side * weight * (under ? 22f : 17f), player.forward)
                        * Quaternion.AngleAxis(-yaw * .8f * weight, Vector3.up) * neck.rotation;

                // Wrist seats are relative to the centre of the 30 cm tube
                // or the support handle. Mirror across the operator's midline.
                if (under)
                {
                    PlacePalm(true, tube.Contact(true, false),
                        new Vector3(-.306f, -.090f, -.015f), new Vector3(-.290f, -.126f, 0f),
                        new Vector3(16.9f, 13.7f, -142.7f), new Vector3(38.8f, -11.9f, -129.4f));
                    PlacePalm(false, support,
                        new Vector3(-.186f, .088f, -.173f), new Vector3(-.126f, .093f, -.162f),
                        new Vector3(12f, -57f, -41f), new Vector3(17.3f, -59f, -40.9f));
                }
                else
                {
                    Brace(left, -1);
                    Brace(right, 1);
                }

                void Brace(Transform hand, int sign)
                {
                    if (!hand) return;
                    Vector3 wrist = FrontWrist(grip, support, sign);
                    Vector3 bend = Vector3.down + player.right * (sign * 1.5f) - player.forward * .5f;
                    CharacterModelAnimatorMirror.SolveContact(hand.parent.parent, hand.parent, hand,
                        Vector3.Lerp(hand.position, wrist, weight), null, 0f, bend);
                    Quaternion palm = Quaternion.Slerp(Quaternion.Euler(5.9f, -sign * 86.1f, -sign * 166.5f),
                        Quaternion.Euler(-1.2f, -sign * 83.2f, -sign * 116.2f), Reach);
                    hand.rotation = Quaternion.Slerp(hand.rotation, grip.transform.rotation * GripRoll * palm, weight);
                }

                void PlacePalm(bool outside, Vector3 center, Vector3 shortArm, Vector3 longArm,
                    Vector3 shortAngles, Vector3 longAngles)
                {
                    int sign = outside ? side : -side;
                    Transform hand = sign < 0 ? left : right;
                    if (!hand) return;
                    Vector3 offset = Vector3.Lerp(shortArm, longArm, Reach);
                    offset.x *= side;
                    Quaternion supportFrame = tube.RearTurn * player.rotation;
                    Vector3 wrist = center + supportFrame * offset;
                    Vector3 bend = Vector3.down - player.forward * .35f
                        + player.right * (sign * (outside ? -.55f : .2f));
                    // A lateral approach pushes the tube around the nozzle operator.
                    // Let the clavicle contribute only when the arm cannot reach
                    // the displaced seat. Solve in rig space to preserve bone lengths.
                    Transform elbow = hand.parent, upper = elbow.parent;
                    Transform space = spine ? spine.parent : null;
                    if (space && upper.parent && upper.parent != chest)
                    {
                        Vector3 shoulder = space.InverseTransformPoint(upper.position);
                        Vector3 mid = space.InverseTransformPoint(elbow.position);
                        float reach = Vector3.Distance(shoulder, mid)
                            + Vector3.Distance(mid, space.InverseTransformPoint(hand.position));
                        var goal = space.InverseTransformPoint(wrist);
                        if (outside)
                        {
                            // Resolve the outer grip first. During a lateral pickup, the
                            // tube can briefly clear the partner beyond clavicle reach.
                            var rest = upper.parent.localRotation;
                            CharacterModelAnimatorMirror.TurnForReach(space, upper.parent, shoulder, goal, .98f * reach, 85f, weight);
                            var headRotation = neck ? neck.rotation : Quaternion.identity;
                            CharacterModelAnimatorMirror.TurnForReach(space, spine,
                                space.InverseTransformPoint(upper.position), goal, .98f * reach, 32f, weight);
                            if (neck) neck.rotation = headRotation;
                            upper.parent.localRotation = rest;
                            shoulder = space.InverseTransformPoint(upper.position);
                        }
                        CharacterModelAnimatorMirror.TurnForReach(space, upper.parent, shoulder, goal, .98f * reach, 85f, weight);
                    }
                    CharacterModelAnimatorMirror.SolveContact(upper, elbow, hand,
                        Vector3.Lerp(hand.position, wrist, weight), null, 0f, bend, space);
                    Quaternion palm = Quaternion.Slerp(Mirror(shortAngles), Mirror(longAngles), Reach);
                    // The short armature needs extra finger clearance on lateral turns.
                    float turn = Quaternion.Angle(Quaternion.identity, tube.RearTurn);
                    float roll = (1f - Reach) * Mathf.SmoothStep(0f, 1f, turn / 48f);
                    var correction = outside ? new Vector3(-4f, 6f, 0f) : new Vector3(4f, 12f, 8f);
                    palm *= Quaternion.Slerp(Quaternion.identity, Mirror(correction), roll);
                    hand.rotation = Quaternion.Slerp(hand.rotation, supportFrame * palm, weight);
                }

                Quaternion Mirror(Vector3 angles) => Quaternion.Euler(angles.x, side * angles.y, side * angles.z);
            }
        }
    }
}
