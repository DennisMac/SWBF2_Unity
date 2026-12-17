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
        /// Resolves local_config.json from the repo root (in Editor) or persistentDataPath (in standalone / Quest builds).
        /// On Android/Quest, automatically falls back to Application.persistentDataPath if GameData/data/_lvl_pc was pushed there.
        /// </summary>
        public static LocalConfig Load()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            string[] candidates =
            {
                Path.Combine(Application.persistentDataPath, "local_config.json"),
                "/sdcard/SWBF2/local_config.json"
            };
#else
            string[] candidates =
            {
                // Repo root: <repo>/UnityProject/Assets -> <repo>/local_config.json
                Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "local_config.json")),
                // UnityProject root
                Path.GetFullPath(Path.Combine(Application.dataPath, "..", "local_config.json")),
                // Standalone build folder / persistent data
                Path.Combine(Application.persistentDataPath, "local_config.json")
            };
#endif

            LocalConfig loaded = null;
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
                            loaded = cfg;
                            break;
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[SWBF2VR] Failed to parse {path}: {ex.Message}");
                    }
                }
            }

            if (loaded == null)
            {
                loaded = new LocalConfig();
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            if (string.IsNullOrWhiteSpace(loaded.GetLvlPcRoot()) || !Directory.Exists(loaded.GetLvlPcRoot()))
            {
                string[] autoRoots =
                {
                    Application.persistentDataPath,
                    "/sdcard/SWBF2"
                };
                foreach (string root in autoRoots)
                {
                    string candidateLvl = Path.Combine(root, "GameData", "data", "_lvl_pc");
                    if (Directory.Exists(candidateLvl))
                    {
                        loaded.gameInstallPath = root;
                        Debug.Log($"[SWBF2VR] Auto-detected Quest SWBF2 data root: {root}");
                        return loaded;
                    }
                }
            }
#endif

            if (string.IsNullOrWhiteSpace(loaded.gameInstallPath))
            {
                Debug.LogWarning("[SWBF2VR] local_config.json not found. Create one from local_config.example.json (or push LVL files via Scripts/InstallToQuest.ps1).");
            }
            return loaded;
        }

        public string GetLvlPcRoot()
        {
            if (string.IsNullOrWhiteSpace(gameInstallPath))
            {
                return string.Empty;
            }
            string trimmed = gameInstallPath.TrimEnd('/', '\\');
            if (trimmed.EndsWith("_lvl_pc", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed;
            }
            return Path.Combine(trimmed, "GameData", "data", "_lvl_pc");
        }
    }
}
