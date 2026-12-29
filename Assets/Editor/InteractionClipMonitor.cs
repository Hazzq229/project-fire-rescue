using System.Linq;
using UnityEditor;
using UnityEngine;

// Runtime overrides are private to each player. The controller graph shows the original slots.
public class InteractionClipMonitor : EditorWindow
{
    [MenuItem("Tools/Fire Rescue/Interaction Clip Monitor")]
    static void Open()
    {
        GetWindow<InteractionClipMonitor>("Interaction Clips").minSize = new Vector2(500, 290);
    }

    void OnInspectorUpdate()
    {
        if (EditorApplication.isPlaying) Repaint();
    }

    void OnGUI()
    {
        EditorGUILayout.LabelField("Animator  /  Interaction clips", EditorStyles.boldLabel);
        EditorGUILayout.HelpBox("Survivor: Pickup (lift / place) and CarryHold (support). Hose: HoseHold. " +
            "A layer with zero weight does not contribute to the pose.", MessageType.Info);
        if (!EditorApplication.isPlaying)
        {
            EditorGUILayout.LabelField("Enter Play Mode to inspect both spawned players.");
            return;
        }
        foreach (var id in new[] { "Player1", "Player2" })
        {
            var player = GameObject.Find(id);
            var animator = player ? player.GetComponent<Animator>() : null;
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(id, EditorStyles.boldLabel);
            if (!animator || !animator.isInitialized)
            {
                EditorGUILayout.LabelField("Waiting for player");
                continue;
            }
            for (int i = 0; i < animator.layerCount; i++)
            {
                string layer = animator.GetLayerName(i);
                float weight = i == 0 ? 1 : animator.GetLayerWeight(i);
                string current = Describe(animator.GetCurrentAnimatorStateInfo(i), animator.GetCurrentAnimatorClipInfo(i));
                EditorGUILayout.LabelField($"{layer}  ({weight:0.00})", current);
                if (animator.IsInTransition(i))
                    EditorGUILayout.LabelField("Next", Describe(animator.GetNextAnimatorStateInfo(i), animator.GetNextAnimatorClipInfo(i)));
            }
        }
    }

    static string Describe(AnimatorStateInfo state, AnimatorClipInfo[] clips)
    {
        var name = new[] { "Pickup", "CarryHold", "HoseHold", "ObjectInteraction", "Walking", "Dash", "Idle 0" }
            .FirstOrDefault(s => Animator.StringToHash(s) == state.shortNameHash);
        var clipNames = string.Join(", ", clips.Where(c => c.clip).Select(c => c.clip.name));
        return (name ?? "Other") + "  /  " + clipNames;
    }
}
