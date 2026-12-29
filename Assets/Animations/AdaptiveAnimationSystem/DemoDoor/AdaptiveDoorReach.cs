using System;
using System.Collections;
using System.Collections.Generic;
using HGame.Objects;
using UnityEngine;

namespace TA.AdaptiveAnimation
{
    // Opt-in for the demo players. The dispatcher retains ownership, locks and contact events.
    [DefaultExecutionOrder(310)]
    [DisallowMultipleComponent]
    public sealed class AdaptiveDoorReach : MonoBehaviour
    {
        const string Path = "Base Layer." + HPlayer.DoorInteractionController.InteractionState;
        ProceduralLayerDemoToggle controls;
        Vector3 palmLocal, fingertipLocal;
        BoxCollider lampSwitch;
        bool doorsOnly;
        public void Configure(ProceduralLayerDemoToggle toggle, Vector3 palm, Vector3 fingertip, bool doorsOnly = false)
        {
            this.doorsOnly = doorsOnly;
            controls = toggle;
            palmLocal = palm;
            fingertipLocal = fingertip;
        }
        AdaptiveAnimationManager manager;
        Animator animator;
        SkinnedMeshRenderer torso;
        Transform[] fittedBones, originalBones;

        internal void SetDoorJacket(SkinnedMeshRenderer skin, Transform[] fitted)
        {
            torso = skin;
            fittedBones = fitted;
            originalBones = skin.bones;
        }

        internal void SetReaching(bool active)
        {
            if (torso) torso.bones = active ? fittedBones : originalBones;
        }

        Rigidbody body;
        CharacterModelSlot slot;
        DoorInteractable target;
        Transform grip, hand, neck, spine;
        readonly List<Vector3> approach = new List<Vector3>(4);
        Vector3 anchor, gripAtStart;
        Quaternion anchorRotation, facing;
        bool pulling;
        static readonly WaitForFixedUpdate FixedStep = new WaitForFixedUpdate();

        void Awake()
        {
            manager = GetComponent<AdaptiveAnimationManager>();
            animator = GetComponent<Animator>();
            body = GetComponent<Rigidbody>();
            slot = GetComponent<CharacterModelSlot>();
        }

        public bool Plan(DoorInteractable door, Transform point, Func<Vector3, Vector3, ObjectInteractionTarget, bool> blocked)
        {
            if (!manager) manager = GetComponent<AdaptiveAnimationManager>();
            var hinge = door.Hinge;
            if (!hinge) return false;
            var front = hinge.Find("GripFront");
            var back = hinge.Find("GripBack");
            if (!front || !back) return false;
            Vector3 rest = point.position;
            rest.y = body.position.y;
            var handle = Vector3.Dot(rest - hinge.position, hinge.forward) > 0 ? back : front;
            var turn = Quaternion.LookRotation(-handle.forward);
            // On the paired doors the right-hand stance can put the capsule in the adjacent leaf's lane.
            // Aim the right shoulder at the grip from inside the opening instead.
            bool nearEdge = !door.IsOpen && Vector3.Dot(rest - handle.position, turn * Vector3.right) > 0f;
            Vector3 stance = handle.position + handle.forward * .265f;
            if (nearEdge) turn *= Quaternion.Euler(0f, -26f, 0f);
            else stance -= turn * Vector3.right * .145f;
            stance.y = rest.y;
            bool viaRest = blocked(body.position, stance, door);
            bool canReturn = !blocked(stance, rest, door);
            // If furniture obstructs the centred stance, try the original offset grip before
            // rejecting this leaf. Both approaches still use the same capsule and wall checks.
            if (nearEdge && viaRest && !canReturn)
            {
                turn = Quaternion.LookRotation(-handle.forward);
                stance -= turn * Vector3.right * .145f;
                viaRest = blocked(body.position, stance, door);
                canReturn = !blocked(stance, rest, door);
            }
            if (viaRest && (!canReturn || blocked(body.position, rest, door) || blocked(rest, stance, door))) return false;
            if (!canReturn && door.IsOpen) return false;

            // Commit only after validating both paths. A push can end at the grip if the rest point is occupied.
            anchor = canReturn ? rest : stance;
            anchorRotation = Quaternion.LookRotation(Vector3.ProjectOnPlane(point.forward, Vector3.up));
            grip = handle;
            gripAtStart = handle.position;
            facing = turn;
            pulling = door.IsOpen;
            approach.Clear();
            if (viaRest) approach.Add(rest);
            approach.Add(stance);
            target = door;
            hand = null;
            return true;
        }

        public IEnumerator AlignAndReach(Action trigger)
        {
            bool fired = false;
            for (int i = 0; i < approach.Count; i++)
            {
                var start = body.position;
                var rotation = body.rotation;
                float duration = Mathf.Clamp(Vector3.Distance(start, approach[i]) / 8f, .06f, .28f);
                for (float t = 0; t < duration; t += Time.fixedDeltaTime)
                {
                    if (!fired && i == approach.Count - 1 && duration - t <= .10f)
                    {
                        fired = true;
                        trigger();
                    }
                    float u = Mathf.SmoothStep(0, 1, (t + Time.fixedDeltaTime) / duration);
                    body.MovePosition(Vector3.Lerp(start, approach[i], u));
                    body.MoveRotation(Quaternion.Slerp(rotation, facing, u));
                    yield return FixedStep;
                }
            }
            if (!fired) trigger();
            while (target && !target.IsMoving) yield return FixedStep;
            if (!target) yield break;
            yield return FixedStep;
            yield return FixedStep;
            yield return FixedStep;
            // Step back ahead of the closing arc. A push can linger for the wrist follow-through.
            var contact = body.position;
            float recovery = pulling ? .19f : .23f;
            for (float t = 0; t < recovery; t += Time.fixedDeltaTime)
            {
                float u = Mathf.Clamp01((t + Time.fixedDeltaTime) / recovery);
                float weight = pulling ? u * (2 - u) : Mathf.SmoothStep(0, 1, u);
                body.MovePosition(Vector3.Lerp(contact, anchor, weight));
                body.MoveRotation(Quaternion.Slerp(facing, anchorRotation, Mathf.SmoothStep(0, 1, u)));
                yield return FixedStep;
            }
        }

        void LateUpdate()
        {
            if (!manager || manager.Result.BaseAnimationState != Path || (controls && !controls.HandIkEnabled)) return;
            var active = manager.Context.ObjectTarget;
            var lamp = active as LampInteractable;
            if (doorsOnly && lamp) return;
            if (!lamp && (!target || !grip || active != target)) return;
            var state = animator.GetCurrentAnimatorStateInfo(0);
            if (!state.IsName(Path) && animator.IsInTransition(0)) state = animator.GetNextAnimatorStateInfo(0);
            if (!state.IsName(Path)) return;
            float frame = 1f + state.normalizedTime * 30f;
            float weight = Mathf.SmoothStep(0, 1, (frame - 1) / 5.5f) *
                           Mathf.SmoothStep(1, 0, (frame - 10) / 10f);
            if (weight <= 0) return;
            if (!hand)
            {
                var visual = slot && slot.generatedVisuals ? slot.generatedVisuals.transform : transform;
                foreach (var bone in visual.GetComponentsInChildren<Transform>())
                {
                    if (bone.name == "hand.R") hand = bone;
                    if (bone.name == "spine.004") neck = bone;
                    if (bone.name == "spine.001") spine = bone;
                }
            }
            if (!hand || !hand.parent || !hand.parent.parent) return;
            if (lamp)
            {
                if (!lampSwitch || lampSwitch.transform.parent != lamp.transform)
                    lampSwitch = lamp.transform.Find("LampSwitch")?.GetComponent<BoxCollider>();
                if (!lampSwitch) return;
                var face = lampSwitch.center - Vector3.forward * (lampSwitch.size.z * .5f);
                SolveReach(lampSwitch.transform.TransformPoint(face), weight, true);
            }
            else
            {
                // Let go progressively as the lever swings out of reach, including during the walk blend.
                if (!pulling)
                    weight *= Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(.03f, .50f,
                        Vector3.Distance(grip.position, gripAtStart)));
                if (weight > 0f) SolveReach(grip.position, weight, false);
            }
        }

        // Solve in skeleton space to remove the non-uniform scale of the replacement model.
        // The mirror writes a fresh authored pose before this pass each frame.
        void SolveReach(Vector3 goal, float blend, bool pressing)
        {
            // Make room for the oversized head while the arm reaches the contact.
            if (spine) spine.rotation = Quaternion.AngleAxis(-10f * blend, transform.right) * spine.rotation;
            if (neck) neck.rotation = Quaternion.AngleAxis((pressing ? -32f : -24f) * blend, transform.right) * neck.rotation;
            var elbow = hand.parent;
            var shoulder = elbow.parent;
            var space = shoulder.parent;
            Vector3 Local(Transform t) => space.InverseTransformPoint(t.position);
            Vector3 origin = Local(shoulder);
            Vector3 localGoal = space.InverseTransformPoint(goal);
            Vector3 offset = localGoal - origin;
            float a = (Local(elbow) - origin).magnitude;
            float b = (Local(hand) - Local(elbow)).magnitude;
            Vector3 Contact() => space.InverseTransformPoint(hand.TransformPoint(pressing ? fingertipLocal : palmLocal));
            float c = (Contact() - Local(hand)).magnitude;
            if (offset.sqrMagnitude < 1e-10f || a * b * c <= 0) return;
            // Bring the shoulder forward only when the contact is out of comfortable reach.
            // Keep a small bend at the elbow without stretching the bones or moving the player.
            float reach = (a + b) * .96f + c;
            if (offset.magnitude > reach && origin.sqrMagnitude > 1e-10f && localGoal.sqrMagnitude > 1e-10f)
            {
                // Law of cosines: rotate the clavicle only as far as the arm needs.
                float cosine = (origin.sqrMagnitude + localGoal.sqrMagnitude - reach * reach) /
                               (2f * origin.magnitude * localGoal.magnitude);
                float allowed = Mathf.Acos(Mathf.Clamp(cosine, -1f, 1f)) * Mathf.Rad2Deg;
                float turn = Mathf.Max(0f, Vector3.Angle(origin, localGoal) - allowed);
                space.localRotation *= Quaternion.RotateTowards(Quaternion.identity,
                    Quaternion.FromToRotation(origin, localGoal), turn * blend);
                offset = space.InverseTransformPoint(goal) - origin;
            }
            var upperBase = shoulder.localRotation;
            var foreBase = elbow.localRotation;
            var wristBase = hand.localRotation;
            var axis = offset.normalized;
            var bend = Vector3.ProjectOnPlane(space.InverseTransformVector(transform.right * .64f - transform.up), axis).normalized;
            if (bend.sqrMagnitude < .01f) return;
            var palmAxis = (axis - bend * .18f).normalized;
            var wrist = offset - palmAxis * c;
            float distance = Mathf.Clamp(wrist.magnitude, Mathf.Abs(a - b) + .000001f, (a + b) * .9995f);
            float along = (a * a + distance * distance - b * b) / (2 * distance);
            var mid = wrist.normalized * along + Vector3.ProjectOnPlane(bend, wrist).normalized *
                Mathf.Sqrt(Mathf.Max(0, a * a - along * along));
            shoulder.localRotation = Quaternion.FromToRotation(Local(elbow) - origin, mid) * upperBase;
            var upper = shoulder.localRotation;
            elbow.localRotation = Quaternion.Inverse(upper) * Quaternion.FromToRotation(
                Local(hand) - Local(elbow), wrist.normalized * distance - mid) * upper * foreBase;
            var fore = upper * elbow.localRotation;
            hand.localRotation = Quaternion.Inverse(fore) * Quaternion.FromToRotation(Contact() - Local(hand), palmAxis) * fore * wristBase;
            shoulder.localRotation = Quaternion.Slerp(upperBase, shoulder.localRotation, blend);
            elbow.localRotation = Quaternion.Slerp(foreBase, elbow.localRotation, blend);
            hand.localRotation = Quaternion.Slerp(wristBase, hand.localRotation, blend);
        }
    }
}
