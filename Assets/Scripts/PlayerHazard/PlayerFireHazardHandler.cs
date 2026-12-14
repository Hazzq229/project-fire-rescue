using System;
using System.Collections.Generic;
using System.Reflection;
using HInteractions;
using HPlayer;
using TA.AdaptiveAnimation;
using UnityEngine;

namespace DisasterSquad.PlayerHazard
{
    public enum PlayerFireHazardState
    {
        Normal = 0,
        RecheckCooldown = 1,
        Recovering = 2,
        Respawning = 3
    }

    /// <summary>
    /// Standalone modular fire hazard handler for Player prefabs (P1 & P2):
    /// - Detects active Fire (both Trigger and solid FireBarrierCollider) and burning CombustObjects (Ignited/Burning)
    ///   strictly via the root body CapsuleCollider, plus burning objects held by the player (HeldObject).
    /// - Single-hit Minecraft-style damage (no DOT, no knockback), forcing drop of single-player and 2-player co-op
    ///   carries/hoses (propagating shared held-burning-object hits to co-op partners) and safely clearing
    ///   mid-pickup/placement/door locks.
    /// - Configurable millisecond recheck delay loop while touching fire/burning objects, and gradual -1 hit recovery outside.
    /// - On max hits (default 4), enters a 3-second dead/respawning state with world-space countdown at the player's
    ///   initial spawn point, then teleports back without destroying the player or granting post-respawn invulnerability.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CapsuleCollider), typeof(Rigidbody))]
    [AddComponentMenu("Disaster Squad/Player Hazard/Player Fire Hazard Handler")]
    public sealed class PlayerFireHazardHandler : MonoBehaviour
    {
        private static readonly FieldInfo CombustStateField =
            typeof(CombustObject).GetField("state", BindingFlags.Instance | BindingFlags.NonPublic);

        [Header("References (Auto-Resolved If Null)")]
        [SerializeField] private CapsuleCollider bodyCollider;
        [SerializeField] private Rigidbody playerRigidbody;
        [SerializeField] private ThirdPersonPlayerController playerController;
        [SerializeField] private InteractionController interactionController;
        [SerializeField] private DoorInteractionController doorInteractionController;
        [SerializeField] private PlayerDamageVisualFeedback visualFeedback;
        [SerializeField] private SpawnRespawnCountdownUI respawnCountdownUI;

        [Tooltip("Optional explicit respawn point override. When null, captures the player's initial spawn transform in Start().")]
        [SerializeField] private Transform customSpawnPoint;

        [Header("Fire Detection (Body Capsule Only)")]
        [SerializeField] private LayerMask fireLayerMask = ~0;
        [SerializeField, Range(0f, 0.25f)] private float contactPadding = 0.05f;
        [SerializeField, Range(0.001f, 1f)] private float minActiveFireIntensity = 0.05f;
        [SerializeField] private bool checkLineOfSight = true;
        [SerializeField] private LayerMask lineOfSightObstacleMask = ~0;

        [Header("Burning Object Detection (CombustObject)")]
        [Tooltip("Detect body capsule contact with CombustObjects that are currently on fire.")]
        [SerializeField] private bool detectTouchingBurningObjects = true;

        [Tooltip("Detect when the player is holding (HeldObject) a CombustObject or object with active Fire.")]
        [SerializeField] private bool detectBurningHeldObject = true;

        [Tooltip("Optional: also trigger hit immediately when starting to pick up a burning object before Pickup_Grab completes.")]
        [SerializeField] private bool detectBurningPendingPickup;

        [Tooltip("Treat CombustObject.ObjectState.Ignited as an active fire hazard.")]
        [SerializeField] private bool damageOnIgnitedObjects = true;

        [Tooltip("Treat CombustObject.ObjectState.Burning as an active fire hazard (VFX fire still attached until Extinguised).")]
        [SerializeField] private bool damageOnBurningObjects = true;

        [Tooltip("When 2 players carry a burning cooperative object together, both holders receive the hit and drop it.")]
        [SerializeField] private bool propagateHeldBurningHitToCoopPartners = true;

        [Header("Damage & Recovery")]
        [SerializeField, Range(1, 20)] private int maxFireHits = 4;
        [SerializeField, Min(0)] private int damageRecheckDelayMs = 600;
        [SerializeField, Min(0.1f)] private float healIntervalSeconds = 4f;

        [Header("Respawn")]
        [SerializeField, Min(0f)] private float respawnDelaySeconds = 3f;
        [SerializeField, Range(0f, 5f)] private float countdownHeightOffset = 1.9f;

        [Header("Debug")]
        [SerializeField] private bool drawDetectionGizmos;

        private Collider[] _overlapBuffer = new Collider[32];
        private readonly RaycastHit[] _losHits = new RaycastHit[16];
        private readonly List<InteractionController> _holdersSnapshot = new List<InteractionController>(4);
        private readonly List<PlayerFireHazardHandler> _sharedHazardPartners = new List<PlayerFireHazardHandler>(4);
        private bool _isProcessingHit;

        private Collider _handTriggerCollider;
        private PlayerFireHazardState _state = PlayerFireHazardState.Normal;
        private int _currentFireHits;
        private float _recheckRemainingSeconds;
        private float _healRemainingSeconds;
        private float _respawnRemainingSeconds;
        private int _lastCountdownSecond;

        private Vector3 _initialSpawnPosition;
        private Quaternion _initialSpawnRotation = Quaternion.identity;
        private bool _spawnCaptured;

        private bool _wasDoorEnabled;
        private bool _wasInteractionEnabled;
        private bool _wasMovementEnabled;
        private bool _wasBodyColliderEnabled;
        private bool _wasHandColliderEnabled;
        private bool _savedIsKinematic;
        private CollisionDetectionMode _savedCollisionMode;

        public event Action<int, Fire> OnFireHit;
        public event Action<int, CombustObject> OnBurningObjectHit;
        public event Action<int, int> OnDamageCountChanged;
        public event Action OnPlayerDied;
        public event Action<int> OnRespawnCountdownChanged;
        public event Action OnPlayerRespawned;

        public int CurrentFireHits => _currentFireHits;
        public int MaxFireHits => maxFireHits;
        public PlayerFireHazardState State => _state;
        public bool IsDead => _state == PlayerFireHazardState.Respawning;
        public bool IsInRecheckCooldown => _state == PlayerFireHazardState.RecheckCooldown;
        public float RecheckRemainingSeconds => _recheckRemainingSeconds;
        public float HealRemainingSeconds => _healRemainingSeconds;
        public float RespawnRemainingSeconds => _respawnRemainingSeconds;
        public Vector3 InitialSpawnPosition => _initialSpawnPosition;
        public Quaternion InitialSpawnRotation => _initialSpawnRotation;
        public Vector3 EffectiveSpawnPosition => customSpawnPoint != null ? customSpawnPoint.position : _initialSpawnPosition;
        public Quaternion EffectiveSpawnRotation => customSpawnPoint != null ? customSpawnPoint.rotation : _initialSpawnRotation;

        private void Awake()
        {
            ResolveComponents();
        }

        private void Start()
        {
            if (!_spawnCaptured)
            {
                CaptureInitialSpawnPoint();
            }
        }

        private void OnValidate()
        {
            contactPadding = Mathf.Clamp(contactPadding, 0f, 0.25f);
            minActiveFireIntensity = Mathf.Clamp(minActiveFireIntensity, 0.001f, 1f);
            maxFireHits = Mathf.Max(1, maxFireHits);
            damageRecheckDelayMs = Mathf.Max(0, damageRecheckDelayMs);
            healIntervalSeconds = Mathf.Max(0.1f, healIntervalSeconds);
            respawnDelaySeconds = Mathf.Max(0f, respawnDelaySeconds);
            countdownHeightOffset = Mathf.Clamp(countdownHeightOffset, 0f, 5f);
        }

        private void OnDisable()
        {
            respawnCountdownUI?.Hide();
        }

        private void FixedUpdate()
        {
            if (!_spawnCaptured)
            {
                CaptureInitialSpawnPoint();
            }

            float dt = Time.fixedDeltaTime;

            switch (_state)
            {
                case PlayerFireHazardState.Normal:
                    if (IsTouchingActiveHazard(out Fire normalFire, out CombustObject normalCombust, out bool normalHeld))
                    {
                        HandleHazardHit(normalFire, normalCombust, normalHeld);
                    }
                    break;

                case PlayerFireHazardState.RecheckCooldown:
                    _recheckRemainingSeconds -= dt;
                    if (_recheckRemainingSeconds <= 0f)
                    {
                        _recheckRemainingSeconds = 0f;
                        if (IsTouchingActiveHazard(out Fire recheckFire, out CombustObject recheckCombust, out bool recheckHeld))
                        {
                            HandleHazardHit(recheckFire, recheckCombust, recheckHeld);
                        }
                        else if (_currentFireHits > 0)
                        {
                            _state = PlayerFireHazardState.Recovering;
                            _healRemainingSeconds = healIntervalSeconds;
                        }
                        else
                        {
                            _state = PlayerFireHazardState.Normal;
                        }
                    }
                    break;

                case PlayerFireHazardState.Recovering:
                    if (IsTouchingActiveHazard(out Fire recoveryFire, out CombustObject recoveryCombust, out bool recoveryHeld))
                    {
                        HandleHazardHit(recoveryFire, recoveryCombust, recoveryHeld);
                        break;
                    }

                    _healRemainingSeconds -= dt;
                    if (_healRemainingSeconds <= 0f)
                    {
                        _currentFireHits = Mathf.Max(0, _currentFireHits - 1);
                        OnDamageCountChanged?.Invoke(_currentFireHits, maxFireHits);

                        if (_currentFireHits <= 0)
                        {
                            _currentFireHits = 0;
                            _healRemainingSeconds = 0f;
                            _state = PlayerFireHazardState.Normal;
                        }
                        else
                        {
                            _healRemainingSeconds = healIntervalSeconds;
                        }
                    }
                    break;

                case PlayerFireHazardState.Respawning:
                    _respawnRemainingSeconds -= dt;
                    if (_respawnRemainingSeconds > 0f)
                    {
                        int sec = Mathf.Max(1, Mathf.CeilToInt(_respawnRemainingSeconds));
                        if (sec != _lastCountdownSecond)
                        {
                            _lastCountdownSecond = sec;
                            respawnCountdownUI?.SetSeconds(sec);
                            OnRespawnCountdownChanged?.Invoke(sec);
                        }
                    }
                    else
                    {
                        CompleteRespawn();
                    }
                    break;
            }
        }

        public void SetSpawnPoint(Vector3 position, Quaternion rotation)
        {
            _initialSpawnPosition = position;
            _initialSpawnRotation = rotation;
            _spawnCaptured = true;
        }

        public void CaptureCurrentTransformAsSpawnPoint()
        {
            _initialSpawnPosition = transform.position;
            _initialSpawnRotation = transform.rotation;
            _spawnCaptured = true;
        }

        public void ResetHazardState()
        {
            if (_state == PlayerFireHazardState.Respawning)
            {
                CompleteRespawn();
                return;
            }

            bool hitsChanged = _currentFireHits != 0;
            _currentFireHits = 0;
            _recheckRemainingSeconds = 0f;
            _healRemainingSeconds = 0f;
            _respawnRemainingSeconds = 0f;
            _lastCountdownSecond = 0;
            _state = PlayerFireHazardState.Normal;
            respawnCountdownUI?.Hide();

            if (hitsChanged)
            {
                OnDamageCountChanged?.Invoke(0, maxFireHits);
            }
        }

        /// <summary>
        /// Reads CombustObject.state without modifying CombustObject.cs.
        /// </summary>
        public static bool TryGetCombustObjectState(CombustObject combust, out CombustObject.ObjectState state)
        {
            state = CombustObject.ObjectState.Normal;
            if (combust == null || CombustStateField == null) return false;
            state = (CombustObject.ObjectState)CombustStateField.GetValue(combust);
            return true;
        }

        /// <summary>
        /// Checks whether the player's root body CapsuleCollider currently touches or overlaps any active Fire
        /// (both Trigger Fire colliders and solid FireBarrierCollider children).
        /// </summary>
        public bool IsTouchingActiveFire(out Fire activeFire)
        {
            return IsTouchingActiveHazard(out activeFire, out _, out _) && activeFire != null;
        }

        /// <summary>
        /// Checks whether the player is currently exposed to any active fire hazard:
        /// 1) Holding a burning object (HeldObject with active CombustObject or Fire),
        /// 2) Optionally starting pickup of a burning object (PendingPickupObject), or
        /// 3) Body CapsuleCollider touching an active Fire or burning CombustObject.
        /// </summary>
        public bool IsTouchingActiveHazard(out Fire activeFire, out CombustObject activeCombust, out bool isFromHeldObject)
        {
            activeFire = null;
            activeCombust = null;
            isFromHeldObject = false;

            if (detectBurningHeldObject && interactionController != null && interactionController.HeldObject != null)
            {
                if (TryFindActiveHazardOnTransform(interactionController.HeldObject.transform, out activeFire, out activeCombust))
                {
                    isFromHeldObject = true;
                    return true;
                }
            }

            if (detectBurningPendingPickup && interactionController != null && interactionController.PendingPickupObject != null)
            {
                if (TryFindActiveHazardOnTransform(interactionController.PendingPickupObject.transform, out activeFire, out activeCombust))
                {
                    return true;
                }
            }

            if (bodyCollider == null || !bodyCollider.enabled || !bodyCollider.gameObject.activeInHierarchy)
            {
                return false;
            }

            ComputeBodyCapsule(out Vector3 point0, out Vector3 point1, out float queryRadius, out Vector3 worldCenter);

            int hitCount = Physics.OverlapCapsuleNonAlloc(
                point0,
                point1,
                queryRadius,
                _overlapBuffer,
                fireLayerMask,
                QueryTriggerInteraction.Collide);

            if (hitCount == _overlapBuffer.Length && _overlapBuffer.Length < 128)
            {
                _overlapBuffer = new Collider[Mathf.Min(128, _overlapBuffer.Length * 2)];
                hitCount = Physics.OverlapCapsuleNonAlloc(
                    point0,
                    point1,
                    queryRadius,
                    _overlapBuffer,
                    fireLayerMask,
                    QueryTriggerInteraction.Collide);
            }

            for (int i = 0; i < hitCount; i++)
            {
                Collider col = _overlapBuffer[i];
                if (col == null || !col.enabled || col.transform.IsChildOf(transform)) continue;

                Fire fire = col.GetComponentInParent<Fire>();
                if (IsFireActive(fire))
                {
                    if (!checkLineOfSight || HasLineOfSightToTarget(col, fire.transform, worldCenter, point0, point1))
                    {
                        activeFire = fire;
                        CombustObject parentCombust = col.GetComponentInParent<CombustObject>();
                        if (IsCombustObjectActive(parentCombust)) activeCombust = parentCombust;
                        return true;
                    }
                }

                if (detectTouchingBurningObjects)
                {
                    CombustObject combust = col.GetComponentInParent<CombustObject>();
                    if (IsCombustObjectActive(combust))
                    {
                        if (!checkLineOfSight || HasLineOfSightToTarget(col, combust.transform, worldCenter, point0, point1))
                        {
                            activeCombust = combust;
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private bool CanReceiveHazardHitNow()
        {
            return isActiveAndEnabled &&
                   !_isProcessingHit &&
                   (_state == PlayerFireHazardState.Normal || _state == PlayerFireHazardState.Recovering);
        }

        private void TryApplySharedBurningHeldHit(Fire sourceFire, CombustObject sourceCombust)
        {
            if (!CanReceiveHazardHitNow()) return;
            HandleHazardHit(sourceFire, sourceCombust, isFromHeldObject: false);
        }

        private void HandleHazardHit(Fire sourceFire, CombustObject sourceCombust, bool isFromHeldObject)
        {
            if (_isProcessingHit || _state == PlayerFireHazardState.Respawning) return;

            _isProcessingHit = true;
            List<PlayerFireHazardHandler> partnersToNotify = null;

            try
            {
                if (isFromHeldObject && propagateHeldBurningHitToCoopPartners)
                {
                    CollectSharedHeldCoopPartners();
                    if (_sharedHazardPartners.Count > 0)
                    {
                        partnersToNotify = new List<PlayerFireHazardHandler>(_sharedHazardPartners);
                        _sharedHazardPartners.Clear();
                    }
                }

                bool isLethal = _currentFireHits + 1 >= maxFireHits;

                // Capture component enabled states BEFORE force-drop may toggle controllers during mid-pickup cleanup.
                if (isLethal)
                {
                    CapturePreDeathComponentStates();
                }

                _currentFireHits++;
                _healRemainingSeconds = 0f;

                // Rule 1: Force-drop held items (single & 2-player co-op/hose) and abort mid-pickup/placement/door locks.
                ForceDropAllHeldAndAbortInteractions(isLethal);

                // Rule 2: Immediate visual/audio hit feedback + C# events.
                if (!isLethal)
                {
                    visualFeedback?.PlayHitFeedback();
                }

                OnFireHit?.Invoke(_currentFireHits, sourceFire);
                if (sourceCombust != null)
                {
                    OnBurningObjectHit?.Invoke(_currentFireHits, sourceCombust);
                }
                OnDamageCountChanged?.Invoke(_currentFireHits, maxFireHits);

                if (isLethal)
                {
                    EnterDeadState();
                }
                else
                {
                    _state = PlayerFireHazardState.RecheckCooldown;
                    _recheckRemainingSeconds = Mathf.Max(0f, damageRecheckDelayMs * 0.001f);
                }
            }
            finally
            {
                _isProcessingHit = false;
            }

            // Notify co-op partners who were holding the SAME burning object so both players take the hit.
            if (partnersToNotify != null)
            {
                for (int i = 0; i < partnersToNotify.Count; i++)
                {
                    PlayerFireHazardHandler partner = partnersToNotify[i];
                    if (partner != null && partner != this)
                    {
                        partner.TryApplySharedBurningHeldHit(sourceFire, sourceCombust);
                    }
                }
            }
        }

        private void CollectSharedHeldCoopPartners()
        {
            _sharedHazardPartners.Clear();
            if (interactionController == null || interactionController.HeldObject == null) return;

            Liftable held = interactionController.HeldObject;
            if (held is CooperativeHoseGrip hoseGrip && hoseGrip.Hose != null)
            {
                TryAddPartnerFromController(hoseGrip.Hose.FrontPlayer);
                TryAddPartnerFromController(hoseGrip.Hose.RearPlayer);
                return;
            }

            List<IObjectHolder> liveHolders = held.Holders;
            for (int i = 0; i < liveHolders.Count; i++)
            {
                if (liveHolders[i] is InteractionController ic)
                {
                    TryAddPartnerFromController(ic);
                }
            }
        }

        private void TryAddPartnerFromController(InteractionController controller)
        {
            if (controller == null || controller == interactionController) return;
            PlayerFireHazardHandler partner = controller.GetComponent<PlayerFireHazardHandler>();
            if (partner != null && partner != this && !_sharedHazardPartners.Contains(partner))
            {
                _sharedHazardPartners.Add(partner);
            }
        }

        private void ForceDropAllHeldAndAbortInteractions(bool isLethal)
        {
            if (interactionController != null)
            {
                Liftable held = interactionController.HeldObject;

                if (held is CooperativeHoseGrip hoseGrip)
                {
                    CooperativeFireHose hose = hoseGrip.Hose;
                    InteractionController front = hose != null ? hose.FrontPlayer : null;
                    InteractionController rear = hose != null ? hose.RearPlayer : null;

                    if (hose != null)
                    {
                        hose.ReleaseTeam();
                    }

                    if (interactionController.HeldObject != null)
                    {
                        interactionController.ReleaseHeldObject();
                    }

                    AbortPendingPickupOrPlacementIfNeeded(front, isLethal && front == interactionController);
                    if (rear != front)
                    {
                        AbortPendingPickupOrPlacementIfNeeded(rear, isLethal && rear == interactionController);
                    }
                }
                else if (held != null)
                {
                    _holdersSnapshot.Clear();
                    List<IObjectHolder> liveHolders = held.Holders;
                    for (int i = 0; i < liveHolders.Count; i++)
                    {
                        if (liveHolders[i] is InteractionController ic && ic != null && !_holdersSnapshot.Contains(ic))
                        {
                            _holdersSnapshot.Add(ic);
                        }
                    }

                    if (!_holdersSnapshot.Contains(interactionController))
                    {
                        _holdersSnapshot.Add(interactionController);
                    }

                    for (int i = 0; i < _holdersSnapshot.Count; i++)
                    {
                        InteractionController holder = _holdersSnapshot[i];
                        if (holder == null) continue;

                        bool keepDisabled = isLethal && holder == interactionController;
                        if (holder.IsPickingUp || holder.IsPlacingDown || holder.PendingPickupObject != null)
                        {
                            AbortPendingPickupOrPlacementIfNeeded(holder, keepDisabled);
                        }
                        else if (holder.HeldObject != null)
                        {
                            holder.ReleaseHeldObject();
                        }
                    }

                    _holdersSnapshot.Clear();
                }

                // Cover mid-pickup before Pickup_Grab (HeldObject is still null while PendingPickupObject is active).
                AbortPendingPickupOrPlacementIfNeeded(interactionController, isLethal);
            }

            // Cover in-progress door interaction alignment/reservation so the player is never left locked.
            if (!isLethal && doorInteractionController != null &&
                doorInteractionController.enabled && doorInteractionController.IsInteractingWithDoor)
            {
                doorInteractionController.enabled = false;
                doorInteractionController.enabled = true;
            }
        }

        private static void AbortPendingPickupOrPlacementIfNeeded(InteractionController controller, bool keepDisabled)
        {
            if (controller == null || !controller.enabled) return;
            if (!controller.IsPickingUp && !controller.IsPlacingDown && controller.PendingPickupObject == null) return;

            // InteractionController.OnDisable() invokes FinishPickup() -> EndInteraction() -> DropObject(),
            // cleanly clearing pickup/placement state and unlocking player movement without editing InteractionController.cs.
            controller.enabled = false;
            if (!keepDisabled)
            {
                controller.enabled = true;
            }
        }

        private void CapturePreDeathComponentStates()
        {
            _wasDoorEnabled = doorInteractionController != null && doorInteractionController.enabled;
            _wasInteractionEnabled = interactionController != null && interactionController.enabled;
            _wasMovementEnabled = playerController != null && playerController.enabled;
            _wasBodyColliderEnabled = bodyCollider != null && bodyCollider.enabled;
            _wasHandColliderEnabled = _handTriggerCollider != null && _handTriggerCollider.enabled;

            if (playerRigidbody != null)
            {
                _savedIsKinematic = playerRigidbody.isKinematic;
                _savedCollisionMode = playerRigidbody.collisionDetectionMode;
            }
        }

        private void EnterDeadState()
        {
            _state = PlayerFireHazardState.Respawning;
            _recheckRemainingSeconds = 0f;
            _healRemainingSeconds = 0f;

            visualFeedback?.PlayDeathFeedback();

            // Disable in strict order so OnDisable() cleanups never re-unlock movement prematurely:
            // DoorInteractionController -> InteractionController -> ThirdPersonPlayerController.
            if (doorInteractionController != null && doorInteractionController.enabled)
            {
                doorInteractionController.enabled = false;
            }

            if (interactionController != null && interactionController.enabled)
            {
                interactionController.enabled = false;
            }

            if (playerController != null && playerController.enabled)
            {
                playerController.enabled = false;
            }

            if (bodyCollider != null)
            {
                bodyCollider.enabled = false;
            }

            if (_handTriggerCollider != null)
            {
                _handTriggerCollider.enabled = false;
            }

            if (playerRigidbody != null)
            {
                if (!playerRigidbody.isKinematic)
                {
                    playerRigidbody.velocity = Vector3.zero;
                    playerRigidbody.angularVelocity = Vector3.zero;
                }

                // Unity 2022.3 PhysX warns if isKinematic=true is set while collisionDetectionMode is Continuous.
                playerRigidbody.collisionDetectionMode = CollisionDetectionMode.Discrete;
                playerRigidbody.isKinematic = true;
            }

            visualFeedback?.SetVisualsVisible(false);

            OnPlayerDied?.Invoke();

            if (respawnDelaySeconds <= 0f)
            {
                CompleteRespawn();
                return;
            }

            _respawnRemainingSeconds = respawnDelaySeconds;
            _lastCountdownSecond = Mathf.Max(1, Mathf.CeilToInt(_respawnRemainingSeconds));

            Vector3 countdownWorldPos = EffectiveSpawnPosition + Vector3.up * countdownHeightOffset;
            respawnCountdownUI?.Show(countdownWorldPos, _lastCountdownSecond);
            OnRespawnCountdownChanged?.Invoke(_lastCountdownSecond);
        }

        private void CompleteRespawn()
        {
            respawnCountdownUI?.Hide();

            Vector3 spawnPos = EffectiveSpawnPosition;
            Quaternion spawnRot = EffectiveSpawnRotation;

            // Mirror GameplayPlayerSpawner's exact teleport sequence so FreezePositionY never snaps Y back.
            if (playerRigidbody != null)
            {
                playerRigidbody.position = spawnPos;
                playerRigidbody.rotation = spawnRot;
            }

            transform.SetPositionAndRotation(spawnPos, spawnRot);
            Physics.SyncTransforms();

            if (playerRigidbody != null)
            {
                playerRigidbody.isKinematic = _savedIsKinematic;
                playerRigidbody.collisionDetectionMode = _savedCollisionMode;
                if (!playerRigidbody.isKinematic)
                {
                    playerRigidbody.velocity = Vector3.zero;
                    playerRigidbody.angularVelocity = Vector3.zero;
                }
                playerRigidbody.WakeUp();
            }

            // Reset state cleanly with ZERO post-respawn invulnerability.
            _currentFireHits = 0;
            _recheckRemainingSeconds = 0f;
            _healRemainingSeconds = 0f;
            _respawnRemainingSeconds = 0f;
            _lastCountdownSecond = 0;
            _state = PlayerFireHazardState.Normal;

            visualFeedback?.SetVisualsVisible(true);
            visualFeedback?.PlayRespawnFeedback(spawnPos);

            if (bodyCollider != null)
            {
                bodyCollider.enabled = _wasBodyColliderEnabled;
            }

            if (_handTriggerCollider != null)
            {
                _handTriggerCollider.enabled = _wasHandColliderEnabled;
            }

            if (playerController != null)
            {
                playerController.enabled = _wasMovementEnabled;
            }

            if (interactionController != null)
            {
                interactionController.enabled = _wasInteractionEnabled;
            }

            if (doorInteractionController != null)
            {
                doorInteractionController.enabled = _wasDoorEnabled;
            }

            OnRespawnCountdownChanged?.Invoke(0);
            OnDamageCountChanged?.Invoke(0, maxFireHits);
            OnPlayerRespawned?.Invoke();
        }

        private bool IsFireActive(Fire fire)
        {
            return fire != null &&
                   fire.isActiveAndEnabled &&
                   fire.GetIntensity() > minActiveFireIntensity;
        }

        private bool IsCombustObjectActive(CombustObject combust)
        {
            if (combust == null || !combust.isActiveAndEnabled) return false;
            if (!TryGetCombustObjectState(combust, out CombustObject.ObjectState state)) return false;

            return (state == CombustObject.ObjectState.Ignited && damageOnIgnitedObjects) ||
                   (state == CombustObject.ObjectState.Burning && damageOnBurningObjects);
        }

        private bool TryFindActiveHazardOnTransform(Transform root, out Fire activeFire, out CombustObject activeCombust)
        {
            activeFire = null;
            activeCombust = null;
            if (root == null) return false;

            CombustObject combust = root.GetComponentInParent<CombustObject>();
            if (!IsCombustObjectActive(combust))
            {
                CombustObject[] childCombusts = root.GetComponentsInChildren<CombustObject>(false);
                for (int i = 0; i < childCombusts.Length; i++)
                {
                    if (IsCombustObjectActive(childCombusts[i]))
                    {
                        combust = childCombusts[i];
                        break;
                    }
                }
            }

            if (IsCombustObjectActive(combust))
            {
                activeCombust = combust;
            }

            Fire fire = root.GetComponentInParent<Fire>();
            if (!IsFireActive(fire))
            {
                Fire[] childFires = root.GetComponentsInChildren<Fire>(false);
                for (int i = 0; i < childFires.Length; i++)
                {
                    if (IsFireActive(childFires[i]))
                    {
                        fire = childFires[i];
                        break;
                    }
                }
            }

            if (IsFireActive(fire))
            {
                activeFire = fire;
            }

            return activeFire != null || activeCombust != null;
        }

        private bool HasLineOfSightToTarget(
            Collider targetCollider,
            Transform targetRoot,
            Vector3 bodyCenter,
            Vector3 capsuleTop,
            Vector3 capsuleBottom)
        {
            Vector3 nearTarget = GetClosestPointSafe(targetCollider, bodyCenter);
            Vector3 nearPlayer = bodyCollider.ClosestPoint(nearTarget);
            Vector3 gap = nearTarget - nearPlayer;
            float gapDistance = gap.magnitude;

            if (gapDistance > 0.02f)
            {
                Vector3 dir = gap / gapDistance;
                if (IsBlockedBySolidObstacle(nearPlayer + dir * 0.005f, dir, gapDistance - 0.01f, targetRoot))
                {
                    return false;
                }
            }

            // If overlapping a trigger hazard, verify no solid wall separates the player from the hazard's core.
            if (targetCollider.isTrigger)
            {
                Vector3 hazardTarget = targetCollider.bounds.center;
                float minY = Mathf.Min(capsuleTop.y, capsuleBottom.y);
                float maxY = Mathf.Max(capsuleTop.y, capsuleBottom.y);
                hazardTarget.y = Mathf.Clamp(hazardTarget.y, minY, maxY);

                Vector3 toCore = hazardTarget - bodyCenter;
                float coreDistance = toCore.magnitude;
                if (coreDistance > 0.05f)
                {
                    Vector3 coreDir = toCore / coreDistance;
                    if (IsBlockedBySolidObstacle(bodyCenter, coreDir, coreDistance - 0.02f, targetRoot))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private bool IsBlockedBySolidObstacle(Vector3 origin, Vector3 direction, float maxDistance, Transform targetRoot)
        {
            if (maxDistance <= 0.005f) return false;

            int count = Physics.RaycastNonAlloc(
                origin,
                direction,
                _losHits,
                maxDistance,
                lineOfSightObstacleMask,
                QueryTriggerInteraction.Ignore);

            Transform heldTransform = interactionController != null && interactionController.HeldObject != null
                ? interactionController.HeldObject.transform
                : null;

            for (int i = 0; i < count; i++)
            {
                Collider hitCol = _losHits[i].collider;
                if (hitCol == null || hitCol.isTrigger) continue;
                if (hitCol.transform.IsChildOf(transform)) continue;
                if (targetRoot != null && hitCol.transform.IsChildOf(targetRoot)) continue;
                if (heldTransform != null && hitCol.transform.IsChildOf(heldTransform)) continue;
                if (hitCol.GetComponentInParent<ThirdPersonPlayerController>() != null) continue;

                return true;
            }

            return false;
        }

        private static Vector3 GetClosestPointSafe(Collider col, Vector3 worldPoint)
        {
            if (col is MeshCollider meshCollider && !meshCollider.convex)
            {
                return col.bounds.ClosestPoint(worldPoint);
            }

            return col.ClosestPoint(worldPoint);
        }

        private void ComputeBodyCapsule(out Vector3 point0, out Vector3 point1, out float queryRadius, out Vector3 worldCenter)
        {
            Transform t = bodyCollider.transform;
            Vector3 lossy = t.lossyScale;
            Vector3 absScale = new Vector3(Mathf.Abs(lossy.x), Mathf.Abs(lossy.y), Mathf.Abs(lossy.z));

            Vector3 localAxis;
            float axisScale;
            float radialScale;
            switch (bodyCollider.direction)
            {
                case 0:
                    localAxis = Vector3.right;
                    axisScale = absScale.x;
                    radialScale = Mathf.Max(absScale.y, absScale.z);
                    break;
                case 2:
                    localAxis = Vector3.forward;
                    axisScale = absScale.z;
                    radialScale = Mathf.Max(absScale.x, absScale.y);
                    break;
                default:
                    localAxis = Vector3.up;
                    axisScale = absScale.y;
                    radialScale = Mathf.Max(absScale.x, absScale.z);
                    break;
            }

            float baseRadius = bodyCollider.radius * radialScale;
            queryRadius = baseRadius + contactPadding;
            float halfCylinder = Mathf.Max(0f, bodyCollider.height * axisScale * 0.5f - baseRadius);

            worldCenter = t.TransformPoint(bodyCollider.center);
            Vector3 worldAxis = (t.rotation * localAxis).normalized;
            point0 = worldCenter + worldAxis * halfCylinder;
            point1 = worldCenter - worldAxis * halfCylinder;
        }

        private void CaptureInitialSpawnPoint()
        {
            _initialSpawnPosition = customSpawnPoint != null ? customSpawnPoint.position : transform.position;
            _initialSpawnRotation = customSpawnPoint != null ? customSpawnPoint.rotation : transform.rotation;
            _spawnCaptured = true;
        }

        private void ResolveComponents()
        {
            if (bodyCollider == null) bodyCollider = GetComponent<CapsuleCollider>();
            if (playerRigidbody == null) playerRigidbody = GetComponent<Rigidbody>();
            if (playerController == null) playerController = GetComponent<ThirdPersonPlayerController>();
            if (interactionController == null) interactionController = GetComponent<InteractionController>();
            if (doorInteractionController == null) doorInteractionController = GetComponent<DoorInteractionController>();
            if (visualFeedback == null) visualFeedback = GetComponent<PlayerDamageVisualFeedback>();
            if (respawnCountdownUI == null) respawnCountdownUI = GetComponent<SpawnRespawnCountdownUI>();

            if (_handTriggerCollider == null)
            {
                Transform hand = transform.Find("Hand");
                if (hand != null)
                {
                    _handTriggerCollider = hand.GetComponent<Collider>();
                }
            }
        }

#if UNITY_EDITOR
        private void OnDrawGizmosSelected()
        {
            if (!drawDetectionGizmos) return;
            if (bodyCollider == null) bodyCollider = GetComponent<CapsuleCollider>();
            if (bodyCollider == null) return;

            ComputeBodyCapsule(out Vector3 p0, out Vector3 p1, out float r, out _);
            Gizmos.color = _state == PlayerFireHazardState.Respawning
                ? new Color(0.5f, 0.5f, 0.5f, 0.5f)
                : new Color(1f, 0.35f, 0.1f, 0.65f);
            Gizmos.DrawWireSphere(p0, r);
            Gizmos.DrawWireSphere(p1, r);
            Gizmos.DrawLine(p0, p1);

            if (_spawnCaptured)
            {
                Gizmos.color = Color.cyan;
                Gizmos.DrawWireSphere(EffectiveSpawnPosition + Vector3.up * countdownHeightOffset, 0.2f);
            }
        }
#endif
    }
}
