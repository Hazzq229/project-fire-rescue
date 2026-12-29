using UnityEngine;

namespace TA.AdaptiveAnimation
{
    // Scene-only substitutions, selected by character rather than by input slot.
    public sealed class DemoDoorBindings : MonoBehaviour
    {
        [SerializeField] RuntimeAnimatorController fox, cat, foxDemo, catDemo;
        [SerializeField] ProceduralLayerDemoToggle controls;

        void Awake()
        {
            foreach (var door in FindObjectsByType<HGame.Objects.DoorInteractable>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (door.gameObject.scene == gameObject.scene && door.Hinge && door.Hinge.Find("GripFront"))
                    door.SideStepClose = true;
        }

        public void Bind(Animator animator)
        {
            if (!animator || animator.gameObject.scene != gameObject.scene) return;
            var current = animator.runtimeAnimatorController;
            var replacement = current == fox ? foxDemo : current == cat ? catDemo : null;
            if (!current || (current != fox && current != cat)) return;
            // Gameplay already uses the same interaction state and clip. Keep the
            // character's own locomotion, carry overrides and switch interaction.
            if (replacement) animator.runtimeAnimatorController = replacement;
            // Palm centres in hand.R bind space. The cat rig has no terminal hand bone.
            var palm = current == fox ? new Vector3(-.0008f, .00155f, .00055f)
                                      : new Vector3(-.027f, .18f, .024f);
            // Visible fingertip in the same hand.R space, for pressing a flat switch.
            var tip = current == fox ? new Vector3(-.001448f, .002656f, .001686f)
                                     : new Vector3(-.09923f, .28675f, .07964f);
            var reach = animator.gameObject.AddComponent<AdaptiveDoorReach>();
            reach.Configure(controls, palm, tip, doorsOnly: !replacement);
            if (current == fox) FitFoxJacket(animator, replacement ? null : reach);
        }

        // The fox's inner torso follows pelvis.R under the sleeve even when the jacket follows the arm.
        // Keep its skin inside the jacket in both idle and reach poses, without moving any rig bones.
        static void FitFoxJacket(Animator animator, AdaptiveDoorReach temporary)
        {
            var slot = animator.GetComponent<CharacterModelSlot>();
            if (!slot || !slot.generatedVisuals) return;
            var torso = System.Array.Find(slot.generatedVisuals.GetComponentsInChildren<SkinnedMeshRenderer>(true),
                skin => skin.name == "Badan");
            if (!torso) return;
            var bones = torso.bones;
            int index = System.Array.FindIndex(bones, bone => bone && bone.name == "pelvis.R");
            if (index < 0) return;
            var fit = new GameObject("JacketFit.R").transform;
            fit.SetParent(bones[index], false);
            const float foxInset = .13f; // Calibrated for the weighted vertices of Rubah_P1.
            fit.position = bones[index].position - animator.transform.right * foxInset;
            bones[index] = fit;
            if (temporary) temporary.SetDoorJacket(torso, bones);
            else torso.bones = bones;
        }
    }
}
