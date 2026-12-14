using System;
using System.Collections.Generic;
using HInteractions;
using TA.AdaptiveAnimation;
using UnityEngine;

namespace DisasterSquad.PlayerHazard
{
    /// <summary>
    /// Handles visual and optional audio/VFX feedback for player fire hazard hits, death, and respawn:
    /// - URP/Lit (_BaseColor, _EmissionColor) and CelShader (_Color) red flash via MaterialPropertyBlock (no material leaks).
    /// - Minecraft-style visual-only hop and tilt applied to CharacterAppearance in LateUpdate (+500)
    ///   and cleanly reversed in Update so FreeWalkFootContacts, CharacterModelAnimatorMirror, and
    ///   CharacterRigidHeadFollower (+10000) never fight or drift, and Rigidbody.position.y is untouched.
    /// - Selective hide/restore of active character renderers, (Outline) duplicates, and optional indicators during death.
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(500)]
    [AddComponentMenu("Disaster Squad/Player Hazard/Player Damage Visual Feedback")]
    public sealed class PlayerDamageVisualFeedback : MonoBehaviour
    {
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");

        private struct MaterialSlotInfo
        {
            public int SlotIndex;
            public bool HasBaseColor;
            public bool HasEmissionColor;
            public bool HasColor;
            public Color OriginalBaseColor;
            public Color OriginalEmissionColor;
            public Color OriginalColor;
        }

        private struct CharacterRendererEntry
        {
            public Renderer Renderer;
            public MaterialSlotInfo[] Slots;
        }

        [Header("Visual Targets")]
        [Tooltip("Optional override for the visual root transform. When null, automatically uses CharacterModelSlot.generatedVisuals (CharacterAppearance).")]
        [SerializeField] private Transform visualRootOverride;

        [Tooltip("When enabled, temporarily hides player ground/head indicators (SpriteRenderers & head WorldSpace Canvas) during death.")]
        [SerializeField] private bool hidePlayerIndicatorsWhileDead = true;

        [Header("Hit Flash (Red)")]
        [SerializeField] private Color hitFlashColor = new Color(1f, 0.2f, 0.2f, 1f);
        [SerializeField, ColorUsage(true, true)] private Color hitEmissionColor = new Color(0.8f, 0.08f, 0.08f, 1f);
        [SerializeField, Range(0.05f, 1f)] private float hitFlashDuration = 0.22f;

        [Header("Hit Hop & Tilt (Visual-Only)")]
        [SerializeField, Range(0.05f, 1f)] private float hitMotionDuration = 0.22f;
        [SerializeField, Range(0f, 0.5f)] private float hopHeight = 0.18f;
        [SerializeField, Range(0f, 45f)] private float hitRollDegrees = 14f;
        [SerializeField, Range(-30f, 30f)] private float hitPitchDegrees = -6f;

        [Header("Audio Hooks (Optional)")]
        [SerializeField] private AudioSource audioSource;
        [SerializeField] private AudioClip hitSfx;
        [SerializeField] private AudioClip deathSfx;
        [SerializeField] private AudioClip respawnSfx;
        [SerializeField, Range(0f, 1f)] private float sfxVolume = 0.85f;

        [Header("VFX Hooks (Optional)")]
        [SerializeField] private GameObject hitVfxPrefab;
        [SerializeField] private GameObject deathVfxPrefab;
        [SerializeField] private GameObject respawnVfxPrefab;
        [SerializeField] private Vector3 vfxSpawnOffset = new Vector3(0f, 0.8f, 0f);

        private readonly List<CharacterRendererEntry> _characterEntries = new List<CharacterRendererEntry>(16);
        private readonly List<Renderer> _cachedRenderersReadOnly = new List<Renderer>(16);
        private readonly List<Renderer> _hiddenCharacterRenderers = new List<Renderer>(16);
        private readonly List<Renderer> _hiddenOutlineRenderers = new List<Renderer>(16);
        private readonly List<SpriteRenderer> _hiddenIndicatorSprites = new List<SpriteRenderer>(4);
        private readonly List<Canvas> _hiddenIndicatorCanvases = new List<Canvas>(4);

        private MaterialPropertyBlock _mpb;
        private CharacterModelSlot _modelSlot;
        private Transform _visualRoot;
        private Quaternion _baselineLocalRotation = Quaternion.identity;
        private bool _cacheInitialized;

        private bool _flashActive;
        private float _flashElapsed;

        private bool _motionActive;
        private float _motionElapsed;
        private float _tiltSign = 1f;
        private bool _hasAppliedMotionOffset;
        private Vector3 _appliedLocalPositionOffset;
        private Quaternion _appliedLocalRotationOffset = Quaternion.identity;

        private bool _visualsHidden;

        public Transform VisualRoot
        {
            get
            {
                if (_visualRoot == null) ResolveVisualRoot();
                return _visualRoot;
            }
        }

        public bool IsFlashing => _flashActive;
        public bool IsAnimatingHitMotion => _motionActive;
        public bool AreVisualsVisible => !_visualsHidden;
        public IReadOnlyList<Renderer> CachedCharacterRenderers => _cachedRenderersReadOnly;

        private void Awake()
        {
            _modelSlot = GetComponent<CharacterModelSlot>();
            _mpb = new MaterialPropertyBlock();
            ResolveVisualRoot();
        }

        private void Start()
        {
            RefreshVisualCache();
        }

        private void OnValidate()
        {
            hitFlashDuration = Mathf.Clamp(hitFlashDuration, 0.05f, 1f);
            hitMotionDuration = Mathf.Clamp(hitMotionDuration, 0.05f, 1f);
            hopHeight = Mathf.Clamp(hopHeight, 0f, 0.5f);
            hitRollDegrees = Mathf.Clamp(hitRollDegrees, 0f, 45f);
            hitPitchDegrees = Mathf.Clamp(hitPitchDegrees, -30f, 30f);
            sfxVolume = Mathf.Clamp01(sfxVolume);
        }

        public void RefreshVisualCache()
        {
            ClearAppliedMotionOffset();
            ClearFlashPropertyBlocks();

            ResolveVisualRoot();
            _characterEntries.Clear();
            _cachedRenderersReadOnly.Clear();

            if (_visualRoot == null)
            {
                _cacheInitialized = true;
                return;
            }

            HashSet<Renderer> excludedOriginals = null;
            if (_modelSlot != null && _modelSlot.originalRenderers != null && _modelSlot.originalRenderers.Length > 0)
            {
                excludedOriginals = new HashSet<Renderer>(_modelSlot.originalRenderers);
            }

            Transform carryAnchor = transform.Find("CarryAnchor");
            Transform handTransform = transform.Find("Hand");

            Renderer[] candidates = _visualRoot.GetComponentsInChildren<Renderer>(false);
            for (int i = 0; i < candidates.Length; i++)
            {
                Renderer r = candidates[i];
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                if (excludedOriginals != null && excludedOriginals.Contains(r)) continue;
                if (r.gameObject.name.EndsWith("(Outline)", StringComparison.Ordinal)) continue;
                if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer || r is SpriteRenderer) continue;
                if (carryAnchor != null && r.transform.IsChildOf(carryAnchor)) continue;
                if (handTransform != null && r.transform.IsChildOf(handTransform)) continue;
                if (r.GetComponentInParent<Liftable>() != null) continue;

                Material[] sharedMats = r.sharedMaterials;
                if (sharedMats == null || sharedMats.Length == 0) continue;

                var slots = new MaterialSlotInfo[sharedMats.Length];
                for (int s = 0; s < sharedMats.Length; s++)
                {
                    Material mat = sharedMats[s];
                    MaterialSlotInfo info = new MaterialSlotInfo { SlotIndex = s };
                    if (mat != null)
                    {
                        info.HasBaseColor = mat.HasProperty(BaseColorId);
                        info.HasEmissionColor = mat.HasProperty(EmissionColorId);
                        info.HasColor = mat.HasProperty(ColorId);

                        if (info.HasBaseColor) info.OriginalBaseColor = mat.GetColor(BaseColorId);
                        if (info.HasEmissionColor) info.OriginalEmissionColor = mat.GetColor(EmissionColorId);
                        if (info.HasColor) info.OriginalColor = mat.GetColor(ColorId);
                    }
                    slots[s] = info;
                }

                _characterEntries.Add(new CharacterRendererEntry
                {
                    Renderer = r,
                    Slots = slots
                });
                _cachedRenderersReadOnly.Add(r);
            }

            _cacheInitialized = true;
        }

        public void PlayHitFeedback()
        {
            if (!_cacheInitialized) RefreshVisualCache();

            PlaySfx(hitSfx, transform.position);
            SpawnVfx(hitVfxPrefab, transform.position);

            if (_visualsHidden) return;

            // Start red flash immediately so visual feedback is visible from the hit frame.
            _flashActive = true;
            _flashElapsed = 0f;
            ApplyFlashWeight(1f);

            // Reset any in-progress motion offset cleanly before launching a new hop/tilt cycle.
            ClearAppliedMotionOffset();
            if (_visualRoot != null && !_motionActive)
            {
                _baselineLocalRotation = _visualRoot.localRotation;
            }
            _motionActive = true;
            _motionElapsed = 0f;
            _tiltSign = -_tiltSign;
        }

        public void PlayDeathFeedback()
        {
            PlaySfx(deathSfx != null ? deathSfx : hitSfx, transform.position);
            SpawnVfx(deathVfxPrefab != null ? deathVfxPrefab : hitVfxPrefab, transform.position);
        }

        public void PlayRespawnFeedback(Vector3 worldPosition)
        {
            PlaySfx(respawnSfx, worldPosition);
            SpawnVfx(respawnVfxPrefab, worldPosition);
        }

        public void SetVisualsVisible(bool visible)
        {
            if (!_cacheInitialized) RefreshVisualCache();

            if (!visible)
            {
                if (_visualsHidden) return;

                StopFlash();
                StopMotion();

                _hiddenCharacterRenderers.Clear();
                _hiddenOutlineRenderers.Clear();
                _hiddenIndicatorSprites.Clear();
                _hiddenIndicatorCanvases.Clear();

                for (int i = 0; i < _characterEntries.Count; i++)
                {
                    Renderer r = _characterEntries[i].Renderer;
                    if (r != null && r.enabled)
                    {
                        r.enabled = false;
                        _hiddenCharacterRenderers.Add(r);
                    }
                }

                // Disable duplicate "(Outline)" renderers via Renderer.enabled = false.
                // CharacterOutlineHighlight.UpdateVisibility() only toggles GameObject.SetActive,
                // so outline shells stay hidden even if WallOcclusionController updates while dead.
                Transform outlineScope = _visualRoot != null ? _visualRoot : transform;
                Renderer[] allUnderVisual = outlineScope.GetComponentsInChildren<Renderer>(true);
                for (int i = 0; i < allUnderVisual.Length; i++)
                {
                    Renderer r = allUnderVisual[i];
                    if (r != null && r.enabled && r.gameObject.name.EndsWith("(Outline)", StringComparison.Ordinal))
                    {
                        r.enabled = false;
                        _hiddenOutlineRenderers.Add(r);
                    }
                }

                if (hidePlayerIndicatorsWhileDead)
                {
                    Transform carryAnchor = transform.Find("CarryAnchor");
                    Transform handTransform = transform.Find("Hand");

                    SpriteRenderer[] sprites = GetComponentsInChildren<SpriteRenderer>(false);
                    for (int i = 0; i < sprites.Length; i++)
                    {
                        SpriteRenderer sr = sprites[i];
                        if (sr == null || !sr.enabled) continue;
                        if (carryAnchor != null && sr.transform.IsChildOf(carryAnchor)) continue;
                        if (handTransform != null && sr.transform.IsChildOf(handTransform)) continue;
                        if (sr.GetComponentInParent<Liftable>() != null) continue;

                        sr.enabled = false;
                        _hiddenIndicatorSprites.Add(sr);
                    }

                    Canvas[] canvases = GetComponentsInChildren<Canvas>(false);
                    for (int i = 0; i < canvases.Length; i++)
                    {
                        Canvas c = canvases[i];
                        if (c == null || !c.enabled) continue;
                        if (carryAnchor != null && c.transform.IsChildOf(carryAnchor)) continue;
                        if (handTransform != null && c.transform.IsChildOf(handTransform)) continue;
                        if (c.GetComponentInParent<Liftable>() != null) continue;

                        c.enabled = false;
                        _hiddenIndicatorCanvases.Add(c);
                    }
                }

                _visualsHidden = true;
            }
            else
            {
                if (!_visualsHidden) return;

                for (int i = 0; i < _hiddenCharacterRenderers.Count; i++)
                {
                    if (_hiddenCharacterRenderers[i] != null)
                        _hiddenCharacterRenderers[i].enabled = true;
                }

                for (int i = 0; i < _hiddenOutlineRenderers.Count; i++)
                {
                    if (_hiddenOutlineRenderers[i] != null)
                        _hiddenOutlineRenderers[i].enabled = true;
                }

                for (int i = 0; i < _hiddenIndicatorSprites.Count; i++)
                {
                    if (_hiddenIndicatorSprites[i] != null)
                        _hiddenIndicatorSprites[i].enabled = true;
                }

                for (int i = 0; i < _hiddenIndicatorCanvases.Count; i++)
                {
                    if (_hiddenIndicatorCanvases[i] != null)
                        _hiddenIndicatorCanvases[i].enabled = true;
                }

                _hiddenCharacterRenderers.Clear();
                _hiddenOutlineRenderers.Clear();
                _hiddenIndicatorSprites.Clear();
                _hiddenIndicatorCanvases.Clear();
                _visualsHidden = false;
            }
        }

        private void Update()
        {
            // Reverse the previous frame's visual hop/tilt BEFORE CharacterModelAnimatorMirror.LateUpdate (0)
            // and FreeWalkFootContacts sample CharacterAppearance.localPosition.
            ClearAppliedMotionOffset();

            if (_flashActive)
            {
                _flashElapsed += Time.deltaTime;
                if (_flashElapsed >= hitFlashDuration)
                {
                    StopFlash();
                }
                else
                {
                    float t = Mathf.Clamp01(_flashElapsed / hitFlashDuration);
                    // Hold strong red briefly (Minecraft feel), then fade swiftly back to normal.
                    float weight = t < 0.35f ? 1f : 1f - Mathf.InverseLerp(0.35f, 1f, t);
                    ApplyFlashWeight(weight);
                }
            }

            if (_motionActive)
            {
                _motionElapsed += Time.deltaTime;
                if (_motionElapsed >= hitMotionDuration)
                {
                    StopMotion();
                }
            }
        }

        private void LateUpdate()
        {
            if (_visualsHidden || !_motionActive || _visualRoot == null) return;

            float t = hitMotionDuration > 0.0001f ? Mathf.Clamp01(_motionElapsed / hitMotionDuration) : 1f;
            float curve = Mathf.Sin(t * Mathf.PI);
            if (curve <= 0.0001f) return;

            Vector3 worldHop = Vector3.up * (hopHeight * curve);
            Vector3 localHop = _visualRoot.parent != null
                ? _visualRoot.parent.InverseTransformVector(worldHop)
                : worldHop;
            Quaternion localTilt = Quaternion.Euler(hitPitchDegrees * curve, 0f, hitRollDegrees * _tiltSign * curve);

            _visualRoot.localPosition += localHop;
            _visualRoot.localRotation = _visualRoot.localRotation * localTilt;

            _appliedLocalPositionOffset = localHop;
            _appliedLocalRotationOffset = localTilt;
            _hasAppliedMotionOffset = true;
        }

        private void OnDisable()
        {
            StopFlash();
            StopMotion();
        }

        private void ResolveVisualRoot()
        {
            if (visualRootOverride != null)
            {
                _visualRoot = visualRootOverride;
            }
            else if (_modelSlot != null && _modelSlot.generatedVisuals != null)
            {
                _visualRoot = _modelSlot.generatedVisuals.transform;
            }
            else
            {
                Transform appearance = FindActiveChildByName("CharacterAppearance");
                _visualRoot = appearance != null ? appearance : transform;
            }

            if (_visualRoot != null && !_hasAppliedMotionOffset)
            {
                _baselineLocalRotation = _visualRoot.localRotation;
            }
        }

        private Transform FindActiveChildByName(string childName)
        {
            for (int i = 0; i < transform.childCount; i++)
            {
                Transform child = transform.GetChild(i);
                if (child.gameObject.activeSelf && string.Equals(child.name, childName, StringComparison.Ordinal))
                {
                    return child;
                }
            }

            return null;
        }

        private void ApplyFlashWeight(float weight)
        {
            if (_mpb == null) _mpb = new MaterialPropertyBlock();

            float clamped = Mathf.Clamp01(weight);
            for (int i = 0; i < _characterEntries.Count; i++)
            {
                CharacterRendererEntry entry = _characterEntries[i];
                if (entry.Renderer == null) continue;

                MaterialSlotInfo[] slots = entry.Slots;
                for (int s = 0; s < slots.Length; s++)
                {
                    MaterialSlotInfo slot = slots[s];
                    entry.Renderer.GetPropertyBlock(_mpb, slot.SlotIndex);

                    bool wroteAny = false;
                    if (slot.HasBaseColor)
                    {
                        _mpb.SetColor(BaseColorId, Color.Lerp(slot.OriginalBaseColor, hitFlashColor, clamped));
                        wroteAny = true;
                    }
                    else if (slot.HasColor)
                    {
                        _mpb.SetColor(ColorId, Color.Lerp(slot.OriginalColor, hitFlashColor, clamped));
                        wroteAny = true;
                    }

                    if (slot.HasEmissionColor)
                    {
                        _mpb.SetColor(EmissionColorId, Color.Lerp(slot.OriginalEmissionColor, hitEmissionColor, clamped));
                        wroteAny = true;
                    }

                    if (wroteAny)
                    {
                        entry.Renderer.SetPropertyBlock(_mpb, slot.SlotIndex);
                    }
                }
            }
        }

        private void StopFlash()
        {
            bool wasActive = _flashActive;
            _flashActive = false;
            _flashElapsed = 0f;
            if (wasActive)
            {
                ClearFlashPropertyBlocks();
            }
        }

        private void ClearFlashPropertyBlocks()
        {
            for (int i = 0; i < _characterEntries.Count; i++)
            {
                CharacterRendererEntry entry = _characterEntries[i];
                if (entry.Renderer == null) continue;

                for (int s = 0; s < entry.Slots.Length; s++)
                {
                    entry.Renderer.SetPropertyBlock(null, entry.Slots[s].SlotIndex);
                }
            }
        }

        private void StopMotion()
        {
            ClearAppliedMotionOffset();
            if (_motionActive && _visualRoot != null)
            {
                _visualRoot.localRotation = _baselineLocalRotation;
            }
            _motionActive = false;
            _motionElapsed = 0f;
        }

        private void ClearAppliedMotionOffset()
        {
            if (!_hasAppliedMotionOffset) return;

            if (_visualRoot != null)
            {
                _visualRoot.localPosition -= _appliedLocalPositionOffset;
                _visualRoot.localRotation = _visualRoot.localRotation * Quaternion.Inverse(_appliedLocalRotationOffset);
            }

            _appliedLocalPositionOffset = Vector3.zero;
            _appliedLocalRotationOffset = Quaternion.identity;
            _hasAppliedMotionOffset = false;
        }

        private void PlaySfx(AudioClip clip, Vector3 position)
        {
            if (clip == null) return;

            if (audioSource != null && audioSource.isActiveAndEnabled)
            {
                audioSource.PlayOneShot(clip, sfxVolume);
            }
            else
            {
                AudioSource.PlayClipAtPoint(clip, position, sfxVolume);
            }
        }

        private void SpawnVfx(GameObject prefab, Vector3 basePosition)
        {
            if (prefab == null) return;

            GameObject spawned = Instantiate(prefab, basePosition + vfxSpawnOffset, Quaternion.identity);
            float maxLifetime = 0f;
            ParticleSystem[] systems = spawned.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < systems.Length; i++)
            {
                ParticleSystem.MainModule main = systems[i].main;
                float duration = main.duration + main.startLifetime.constantMax;
                if (duration > maxLifetime) maxLifetime = duration;
            }

            Destroy(spawned, maxLifetime > 0.1f ? maxLifetime + 0.25f : 3f);
        }
    }
}
