using UnityEngine;

namespace TA.AdaptiveAnimation
{
    /// <summary>Optional fit for a prop whose grip is shared by different character silhouettes.</summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(ScenePropCarrySettings))]
    public sealed class ModelCarryOffset : MonoBehaviour
    {
        [SerializeField] private GameObject characterModel;
        [Tooltip("Additional offset in CarryAnchor space. Moves the prop and both surface contacts together.")]
        [SerializeField] private Vector3 offset;

        public Vector3 ForModel(CharacterModelSlot slot) =>
            isActiveAndEnabled && slot && characterModel && slot.appliedModel == characterModel
                ? offset : Vector3.zero;
    }
}
