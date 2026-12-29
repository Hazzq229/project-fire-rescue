using UnityEngine;
using TMPro;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using System.Collections.Generic;

public class GameManager : MonoBehaviour
{
    public static GameManager Instance { get; private set; }

    public enum GameState
    {
        Initialization,
        Playing,
        Victory,
        GameOver
    }

    public GameState CurrentState { get; private set; }

    [Header("Game Mode")]
    [Tooltip("Centang untuk mewajibkan semua api padam agar bisa menang. Jika tidak dicentang, pemain menang asalkan semua korban selamat.")]
    public bool requireAllFiresExtinguishedToWin = true;

    [Header("Game Settings")]
    public float maxFireDamageThreshold = 100f;
    [Tooltip("Jumlah damage yang bertambah setiap detiknya")]
    public float damageIncreaseRate = 2f;
    [SerializeField] private float currentFireDamage = 0f;

    [Header("Win Condition")]
    [SerializeField] private bool hasActiveFire = false;
    [SerializeField] private List<Fire> activeFires = new List<Fire>();
    [SerializeField] private List<VictimAI> activeVictims = new List<VictimAI>();

    [Header("UI References")]
    public TextMeshProUGUI stateText;
    public TextMeshProUGUI damageText;
    public Slider damageSlider;
    public TextMeshProUGUI victimRescuedText;
    public TextMeshProUGUI totalVictimText;

    [Header("Round UI")]
    [SerializeField] private bool autoCreateRoundUI;
    [SerializeField] private GameObject endScreenPanel;
    [SerializeField] private TextMeshProUGUI endTitleText;
    [SerializeField] private TextMeshProUGUI endSummaryText;
    [SerializeField] private Button endRestartButton;
    [SerializeField] private Button endMainMenuButton;
    [SerializeField] private string mainMenuSceneName = "MainMenu";
    [SerializeField] private bool hideDebugStateTextDuringPlay;

    private bool HasEndScreen => autoCreateRoundUI || endScreenPanel;
    public bool BlocksPause => HasEndScreen && (CurrentState == GameState.Victory || CurrentState == GameState.GameOver);

    private int DamagePercent => maxFireDamageThreshold > 0f
        ? Mathf.Clamp(Mathf.FloorToInt(100f * currentFireDamage / maxFireDamageThreshold), 0, 100)
        : 0;

    private bool endScreenShown;
    private TextMeshProUGUI runtimeDamageLabel;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
    }

    private void Start()
    {
        ChangeState(GameState.Initialization);
    }

    private void Update()
    {
        if (CurrentState == GameState.Playing && Time.timeScale > 0f)
        {
            CheckActiveFire();
            ApplyFireDamage();
            if (CurrentState != GameState.Playing) return;
            UpdateUI();
            CheckWinCondition();
        }
    }

    public void ChangeState(GameState newState)
    {
        CurrentState = newState;
        UpdateUI();

        switch (newState)
        {
            case GameState.Initialization:
                HandleInitialization();
                break;
            case GameState.Playing:
                if (endScreenShown) Time.timeScale = 1f;
                endScreenShown = false;
                if (endScreenPanel != null) endScreenPanel.SetActive(false);
                break;
            case GameState.Victory:
                if (HasEndScreen) StartCoroutine(ShowVictoryAfterRecovery());
                break;
            case GameState.GameOver:
                if (HasEndScreen) ShowEndScreen(false);
                break;
        }
    }

    private void OnDestroy()
    {
        if (Instance == this)
        {
            if (endScreenShown) Time.timeScale = 1f;
            Instance = null;
        }
    }

    private void HandleInitialization()
    {
        VictimAI[] victimsInScene = FindObjectsByType<VictimAI>(FindObjectsSortMode.None);
        activeVictims.Clear();
        activeVictims.AddRange(victimsInScene);

        currentFireDamage = 0f;

        if (damageSlider != null)
        {
            damageSlider.maxValue = maxFireDamageThreshold;
            damageSlider.value = 0f;
            if (autoCreateRoundUI) EnsureDamageBarLabel();
        }

        ChangeState(GameState.Playing);
    }

    public void RegisterFire(Fire newFire)
    {
        if (!activeFires.Contains(newFire))
        {
            activeFires.Add(newFire);
        }
    }

    private void CheckActiveFire()
    {
        hasActiveFire = false;

        foreach (Fire fire in activeFires)
        {
            if (fire != null && fire.enabled)
            {
                hasActiveFire = true;
                break;
            }
        }
    }

    private void CheckWinCondition()
    {
        // Fail immediately if any victim dies so the round never enters an unwinnable soft-lock.
        foreach (VictimAI victim in activeVictims)
        {
            if (victim != null && victim.currentState == VictimAI.VictimState.Dead)
            {
                ChangeState(GameState.GameOver);
                return;
            }
        }

        if (requireAllFiresExtinguishedToWin && hasActiveFire) return;
        if (!requireAllFiresExtinguishedToWin && activeVictims.Count == 0) return;

        foreach (VictimAI victim in activeVictims)
        {
            if (victim != null && !victim.isSafe)
            {
                return;
            }
        }

        ChangeState(GameState.Victory);
    }

    private void ApplyFireDamage()
    {
        if (hasActiveFire)
        {
            currentFireDamage += damageIncreaseRate * Time.deltaTime;

            if (currentFireDamage >= maxFireDamageThreshold)
            {
                currentFireDamage = maxFireDamageThreshold;
                ChangeState(GameState.GameOver);
                return;
            }
        }
    }

    private void UpdateUI()
    {
        if (stateText != null)
        {
            if (hideDebugStateTextDuringPlay)
                stateText.text = string.Empty;
            else
                stateText.text = $"{CurrentState.ToString()}";
        }

        if (damageText != null)
        {
            damageText.text = $"{Mathf.FloorToInt(currentFireDamage)} / {maxFireDamageThreshold}";
        }
        else if (runtimeDamageLabel != null)
        {
            runtimeDamageLabel.text = $"API {DamagePercent}%";
        }

        if (damageSlider != null)
        {
            damageSlider.value = currentFireDamage;
        }

        if (victimRescuedText != null)
        {
            int safeVictimsCount = CountSafeVictims();
            victimRescuedText.text = $"{safeVictimsCount}";
            if (totalVictimText != null)
                totalVictimText.text = $"/ {activeVictims.Count}";
        }
    }

    private int CountSafeVictims()
    {
        int count = 0;
        foreach (VictimAI victim in activeVictims)
        {
            if (victim != null && victim.isSafe) count++;
        }
        return count;
    }

    private void EnsureDamageBarLabel()
    {
        if (damageText != null || runtimeDamageLabel != null || damageSlider == null) return;
        Transform parent = damageSlider.transform.parent != null ? damageSlider.transform.parent : damageSlider.transform;
        var labelObj = new GameObject("FireDamagePercentLabel", typeof(RectTransform), typeof(TextMeshProUGUI));
        labelObj.transform.SetParent(parent, false);
        var sliderRect = damageSlider.GetComponent<RectTransform>();
        var rect = labelObj.GetComponent<RectTransform>();
        if (sliderRect != null && parent == damageSlider.transform.parent)
        {
            rect.anchorMin = sliderRect.anchorMin;
            rect.anchorMax = sliderRect.anchorMax;
            rect.pivot = sliderRect.pivot;
            rect.anchoredPosition = sliderRect.anchoredPosition + Vector2.down * 8f;
            rect.sizeDelta = new Vector2(220f, 36f);
            rect.localScale = Vector3.one;
        }
        else
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            rect.localScale = Vector3.one;
        }

        runtimeDamageLabel = labelObj.GetComponent<TextMeshProUGUI>();
        if (victimRescuedText != null && victimRescuedText.font != null)
            runtimeDamageLabel.font = victimRescuedText.font;
        runtimeDamageLabel.alignment = TextAlignmentOptions.Center;
        runtimeDamageLabel.fontSize = 25f;
        runtimeDamageLabel.fontStyle = FontStyles.Bold;
        runtimeDamageLabel.color = Color.white;
        runtimeDamageLabel.raycastTarget = false;
        runtimeDamageLabel.enableWordWrapping = false;
        runtimeDamageLabel.outlineWidth = 0.25f;
        runtimeDamageLabel.outlineColor = new Color32(25, 15, 10, 235);
    }

    // Lock the result immediately so fire cannot reverse a completed rescue.
    // Let the final recovery and its blend to idle finish before pausing the world.
    private System.Collections.IEnumerator ShowVictoryAfterRecovery()
    {
        float deadline = Time.time + 6f;
        foreach (var victim in activeVictims)
        {
            if (!victim || victim.currentState != VictimAI.VictimState.Recovering) continue;
            while (victim && victim.currentState == VictimAI.VictimState.Recovering && Time.time < deadline)
                yield return null;

            if (!victim) continue;
            var animator = victim.GetComponentInChildren<Animator>();
            yield return null;
            while (animator && animator.isActiveAndEnabled && animator.IsInTransition(0) && Time.time < deadline)
                yield return null;
        }

        if (CurrentState == GameState.Victory) ShowEndScreen(true);
    }

    private void ShowEndScreen(bool victory)
    {
        if (endScreenShown) return;
        endScreenShown = true;

        EnsureEndScreenUI();
        if (endRestartButton) endRestartButton.interactable = SceneManager.GetActiveScene().buildIndex >= 0;

        int rescued = CountSafeVictims();
        int total = activeVictims.Count;
        bool anyDead = false;
        foreach (VictimAI v in activeVictims)
            if (v != null && v.currentState == VictimAI.VictimState.Dead) { anyDead = true; break; }

        if (endTitleText != null)
        {
            endTitleText.text = victory ? "MISI BERHASIL!" : "MISI GAGAL";
            endTitleText.color = victory ? new Color(0.18f, 0.88f, 0.55f) : new Color(1f, 0.34f, 0.24f);
        }

        if (endSummaryText != null)
        {
            string reason = victory
                ? "Semua korban berhasil dievakuasi."
                : anyDead
                    ? "Salah satu korban tidak tertolong."
                    : "Kerusakan bangunan mencapai batas.";
            endSummaryText.text = $"{reason}\n\n<b>Selamat  {rescued} / {total}</b>   |   <b>Kerusakan api  {DamagePercent}%</b>";
        }

        endScreenPanel.SetActive(true);
        Time.timeScale = 0f;

        var focus = endRestartButton && endRestartButton.interactable ? endRestartButton : endMainMenuButton;
        if (EventSystem.current && focus) EventSystem.current.SetSelectedGameObject(focus.gameObject);
    }

    private void EnsureEndScreenUI()
    {
        if (endScreenPanel != null)
        {
            BindEndScreenButtons();
            return;
        }

        TMP_FontAsset sharedFont = victimRescuedText != null ? victimRescuedText.font : TMP_Settings.defaultFontAsset;

        var canvasObj = new GameObject("EndScreenCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        var canvas = canvasObj.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 200;
        var scaler = canvasObj.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        endScreenPanel = new GameObject("EndScreenModal", typeof(RectTransform), typeof(Image));
        endScreenPanel.transform.SetParent(canvasObj.transform, false);
        var bgRect = endScreenPanel.GetComponent<RectTransform>();
        bgRect.anchorMin = Vector2.zero;
        bgRect.anchorMax = Vector2.one;
        bgRect.offsetMin = Vector2.zero;
        bgRect.offsetMax = Vector2.zero;
        endScreenPanel.GetComponent<Image>().color = new Color(0.06f, 0.05f, 0.08f, 0.72f);

        var card = new GameObject("Card", typeof(RectTransform), typeof(Image), typeof(Outline));
        card.transform.SetParent(endScreenPanel.transform, false);
        var cardRect = card.GetComponent<RectTransform>();
        cardRect.anchorMin = new Vector2(0.5f, 0.5f);
        cardRect.anchorMax = new Vector2(0.5f, 0.5f);
        cardRect.sizeDelta = new Vector2(760f, 460f);
        card.GetComponent<Image>().color = new Color(1f, 0.93f, 0.84f, 0.98f);
        var cardOutline = card.GetComponent<Outline>();
        cardOutline.effectColor = new Color(0.96f, 0.44f, 0.16f, 1f);
        cardOutline.effectDistance = new Vector2(6f, -6f);

        var titleObj = new GameObject("Title", typeof(RectTransform), typeof(TextMeshProUGUI));
        titleObj.transform.SetParent(card.transform, false);
        var titleRect = titleObj.GetComponent<RectTransform>();
        titleRect.anchorMin = new Vector2(0.08f, 0.68f);
        titleRect.anchorMax = new Vector2(0.92f, 0.92f);
        titleRect.offsetMin = Vector2.zero;
        titleRect.offsetMax = Vector2.zero;
        endTitleText = titleObj.GetComponent<TextMeshProUGUI>();
        endTitleText.font = sharedFont;
        endTitleText.fontSize = 54f;
        endTitleText.fontStyle = FontStyles.Bold;
        endTitleText.alignment = TextAlignmentOptions.Center;
        endTitleText.outlineWidth = 0.2f;
        endTitleText.outlineColor = new Color32(28, 18, 12, 240);

        var summaryObj = new GameObject("Summary", typeof(RectTransform), typeof(TextMeshProUGUI));
        summaryObj.transform.SetParent(card.transform, false);
        var summaryRect = summaryObj.GetComponent<RectTransform>();
        summaryRect.anchorMin = new Vector2(0.08f, 0.34f);
        summaryRect.anchorMax = new Vector2(0.92f, 0.66f);
        summaryRect.offsetMin = Vector2.zero;
        summaryRect.offsetMax = Vector2.zero;
        endSummaryText = summaryObj.GetComponent<TextMeshProUGUI>();
        endSummaryText.font = TMP_Settings.defaultFontAsset;
        endSummaryText.fontSize = 30f;
        endSummaryText.color = new Color(0.2f, 0.15f, 0.14f);
        endSummaryText.alignment = TextAlignmentOptions.Center;

        endRestartButton = CreateModalButton(card.transform, "RestartButton", "MAIN LAGI",
            new Vector2(-155f, -145f), new Color(0.18f, 0.78f, 0.62f), sharedFont);
        endMainMenuButton = CreateModalButton(card.transform, "MainMenuButton", "MAIN MENU",
            new Vector2(155f, -145f), new Color(0.24f, 0.35f, 0.86f), sharedFont);

        var navRestart = endRestartButton.navigation;
        navRestart.mode = Navigation.Mode.Explicit;
        navRestart.selectOnRight = endMainMenuButton;
        navRestart.selectOnLeft = endMainMenuButton;
        endRestartButton.navigation = navRestart;

        var navMenu = endMainMenuButton.navigation;
        navMenu.mode = Navigation.Mode.Explicit;
        navMenu.selectOnLeft = endRestartButton;
        navMenu.selectOnRight = endRestartButton;
        endMainMenuButton.navigation = navMenu;

        BindEndScreenButtons();
    }

    private Button CreateModalButton(Transform parent, string name, string label, Vector2 anchoredPos, Color bgColor, TMP_FontAsset font)
    {
        var btnObj = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
        btnObj.transform.SetParent(parent, false);
        var rect = btnObj.GetComponent<RectTransform>();
        rect.anchorMin = new Vector2(0.5f, 0.5f);
        rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = anchoredPos;
        rect.sizeDelta = new Vector2(260f, 74f);

        var img = btnObj.GetComponent<Image>();
        img.color = bgColor;
        btnObj.GetComponent<Button>().targetGraphic = img;

        var textObj = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
        textObj.transform.SetParent(btnObj.transform, false);
        var tRect = textObj.GetComponent<RectTransform>();
        tRect.anchorMin = Vector2.zero;
        tRect.anchorMax = Vector2.one;
        tRect.offsetMin = Vector2.zero;
        tRect.offsetMax = Vector2.zero;
        var tmp = textObj.GetComponent<TextMeshProUGUI>();
        tmp.font = font;
        tmp.text = label;
        tmp.fontSize = 28f;
        tmp.fontStyle = FontStyles.Bold;
        tmp.color = Color.white;
        tmp.alignment = TextAlignmentOptions.Center;

        btnObj.AddComponent<UIButtonEffects>();
        return btnObj.GetComponent<Button>();
    }

    private void BindEndScreenButtons()
    {
        if (endRestartButton != null)
        {
            endRestartButton.onClick.RemoveListener(RestartFromEndScreen);
            endRestartButton.onClick.AddListener(RestartFromEndScreen);
        }
        if (endMainMenuButton != null)
        {
            endMainMenuButton.onClick.RemoveListener(ReturnToMainMenuFromEndScreen);
            endMainMenuButton.onClick.AddListener(ReturnToMainMenuFromEndScreen);
        }
    }

    public void RestartFromEndScreen()
    {
        int index = SceneManager.GetActiveScene().buildIndex;
        if (index < 0) return;
        Time.timeScale = 1f;
        SceneManager.LoadScene(index);
    }

    public void ReturnToMainMenuFromEndScreen()
    {
        Time.timeScale = 1f;
        SceneManager.LoadScene(mainMenuSceneName);
    }
}
