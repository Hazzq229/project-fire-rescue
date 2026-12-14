using UnityEditor;
using UnityEngine;

namespace DisasterSquad.PlayerHazard.Editor
{
    /// <summary>
    /// Editor-safe utility to attach the standalone Player Fire Hazard components to Assets/Prefabs/Player.prefab
    /// and validate inheritance on Assets/Prefabs/Player_Kucing.prefab without manual YAML or .meta edits.
    /// </summary>
    public static class PlayerFireHazardPrefabUtility
    {
        public const string PlayerPrefabPath = "Assets/Prefabs/Player.prefab";
        public const string PlayerKucingPrefabPath = "Assets/Prefabs/Player_Kucing.prefab";

        [MenuItem("Tools/Disaster Squad/Attach Fire Hazard Components to Player Prefab")]
        public static void AttachToPlayerPrefab()
        {
            GameObject prefabRoot = PrefabUtility.LoadPrefabContents(PlayerPrefabPath);
            if (prefabRoot == null)
            {
                Debug.LogError($"[PlayerFireHazardPrefabUtility] Failed to load prefab at '{PlayerPrefabPath}'.");
                return;
            }

            bool modified = false;
            try
            {
                if (prefabRoot.GetComponent<SpawnRespawnCountdownUI>() == null)
                {
                    prefabRoot.AddComponent<SpawnRespawnCountdownUI>();
                    modified = true;
                }

                if (prefabRoot.GetComponent<PlayerDamageVisualFeedback>() == null)
                {
                    prefabRoot.AddComponent<PlayerDamageVisualFeedback>();
                    modified = true;
                }

                if (prefabRoot.GetComponent<PlayerFireHazardHandler>() == null)
                {
                    prefabRoot.AddComponent<PlayerFireHazardHandler>();
                    modified = true;
                }

                if (modified)
                {
                    PrefabUtility.SaveAsPrefabAsset(prefabRoot, PlayerPrefabPath);
                    Debug.Log($"[PlayerFireHazardPrefabUtility] Attached fire hazard components to '{PlayerPrefabPath}'.");
                }
                else
                {
                    Debug.Log($"[PlayerFireHazardPrefabUtility] '{PlayerPrefabPath}' already has all fire hazard components.");
                }
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(prefabRoot);
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            ValidatePrefab(PlayerPrefabPath);
            ValidatePrefab(PlayerKucingPrefabPath);
        }

        private static void ValidatePrefab(string prefabPath)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            if (prefab == null)
            {
                Debug.LogError($"[PlayerFireHazardPrefabUtility] Missing prefab '{prefabPath}'.");
                return;
            }

            bool hasHandler = prefab.GetComponent<PlayerFireHazardHandler>() != null;
            bool hasFeedback = prefab.GetComponent<PlayerDamageVisualFeedback>() != null;
            bool hasCountdown = prefab.GetComponent<SpawnRespawnCountdownUI>() != null;

            if (!hasHandler || !hasFeedback || !hasCountdown)
            {
                Debug.LogError(
                    $"[PlayerFireHazardPrefabUtility] Validation failed on '{prefabPath}': " +
                    $"Handler={hasHandler}, VisualFeedback={hasFeedback}, CountdownUI={hasCountdown}.");
            }
            else
            {
                Debug.Log($"[PlayerFireHazardPrefabUtility] Verified all 3 fire hazard components on '{prefabPath}'.");
            }
        }
    }
}
