using TMPro;
using UnityEngine;

namespace DisasterSquad.PlayerHazard
{
    /// <summary>
    /// Displays a detached world-space countdown ("3", "2", "1") at the player's initial spawn point
    /// while the player is dead/respawning, billboarded toward the active camera on Layer 17 (WorldSpace UI).
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(1000)]
    [AddComponentMenu("Disaster Squad/Player Hazard/Spawn Respawn Countdown UI")]
    public sealed class SpawnRespawnCountdownUI : MonoBehaviour
    {
        [Header("UI Setup")]
        [Tooltip("Optional World-Space TMP prefab (supports TextMeshPro or TextMeshProUGUI). If null, a fallback World-Space Canvas + TextMeshProUGUI is auto-generated.")]
        [SerializeField] private GameObject countdownPrefab;

        [Tooltip("Layer name for World-Space UI rendering (default: 'WorldSpace UI' = Layer 17).")]
        [SerializeField] private string worldSpaceUiLayerName = "WorldSpace UI";

        [Tooltip("Fallback layer index used if the configured layer name does not exist.")]
        [SerializeField, Range(0, 31)] private int fallbackLayerIndex = 17;

        [Header("Fallback Typography")]
        [Tooltip("Optional TMP Font Asset override for the auto-generated countdown text. Defaults to TMP_Settings.defaultFontAsset.")]
        [SerializeField] private TMP_FontAsset fontAssetOverride;

        [SerializeField, Min(1f)] private float fontSize = 110f;
        [SerializeField] private Color textColor = new Color(1f, 0.35f, 0.2f, 1f);
        [SerializeField, Min(0.001f)] private float worldScale = 0.01f;
        [SerializeField] private int canvasSortingOrder = 100;

        [Header("Tick Punch Animation")]
        [SerializeField, Min(1f)] private float tickPunchScale = 1.28f;
        [SerializeField, Min(0f)] private float tickPunchDuration = 0.18f;

        private GameObject _instance;
        private Transform _instanceTransform;
        private Canvas _canvas;
        private TMP_Text _textComponent;
        private Vector3 _baseScale = Vector3.one;
        private int _displayedSeconds;
        private bool _isVisible;
        private float _punchRemaining;
        private int _resolvedLayer = -1;
        private ThirdPersonPlayerController _ownerController;

        public bool IsVisible => _isVisible && _instance != null && _instance.activeSelf;
        public int DisplayedSeconds => _displayedSeconds;
        public GameObject ActiveInstance => _instance;
        public TMP_Text TextComponent => _textComponent;

        private void Awake()
        {
            _ownerController = GetComponent<ThirdPersonPlayerController>();
        }

        private void OnValidate()
        {
            fontSize = Mathf.Max(1f, fontSize);
            worldScale = Mathf.Max(0.001f, worldScale);
            tickPunchScale = Mathf.Max(1f, tickPunchScale);
            tickPunchDuration = Mathf.Max(0f, tickPunchDuration);
            fallbackLayerIndex = Mathf.Clamp(fallbackLayerIndex, 0, 31);
        }

        public void Show(Vector3 worldPosition, int initialSeconds)
        {
            EnsureInstance();
            if (_instance == null || _instanceTransform == null) return;

            _instanceTransform.position = worldPosition;
            _instanceTransform.localScale = _baseScale;
            _instance.SetActive(true);
            _isVisible = true;
            _displayedSeconds = int.MinValue;

            SetSeconds(initialSeconds);
            UpdateBillboard();
        }

        public void SetSeconds(int seconds)
        {
            if (!_isVisible || _instance == null || _instanceTransform == null) return;

            int clamped = Mathf.Max(0, seconds);
            if (clamped == _displayedSeconds) return;

            _displayedSeconds = clamped;
            if (_textComponent != null)
            {
                _textComponent.text = clamped > 0 ? clamped.ToString() : string.Empty;
            }

            if (clamped > 0 && tickPunchDuration > 0f && tickPunchScale > 1f)
            {
                _punchRemaining = tickPunchDuration;
                _instanceTransform.localScale = _baseScale * tickPunchScale;
            }
            else
            {
                _punchRemaining = 0f;
                _instanceTransform.localScale = _baseScale;
            }
        }

        public void Hide()
        {
            _isVisible = false;
            _displayedSeconds = 0;
            _punchRemaining = 0f;

            if (_instance != null)
            {
                if (_instanceTransform != null)
                {
                    _instanceTransform.localScale = _baseScale;
                }
                _instance.SetActive(false);
            }
        }

        private void LateUpdate()
        {
            if (!_isVisible || _instance == null || _instanceTransform == null || !_instance.activeSelf) return;

            UpdateBillboard();

            if (_punchRemaining > 0f && tickPunchDuration > 0f)
            {
                _punchRemaining = Mathf.Max(0f, _punchRemaining - Time.deltaTime);
                float t = _punchRemaining / tickPunchDuration;
                float scaleFactor = Mathf.Lerp(1f, tickPunchScale, t * t);
                _instanceTransform.localScale = _baseScale * scaleFactor;
            }
        }

        private void OnDestroy()
        {
            if (_instance != null)
            {
                Destroy(_instance);
                _instance = null;
                _instanceTransform = null;
                _canvas = null;
                _textComponent = null;
            }
        }

        private void EnsureInstance()
        {
            if (_instance != null) return;

            _resolvedLayer = ResolveUiLayer();

            if (countdownPrefab != null)
            {
                _instance = Instantiate(countdownPrefab);
                _instance.name = $"{gameObject.name}_RespawnCountdownUI";
                _instanceTransform = _instance.transform;
                _baseScale = _instanceTransform.localScale;
                _canvas = _instance.GetComponentInChildren<Canvas>(true);
                _textComponent = _instance.GetComponentInChildren<TMP_Text>(true);
                SetLayerRecursively(_instance, _resolvedLayer);

                if (_canvas != null && _canvas.renderMode == RenderMode.WorldSpace)
                {
                    _canvas.worldCamera = ResolveActiveCamera();
                }
            }
            else
            {
                BuildFallbackUi(_resolvedLayer);
            }

            if (_instance != null)
            {
                _instance.SetActive(false);
            }
        }

        private void BuildFallbackUi(int uiLayer)
        {
            _instance = new GameObject($"{gameObject.name}_RespawnCountdownUI");
            _instance.layer = uiLayer;

            // Adding Canvas replaces the GameObject's Transform with RectTransform;
            // cache _instanceTransform strictly AFTER AddComponent<Canvas>().
            _canvas = _instance.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.WorldSpace;
            _canvas.sortingOrder = canvasSortingOrder;
            _canvas.worldCamera = ResolveActiveCamera();

            RectTransform canvasRect = _instance.GetComponent<RectTransform>();
            canvasRect.sizeDelta = new Vector2(200f, 200f);
            _instanceTransform = canvasRect;

            _baseScale = Vector3.one * worldScale;
            _instanceTransform.localScale = _baseScale;

            GameObject textGo = new GameObject("CountdownText");
            textGo.layer = uiLayer;
            textGo.transform.SetParent(_instanceTransform, false);

            RectTransform textRect = textGo.AddComponent<RectTransform>();
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = Vector2.zero;
            textRect.offsetMax = Vector2.zero;

            TextMeshProUGUI tmp = textGo.AddComponent<TextMeshProUGUI>();
            TMP_FontAsset resolvedFont = fontAssetOverride != null
                ? fontAssetOverride
                : TMP_Settings.defaultFontAsset;
            if (resolvedFont != null)
            {
                tmp.font = resolvedFont;
            }

            tmp.enableAutoSizing = false;
            tmp.fontSize = fontSize;
            tmp.fontStyle = FontStyles.Bold;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.enableWordWrapping = false;
            tmp.overflowMode = TextOverflowModes.Overflow;
            tmp.color = textColor;
            tmp.raycastTarget = false;

            _textComponent = tmp;
        }

        private void UpdateBillboard()
        {
            Camera cam = ResolveActiveCamera();
            if (cam == null || _instanceTransform == null) return;

            _instanceTransform.rotation = cam.transform.rotation;
            if (_canvas != null && _canvas.renderMode == RenderMode.WorldSpace && _canvas.worldCamera != cam)
            {
                _canvas.worldCamera = cam;
            }
        }

        private Camera ResolveActiveCamera()
        {
            int layerBit = _resolvedLayer >= 0 ? (1 << _resolvedLayer) : ~0;

            if (_ownerController != null)
            {
                Transform ownerCamTransform = _ownerController.GetActiveCameraTransform();
                if (ownerCamTransform != null &&
                    ownerCamTransform.TryGetComponent(out Camera ownerCam) &&
                    ownerCam.isActiveAndEnabled &&
                    (ownerCam.cullingMask & layerBit) != 0)
                {
                    return ownerCam;
                }
            }

            Camera mainCam = Camera.main;
            if (mainCam != null && mainCam.isActiveAndEnabled)
            {
                return mainCam;
            }

            int camCount = Camera.allCamerasCount;
            if (camCount > 0)
            {
                Camera[] all = Camera.allCameras;
                for (int i = 0; i < all.Length; i++)
                {
                    Camera c = all[i];
                    if (c != null && c.isActiveAndEnabled && (c.cullingMask & layerBit) != 0)
                    {
                        return c;
                    }
                }

                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i] != null && all[i].isActiveAndEnabled)
                    {
                        return all[i];
                    }
                }
            }

            return null;
        }

        private int ResolveUiLayer()
        {
            if (!string.IsNullOrEmpty(worldSpaceUiLayerName))
            {
                int namedLayer = LayerMask.NameToLayer(worldSpaceUiLayerName);
                if (namedLayer >= 0) return namedLayer;
            }

            return Mathf.Clamp(fallbackLayerIndex, 0, 31);
        }

        private static void SetLayerRecursively(GameObject root, int layer)
        {
            if (root == null) return;

            Transform[] transforms = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < transforms.Length; i++)
            {
                transforms[i].gameObject.layer = layer;
            }
        }
    }
}
