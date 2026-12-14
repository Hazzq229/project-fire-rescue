using UnityEngine;

public class ProximityGlow : MonoBehaviour
{
    [Header("Material Settings")]
    public Renderer targetRenderer;
    public Material normalMaterial;
    public Material glowMaterial;

    [Header("Interaction UI")]
    public GameObject interactionUI;

    [Header("Detection Settings")]
    public LayerMask playerLayer;
    public float interactionRadius = 2f;

    private bool isGlowing;

    void Awake()
    {
        if (targetRenderer == null)
            targetRenderer = GetComponentInChildren<Renderer>();

        SetInteractionState(false);
    }

    void Update()
    {
        bool playerNearby = Physics.CheckSphere(
            transform.position,
            interactionRadius,
            playerLayer,
            QueryTriggerInteraction.Collide
        );

        if (playerNearby == isGlowing)
            return;

        isGlowing = playerNearby;

        SetInteractionState(isGlowing);
    }

    void SetInteractionState(bool active)
    {
        // Mengatur material glow
        if (targetRenderer != null)
        {
            Material selectedMaterial = active
                ? glowMaterial
                : normalMaterial;

            if (selectedMaterial != null)
                targetRenderer.sharedMaterial = selectedMaterial;
        }

        // Mengatur UI indikator interaksi
        if (interactionUI != null)
            interactionUI.SetActive(active);
    }

    void OnDisable()
    {
        isGlowing = false;

        SetInteractionState(false);
    }

    void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.yellow;

        Gizmos.DrawWireSphere(
            transform.position,
            interactionRadius
        );
    }
}