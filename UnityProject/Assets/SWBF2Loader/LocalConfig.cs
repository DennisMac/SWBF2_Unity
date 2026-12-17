using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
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
        /// Resolves SWBF2 (2005) game path automatically:
        /// - Checks local_config.json (repo root, next to .exe, or persistentDataPath)
        /// - On Windows/PCVR: checks GameData next to .exe, Steam/GOG registry + Steam libraryfolders.vdf,
        ///   and common Steam/GOG/EA paths across all fixed drives, caching the discovered path.
        /// - On Android/Quest: auto-detects persistentDataPath/GameData/data/_lvl_pc (populated via Wi-Fi or ADB).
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
                // Standalone build folder (next to BF2XR.exe) / UnityProject root
                Path.GetFullPath(Path.Combine(Application.dataPath, "..", "local_config.json")),
                // Persistent data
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

            if (HasValidLvlRoot(loaded))
            {
                return loaded;
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            string[] autoRoots =
            {
                Application.persistentDataPath,
                "/sdcard/SWBF2"
            };
            foreach (string root in autoRoots)
            {
                if (IsValidLvlPcDir(Path.Combine(root, "GameData", "data", "_lvl_pc")))
                {
                    loaded.gameInstallPath = root;
                    Debug.Log($"[SWBF2VR] Auto-detected Quest SWBF2 data root: {root}");
                    return loaded;
                }
            }
#else
            string detected = AutoDetectWindowsInstall();
            if (!string.IsNullOrEmpty(detected))
            {
                loaded.gameInstallPath = detected;
                Debug.Log($"[SWBF2VR] Auto-detected retail SWBF2 (2005) install: {detected}");
                TrySaveCachedConfig(loaded);
                return loaded;
            }
#endif

            Debug.LogWarning("[SWBF2VR] SWBF2 (2005) _lvl_pc directory not found yet.");
            return loaded;
        }

        public static bool HasValidLvlRoot(LocalConfig cfg)
        {
            if (cfg == null) return false;
            return IsValidLvlPcDir(cfg.GetLvlPcRoot());
        }

        public static bool IsValidLvlPcDir(string lvlDir)
        {
            if (string.IsNullOrWhiteSpace(lvlDir) || !Directory.Exists(lvlDir))
            {
                return false;
            }
            // Require core.lvl and common.lvl so leftover/uninstalled Steam or mod folders are skipped
            return File.Exists(Path.Combine(lvlDir, "core.lvl"))
                && File.Exists(Path.Combine(lvlDir, "common.lvl"));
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

#if !(UNITY_ANDROID && !UNITY_EDITOR)
        private static string AutoDetectWindowsInstall()
        {
            var rootsToCheck = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddCandidate(string dir)
            {
                if (string.IsNullOrWhiteSpace(dir)) return;
                string clean = dir.Trim().Trim('"').TrimEnd('/', '\\');
                if (clean.Length > 2 && seen.Add(clean))
                {
                    rootsToCheck.Add(clean);
                }
            }

            // 1. Dropped directly next to BF2XR.exe or in persistentDataPath
            try { AddCandidate(Path.GetFullPath(Path.Combine(Application.dataPath, ".."))); } catch { }
            AddCandidate(Application.persistentDataPath);

            // 2. Scan Steam's libraryfolders.vdf + common Steam / GOG / EA / Epic folders across all fixed drives (C..Z)
            string[] steamRootSubPaths =
            {
                @"Program Files (x86)\Steam",
                @"Program Files\Steam",
                @"Steam"
            };

            string[] relativeSubPaths =
            {
                @"Program Files (x86)\Steam\steamapps\common\Star Wars Battlefront II Classic",
                @"Program Files (x86)\Steam\steamapps\common\Star Wars Battlefront II",
                @"Program Files\Steam\steamapps\common\Star Wars Battlefront II Classic",
                @"Program Files\Steam\steamapps\common\Star Wars Battlefront II",
                @"SteamLibrary\steamapps\common\Star Wars Battlefront II Classic",
                @"SteamLibrary\steamapps\common\Star Wars Battlefront II",
                @"Steam\steamapps\common\Star Wars Battlefront II Classic",
                @"Steam\steamapps\common\Star Wars Battlefront II",
                @"Program Files (x86)\GOG Galaxy\Games\Star Wars - Battlefront 2",
                @"Program Files (x86)\GOG Galaxy\Games\Star Wars - Battlefront II",
                @"Program Files\GOG Galaxy\Games\Star Wars - Battlefront 2",
                @"GOG Galaxy\Games\Star Wars - Battlefront 2",
                @"GOG Galaxy\Games\Star Wars - Battlefront II",
                @"GOG Games\Star Wars - Battlefront 2",
                @"GOG Games\Star Wars - Battlefront II",
                @"Games\Star Wars - Battlefront 2",
                @"Games\Star Wars Battlefront II",
                @"Games\Star Wars Battlefront II Classic",
                @"Program Files\EA Games\Star Wars Battlefront II",
                @"Program Files (x86)\Origin Games\Star Wars Battlefront II",
                @"Program Files\Epic Games\StarWarsBattlefront2",
                @"Program Files (x86)\LucasArts\Star Wars Battlefront II"
            };

            try
            {
                foreach (DriveInfo drive in DriveInfo.GetDrives())
                {
                    if (!drive.IsReady || (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable)) continue;
                    string root = drive.RootDirectory.FullName;

                    // Parse any Steam libraryfolders.vdf on this drive to find custom Steam library folders
                    foreach (string steamSub in steamRootSubPaths)
                    {
                        string steamRoot = Path.Combine(root, steamSub);
                        string vdfPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
                        if (!File.Exists(vdfPath)) continue;

                        AddSteamLibraryCandidates(steamRoot, AddCandidate);
                        try
                        {
                            string vdf = File.ReadAllText(vdfPath);
                            MatchCollection matches = Regex.Matches(vdf, "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
                            foreach (Match m in matches)
                            {
                                string libPath = m.Groups[1].Value.Replace("\\\\", "\\");
                                AddSteamLibraryCandidates(libPath, AddCandidate);
                            }
                        }
                        catch { }
                    }

                    foreach (string rel in relativeSubPaths)
                    {
                        AddCandidate(Path.Combine(root, rel));
                    }
                }
            }
            catch { }

            foreach (string candidate in rootsToCheck)
            {
                string lvlDir = Path.Combine(candidate, "GameData", "data", "_lvl_pc");
                if (IsValidLvlPcDir(lvlDir))
                {
                    return candidate;
                }
            }

            return string.Empty;
        }

        private static void AddSteamLibraryCandidates(string steamLibRoot, Action<string> add)
        {
            if (string.IsNullOrWhiteSpace(steamLibRoot)) return;
            add(Path.Combine(steamLibRoot, "steamapps", "common", "Star Wars Battlefront II Classic"));
            add(Path.Combine(steamLibRoot, "steamapps", "common", "Star Wars Battlefront II"));
        }

        private static void TrySaveCachedConfig(LocalConfig cfg)
        {
            // Only cache in standalone builds (never clobber repo/Editor config)
#if !UNITY_EDITOR
            try
            {
                string outPath = Path.Combine(Application.persistentDataPath, "local_config.json");
                File.WriteAllText(outPath, JsonUtility.ToJson(cfg, prettyPrint: true));
            }
            catch { }
#endif
        }
#endif
    }
}
