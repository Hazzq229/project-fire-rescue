using System.Collections;
using HGame.Objects;
using UnityEngine;

namespace HPlayer
{
    [RequireComponent(typeof(Rigidbody), typeof(LocalPlayerInput))]
    [AddComponentMenu("TA/Adaptive Animation/Object Interaction Controller")]
    public class DoorInteractionController : MonoBehaviour
    {
        [SerializeField] private Animator animator;
        [SerializeField] private ThirdPersonPlayerController playerController;
        [SerializeField] private InteractionController interactionController;
        [SerializeField, Min(0.05f)] private float interactionDistance = 0.45f;
        private LocalPlayerInput localInput;
        [SerializeField] private string idleStatePath = "Base Layer.Idle 0";
        [SerializeField, Min(1f)] private float maxActionSeconds = 8f;
        [SerializeField, Min(.05f)] private float alignmentDuration = .2f;
        public const string InteractionState = "ObjectInteraction";

        public bool IsInteractingWithDoor { get; private set; }
        // Alias bagi pengguna kode versi lama: true juga ketika menutup.
        public bool IsOpeningDoor => IsInteractingWithDoor;
        // Legacy class/serialized references are retained for all existing door scenes.
        public bool IsInteractingWithObject => IsInteractingWithDoor;
        public ObjectInteractionTarget ActiveTarget => activeDoor;
        public string ActiveAnimationName { get; private set; }
        private Rigidbody body;
        private CapsuleCollider capsule;
        private ObjectInteractionTarget activeDoor;
        private Transform selectedPoint;
        private bool entered, contactReceived, requested, stateExited, walkReleased;
        private static readonly int WalkingState = Animator.StringToHash("Base Layer.Walking");
        private static readonly int IsWalking = Animator.StringToHash("isWalking");
        private float startedAt, requestedAt;
        private Coroutine alignRoutine;
        private TA.AdaptiveAnimation.AdaptiveDoorReach demoReach;
        private int activeStateHash, activeTriggerHash;
        internal bool UseGameplayDoorTiming => interactionController && interactionController.UseGameplayTiming && !demoReach;
        internal bool UsesAdaptiveDoorReach => demoReach;
        private bool QuickDoor => activeDoor is DoorInteractable && !demoReach && interactionController.UseGameplayTiming;

        private void Awake()
        {
            body = GetComponent<Rigidbody>();
            capsule = GetComponent<CapsuleCollider>();
            localInput = GetComponent<LocalPlayerInput>();
            if (!playerController) playerController = GetComponent<ThirdPersonPlayerController>();
            if (!interactionController) interactionController = GetComponent<InteractionController>();
            if (!animator) animator = GetComponentInChildren<Animator>();
            // Resolve the demo controller before SurvivorCarryAnimation wraps it in Awake.
            var demo = FindFirstObjectByType<TA.AdaptiveAnimation.DemoDoorBindings>();
            if (demo) demo.Bind(animator);
        }

        private void Update()
        {
            if (IsInteractingWithDoor)
            {
                if (!activeDoor || !activeDoor.isActiveAndEnabled || !animator ||
                    !animator.isActiveAndEnabled || !interactionController ||
                    !interactionController.isActiveAndEnabled || !playerController ||
                    !playerController.isActiveAndEnabled)
                {
                    CancelAction("Door: referensi atau komponen dinonaktifkan.");
                    return;
                }
                // Cancel the demo's return to its stationary closing anchor on the first move input.
                if (walkReleased && demoReach && alignRoutine != null && playerController.RequestedMove.sqrMagnitude > .001f)
                {
                    StopCoroutine(alignRoutine);
                    alignRoutine = null;
                }
                // Blend out of the push as soon as locomotion actually starts, even mid-swing.
                bool walkingThrough = walkReleased && !stateExited && alignRoutine == null && animator.GetBool(IsWalking);
                if (walkingThrough && !animator.IsInTransition(0) &&
                    animator.GetCurrentAnimatorStateInfo(0).fullPathHash == activeStateHash &&
                    animator.HasState(0, WalkingState))
                    animator.CrossFadeInFixedTime(WalkingState, .1f, 0);

                if ((QuickDoor || walkingThrough) && contactReceived && !stateExited && !activeDoor.IsMoving)
                {
                    if (!walkingThrough && animator.HasState(0, Animator.StringToHash(idleStatePath)))
                        animator.CrossFadeInFixedTime(idleStatePath, .08f, 0);
                    FinishAction();
                }
                else if (stateExited && !activeDoor.IsMoving) FinishAction();
                else if (requested && !entered && Time.time - requestedAt > (QuickDoor ? 1f : 1.5f))
                    CancelAction("Door: state tidak masuk. Periksa Trigger, transition dan Behaviour.");
                else if (Time.time - startedAt > (QuickDoor ? 1.8f : maxActionSeconds))
                    CancelAction("Door: aksi terlalu lama. Periksa transition keluar dan durasi pintu.");
                return;
            }
            if (localInput && localInput.ObjectInteractPressed)
                TryInteract();
        }

        public void TryInteract()
        {
            if (!isActiveAndEnabled || IsInteractingWithDoor) return;
            if (!animator || !animator.runtimeAnimatorController || !animator.isActiveAndEnabled ||
                !playerController || !playerController.isActiveAndEnabled ||
                !interactionController || !interactionController.isActiveAndEnabled)
            {
                Debug.LogWarning("Door: isi Animator, Player Controller dan Interaction Controller.", this);
                return;
            }
            if (interactionController.IsPickingUp || interactionController.ExternalInteractionLocked || body.isKinematic) return;
            var held = interactionController.HeldObject;
            bool gameplay = UseGameplayDoorTiming;
            if (held && !gameplay) return;
            if (held && (!held.SupportsStableSingleCarry || held is TA.AdaptiveAnimation.CooperativeCarryObject ||
                         held is TA.AdaptiveAnimation.CooperativeHoseGrip))
            {
                interactionController.PlayBlockedFeedback();
                return;
            }

            ObjectInteractionTarget nearest = null;
            var reachLayer = held ? null : GetComponent<TA.AdaptiveAnimation.AdaptiveDoorReach>();
            Transform pointFound = null;
            float best = float.PositiveInfinity;
            foreach (var door in ObjectInteractionTarget.ActiveTargets)
            {
                if (!door || !door.Available || (held && !(door is DoorInteractable))) continue;
                for (int side = 0; side < door.InteractionPointCount; side++)
                {
                    bool front = side == 0;
                    var hingedDoor = door as DoorInteractable;
                    Transform point = held && hingedDoor ? hingedDoor.GetCarryPoint(front) : door.GetInteractionPoint(side);
                    bool adaptiveDoor = hingedDoor && reachLayer;
                    float heightLimit = hingedDoor && gameplay ? .5f : adaptiveDoor ? .45f : .25f;
                    if (!point || Mathf.Abs(point.position.y - body.position.y) > heightLimit) continue;
                    Vector3 delta = point.position - body.position;
                    delta.y = 0f;
                    float distance = delta.sqrMagnitude;
                    var lamp = door as LampInteractable;
                    float reach = hingedDoor ? hingedDoor.InteractionReach : lamp ? lamp.InteractionReach : interactionDistance;
                    if (hingedDoor) distance = hingedDoor.SelectionDistanceSquared(body.position, side, point);
                    if (distance > reach * reach) continue;
                    // An open leaf may be farther away than the neighbouring closed leaf.
                    // Keep the original distance gate and rank by the intended doorway too.
                    if (adaptiveDoor && hingedDoor.IsOpen)
                    {
                        var closedPoint = hingedDoor.transform.Find(front ? "ClosedFrontPoint" : "ClosedBackPoint");
                        if (closedPoint)
                            distance = Mathf.Min(distance, Vector3.ProjectOnPlane(closedPoint.position - body.position, Vector3.up).sqrMagnitude);
                    }
                    if (distance > best) continue;
                    // Rank only reachable targets. A failed plan keeps the previous candidate intact.
                    if (adaptiveDoor)
                    {
                        if (!reachLayer.Plan(hingedDoor, point, ApproachBlocked)) continue;
                    }
                    else
                    {
                        bool blocked = hingedDoor && hingedDoor.TryGetClosingWaypoint(body.position, out var waypoint, held)
                            ? ApproachBlocked(body.position, waypoint, door) || ApproachBlocked(waypoint, point.position, door)
                            : ApproachBlocked(body.position, point.position, door);
                        if (blocked) continue;
                    }
                    best = distance;
                    nearest = door;
                    pointFound = point;
                }
            }
            if (!nearest) return;
            bool wantsOpen = !nearest.ActiveState;
            if (held)
            {
                // A solo carrier keeps both hands on the load. Moving leaves remain unavailable
                // after the reservation is released, even if this player is disabled mid-swing.
                if (!nearest.TryReserve(this, wantsOpen)) return;
                try { nearest.PerformReservedAction(this); }
                finally { nearest.Release(this); }
                return;
            }
            const string animationName = InteractionState;
            int stateHash = Animator.StringToHash("Base Layer." + animationName);
            int triggerHash = Animator.StringToHash(animationName);
            bool triggerFound = false;
            foreach (var p in animator.parameters)
                if (p.nameHash == triggerHash && p.type == AnimatorControllerParameterType.Trigger)
                    triggerFound = true;
            if (!triggerFound || !animator.HasState(0, stateHash) ||
                !animator.GetComponent<DoorAnimationEvents>())
            {
                Debug.LogWarning("Door: perlu state Base Layer." + animationName +
                    ", Trigger " + animationName + ", serta DoorAnimationEvents pada Animator.", this);
                return;
            }
            if (animator.GetCurrentAnimatorStateInfo(0).fullPathHash == stateHash) return;
            if (!nearest.TryReserve(this, wantsOpen)) return;
            demoReach = nearest is DoorInteractable ? reachLayer : null;
            if (demoReach) demoReach.SetReaching(true);
            activeDoor = nearest;
            ActiveAnimationName = animationName;
            selectedPoint = pointFound;
            activeStateHash = stateHash;
            activeTriggerHash = triggerHash;
            IsInteractingWithDoor = true;
            entered = contactReceived = requested = stateExited = false;
            startedAt = Time.time;
            interactionController.ExternalInteractionLocked = true;
            playerController.SetMovementLocked(true);
            alignRoutine = StartCoroutine(AlignAndStart());
        }

        private bool ApproachBlocked(Vector3 from, Vector3 to, ObjectInteractionTarget target)
        {
            to.y = from.y;
            Vector3 delta = to - from;
            if (delta.magnitude <= .01f) return false;
            bool checkLeaf = target is DoorInteractable door && door.SideStepClose && !interactionController.HeldObject;
            if (capsule)
            {
                Vector3 scale = capsule.transform.lossyScale;
                float radius = capsule.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
                float halfSegment = Mathf.Max(0f, capsule.height * Mathf.Abs(scale.y) * .5f - radius);
                Vector3 center = from + capsule.transform.TransformVector(capsule.center);
                foreach (var hit in Physics.CapsuleCastAll(center + Vector3.up * halfSegment,
                    center - Vector3.up * halfSegment, radius, delta.normalized, delta.magnitude, ~0, QueryTriggerInteraction.Ignore))
                {
                    if (hit.collider.transform.IsChildOf(transform)) continue;
                    if (interactionController.HeldObject &&
                        hit.collider.transform.IsChildOf(interactionController.HeldObject.transform)) continue;
                    // Starting flush against a leaf can report a zero-distance overlap while moving away.
                    if (target is DoorInteractable && hit.collider.transform.IsChildOf(target.transform)
                        && (!checkLeaf || hit.distance <= .0001f)) continue;
                    if (Vector3.Dot(hit.normal, delta.normalized) < -.01f) return true;
                }
            }
            // Also detect thin walls touching the starting capsule.
            foreach (var hit in Physics.RaycastAll(from + Vector3.up * .3f,
                delta.normalized, delta.magnitude, ~0, QueryTriggerInteraction.Ignore))
            {
                if (hit.collider.transform.IsChildOf(transform)) continue;
                if (interactionController.HeldObject &&
                    hit.collider.transform.IsChildOf(interactionController.HeldObject.transform)) continue;
                if (!checkLeaf && target is DoorInteractable && hit.collider.transform.IsChildOf(target.transform)) continue;
                return true;
            }
            return false;
        }

        private IEnumerator AlignAndStart()
        {
            yield return new WaitForFixedUpdate();
            if (!activeDoor || !selectedPoint)
            {
                alignRoutine = null;
                FinishAction();
                yield break;
            }
            if (demoReach)
            {
                yield return demoReach.AlignAndReach(RequestAnimation);
                alignRoutine = null;
                yield break;
            }
            Vector3 destination = selectedPoint.position;
            destination.y = body.position.y;
            // Snapshot posisi/rotasi sebelum engsel mulai bergerak.
            // Player tidak mengikuti InteractionPoint yang berputar bersama engsel.
            Vector3 forward = selectedPoint.forward;
            forward.y = 0f;
            Vector3 start = body.position;
            Quaternion rotation = body.rotation;
            Quaternion target = forward.sqrMagnitude > .001f ? Quaternion.LookRotation(forward) : rotation;
            var hingedDoor = activeDoor as DoorInteractable;
            Vector3 waypoint;
            Vector3[] path = hingedDoor && hingedDoor.TryGetClosingWaypoint(start, out waypoint)
                ? new[] { waypoint, destination } : new[] { destination };
            foreach (var position in path)
            {
                start = body.position;
                rotation = body.rotation;
                if (QuickDoor && Vector3.Distance(start, position) <= .04f && Quaternion.Angle(rotation, target) <= 6f)
                    continue;
                float duration = QuickDoor ? Mathf.Min(.06f, alignmentDuration) : alignmentDuration;
                for (float elapsed = 0f; elapsed < duration; elapsed += Time.fixedDeltaTime)
                {
                    float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((elapsed + Time.fixedDeltaTime) / duration));
                    body.MovePosition(Vector3.Lerp(start, position, t));
                    body.MoveRotation(Quaternion.Slerp(rotation, target, t));
                    yield return new WaitForFixedUpdate();
                }
            }
            RequestAnimation();
            alignRoutine = null;
        }

        private void RequestAnimation()
        {
            requested = true;
            requestedAt = Time.time;
            animator.ResetTrigger(activeTriggerHash);
            animator.SetTrigger(activeTriggerHash);
        }

        public void StateEntered(int stateHash)
        {
            if (IsInteractingWithDoor && requested && stateHash == activeStateHash) entered = true;
        }

        public void ActAtContact()
        {
            if (!IsInteractingWithDoor || !entered || stateExited || contactReceived) return;
            contactReceived = true;
            if (!activeDoor || !activeDoor.PerformReservedAction(this))
                Debug.LogWarning("Object contact diterima tetapi aksi objek ditolak.", this);
            else if ((QuickDoor || demoReach) && !activeDoor.ActiveState)
            {
                // IsOpen changes only at the end of the swing. Keep the interaction reserved.
                walkReleased = true;
                playerController.SetMovementLocked(false);
            }
        }

        public void StateExited(int stateHash)
        {
            if (!IsInteractingWithDoor || !entered || stateHash != activeStateHash) return;
            stateExited = true;
            if (!contactReceived)
                Debug.LogWarning("Animasi interaksi selesai tanpa Object_Contact. Periksa event clip.", this);
            // Keep the reservation until both the animation and the swing have finished.
            if (!activeDoor || !activeDoor.IsMoving) FinishAction();
        }

        private void CancelAction(string reason)
        {
            Debug.LogWarning(reason, this);
            if (animator && animator.runtimeAnimatorController && animator.isActiveAndEnabled &&
                animator.HasState(0, Animator.StringToHash(idleStatePath)))
                animator.CrossFadeInFixedTime(idleStatePath, 0.1f, 0);
            FinishAction();
        }

        private void FinishAction()
        {
            if (!IsInteractingWithDoor) return;
            IsInteractingWithDoor = false;
            if (alignRoutine != null) StopCoroutine(alignRoutine);
            alignRoutine = null;
            if (activeDoor) activeDoor.Release(this);
            activeDoor = null;
            if (demoReach) demoReach.SetReaching(false);
            demoReach = null;
            ActiveAnimationName = null;
            selectedPoint = null;
            if (interactionController) interactionController.ExternalInteractionLocked = false;
            if (playerController && !walkReleased) playerController.SetMovementLocked(false);
            walkReleased = false;
            if (animator && animator.runtimeAnimatorController) animator.ResetTrigger(activeTriggerHash);
            entered = requested = stateExited = false;
        }

        private void OnDisable() => FinishAction();
    }
}
