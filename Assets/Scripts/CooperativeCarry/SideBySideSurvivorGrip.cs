using HPlayer;
using UnityEngine;

namespace TA.AdaptiveAnimation
{
    /// <summary>
    /// Opt-in 2-player side-by-side supported survivor carry ("dipapah berdua"):
    /// Left rescuer (Back, -X) and Right rescuer (Front, +X) both face the same
    /// forward direction (+Z) with the survivor upright in the middle and both of the
    /// survivor's arms draped across the rescuers' inner shoulders.
    /// Uses anti-accumulation bone slots so unkeyed or paused bones can never spin.
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(110)]
    [RequireComponent(typeof(CooperativeCarryObject), typeof(VictimAI))]
    [AddComponentMenu("TA/Adaptive Animation/Side-by-Side Survivor Grip")]
    public sealed class SideBySideSurvivorGrip : GripPointProvider
    {
        [Header("Side-by-Side Formation")]
        [Tooltip("Lateral distance from survivor center to each rescuer root (metres).")]
        [SerializeField, Min(0.35f)] private float lateralSpacing = 0.78f;
        [Tooltip("Forward offset of survivor center relative to rescuers (slightly behind so arms drape forward over shoulders).")]
        [SerializeField] private float survivorForwardOffset = -0.06f;
        [Tooltip("Extra vertical lift above grounded resting height while supported (metres).")]
        [SerializeField] private float carriedRootHeightOffset = 0.05f;

        [Header("Rescuer Hand Targets (Survivor Local Space)")]
        [Tooltip("Left rescuer (Back, -X): outer/left hand holds survivor's draped left wrist in front of rescuer chest.")]
        [SerializeField] private Vector3 leftRescuerOuterHand = new Vector3(-0.62f, -0.14f, 0.26f);
        [Tooltip("Left rescuer (Back, -X): inner/right hand supports survivor's lower torso/belt.")]
        [SerializeField] private Vector3 leftRescuerInnerHand = new Vector3(-0.34f, -0.26f, 0.06f);
        [Tooltip("Right rescuer (Front, +X): inner/left hand supports survivor's lower torso/belt.")]
        [SerializeField] private Vector3 rightRescuerInnerHand = new Vector3(0.34f, -0.26f, 0.06f);
        [Tooltip("Right rescuer (Front, +X): outer/right hand holds survivor's draped right wrist in front of rescuer chest.")]
        [SerializeField] private Vector3 rightRescuerOuterHand = new Vector3(0.62f, -0.14f, 0.26f);

        [Header("Survivor Draped Arm & Limping Pose")]
        [SerializeField] private Animator visual;
        [SerializeField, Range(0f, 20f)] private float tiredForwardSlouchDegrees = 4f;
        [SerializeField, Range(0f, 20f)] private float headDroopDegrees = 6f;
        [SerializeField, Range(0f, 45f)] private float limpLegSwingDegrees = 22f;
        [SerializeField, Range(0f, 45f)] private float kneeBendDegrees = 26f;
        [SerializeField, Min(0.1f)] private float blendSpeed = 6f;

        private struct SafeBoneSlot
        {
            public Transform bone;
            public Quaternion baseLocal;
            public Quaternion lastWrittenLocal;
            public bool initialized;

            public void Bind(Transform target)
            {
                bone = target;
                if (bone)
                {
                    baseLocal = bone.localRotation;
                    lastWrittenLocal = bone.localRotation;
                    initialized = true;
                }
            }

            public void ApplyWorldAngle(float degrees, Vector3 worldAxis)
            {
                if (!bone || !initialized) return;
                if (Quaternion.Angle(bone.localRotation, lastWrittenLocal) > 0.02f)
                    baseLocal = bone.localRotation;
                else
                    bone.localRotation = baseLocal;

                if (Mathf.Abs(degrees) > 0.001f)
                    bone.rotation = Quaternion.AngleAxis(degrees, worldAxis) * bone.rotation;
                lastWrittenLocal = bone.localRotation;
            }

            public void RestoreIfUnchanged()
            {
                if (!bone || !initialized) return;
                if (Quaternion.Angle(bone.localRotation, lastWrittenLocal) <= 0.02f)
                    bone.localRotation = baseLocal;
                lastWrittenLocal = bone.localRotation;
            }
        }

        private CooperativeCarryObject team;
        private VictimAI survivor;
        private float drapeWeight;
        private float walkCycle;

        private SafeBoneSlot spineMid, spineChest, neckBone, headBone;
        private SafeBoneSlot thighL, shinL, thighR, shinR;
        private Transform upperArmL, forearmL, handL;
        private Transform upperArmR, forearmR, handR;

        private bool? demo;
        internal bool IsDemo => demo ??= InteractionController.SupportsResponsiveCarry(gameObject.scene.path);
        private Collider[] fallContacts;
        public float LateralSpacing => lateralSpacing;
        public float SurvivorForwardOffset => survivorForwardOffset;
        public float CarriedRootHeightOffset => carriedRootHeightOffset;
        public bool IsActivelySupported => team && team.Holders.Count == 2 &&
            (team.State == CooperativeCarryState.Carrying || team.State == CooperativeCarryState.Aligning);

        /// <summary>
        /// Right-side rescuer (CarryRole.Front, +X) mirrors the right-shoulder CarrySurvivor
        /// animation across the sagittal YZ plane so both rescuers lean symmetrically away from Badak.
        /// </summary>
        public bool ShouldMirrorRescuer(InteractionController holder) =>
            isActiveAndEnabled && team && holder && team.GetRole(holder) == CarryRole.Front;

        private void Awake()
        {
            team = GetComponent<CooperativeCarryObject>();
            survivor = GetComponent<VictimAI>();
            if (!visual) visual = GetComponentInChildren<Animator>(false);
            CacheBones();
        }

        internal bool CanLieHere(Rigidbody root)
        {
            fallContacts ??= new Collider[16];
            return OverheadSurvivorGrip.FallFits(root, root.position, root.rotation, ref fallContacts);
        }

        // Plan once, before Collapse moves the mesh away from its upright physics capsule.
        internal void PrepareFall(Rigidbody root)
        {
            fallContacts ??= new Collider[16];
            var start = root.position;
            var yaw = root.rotation;
            // Reserve both shoulder positions and the approach between them. Each rescuer
            // has a 0.32 m capsule, with extra room for the alignment sweep.
            var stance = new Bounds(new Vector3(0f, .32f, -survivorForwardOffset),
                new Vector3(2f * (lateralSpacing + .40f), 1.52f, .80f));
            // In the furnished office a clear landing can still leave a bookcase
            // between the pickup point and a rescuer's shoulder stance.
            bool checkApproach = gameObject.scene.path == "Assets/Scenes/Gameloop_Demo.unity";
            bool hasFallback = false;
            Vector3 landing = start;
            Quaternion heading = yaw;
            for (int ring = 0; ring <= 8; ring++)
            {
                for (int i = 0; i < (ring == 0 ? 1 : 8); i++)
                {
                    Vector3 offset = Quaternion.Euler(0f, 45f * i, 0f) * Vector3.forward * (.2f * ring);
                    if (ring > 0 && root.SweepTest(offset.normalized, out _, offset.magnitude,
                        QueryTriggerInteraction.Ignore)) continue;
                    Vector3 point = start + offset;
                    for (int turn = 0; turn < 16; turn++)
                    {
                        int step = (turn + 1) / 2 * (turn % 2 == 0 ? -1 : 1);
                        Quaternion facing = Quaternion.AngleAxis(step * 22.5f, Vector3.up) * yaw;
                        if (OverheadSurvivorGrip.TouchesWall(root, point, facing, stance, ref fallContacts) ||
                            !OverheadSurvivorGrip.FallFits(root, point, facing, ref fallContacts)) continue;
                        if (!hasFallback)
                        {
                            landing = point;
                            heading = facing;
                            hasFallback = true;
                        }
                        if (checkApproach && ApproachBlocked(root, point, facing)) continue;
                        Land(point, facing);
                        return;
                    }
                }
            }
            // A wall-safe pose still takes priority if every approach has loose props.
            if (hasFallback) Land(landing, heading);

            void Land(Vector3 point, Quaternion facing)
            {
                root.position = point;
                root.rotation = facing;
                transform.SetPositionAndRotation(point, facing);
            }
        }

        private bool ApproachBlocked(Rigidbody root, Vector3 point, Quaternion facing)
        {
            // Cover the route from the lying torso to both stances. Ignore floor
            // clutter and the players themselves, who may already be approaching.
            Vector3 center = point + facing * new Vector3(0f, .32f, -.53f);
            Vector3 half = new Vector3(lateralSpacing + .39f, .72f, 1f);
            int count = Physics.OverlapBoxNonAlloc(center, half, fallContacts, facing,
                ~0, QueryTriggerInteraction.Ignore);
            if (count == fallContacts.Length) return true;
            for (int i = 0; i < count; i++)
            {
                var hit = fallContacts[i];
                var other = hit.attachedRigidbody;
                if (other && other != root && hit.bounds.max.y > point.y - .36f &&
                    !other.GetComponent<InteractionController>()) return true;
            }
            return false;
        }

        private void CacheBones()
        {
            if (!visual) return;
            foreach (var bone in visual.GetComponentsInChildren<Transform>(true))
            {
                switch (bone.name)
                {
                    case "spine.001": spineMid.Bind(bone); break;
                    case "spine.003": spineChest.Bind(bone); break;
                    case "spine.004": neckBone.Bind(bone); break;
                    case "spine.006": headBone.Bind(bone); break;
                    case "upper_arm.L": upperArmL = bone; break;
                    case "forearm.L": forearmL = bone; break;
                    case "hand.L": handL = bone; break;
                    case "upper_arm.R": upperArmR = bone; break;
                    case "forearm.R": forearmR = bone; break;
                    case "hand.R": handR = bone; break;
                    case "thigh.L": thighL.Bind(bone); break;
                    case "shin.L": shinL.Bind(bone); break;
                    case "thigh.R": thighR.Bind(bone); break;
                    case "shin.R": shinR.Bind(bone); break;
                }
            }
        }

        public override bool TryGetGripPoints(out Vector3 pointA, out Vector3 pointB)
        {
            pointA = pointB = Vector3.zero;
            return false;
        }

        public override bool TryGetGripPoints(InteractionController holder, out Vector3 left, out Vector3 right)
        {
            left = right = Vector3.zero;
            if (!team || !holder) return false;
            CarryRole role = team.GetRole(holder);
            if (role == CarryRole.None) return false;

            if (role == CarryRole.Back)
            {
                // Left rescuer (-X): left hand holds survivor's draped left wrist, right hand supports waist.
                left = transform.TransformPoint(leftRescuerOuterHand);
                right = transform.TransformPoint(leftRescuerInnerHand);
            }
            else
            {
                // Right rescuer (+X): left hand supports waist, right hand holds survivor's draped right wrist.
                left = transform.TransformPoint(rightRescuerInnerHand);
                right = transform.TransformPoint(rightRescuerOuterHand);
            }
            return true;
        }

        private void LateUpdate()
        {
            if (!team || !visual) return;
            bool supported = team.Holders.Count == 2;
            // Once released, a repeated animation sample is not a procedural write to undo.
            if (!supported && drapeWeight <= .001f && IsDemo) return;
            drapeWeight = Mathf.MoveTowards(drapeWeight, supported ? 1f : 0f, Mathf.Min(Time.deltaTime, 0.05f) * blendSpeed);
            if (drapeWeight <= 0.001f)
            {
                spineMid.RestoreIfUnchanged();
                spineChest.RestoreIfUnchanged();
                neckBone.RestoreIfUnchanged();
                headBone.RestoreIfUnchanged();
                thighL.RestoreIfUnchanged();
                shinL.RestoreIfUnchanged();
                thighR.RestoreIfUnchanged();
                shinR.RestoreIfUnchanged();
                return;
            }

            float dt = Mathf.Min(Time.deltaTime, 0.05f);
            float speed = team.GroupVelocity.magnitude;
            walkCycle = Mathf.Repeat(walkCycle + (0.6f + speed * 4.5f) * dt, Mathf.PI * 2f);
            float walkFactor = Mathf.Clamp01(speed / 0.8f);

            // 1. Bounded tired forward slouch + gentle head droop (anti-accumulation SafeBoneSlot prevents spinning!).
            float breath = Mathf.Sin(walkCycle * 0.7f) * 1.8f;
            spineMid.ApplyWorldAngle(-(tiredForwardSlouchDegrees * 0.45f + breath * 0.4f) * drapeWeight, transform.right);
            spineChest.ApplyWorldAngle(-(tiredForwardSlouchDegrees * 0.55f + breath * 0.6f) * drapeWeight, transform.right);
            neckBone.ApplyWorldAngle(-(headDroopDegrees * 0.55f + Mathf.Sin(walkCycle) * 2.5f * walkFactor) * drapeWeight, transform.right);
            headBone.ApplyWorldAngle(-(headDroopDegrees * 0.45f) * drapeWeight, transform.right);

            // 2. Drape Badak's arms over Left (Back, -X) and Right (Front, +X) rescuers' shoulders.
            Vector3 leftDrapeTarget = transform.TransformPoint(leftRescuerOuterHand + new Vector3(-0.04f, 0.04f, 0.02f));
            Vector3 rightDrapeTarget = transform.TransformPoint(rightRescuerOuterHand + new Vector3(0.04f, 0.04f, 0.02f));

            if (upperArmL && forearmL && handL)
            {
                Vector3 goalL = Vector3.Lerp(handL.position, leftDrapeTarget, drapeWeight);
                Vector3 bendL = transform.up * 0.95f - transform.right * 0.55f - transform.forward * 0.15f;
                CharacterModelAnimatorMirror.SolveContact(upperArmL, forearmL, handL, goalL, null, 0f, bendL);
            }
            if (upperArmR && forearmR && handR)
            {
                Vector3 goalR = Vector3.Lerp(handR.position, rightDrapeTarget, drapeWeight);
                Vector3 bendR = transform.up * 0.95f + transform.right * 0.55f - transform.forward * 0.15f;
                CharacterModelAnimatorMirror.SolveContact(upperArmR, forearmR, handR, goalR, null, 0f, bendR);
            }

            // 3. Soft trailing / hobbling legs synced with team movement (also anti-accumulating).
            float strideA = Mathf.Sin(walkCycle) * limpLegSwingDegrees * walkFactor;
            float strideB = -strideA;
            float idleHang = kneeBendDegrees * (1f - 0.35f * walkFactor);
            thighL.ApplyWorldAngle((-10f + strideA) * drapeWeight, transform.right);
            shinL.ApplyWorldAngle((idleHang + Mathf.Max(0f, -strideA) * 0.5f) * drapeWeight, transform.right);
            thighR.ApplyWorldAngle((-10f + strideB) * drapeWeight, transform.right);
            shinR.ApplyWorldAngle((idleHang + Mathf.Max(0f, -strideB) * 0.5f) * drapeWeight, transform.right);
        }
    }
}
