using HInteractions;
using TA.AdaptiveAnimation;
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
    [Min(0f)] public float interactionRadius = 2f;

    private bool isGlowing;
    private bool isHeld;
    private bool showInteractionUI = true;
    private Liftable liftable;
    private CooperativeCarryObject cooperativeCarry;
    private CooperativePropPrompt cooperativePrompt;
    private BoxCollider cooperativeShape;
    private int cooperativePlayerMask;

    private Vector3 CooperativeDetectionHalfExtents(Vector3 size) =>
        size * .5f + Vector3.one * Mathf.Max(0f, interactionRadius);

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

        bool playerNearby;
        if (cooperativePrompt)
        {
            bool ready = cooperativeCarry.isActiveAndEnabled;
            bool waiting = ready && cooperativeCarry.State == CooperativeCarryState.WaitingForPartner;
            playerNearby = ready && cooperativeCarry.State == CooperativeCarryState.Idle &&
                Physics.CheckBox(cooperativeShape.transform.TransformPoint(cooperativeShape.center),
                    CooperativeDetectionHalfExtents(cooperativeShape.size),
                    cooperativeShape.transform.rotation, cooperativePlayerMask, QueryTriggerInteraction.Ignore);
            cooperativePrompt.SetVisible(playerNearby || waiting, waiting);
        }
        else
        {
            bool held = liftable != null ? liftable.IsLifted : isHeld;
            playerNearby = !held && playerLayer.value != 0 && Physics.CheckSphere(transform.position, interactionRadius, playerLayer,
                QueryTriggerInteraction.Collide);
        }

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
        if (interactionUI != null && showInteractionUI)
            interactionUI.SetActive(active);
    }

    public void UseCooperativePrompt()
    {
        showInteractionUI = false;
        if (interactionUI != null)
            interactionUI.SetActive(false);
    }

    internal void BindCooperativePrompt(CooperativeCarryObject carry, BoxCollider shape, CooperativePropPrompt prompt,
        int playerReferenceLayer)
    {
        cooperativeCarry = carry;
        cooperativeShape = shape;
        cooperativePrompt = prompt;
        cooperativePlayerMask = playerLayer.value | (1 << playerReferenceLayer) |
            LayerMask.GetMask("PlayerBody", "Character", "Character 2");
        UseCooperativePrompt();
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
        if (cooperativePrompt)
            cooperativePrompt.SetVisible(false, false);
        SetInteractionState(false);
    }

    void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.yellow;

        if (cooperativeShape)
        {
            Transform shape = cooperativeShape.transform;
            DrawCooperativeGizmo(shape.TransformPoint(cooperativeShape.center), shape.rotation, cooperativeShape.size);
            return;
        }

#if UNITY_EDITOR
        if (!Application.isPlaying)
        {
            var settings = GetComponentInParent<ScenePropCarrySettings>();
            if (settings && !settings.CanBeLifted) return;
            foreach (var adapter in FindObjectsOfType<AdaptiveSceneProps>())
            {
                if (adapter.gameObject.scene != gameObject.scene || !adapter.TryGetCooperativePreview(transform,
                    out var center, out var rotation, out var size)) continue;
                DrawCooperativeGizmo(center, rotation, size);
                return;
            }
        }
#endif

        Gizmos.DrawWireSphere(
            transform.position,
            interactionRadius
        );
    }

    private void DrawCooperativeGizmo(Vector3 center, Quaternion rotation, Vector3 size)
    {
        Matrix4x4 previous = Gizmos.matrix;
        Gizmos.matrix = Matrix4x4.TRS(center, rotation, Vector3.one);
        Gizmos.DrawWireCube(Vector3.zero, CooperativeDetectionHalfExtents(size) * 2f);
        Gizmos.matrix = previous;
    }
}
