using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations.Rigging;

namespace TA.AdaptiveAnimation
{
    /// <summary>Synchronizes a replacement model's skeleton with the gameplay skeleton.</summary>
    [DisallowMultipleComponent]
    public sealed class CharacterModelAnimatorMirror : MonoBehaviour
    {
        [Serializable]
        public struct BonePair
        {
            public Transform source;
            public Transform target;
        }

        [SerializeField] Animator sourceAnimator;
        [SerializeField] BonePair[] bonePairs;

        private struct RetargetedLimb
        {
            public TwoBoneIKConstraint constraint;
            public Rig rig;
            public Transform root, mid, tip;
            public Vector3 restMid, restTip;
        }

        private struct LegBones
        {
            public Transform thigh, shin, ankle;
        }

        private RetargetedLimb[] limbs;
        private LegBones leftLeg, rightLeg;
        private Transform chest, spine, neck, head, leftShoulder, rightShoulder;
        private Vector3 neckBeforeBrace;
        private bool neckBraced;
        private Quaternion supportTurn;
        private Pose leftHipRest, rightHipRest;
        private Quaternion waistBeforeTurn;
        private bool waistTurned;
        private Vector3 standingVisualPosition;
        private bool loweringStanceApplied;
        private FreeWalkFootContacts walkFeet;
        private Animator cachedAnimator;
        private HeldObjectGripController gripController;
        private HeldObjectBodyLeanController leanController;
        private bool armsExtended;
        private float carryStrideYaw;
        private Vector3 headSwing;
        private bool demoGait;

        private void OnEnable()
        {
            limbs = null;
            carryStrideYaw = 0f;
            headSwing = Vector3.zero;
        }

        private void OnDestroy() => ClearJacketSupport();

        private void OnDisable()
        {
            SetJacketSupport(false);
            RestoreLoweringStance();
            RestoreContactPose();
            walkFeet?.Reset();
        }

        private void RestoreContactPose()
        {
            if (waistTurned)
            {
                if (spine && spine.parent) spine.parent.localRotation = waistBeforeTurn;
                if (leftLeg.thigh) leftLeg.thigh.SetLocalPositionAndRotation(leftHipRest.position, leftHipRest.rotation);
                if (rightLeg.thigh) rightLeg.thigh.SetLocalPositionAndRotation(rightHipRest.position, rightHipRest.rotation);
                waistTurned = false;
            }
            if (neckBraced && neck) neck.localPosition = neckBeforeBrace;
            neckBraced = false;
            if (!armsExtended || limbs == null) return;
            foreach (var limb in limbs)
            {
                if (limb.mid) limb.mid.localPosition = limb.restMid;
                if (limb.tip) limb.tip.localPosition = limb.restTip;
            }
            armsExtended = false;
        }

        public void Configure(Animator source, Transform sourceSkeletonRoot, Transform replacementSkeletonRoot)
        {
            RestoreLoweringStance();
            RestoreContactPose();
            walkFeet?.Reset();
            walkFeet = null;
            ClearJacketSupport();
            supportRestChecked = demoGait = false;
            headSwing = Vector3.zero;
            supportRest.Clear();
            sourceAnimator = source;
            limbs = null;
            if (!sourceSkeletonRoot || !replacementSkeletonRoot)
            {
                bonePairs = Array.Empty<BonePair>();
                return;
            }

            var replBones = replacementSkeletonRoot.GetComponentsInChildren<Transform>(true);
            var replMap = new Dictionary<string, Transform>(replBones.Length);
            foreach (var b in replBones)
            {
                if (!replMap.ContainsKey(b.name))
                    replMap.Add(b.name, b);
            }

            var srcBones = sourceSkeletonRoot.GetComponentsInChildren<Transform>(true);
            var pairs = new List<BonePair>(srcBones.Length);
            foreach (var s in srcBones)
            {
                if (replMap.TryGetValue(s.name, out var target))
                {
                    pairs.Add(new BonePair { source = s, target = target });
                }
            }

            bonePairs = pairs.ToArray();
        }

        void LateUpdate()
        {
            RestoreLoweringStance();
            RestoreContactPose();
            if (bonePairs == null || bonePairs.Length == 0) return;

            if (!supportRestChecked && sourceAnimator)
            {
                supportRestChecked = true;
                if (sourceAnimator.TryGetComponent<HPlayer.InteractionController>(out var holder))
                {
                    demoGait = holder.IsAdaptiveDemo;
                    if (holder.ResponsiveCarry) CacheSupportRest();
                }
            }
            var mover = sourceAnimator ? sourceAnimator.GetComponent<ThirdPersonPlayerController>() : null;
            Vector2 lean = mover ? mover.WalkBodyLean : Vector2.zero;
            for (var i = 0; i < bonePairs.Length; i++)
            {
                var pair = bonePairs[i];
                if (pair.source && pair.target)
                {
                    pair.target.localRotation = pair.source.localRotation;
                    if (lean.sqrMagnitude > .0001f && pair.target.name == "spine.003")
                    {
                        pair.target.rotation = Quaternion.AngleAxis(lean.y, mover.transform.forward) *
                            Quaternion.AngleAxis(lean.x, mover.transform.right) * pair.target.rotation;
                    }
                }
            }

            ApplyCarryStrideDirection(mover);
            ApplySideBySideMirroredUpperBody();
            if (Application.isPlaying && mover && mover.FreeWalkFloorOffset > 0f && sourceAnimator.isActiveAndEnabled)
            {
                if (walkFeet == null) walkFeet = new FreeWalkFootContacts(transform, bonePairs);
                walkFeet.Apply(mover, sourceAnimator);
            }
            else walkFeet?.Reset();

            // Copying rotations alone cannot preserve world-space contacts on a model with
            // different rest proportions. Resolve the same active IK targets on its own bones.
            if (limbs == null || cachedAnimator != sourceAnimator) CacheLimbs();
            if (!sourceAnimator || !sourceAnimator.isActiveAndEnabled)
            {
                SetJacketSupport(false);
                return;
            }
            float lowOverhead = gripController ? gripController.LowOverheadSupportWeight : 0f;
            if (lowOverhead > .001f) ApplyLoweringStance(lowOverhead);
            else if (leanController && leanController.isActiveAndEnabled && leanController.HeavyLegBraceWeight > .001f)
                ApplyHeavyBraceStance(leanController.HeavyLegBraceWeight);
            supportBlend = 0f;
            var supportSpace = AlignSupportedCarry();
            SetJacketSupport(supportBlend > 0f);
            foreach (var limb in limbs)
            {
                if (!limb.constraint || !limb.constraint.isActiveAndEnabled ||
                    !limb.rig || !limb.rig.isActiveAndEnabled || !limb.root || !limb.mid || !limb.tip)
                    continue;
                var data = limb.constraint.data;
                if (!data.target) continue;
                // Offset constraints require their bind-pose offsets; leave those to the
                // original rotation mirror instead of inventing a different contact target.
                if (data.maintainTargetPositionOffset || data.maintainTargetRotationOffset) continue;
                float influence = Mathf.Clamp01(limb.rig.weight * limb.constraint.weight);
                if (influence <= 0f) continue;
                float positionWeight = influence * data.targetPositionWeight;
                if (positionWeight > 0f)
                {
                    var target = Vector3.Lerp(limb.tip.position, data.target.position, positionWeight);
                    bool overhead = gripController && gripController.UsesOverheadSupport;
                    Vector3 outward = Vector3.zero;
                    if (overhead)
                    {
                        float length = Vector3.Distance(limb.root.position, limb.mid.position) +
                                       Vector3.Distance(limb.mid.position, limb.tip.position);
                        // Keep enough length for a soft elbow while the wrist supports the load.
                        float stretch = Mathf.Max(1f, Vector3.Distance(limb.root.position, target) / Mathf.Max(.001f, length) * 1.055f);
                        limb.mid.localPosition = limb.restMid * stretch;
                        limb.tip.localPosition = limb.restTip * stretch;
                        armsExtended = true;
                        float side = Mathf.Sign(Vector3.Dot(limb.root.position - sourceAnimator.transform.position, sourceAnimator.transform.right));
                        outward = sourceAnimator.transform.right * side + sourceAnimator.transform.forward * .65f;
                    }
                    if (supportSpace && (limb.tip.name == "hand.L" || limb.tip.name == "hand.R"))
                    {
                        // Use the skeleton's unscaled coordinates for imported non-uniform armatures.
                        if (limb.root.parent && limb.root.parent.IsChildOf(spine))
                            TurnForReach(supportSpace, limb.root.parent, supportSpace.InverseTransformPoint(limb.root.position),
                                supportSpace.InverseTransformPoint(target), ArmReach(limb, supportSpace) * .98f, supportBlend > 0f ? 20f : 85f, positionWeight);
                        if (supportBlend > 0f)
                        {
                            float side = limb.tip.name == "hand.L" ? -1f : 1f;
                            var actor = sourceAnimator.transform;
                            // Bend in the turned chest frame, clear of the jacket.
                            outward = supportTurn * (actor.right * side - actor.up * .65f
                                + actor.forward * (side == towardPatient ? -.16f : .72f));
                        }
                    }
                    SolveContact(limb.root, limb.mid, limb.tip, target, data.hint,
                        overhead || (supportBlend > 0f && outward != Vector3.zero) ? 0f : data.hintWeight * influence, outward, supportSpace);
                }
                // BraceForPartner already aligns the palm with its cuff. Fade out
                // the source wrist rotation as the visual torso turns toward Badak.
                float rotationWeight = influence * data.targetRotationWeight;
                if (supportBlend > 0f && (limb.tip.name == "hand.L" || limb.tip.name == "hand.R"))
                    rotationWeight *= 1f - supportBlend;
                limb.tip.rotation = Quaternion.Slerp(limb.tip.rotation, data.target.rotation, rotationWeight);
                // Cup the shins instead of leaving the open palm pointing past the boot.
                if (limb.tip.name == "hand.L" && gripController && gripController.DemoShoulderSupport > 0f)
                    limb.tip.rotation = Quaternion.AngleAxis(68f * influence, mover.transform.up) * limb.tip.rotation;
            }

            // Head-only pass after the carry pose fixes the gaze. Never feed this back into the IK rig.
            if (head && mover && walkFeet != null &&
                (demoGait || supportBlend > 0f || (gripController && gripController.DemoShoulderSupport > 0f)))
                ApplyHeadSwing(mover);
            else headSwing = Vector3.zero;
        }

        private void ApplyHeadSwing(ThirdPersonPlayerController mover)
        {
            if (!mover.CanPlantWalkingFeet || !leanController || !leanController.isActiveAndEnabled)
            {
                headSwing = Vector3.zero;
                return;
            }

            // One arc per stride and a smaller nod per landing. Damping lets the helmet lag the feet.
            float cycle = (walkFeet.StridePhase - .065f) * (2f * Mathf.PI);
            float drive = walkFeet.StrideWeight * Mathf.SmoothStep(0f, 1f, mover.LocomotionVelocity.magnitude / .65f);
            float amplitude = supportBlend > 0f ? 4.5f : mover.UsesCarryGait ? 5.5f : 6.5f;
            var swing = new Vector3(.4f * Mathf.Sin(2f * cycle), -.24f * Mathf.Sin(cycle), Mathf.Cos(cycle));
            headSwing = Vector3.Lerp(headSwing, swing * (amplitude * drive), 1f - Mathf.Exp(-Time.deltaTime / .05f));
            head.rotation *= Quaternion.Euler(headSwing);
        }

        // Start the rescue solve from this model's own shoulder axes. The source
        // rig already has IK baked into its rotations by the time we mirror it.
        private readonly Dictionary<Transform, Quaternion> supportRest = new Dictionary<Transform, Quaternion>();
        private bool supportRestChecked;
        private float supportBlend;
        private float towardPatient;

        // The fox's jacket trim is weighted to legs and wrists as well as the waist.
        // Give only the clothing renderers a stable waist-relative pose during support.
        // The animated bones, imported meshes and foot contacts stay untouched.
        private readonly List<(SkinnedMeshRenderer skin, Transform[] original, Transform[] braced)> jacket = new();
        private readonly Dictionary<(Transform bone, bool lining), Transform> waistBones = new();
        private bool jacketReady, jacketActive;

        private void SetJacketSupport(bool active)
        {
            if (jacketActive == active) return;
            if (active && !jacketReady)
            {
                foreach (var skin in GetComponentsInChildren<SkinnedMeshRenderer>())
                {
                    if (!skin.enabled) continue;
                    switch (skin.name)
                    {
                        case "Baju": case "Part_Baju": case "Part_Baju_2": case "Sabuk_Air":
                        case "Sabuk_Tambahan": case "Rasleting": case "Badan": break;
                        default: continue;
                    }
                    var original = skin.bones;
                    var waist = spine.parent;
                    int hip = Array.IndexOf(original, waist);
                    if (hip < 0 || !skin.sharedMesh) continue;
                    var bind = skin.sharedMesh.bindposes;
                    if (bind.Length != original.Length) continue;
                    var used = new bool[original.Length];
                    if (skin.sharedMesh.isReadable)
                    {
                        foreach (var influence in skin.sharedMesh.GetAllBoneWeights())
                            used[influence.boneIndex] = true;
                    }
                    else Array.Fill(used, true);
                    var braced = (Transform[])original.Clone();
                    // Fit the fox's inner torso under the coat independently of the
                    // sleeves. Use its existing bind-pose bounds as the pivot.
                    bool lining = skin.name == "Badan";
                    var centre = bind[hip].MultiplyPoint3x4(skin.sharedMesh.bounds.center);
                    for (int i = 0; i < original.Length; i++)
                    {
                        var bone = original[i];
                        if (!used[i] || !bone || (!lining && bone == waist)) continue;
                        if (skin.name == "Baju" && bone.IsChildOf(spine)) continue;
                        var key = (bone, lining);
                        if (!waistBones.TryGetValue(key, out var anchor))
                        {
                            var pose = bind[hip] * bind[i].inverse;
                            anchor = new GameObject("Jacket " + bone.name).transform;
                            anchor.SetParent(waist, false);
                            float fit = lining ? .78f : 1f;
                            anchor.localPosition = Vector3.Lerp(centre, pose.GetColumn(3), fit);
                            anchor.localRotation = pose.rotation;
                            anchor.localScale = pose.lossyScale * fit;
                            waistBones.Add(key, anchor);
                        }
                        braced[i] = anchor;
                    }
                    jacket.Add((skin, original, braced));
                }
                jacketReady = true;
            }
            foreach (var entry in jacket)
                if (entry.skin) entry.skin.bones = active ? entry.braced : entry.original;
            jacketActive = active;
        }

        private void ClearJacketSupport()
        {
            SetJacketSupport(false);
            foreach (var anchor in waistBones.Values)
                if (anchor) Destroy(anchor.gameObject);
            jacket.Clear();
            waistBones.Clear();
            jacketReady = false;
        }

        private void CacheSupportRest()
        {
            foreach (var pair in bonePairs)
                if (pair.target) supportRest[pair.target] = pair.target.localRotation;
        }

        private void Relax(Transform joint, float keep = 0f)
        {
            if (joint && supportRest.TryGetValue(joint, out var rest))
                joint.localRotation = Quaternion.Slerp(joint.localRotation, rest, supportBlend * (1f - keep));
        }

        private void BraceForPartner(SideBySideSurvivorGrip grip, float weight, bool innerLeft)
        {
            supportBlend = weight;
            towardPatient = innerLeft ? -1f : 1f;
            Relax(spine, .10f);
            Relax(chest.parent, .10f);
            Relax(chest, .12f);
            // Turn the jacket with the rib cage, before solving the arms. Keep both
            // planted leg chains in world space and never rotate the gameplay root.
            Relax(leftShoulder.parent);
            Relax(rightShoulder.parent);
            var waist = spine.parent;
            // Both imported rigs have a different resting yaw and non-uniform scale.
            // Measure the actual shoulder line in the waist parent's space.
            var frame = waist.parent;
            Vector3 axis = frame.InverseTransformVector(Vector3.up).normalized;
            Vector3 across = frame.InverseTransformVector(rightShoulder.position - leftShoulder.position);
            float yaw = 40f * towardPatient;
            Vector3 desired = frame.InverseTransformVector(Quaternion.AngleAxis(yaw, Vector3.up) * grip.transform.right);
            float correction = Vector3.SignedAngle(Vector3.ProjectOnPlane(across, axis),
                Vector3.ProjectOnPlane(desired, axis), axis);
            supportTurn = Quaternion.AngleAxis(yaw * weight, Vector3.up);
            var left = leftLeg.thigh;
            var right = rightLeg.thigh;
            if (left && right)
            {
                waistBeforeTurn = waist.localRotation;
                leftHipRest = new Pose(left.localPosition, left.localRotation);
                rightHipRest = new Pose(right.localPosition, right.localRotation);
                var l = new Pose(left.position, left.rotation);
                var r = new Pose(right.position, right.rotation);
                // Let the belt and jacket lean with the load while the feet stay planted.
                var leanAxis = frame.InverseTransformVector(grip.transform.forward).normalized;
                waist.localRotation = Quaternion.AngleAxis(5f * towardPatient * weight, leanAxis)
                    * Quaternion.AngleAxis(correction * weight, axis) * waist.localRotation;
                left.SetPositionAndRotation(l.position, l.rotation);
                right.SetPositionAndRotation(r.position, r.rotation);
                waistTurned = true;
            }
            else spine.rotation = supportTurn * spine.rotation;
            spine.rotation = Quaternion.AngleAxis(5f * towardPatient * weight,
                supportTurn * grip.transform.forward) * spine.rotation;
            Relax(neck);
            Relax(head.parent);
            Relax(head);
            neckBeforeBrace = neck.localPosition;
            neckBraced = true;
            // Counterbalance the load with the cheek and helmet tipped out. Use the
            // formation frame so the pose mirrors when the carriers swap sides.
            var away = grip.transform.right * -towardPatient;
            float clearance = Vector3.Dot(neck.position - grip.transform.position, away);
            // Keep the head seated in the collar. Take the load through the torso,
            // not a long translation of the neck away from the jacket.
            var offset = away * Mathf.Clamp(1.018f - clearance, 0f, .132f)
                + grip.transform.forward * .032f - Vector3.up * .043f;
            neck.position += offset * weight;
            var gaze = grip.transform.rotation *
                Quaternion.Euler(-5f, 62f * towardPatient, 35f * towardPatient);
            head.rotation = Quaternion.Slerp(head.rotation, gaze, weight);
            foreach (var arm in limbs)
            {
                if (!arm.root || !arm.tip || (arm.tip.name != "hand.L" && arm.tip.name != "hand.R")) continue;
                Relax(arm.root);
                Relax(arm.mid);
                Relax(arm.tip);
            }
        }

        // Shift the shoulders only as far as required to reach the waist with an unscaled arm.
        private Transform AlignSupportedCarry()
        {
            if (!spine || !spine.parent || !gripController || !gripController.isActiveAndEnabled) return null;
            var actor = sourceAnimator.GetComponent<HPlayer.InteractionController>();
            // Counterbalance the right shoulder load on the visible rig. RestoreContactPose
            // resets the local offset each frame, including after a drop or a model swap.
            if (neck && actor && gripController.DemoShoulderSupport > 0f)
            {
                float support = gripController.DemoShoulderSupport;
                neckBeforeBrace = neck.localPosition;
                neckBraced = true;
                neck.position -= actor.transform.right * (.065f * support);
                neck.rotation = Quaternion.AngleAxis(4f * support, actor.transform.forward) * neck.rotation;
                return null;
            }
            if (!actor || !actor.HeldObject ||
                !actor.HeldObject.TryGetComponent<SideBySideSurvivorGrip>(out var grip) ||
                !grip.isActiveAndEnabled || !grip.IsActivelySupported) return null;

            var space = spine.parent;
            string inner = grip.ShouldMirrorRescuer(actor) ? "hand.L" : "hand.R";
            foreach (var limb in limbs)
            {
                if (!limb.tip || limb.tip.name != inner || !limb.root || !limb.mid || !limb.constraint ||
                    !limb.constraint.isActiveAndEnabled || !limb.rig || !limb.rig.isActiveAndEnabled) continue;
                var data = limb.constraint.data;
                float weight = Mathf.Clamp01(limb.rig.weight * limb.constraint.weight * data.targetPositionWeight);
                if (!data.target || weight <= 0f || data.maintainTargetPositionOffset || data.maintainTargetRotationOffset) continue;
                var shoulder = limb.root.parent;
                if (!shoulder || !shoulder.IsChildOf(spine)) continue;
                if (actor.ResponsiveCarry && supportRest.Count > 0 && chest && head && neck &&
                    leftShoulder && rightShoulder && space.parent)
                {
                    BraceForPartner(grip, weight, inner == "hand.L");
                    return space;
                }
                Vector3 goal = space.InverseTransformPoint(data.target.position);
                // Blend out the deep solo scoop as the second rescuer takes the load.
                if (chest)
                {
                    Vector3 up = sourceAnimator.transform.InverseTransformDirection(chest.up);
                    float pitch = Mathf.Atan2(up.z, up.y) * Mathf.Rad2Deg;
                    float lift = Mathf.Clamp(pitch - 28f, 0f, 40f);
                    spine.rotation = Quaternion.AngleAxis(-lift * weight, sourceAnimator.transform.right) * spine.rotation;
                }
                Vector3 clavicle = space.InverseTransformPoint(shoulder.position);
                float reach = ArmReach(limb, space) + Vector3.Distance(clavicle, space.InverseTransformPoint(limb.root.position));
                var headRotation = neck ? neck.rotation : Quaternion.identity;
                TurnForReach(space, spine, clavicle, goal, reach * .97f, 55f, weight);
                // Account for the clavicle's limited swing before solving both arms.
                var rest = shoulder.localRotation;
                float arm = ArmReach(limb, space) * .98f;
                TurnForReach(space, shoulder, space.InverseTransformPoint(limb.root.position), goal, arm, 85f, weight);
                TurnForReach(space, spine, space.InverseTransformPoint(limb.root.position), goal, arm, 25f, weight);
                shoulder.localRotation = rest;
                if (neck)
                {
                    // Tip the helmet away from the survivor without changing the grip.
                    var away = Vector3.ProjectOnPlane(actor.transform.position - grip.transform.position, Vector3.up);
                    var axis = Vector3.Cross(Vector3.up, away);
                    if (axis.sqrMagnitude > .0001f && head)
                    {
                        // The stylized rigs have off-centre neck pivots. Keep the
                        // helmet outside the draped sleeve in formation space.
                        float sign = inner == "hand.L" ? 1f : -1f;
                        Vector3 side = grip.transform.right * sign;
                        float clearance = Vector3.Dot(neck.position - grip.transform.position, side);
                        // The taller rig has a wider helmet brim. Turn the face
                        // toward the survivor when the inside shoulder is crowded.
                        float length = Vector3.Distance(limb.root.position, limb.mid.position)
                            + Vector3.Distance(limb.mid.position, limb.tip.position);
                        float brim = Mathf.InverseLerp(.255f, .30f, length)
                            * Mathf.InverseLerp(.86f, .72f, clearance);
                        float brace = Mathf.Clamp(.835f - clearance, 0f, .155f) + .018f * brim;
                        neckBeforeBrace = neck.localPosition;
                        neckBraced = true;
                        neck.position += side * ((brace + (actor.ResponsiveCarry ? .025f : 0f)) * weight);
                        neck.rotation = Quaternion.AngleAxis(26f * weight, axis) *
                            Quaternion.AngleAxis(45f * sign * weight, Vector3.up) * headRotation;
                        // Counter the neck roll independently so the face stays forward.
                        var gaze = grip.transform.rotation * Quaternion.Euler(-6f,
                            -(10f + 14f * brim) * sign, -(40f + 5f * brim) * sign);
                        head.rotation = Quaternion.Slerp(head.rotation, gaze, weight);
                    }
                    else neck.rotation = headRotation;
                }
                return space;
            }
            return null;
        }

        private static float ArmReach(RetargetedLimb limb, Transform space)
        {
            Vector3 elbow = space.InverseTransformPoint(limb.mid.position);
            return Vector3.Distance(space.InverseTransformPoint(limb.root.position), elbow)
                 + Vector3.Distance(space.InverseTransformPoint(limb.tip.position), elbow);
        }

        internal static void TurnForReach(Transform space, Transform joint, Vector3 end, Vector3 goal,
            float reach, float limit, float weight)
        {
            if ((end - goal).sqrMagnitude <= reach * reach) return;
            var pivot = space.InverseTransformPoint(joint.position);
            Vector3 from = end - pivot, to = goal - pivot;
            float divisor = 2f * from.magnitude * to.magnitude;
            if (divisor < 1e-8f) return;
            float cosine = (from.sqrMagnitude + to.sqrMagnitude - reach * reach) / divisor;
            float angle = Vector3.Angle(from, to) - Mathf.Acos(Mathf.Clamp(cosine, -1f, 1f)) * Mathf.Rad2Deg;
            var turn = Quaternion.RotateTowards(Quaternion.identity, Quaternion.FromToRotation(from, to),
                Mathf.Clamp(angle, 0f, limit) * weight);
            joint.rotation = space.rotation * turn * Quaternion.Inverse(space.rotation) * joint.rotation;
        }

        private void ApplySideBySideMirroredUpperBody()
        {
            if (!sourceAnimator || bonePairs == null) return;
            var interaction = sourceAnimator.GetComponent<HPlayer.InteractionController>();
            if (!interaction || !interaction.HeldObject) return;
            if (!interaction.HeldObject.TryGetComponent<SideBySideSurvivorGrip>(out var sbs) ||
                !sbs.ShouldMirrorRescuer(interaction)) return;
            // Respect the Procedural Layer toggle: only mirror when grip/procedural layer is active.
            if (gripController && !gripController.enabled) return;

            Transform player = sourceAnimator.transform;
            Quaternion playerRot = player.rotation;
            Quaternion invPlayerRot = Quaternion.Inverse(playerRot);

            // Capture unmirrored world orientations first so mirroring a parent bone
            // never double-mirrors its children in the spine chain.
            var mirroredTargets = new List<(Transform bone, Quaternion rot)>(6);
            for (int i = 0; i < bonePairs.Length; i++)
            {
                Transform target = bonePairs[i].target;
                if (!target) continue;
                string n = target.name;
                if (n != "spine.001" && n != "spine.002" && n != "spine.003" &&
                    n != "spine.004" && n != "spine.005" && n != "spine.006") continue;

                Vector3 localUp = invPlayerRot * target.up;
                Vector3 localFwd = invPlayerRot * target.forward;
                localUp.x = -localUp.x;
                localFwd.x = -localFwd.x;
                if (localFwd.sqrMagnitude > 0.0001f && localUp.sqrMagnitude > 0.0001f)
                    mirroredTargets.Add((target, playerRot * Quaternion.LookRotation(localFwd.normalized, localUp.normalized)));
            }
            for (int i = 0; i < mirroredTargets.Count; i++)
                mirroredTargets[i].bone.rotation = mirroredTargets[i].rot;
        }

        private void RestoreLoweringStance()
        {
            if (!loweringStanceApplied) return;
            transform.localPosition = standingVisualPosition;
            loweringStanceApplied = false;
        }

        private void ApplyLoweringStance(float weight)
        {
            if (weight <= .001f || !leftLeg.ankle || !rightLeg.ankle ||
                !leftLeg.thigh || !leftLeg.shin || !rightLeg.thigh || !rightLeg.shin) return;

            // Let the legs take some of the reach as the support points approach the floor.
            // Keep the visible ankle poses while the pelvis sinks.
            var leftFoot = new Pose(leftLeg.ankle.position, leftLeg.ankle.rotation);
            var rightFoot = new Pose(rightLeg.ankle.position, rightLeg.ankle.rotation);
            var carrier = sourceAnimator.transform;
            standingVisualPosition = transform.localPosition;
            transform.position -= (Vector3.up * .17f + carrier.forward * .06f) * weight;
            loweringStanceApplied = true;
            SolveContact(leftLeg.thigh, leftLeg.shin, leftLeg.ankle, leftFoot.position, null, 0f, carrier.forward);
            SolveContact(rightLeg.thigh, rightLeg.shin, rightLeg.ankle, rightFoot.position, null, 0f, carrier.forward);
            leftLeg.ankle.rotation = leftFoot.rotation;
            rightLeg.ankle.rotation = rightFoot.rotation;
            if (chest) chest.rotation = Quaternion.AngleAxis(14f * weight, carrier.right) * chest.rotation;
        }

        private void ApplyHeavyBraceStance(float weight)
        {
            if (weight <= .001f || !leftLeg.ankle || !rightLeg.ankle ||
                !leftLeg.thigh || !leftLeg.shin || !rightLeg.thigh || !rightLeg.shin) return;

            var leftFoot = new Pose(leftLeg.ankle.position, leftLeg.ankle.rotation);
            var rightFoot = new Pose(rightLeg.ankle.position, rightLeg.ankle.rotation);
            var carrier = sourceAnimator.transform;
            standingVisualPosition = transform.localPosition;
            // Lower hips slightly and shift pelvis back while feet stay grounded, bending knees
            // backward into a readable heavy-load brace stance.
            float clamped = Mathf.Clamp(weight, 0f, 1.5f);
            transform.position += (-Vector3.up * .075f - carrier.forward * .055f) * clamped;
            loweringStanceApplied = true;
            Vector3 leftTarget = leftFoot.position - carrier.forward * (.04f * clamped);
            Vector3 rightTarget = rightFoot.position - carrier.forward * (.04f * clamped);
            SolveContact(leftLeg.thigh, leftLeg.shin, leftLeg.ankle, leftTarget, null, 0f, carrier.forward);
            SolveContact(rightLeg.thigh, rightLeg.shin, rightLeg.ankle, rightTarget, null, 0f, carrier.forward);
            leftLeg.ankle.rotation = leftFoot.rotation;
            rightLeg.ankle.rotation = rightFoot.rotation;
            if (chest) chest.rotation = Quaternion.AngleAxis(-6f * clamped, carrier.right) * chest.rotation;
        }

        private void ApplyCarryStrideDirection(ThirdPersonPlayerController mover)
        {
            if (!mover || !mover.UsesCarryStrideDirection) { carryStrideYaw = 0f; return; }
            Vector3 velocity = mover.LocomotionVelocity;
            float yaw = 0f;
            if (velocity.sqrMagnitude > .000025f)
            {
                // Reverse the cycle for backward steps, then orient its stride plane
                // toward travel without rotating the carrying torso or hand contacts.
                // Match the controller's directional classification even at low speeds.
                if (Vector3.Dot(velocity.normalized, mover.transform.forward) < -.1f) velocity = -velocity;
                yaw = Vector3.SignedAngle(mover.transform.forward, velocity, Vector3.up);
            }
            carryStrideYaw = Mathf.LerpAngle(carryStrideYaw, yaw, 1f - Mathf.Exp(-Time.deltaTime / .10f));
            Quaternion rotation = Quaternion.AngleAxis(carryStrideYaw, Vector3.up);
            foreach (var pair in bonePairs)
                if (pair.target && (pair.target.name == "thigh.L" || pair.target.name == "thigh.R"))
                    pair.target.rotation = rotation * pair.target.rotation;
        }

        private void CacheLimbs()
        {
            cachedAnimator = sourceAnimator;
            gripController = sourceAnimator ? sourceAnimator.GetComponentInChildren<HeldObjectGripController>() : null;
            leanController = sourceAnimator ? sourceAnimator.GetComponentInChildren<HeldObjectBodyLeanController>() : null;
            leftLeg = new LegBones();
            rightLeg = new LegBones();
            chest = spine = neck = head = leftShoulder = rightShoulder = null;
            var mapped = new Dictionary<Transform, Transform>();
            foreach (var pair in bonePairs)
            {
                if (!pair.source || !pair.target) continue;
                mapped[pair.source] = pair.target;
                switch (pair.target.name)
                {
                    case "upper_arm.L": leftShoulder = pair.target; break;
                    case "upper_arm.R": rightShoulder = pair.target; break;
                    case "thigh.L": leftLeg.thigh = pair.target; break;
                    case "shin.L": leftLeg.shin = pair.target; break;
                    case "foot.L": leftLeg.ankle = pair.target; break;
                    case "thigh.R": rightLeg.thigh = pair.target; break;
                    case "shin.R": rightLeg.shin = pair.target; break;
                    case "foot.R": rightLeg.ankle = pair.target; break;
                    // The first spine segment above the pelvis drives the chest lean.
                    case "spine.001": spine = pair.target; break;
                    case "spine.004": neck = pair.target; break;
                    case "spine.006": head = pair.target; break;
                    case "spine.003": chest = pair.target; break;
                }
            }
            var found = new List<RetargetedLimb>();
            if (sourceAnimator)
                foreach (var constraint in sourceAnimator.GetComponentsInChildren<TwoBoneIKConstraint>(true))
                {
                    var data = constraint.data;
                    if (!data.root || !data.mid || !data.tip ||
                        !mapped.TryGetValue(data.root, out var root) ||
                        !mapped.TryGetValue(data.mid, out var mid) ||
                        !mapped.TryGetValue(data.tip, out var tip)) continue;
                    found.Add(new RetargetedLimb {
                        constraint = constraint, rig = constraint.GetComponentInParent<Rig>(),
                        root = root, mid = mid, tip = tip, restMid = mid.localPosition, restTip = tip.localPosition
                    });
                }
            limbs = found.ToArray();
        }

        internal static void SolveContact(Transform root, Transform mid, Transform tip, Vector3 target,
            Transform hint, float hintWeight, Vector3 preferredBend = default, Transform space = null)
        {
            Vector3 Point(Vector3 p) => space ? space.InverseTransformPoint(p) : p;
            Quaternion Rotation(Vector3 a, Vector3 b)
            {
                var deltaRotation = Quaternion.FromToRotation(a, b);
                return space ? space.rotation * deltaRotation * Quaternion.Inverse(space.rotation) : deltaRotation;
            }
            target = Point(target);
            if (space) preferredBend = space.InverseTransformVector(preferredBend);
            Vector3 origin = Point(root.position);
            float upper = Vector3.Distance(origin, Point(mid.position));
            float lower = Vector3.Distance(Point(mid.position), Point(tip.position));
            Vector3 delta = target - origin;
            float distance = delta.magnitude;
            if (upper < .0001f || lower < .0001f || distance < .0001f) return;
            Vector3 direction = delta / distance;
            float margin = space ? .00001f * (upper + lower) : .00001f;
            float solvedDistance = Mathf.Clamp(distance, Mathf.Abs(upper - lower) + margin,
                upper + lower - margin);
            Vector3 bend = Vector3.ProjectOnPlane(Point(mid.position) - origin, direction);
            if (preferredBend.sqrMagnitude > .001f)
                bend = Vector3.ProjectOnPlane(preferredBend, direction);
            if (hint && hintWeight > 0f)
            {
                Vector3 hinted = Vector3.ProjectOnPlane(Point(hint.position) - origin, direction);
                if (hinted.sqrMagnitude > .000001f)
                    bend = Vector3.Slerp(bend.normalized, hinted.normalized, Mathf.Clamp01(hintWeight));
            }
            if (bend.sqrMagnitude < .000001f)
                bend = Vector3.Cross(direction, Mathf.Abs(direction.y) < .95f ? Vector3.up : Vector3.right);
            float along = (upper * upper + solvedDistance * solvedDistance - lower * lower) / (2f * solvedDistance);
            float away = Mathf.Sqrt(Mathf.Max(0f, upper * upper - along * along));
            Vector3 elbow = origin + direction * along + bend.normalized * away;
            root.rotation = Rotation(Point(mid.position) - origin, elbow - origin) * root.rotation;
            Vector3 reachableTarget = origin + direction * solvedDistance;
            mid.rotation = Rotation(Point(tip.position) - Point(mid.position),
                reachableTarget - Point(mid.position)) * mid.rotation;

            if (space) return;
            // Imported armatures may have non-uniform rest transforms. A few rotation-only
            // refinements remove residual analytical error without editing lengths or scale.
            for (int i = 0; i < 8 && (tip.position - reachableTarget).sqrMagnitude > .000001f; i++)
            {
                mid.rotation = Quaternion.FromToRotation(tip.position - mid.position,
                    reachableTarget - mid.position) * mid.rotation;
                root.rotation = Quaternion.FromToRotation(tip.position - root.position,
                    reachableTarget - root.position) * root.rotation;
            }
        }
    }
}
