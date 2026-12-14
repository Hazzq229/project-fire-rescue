using HInteractions;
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
    private bool isHeld;
    private Liftable liftable;

    void Awake()
    {
        if (targetRenderer == null)
            targetRenderer = GetComponentInChildren<Renderer>();

        SetInteractionState(false);
    }

    void Update()
    {
        // AdaptiveSceneProps can add Liftable after this component's Awake.
        if (liftable == null)
            liftable = GetComponentInParent<Liftable>();

        // IsLifted only becomes true when a holder has successfully picked up the object.
        if (liftable != null ? liftable.IsLifted : isHeld)
        {
            if (isGlowing)
                SetInteractionState(false);

            return;
        }

        bool playerNearby = Physics.CheckSphere(
            transform.position,
            interactionRadius,
            playerLayer,
            QueryTriggerInteraction.Collide
        );

        if (playerNearby == isGlowing)
            return;

        SetInteractionState(playerNearby);
    }

    void SetInteractionState(bool active)
    {
        isGlowing = active;

        // Mengatur material
        if (targetRenderer != null)
        {
            Material selectedMaterial = active
                ? glowMaterial
                : normalMaterial;

            if (selectedMaterial != null)
                targetRenderer.sharedMaterial = selectedMaterial;
        }

        // Mengatur UI indikator
        if (interactionUI != null)
            interactionUI.SetActive(active);
    }

    // Dipanggil ketika barang berhasil diambil
    public void OnPickedUp()
    {
        isHeld = true;
        SetInteractionState(false);
    }

    // Dipanggil ketika barang dilepaskan
    public void OnDropped()
    {
        isHeld = false;
    }

    void OnDisable()
    {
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
