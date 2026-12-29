using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using TMPro;

[RequireComponent(typeof(Button))]
public class UIButtonEffects : MonoBehaviour,
    IPointerEnterHandler, IPointerExitHandler,
    IPointerDownHandler, IPointerUpHandler,
    ISelectHandler, IDeselectHandler, ISubmitHandler
{
    [Header("Visual References")]
    [SerializeField] private Image backgroundImage;
    [SerializeField] private TextMeshProUGUI buttonText;

    [Header("Text Colors")]
    [SerializeField] private Color normalTextColor = Color.white;
    [SerializeField] private Color hoverTextColor = Color.white;

    [Header("Focus Outline (Keyboard / Gamepad)")]
    [SerializeField] private Color focusOutlineColor = new Color(1f, 0.92f, 0.25f, 1f);
    [SerializeField] private Vector2 focusOutlineDistance = new Vector2(4f, -4f);

    [Header("Scale Animation")]
    [SerializeField, Min(1f)] private float hoverScaleMultiplier = 1.08f;
    [SerializeField, Range(0.5f, 1f)] private float pressedScaleMultiplier = 0.94f;
    [SerializeField, Min(0.01f)] private float scaleDuration = 0.12f;
    [SerializeField, Min(0.01f)] private float colorDuration = 0.12f;

    [Header("Sound Effects")]
    [SerializeField] private AudioSource audioSource;
    [SerializeField] private AudioClip hoverSound;
    [SerializeField] private AudioClip clickSound;
    [SerializeField, Range(0f, 1f)] private float soundVolume = 1f;

    private Button button;
    private Outline focusOutline;
    private Vector3 originalScale;
    private Coroutine scaleCoroutine;
    private Coroutine colorCoroutine;
    private bool isHovered;
    private bool isSelected;

    private bool IsHighlighted => (isHovered || isSelected) && button != null && button.interactable;

    private void Awake()
    {
        button = GetComponent<Button>();
        originalScale = transform.localScale;

        if (backgroundImage == null)
            backgroundImage = button.targetGraphic as Image;
        if (buttonText == null)
            buttonText = GetComponentInChildren<TextMeshProUGUI>(true);
        if (buttonText != null && normalTextColor == Color.black && buttonText.color == Color.white)
            normalTextColor = buttonText.color;

        if (backgroundImage != null)
        {
            focusOutline = backgroundImage.GetComponent<Outline>();
            if (focusOutline == null)
                focusOutline = backgroundImage.gameObject.AddComponent<Outline>();
            focusOutline.effectColor = focusOutlineColor;
            focusOutline.effectDistance = focusOutlineDistance;
            focusOutline.enabled = false;
        }

        ApplyColors(false);
        transform.localScale = originalScale;
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        if (!button || !button.interactable) return;

        isHovered = true;
        PlaySound(hoverSound);
        RefreshHighlightVisual();
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        isHovered = false;
        RefreshHighlightVisual();
    }

    public void OnPointerDown(PointerEventData eventData)
    {
        if (!button || !button.interactable) return;

        PlaySound(clickSound);
        AnimateScale(originalScale * pressedScaleMultiplier);
    }

    public void OnPointerUp(PointerEventData eventData)
    {
        RefreshHighlightVisual();
    }

    public void OnSelect(BaseEventData eventData)
    {
        if (!button || !button.interactable) return;

        isSelected = true;
        PlaySound(hoverSound);
        RefreshHighlightVisual();
    }

    public void OnDeselect(BaseEventData eventData)
    {
        isSelected = false;
        RefreshHighlightVisual();
    }

    public void OnSubmit(BaseEventData eventData)
    {
        if (!isActiveAndEnabled || !button || !button.interactable) return;

        PlaySound(clickSound);
        transform.localScale = originalScale * pressedScaleMultiplier;
        RefreshHighlightVisual();
    }

    private void RefreshHighlightVisual()
    {
        bool highlighted = IsHighlighted;
        if (focusOutline != null)
            focusOutline.enabled = highlighted;
        if (isActiveAndEnabled)
        {
            AnimateColors(highlighted ? hoverTextColor : normalTextColor);
            AnimateScale(highlighted ? originalScale * hoverScaleMultiplier : originalScale);
        }
    }

    private void AnimateColors(Color targetText)
    {
        if (!isActiveAndEnabled) return;
        if (colorCoroutine != null) StopCoroutine(colorCoroutine);
        colorCoroutine = StartCoroutine(ColorRoutine(targetText));
    }

    private IEnumerator ColorRoutine(Color targetText)
    {
        Color startText = buttonText != null ? buttonText.color : normalTextColor;
        float elapsed = 0f;

        while (elapsed < colorDuration)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / colorDuration);

            if (buttonText != null)
                buttonText.color = Color.Lerp(startText, targetText, t);

            yield return null;
        }

        if (buttonText != null) buttonText.color = targetText;
        colorCoroutine = null;
    }

    private void AnimateScale(Vector3 targetScale)
    {
        if (!isActiveAndEnabled) return;
        if (scaleCoroutine != null) StopCoroutine(scaleCoroutine);
        scaleCoroutine = StartCoroutine(ScaleRoutine(targetScale));
    }

    private IEnumerator ScaleRoutine(Vector3 targetScale)
    {
        Vector3 startScale = transform.localScale;
        float elapsed = 0f;

        while (elapsed < scaleDuration)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / scaleDuration);
            t = t * t * (3f - 2f * t); // SmoothStep easing
            transform.localScale = Vector3.LerpUnclamped(startScale, targetScale, t);
            yield return null;
        }

        transform.localScale = targetScale;
        scaleCoroutine = null;
    }

    private void ApplyColors(bool hovered)
    {
        if (buttonText != null)
            buttonText.color = hovered ? hoverTextColor : normalTextColor;
    }

    private void PlaySound(AudioClip clip)
    {
        if (audioSource != null && clip != null)
            audioSource.PlayOneShot(clip, soundVolume);
    }

    private void OnDisable()
    {
        if (scaleCoroutine != null) StopCoroutine(scaleCoroutine);
        if (colorCoroutine != null) StopCoroutine(colorCoroutine);
        scaleCoroutine = null;
        colorCoroutine = null;
        isHovered = false;
        isSelected = false;
        if (focusOutline != null) focusOutline.enabled = false;

        if (button != null) ApplyColors(false);
        transform.localScale = originalScale;
    }
}
