using System;
using System.IO;
using UnityEngine;

namespace SWBF2VR.Loader
{
    [Serializable]
    public class LocalConfig
    {
        public string gameInstallPath = string.Empty;
        public string defaultMapLvl = "tat/tat2.lvl";
        public bool loadCollisionMeshes = true;
        public bool enableVrRig = true;

        /// <summary>
        /// Resolves local_config.json from the repo root (in Editor) or next to the executable / persistentDataPath (in builds).
        /// </summary>
        public static LocalConfig Load()
        {
            string[] candidates =
            {
                // Repo root: <repo>/UnityProject/Assets -> <repo>/local_config.json
                Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "local_config.json")),
                // UnityProject root
                Path.GetFullPath(Path.Combine(Application.dataPath, "..", "local_config.json")),
                // Standalone build folder / persistent data
                Path.Combine(Application.persistentDataPath, "local_config.json")
            };

            foreach (string path in candidates)
            {
                if (File.Exists(path))
                {
                    try
                    {
                        string json = File.ReadAllText(path);
                        LocalConfig cfg = JsonUtility.FromJson<LocalConfig>(json);
                        if (cfg != null)
                        {
                            Debug.Log($"[SWBF2VR] Loaded local config from: {path}");
                            return cfg;
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[SWBF2VR] Failed to parse {path}: {ex.Message}");
                    }
                }
            }

            Debug.LogWarning("[SWBF2VR] local_config.json not found. Create one from local_config.example.json.");
            return new LocalConfig();
        }

        public string GetLvlPcRoot()
        {
            if (string.IsNullOrWhiteSpace(gameInstallPath))
            {
                return string.Empty;
            }
            return Path.Combine(gameInstallPath, "GameData", "data", "_lvl_pc");
        }
    }
}
