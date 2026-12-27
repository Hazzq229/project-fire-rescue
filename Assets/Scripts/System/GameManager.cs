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

    [Header("End Screen UI (Optional - Auto-Built If Unassigned)")]
    [SerializeField] private GameObject endScreenPanel;
    [SerializeField] private TextMeshProUGUI endTitleText;
    [SerializeField] private TextMeshProUGUI endSummaryText;
    [SerializeField] private Button endRestartButton;
    [SerializeField] private Button endMainMenuButton;
    [SerializeField] private string mainMenuSceneName = "MainMenu";
    [SerializeField] private bool hideDebugStateTextDuringPlay = true;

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
        if (CurrentState == GameState.Playing)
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
                endScreenShown = false;
                if (endScreenPanel != null) endScreenPanel.SetActive(false);
                break;
            case GameState.Victory:
                ShowEndScreen(true);
                break;
            case GameState.GameOver:
                ShowEndScreen(false);
                break;
        }
    }

    private void OnDestroy()
    {
        if (Instance == this)
        {
            Time.timeScale = 1f;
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
            EnsureDamageBarLabel();
        }

        if (endScreenPanel != null)
            endScreenPanel.SetActive(false);
        endScreenShown = false;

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
                UpdateUI();
                ChangeState(GameState.GameOver);
                return;
            }
        }
    }

    private void UpdateUI()
    {
        if (stateText != null)
        {
            if (hideDebugStateTextDuringPlay && CurrentState == GameState.Playing)
                stateText.text = string.Empty;
            else
                stateText.text = $"{CurrentState.ToString()}";
        }

        int damagePercent = maxFireDamageThreshold > 0.01f
            ? Mathf.Clamp(Mathf.RoundToInt((currentFireDamage / maxFireDamageThreshold) * 100f), 0, 100)
            : 0;

        if (damageText != null)
        {
            damageText.text = $"{Mathf.FloorToInt(currentFireDamage)} / {maxFireDamageThreshold}";
        }
        else if (runtimeDamageLabel != null)
        {
            runtimeDamageLabel.text = $"API {damagePercent}%";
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
            rect.anchoredPosition = sliderRect.anchoredPosition;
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
        runtimeDamageLabel.fontSize = 22f;
        runtimeDamageLabel.fontStyle = FontStyles.Bold;
        runtimeDamageLabel.color = Color.white;
        runtimeDamageLabel.raycastTarget = false;
        runtimeDamageLabel.enableWordWrapping = false;
        runtimeDamageLabel.outlineWidth = 0.25f;
        runtimeDamageLabel.outlineColor = new Color32(25, 15, 10, 235);
    }

    private void ShowEndScreen(bool victory)
    {
        if (endScreenShown) return;
        // Skip spawning runtime UI inside empty headless unit-test scenes that have no Canvas.
        if (endScreenPanel == null && FindObjectOfType<Canvas>() == null) return;
        endScreenShown = true;

        EnsureEndScreenUI();
        if (endScreenPanel == null) return;

        int rescued = CountSafeVictims();
        int total = activeVictims.Count;
        int damagePercent = maxFireDamageThreshold > 0.01f
            ? Mathf.Clamp(Mathf.RoundToInt((currentFireDamage / maxFireDamageThreshold) * 100f), 0, 100)
            : 0;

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
                ? "Semua korban berhasil dievakuasi dengan selamat!"
                : anyDead
                    ? "Salah satu korban tidak tertolong dari kobaran api."
                    : "Bangunan mengalami kerusakan api maksimal (100%).";
            endSummaryText.text = $"{reason}\n\nKorban Selamat: {rescued} / {total}    |    Kerusakan Api: {damagePercent}%";
        }

        endScreenPanel.SetActive(true);
        Time.timeScale = 0f;

        if (EventSystem.current != null && endRestartButton != null)
            EventSystem.current.SetSelectedGameObject(endRestartButton.gameObject);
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
        endSummaryText.font = sharedFont;
        endSummaryText.fontSize = 26f;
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
            endRestartButton.onClick.RemoveAllListeners();
            endRestartButton.onClick.AddListener(RestartFromEndScreen);
        }
        if (endMainMenuButton != null)
        {
            endMainMenuButton.onClick.RemoveAllListeners();
            endMainMenuButton.onClick.AddListener(ReturnToMainMenuFromEndScreen);
        }
    }

    public void RestartFromEndScreen()
    {
        Time.timeScale = 1f;
        SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
    }

    public void ReturnToMainMenuFromEndScreen()
    {
        Time.timeScale = 1f;
        SceneManager.LoadScene(mainMenuSceneName);
    }
}
