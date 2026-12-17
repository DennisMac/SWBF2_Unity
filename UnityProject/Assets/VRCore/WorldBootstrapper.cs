using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using SWBF2VR.Conquest;
using SWBF2VR.Loader;
using SWBF2VR.UI;

namespace SWBF2VR.Core
{
    /// <summary>
    /// Entry point in MainVR.unity. Reads local_config.json, loads a SWBF2 (2005) map .lvl via LibSWBF2,
    /// places the VR player rig on the ground, and lets you cycle maps with [ and ] during desktop testing.
    /// </summary>
    public class WorldBootstrapper : MonoBehaviour
    {
        [Header("References")]
        public VRPlayerRig PlayerRig;

        [Header("Overrides (leave empty to use local_config.json)")]
        public string OverrideGameInstallPath = string.Empty;
        public string OverrideMapLvl = string.Empty;

        [Header("Runtime Info (Read-Only)")]
        [SerializeField] private string _activeMapLvl;
        [SerializeField] private int _loadedInstanceCount;

        public string ActiveMapLvl => _activeMapLvl;
        public IReadOnlyList<string> DiscoveredMaps => _discoveredMaps;

        private LocalConfig _config;
        private LoadedWorldResult _currentWorld;
        private ConquestManager _conquest;
        private readonly List<string> _discoveredMaps = new List<string>();
        private int _currentMapIndex = -1;

        private void Start()
        {
            _config = LocalConfig.Load();
            if (!string.IsNullOrWhiteSpace(OverrideGameInstallPath))
            {
                _config.gameInstallPath = OverrideGameInstallPath;
            }
            if (!string.IsNullOrWhiteSpace(OverrideMapLvl))
            {
                _config.defaultMapLvl = OverrideMapLvl;
            }

            string lvlRoot = _config.GetLvlPcRoot();
            if (string.IsNullOrWhiteSpace(lvlRoot) || !Directory.Exists(lvlRoot))
            {
                Debug.LogError($"[SWBF2VR] SWBF2 _lvl_pc directory not found: '{lvlRoot}'. Set 'gameInstallPath' in local_config.json.");
                return;
            }

            DiscoverMaps(lvlRoot);
            EnsureVrSystems();
            LoadMap(_config.defaultMapLvl);
        }

        private void EnsureVrSystems()
        {
            if (PlayerRig == null) PlayerRig = FindFirstObjectByType<VRPlayerRig>();
            if (PlayerRig != null && PlayerRig.PlayerCamera != null && PlayerRig.PlayerCamera.farClipPlane < 2000f)
            {
                PlayerRig.PlayerCamera.farClipPlane = 2000f;
            }

            VRMenuUI menuUI = FindFirstObjectByType<VRMenuUI>();
            if (menuUI == null)
            {
                var menuGo = new GameObject("VR Menu UI");
                menuUI = menuGo.AddComponent<VRMenuUI>();
                menuUI.Bootstrapper = this;
                menuUI.PlayerRig = PlayerRig;
            }

            BlasterBoltPool boltPool = FindFirstObjectByType<BlasterBoltPool>();
            if (boltPool == null)
            {
                var poolGo = new GameObject("Blaster Bolt Pool");
                boltPool = poolGo.AddComponent<BlasterBoltPool>();
            }

            VRBlasterSystem blaster = FindFirstObjectByType<VRBlasterSystem>();
            if (blaster == null)
            {
                var blasterGo = new GameObject("VR Blaster System");
                blaster = blasterGo.AddComponent<VRBlasterSystem>();
                blaster.PlayerRig = PlayerRig;
                blaster.MenuUI = menuUI;
                blaster.BoltPool = boltPool;
            }

            _conquest = FindFirstObjectByType<ConquestManager>();
            if (_conquest == null)
            {
                var conqGo = new GameObject("Conquest Manager");
                _conquest = conqGo.AddComponent<ConquestManager>();
                _conquest.PlayerRig = PlayerRig;
                _conquest.BoltPool = boltPool;
                _conquest.BlasterSystem = blaster;
            }

            VRWristHUD wristHud = FindFirstObjectByType<VRWristHUD>();
            if (wristHud == null)
            {
                var hudGo = new GameObject("VR Wrist HUD");
                wristHud = hudGo.AddComponent<VRWristHUD>();
                wristHud.PlayerRig = PlayerRig;
                wristHud.Conquest = _conquest;
            }
        }

        private void Update()
        {
            Keyboard kb = Keyboard.current;
            if (kb == null || _discoveredMaps.Count == 0) return;

            if (kb.rightBracketKey.wasPressedThisFrame)
            {
                _currentMapIndex = (_currentMapIndex + 1) % _discoveredMaps.Count;
                LoadMap(_discoveredMaps[_currentMapIndex]);
            }
            else if (kb.leftBracketKey.wasPressedThisFrame)
            {
                _currentMapIndex = (_currentMapIndex - 1 + _discoveredMaps.Count) % _discoveredMaps.Count;
                LoadMap(_discoveredMaps[_currentMapIndex]);
            }
        }

        public void LoadMap(string relativeLvlPath)
        {
            if (string.IsNullOrWhiteSpace(relativeLvlPath)) return;

            _conquest?.ClearMatch();
            _currentWorld?.Dispose();
            _currentWorld = null;

            string lvlRoot = _config.GetLvlPcRoot();
            try
            {
                _currentWorld = WorldImporter.LoadMap(lvlRoot, relativeLvlPath, _config.loadCollisionMeshes);
                _activeMapLvl = _currentWorld.WorldName;
                _loadedInstanceCount = _currentWorld.InstanceCount;

                int idx = _discoveredMaps.FindIndex(m => string.Equals(m, relativeLvlPath, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0) _currentMapIndex = idx;

                if (PlayerRig != null)
                {
                    PlayerRig.TeleportTo(_currentWorld.SuggestedSpawnPoint, _currentWorld.SuggestedSpawnRotation);
                }

                _conquest?.StartMatchForWorld(_currentWorld);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[SWBF2VR] Error loading map '{relativeLvlPath}': {ex}");
            }
        }

        private void DiscoverMaps(string lvlRoot)
        {
            _discoveredMaps.Clear();
            string[] ignoredDirs = { "COMMON", "Shell", "fpm", "load", "movies", "side", "sound", "Test" };
            var ignoredSet = new HashSet<string>(ignoredDirs, StringComparer.OrdinalIgnoreCase);

            foreach (string dir in Directory.GetDirectories(lvlRoot))
            {
                string folderName = Path.GetFileName(dir);
                if (ignoredSet.Contains(folderName)) continue;

                foreach (string file in Directory.GetFiles(dir, "*.lvl"))
                {
                    string fileName = Path.GetFileName(file);
                    // Skip *_sky.lvl or *_con.lvl helper packs if present; main maps are e.g. tat2.lvl, nab2.lvl
                    if (fileName.IndexOf("sky", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    _discoveredMaps.Add($"{folderName}/{fileName}");
                }
            }
            _discoveredMaps.Sort(StringComparer.OrdinalIgnoreCase);
            Debug.Log($"[SWBF2VR] Discovered {_discoveredMaps.Count} map LVLs in {lvlRoot}. Press '[' or ']' in Play Mode to cycle maps.");
        }

        private void OnDestroy()
        {
            _currentWorld?.Dispose();
            _currentWorld = null;
        }
    }
}
