using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using SWBF2VR.Conquest;
using SWBF2VR.Loader;
using SWBF2VR.UI;
using SWBF2VR.Vehicles;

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
        private SwbfMusicStreamer _musicStreamer;
        private QuestPerformanceOptimizer _perfOptimizer;
        private CharacterGalleryManager _gallery;
        private VehicleGalleryManager _vehicleGallery;
        private QuestWifiFileServer _wifiServer;
        private VehicleManager _vehicles;
        private SpaceBattleManager _spaceBattle;
        private CollisionDebugView _collisionDebug;
        private GameObject _missingDataPanel;
        private TextMesh _missingDataText;
        private readonly List<string> _discoveredMaps = new List<string>();
        private int _currentMapIndex = -1;

        public SwbfMusicStreamer MusicStreamer => _musicStreamer;
        public QuestPerformanceOptimizer PerfOptimizer => _perfOptimizer;
        public CharacterGalleryManager Gallery => _gallery;
        public VehicleGalleryManager VehicleGallery => _vehicleGallery;
        public QuestWifiFileServer WifiServer => _wifiServer;
        public VehicleManager Vehicles => _vehicles;
        public SpaceBattleManager SpaceBattle => _spaceBattle;
        public CollisionDebugView CollisionDebug => _collisionDebug;

        private void Start()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            // Standalone Meta Quest performance tuning
            Application.targetFrameRate = 90;
            QualitySettings.vSyncCount = 0;
            if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline is UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset urp)
            {
                urp.shadowDistance = Mathf.Min(urp.shadowDistance, 60f);
            }
#endif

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
            if (!LocalConfig.IsValidLvlPcDir(lvlRoot))
            {
                string expected = Path.Combine(Application.persistentDataPath, "GameData", "data", "_lvl_pc");
                Debug.LogError($"[SWBF2VR] SWBF2 _lvl_pc directory not found: '{lvlRoot}'. Starting Wi-Fi setup server -> '{expected}'.");
                StartWifiSetupMode(expected);
                return;
            }

            DiscoverMaps(lvlRoot);
            EnsureVrSystems();

            // Load weapon, faction & vehicle arsenal BEFORE initial map load so vehicles/bots spawn on Frame 1
            VRBlasterSystem blasterSys = FindFirstObjectByType<VRBlasterSystem>();
            if (blasterSys != null && blasterSys.Arsenal == null)
            {
                blasterSys.ReloadArsenal(lvlRoot);
            }

            string initialMap = _config.defaultMapLvl;
            string initialMapFull = string.IsNullOrWhiteSpace(initialMap)
                ? string.Empty
                : Path.Combine(lvlRoot, initialMap.Replace('/', Path.DirectorySeparatorChar));
            if ((string.IsNullOrWhiteSpace(initialMap) || !File.Exists(initialMapFull)) && _discoveredMaps.Count > 0)
            {
                Debug.LogWarning($"[SWBF2VR] Default map '{initialMap}' not found; falling back to '{_discoveredMaps[0]}'.");
                initialMap = _discoveredMaps[0];
            }

            if (string.IsNullOrWhiteSpace(initialMap))
            {
                StartWifiSetupMode(lvlRoot);
                return;
            }

            LoadMap(initialMap);
        }

        private void EnsureWifiServer()
        {
            if (_wifiServer != null) return;
            var srvGo = new GameObject("Quest Wi-Fi File Server");
            _wifiServer = srvGo.AddComponent<QuestWifiFileServer>();
            _wifiServer.OnLaunchRequested += HandleWifiLaunchRequested;
        }

        public void ToggleWifiFileServer()
        {
            EnsureWifiServer();
            if (_wifiServer.IsRunning)
            {
                _wifiServer.StopServer();
            }
            else
            {
                _wifiServer.StartServer(8080);
            }
        }

        private void StartWifiSetupMode(string expectedLvlPath)
        {
            EnsureWifiServer();
            _wifiServer.StartServer(8080);
            ShowMissingDataNotice(expectedLvlPath);
        }

        private void HandleWifiLaunchRequested()
        {
            if (_missingDataPanel != null)
            {
                Destroy(_missingDataPanel);
                _missingDataPanel = null;
                _missingDataText = null;
            }
            if (PlayerRig != null)
            {
                PlayerRig.FreezeMovement = false;
            }

            _config = LocalConfig.Load();
            string lvlRoot = _config.GetLvlPcRoot();
            if (!LocalConfig.IsValidLvlPcDir(lvlRoot))
            {
                StartWifiSetupMode(Path.Combine(Application.persistentDataPath, "GameData", "data", "_lvl_pc"));
                return;
            }

            DiscoverMaps(lvlRoot);
            EnsureVrSystems();

            VRBlasterSystem blaster = FindFirstObjectByType<VRBlasterSystem>();
            blaster?.ReloadArsenal(lvlRoot);
            _musicStreamer?.InitializeMusic(lvlRoot);

            string map = _config.defaultMapLvl;
            string mapFull = string.IsNullOrWhiteSpace(map)
                ? string.Empty
                : Path.Combine(lvlRoot, map.Replace('/', Path.DirectorySeparatorChar));
            if ((string.IsNullOrWhiteSpace(map) || !File.Exists(mapFull)) && _discoveredMaps.Count > 0)
            {
                map = _discoveredMaps[0];
            }
            if (!string.IsNullOrWhiteSpace(map))
            {
                LoadMap(map);
            }
        }

        private void ShowMissingDataNotice(string expectedLvlPath)
        {
            if (_missingDataPanel != null) Destroy(_missingDataPanel);
            if (PlayerRig == null) PlayerRig = FindFirstObjectByType<VRPlayerRig>();
            if (PlayerRig != null)
            {
                // Prevent gravity from pulling the player through the empty void while reading the notice
                PlayerRig.FreezeMovement = true;
            }

            Vector3 camPos = PlayerRig != null && PlayerRig.PlayerCamera != null
                ? PlayerRig.PlayerCamera.transform.position
                : new Vector3(0f, 1.5f, 0f);
            Vector3 forward = PlayerRig != null && PlayerRig.PlayerCamera != null
                ? PlayerRig.PlayerCamera.transform.forward
                : Vector3.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.001f) forward = Vector3.forward;
            forward.Normalize();

            var panel = new GameObject("SWBF2_MissingDataNotice");
            panel.transform.position = camPos + forward * 2.2f;
            panel.transform.rotation = Quaternion.LookRotation(forward, Vector3.up);
            _missingDataPanel = panel;

            var bg = GameObject.CreatePrimitive(PrimitiveType.Quad);
            bg.transform.SetParent(panel.transform, false);
            bg.transform.localScale = new Vector3(2.6f, 1.35f, 1f);
            Destroy(bg.GetComponent<Collider>());
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit")
                ?? Shader.Find("Sprites/Default")
                ?? Shader.Find("Unlit/Color");
            if (unlit != null)
            {
                var mat = new Material(unlit);
                mat.color = new Color(0.06f, 0.08f, 0.14f, 0.95f);
                bg.GetComponent<Renderer>().sharedMaterial = mat;
            }

            var textGo = new GameObject("Text");
            textGo.transform.SetParent(panel.transform, false);
            textGo.transform.localPosition = new Vector3(0f, 0f, -0.02f);
            textGo.transform.localScale = Vector3.one * 0.015f;
            var tm = textGo.AddComponent<TextMesh>();
            tm.anchor = TextAnchor.MiddleCenter;
            tm.alignment = TextAlignment.Center;
            tm.fontSize = 36;
            tm.color = Color.white;
            _missingDataText = tm;
            UpdateMissingDataNoticeText(expectedLvlPath);
        }

        private void UpdateMissingDataNoticeText(string expectedLvlPath)
        {
            if (_missingDataText == null) return;
            string url = _wifiServer != null && _wifiServer.IsRunning ? _wifiServer.ServerUrl : "(Wi-Fi unavailable)";
            string status = _wifiServer != null ? _wifiServer.StatusSummary : string.Empty;
            _missingDataText.text =
                "BF2XR - Wi-Fi Game File Setup\n\n" +
                "1. On your PC (same Wi-Fi), open in any browser:\n" +
                url + "\n\n" +
                "2. Select your SWBF2 (2005) _lvl_pc folder & Upload\n" +
                status;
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

            _vehicles = FindFirstObjectByType<VehicleManager>();
            if (_vehicles == null)
            {
                var vehGo = new GameObject("Vehicle Manager");
                _vehicles = vehGo.AddComponent<VehicleManager>();
                _vehicles.PlayerRig = PlayerRig;
                _vehicles.BoltPool = boltPool;
                _vehicles.BlasterSystem = blaster;
                _vehicles.MenuUI = menuUI;
            }

            _spaceBattle = FindFirstObjectByType<SpaceBattleManager>();
            if (_spaceBattle == null)
            {
                var spaceGo = new GameObject("Space Battle Manager");
                _spaceBattle = spaceGo.AddComponent<SpaceBattleManager>();
                _spaceBattle.PlayerRig = PlayerRig;
                _spaceBattle.BoltPool = boltPool;
                _spaceBattle.BlasterSystem = blaster;
            }

            _conquest = FindFirstObjectByType<ConquestManager>();
            if (_conquest == null)
            {
                var conqGo = new GameObject("Conquest Manager");
                _conquest = conqGo.AddComponent<ConquestManager>();
                _conquest.PlayerRig = PlayerRig;
                _conquest.BoltPool = boltPool;
                _conquest.BlasterSystem = blaster;
                _conquest.Vehicles = _vehicles;
                _conquest.SpaceBattle = _spaceBattle;
            }
            _vehicles.Conquest = _conquest;
            _spaceBattle.Conquest = _conquest;

            VRWristHUD wristHud = FindFirstObjectByType<VRWristHUD>();
            if (wristHud == null)
            {
                var hudGo = new GameObject("VR Wrist HUD");
                wristHud = hudGo.AddComponent<VRWristHUD>();
                wristHud.PlayerRig = PlayerRig;
                wristHud.Conquest = _conquest;
            }

            _musicStreamer = FindFirstObjectByType<SwbfMusicStreamer>();
            if (_musicStreamer == null)
            {
                var musicGo = new GameObject("SWBF2 Music & Ambience");
                _musicStreamer = musicGo.AddComponent<SwbfMusicStreamer>();
            }
            _musicStreamer.InitializeMusic(_config.GetLvlPcRoot());

            _perfOptimizer = FindFirstObjectByType<QuestPerformanceOptimizer>();
            if (_perfOptimizer == null)
            {
                var perfGo = new GameObject("Quest Performance Optimizer");
                _perfOptimizer = perfGo.AddComponent<QuestPerformanceOptimizer>();
            }

            _gallery = FindFirstObjectByType<CharacterGalleryManager>();
            if (_gallery == null)
            {
                var galGo = new GameObject("Character Gallery Manager");
                _gallery = galGo.AddComponent<CharacterGalleryManager>();
                _gallery.PlayerRig = PlayerRig;
                _gallery.AutoBuildOnStart = false;
            }

            _vehicleGallery = FindFirstObjectByType<VehicleGalleryManager>();
            if (_vehicleGallery == null)
            {
                var vGalGo = new GameObject("Vehicle Gallery Manager");
                _vehicleGallery = vGalGo.AddComponent<VehicleGalleryManager>();
                _vehicleGallery.PlayerRig = PlayerRig;
                _vehicleGallery.Vehicles = _vehicles;
            }
        }

        private void Update()
        {
            if (_missingDataText != null && _wifiServer != null)
            {
                UpdateMissingDataNoticeText(string.Empty);
            }

            Keyboard kb = Keyboard.current;
            if (kb == null) return;

            if (kb.f8Key.wasPressedThisFrame)
            {
                _collisionDebug?.CycleMode();
            }

            if (kb.f9Key.wasPressedThisFrame)
            {
                PlayerRig?.ToggleDebugFlyMode();
            }

            if (_discoveredMaps.Count == 0) return;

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

        public void LoadCharacterGallery()
        {
            _vehicleGallery?.CloseGallery();
            _conquest?.ClearMatch();
            _collisionDebug = null;
            _currentWorld?.Dispose();
            _currentWorld = null;
            _activeMapLvl = "Character Gallery";
            _loadedInstanceCount = 0;

            VRBlasterSystem blaster = FindFirstObjectByType<VRBlasterSystem>();
            if (_gallery != null && blaster != null && blaster.Arsenal != null)
            {
                _gallery.BuildGallery(blaster.Arsenal);
            }
            else if (_gallery != null)
            {
                _gallery.OpenStandaloneGallery();
            }
        }

        public void LoadVehicleGallery()
        {
            _gallery?.CloseGallery();
            _conquest?.ClearMatch();
            _collisionDebug = null;
            _currentWorld?.Dispose();
            _currentWorld = null;
            _activeMapLvl = "Vehicle Gallery";
            _loadedInstanceCount = 0;

            VRBlasterSystem blaster = FindFirstObjectByType<VRBlasterSystem>();
            if (_vehicleGallery != null && blaster != null && blaster.Arsenal != null)
            {
                _vehicleGallery.BuildGallery(blaster.Arsenal);
            }
        }

        public void LoadMap(string relativeLvlPath)
        {
            if (string.IsNullOrWhiteSpace(relativeLvlPath)) return;

            _gallery?.CloseGallery();
            _vehicleGallery?.CloseGallery();
            _conquest?.ClearMatch();
            _collisionDebug = null;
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
                    if (PlayerRig.PlayerCamera != null)
                    {
                        PlayerRig.PlayerCamera.farClipPlane = _currentWorld.IsSpaceMap ? 6500f : 2000f;
                    }
                    PlayerRig.TeleportTo(_currentWorld.SuggestedSpawnPoint, _currentWorld.SuggestedSpawnRotation);
                }

                if (_currentWorld.RootObject != null)
                {
                    _collisionDebug = _currentWorld.RootObject.AddComponent<CollisionDebugView>();
                }

                _conquest?.StartMatchForWorld(_currentWorld);
                _musicStreamer?.StartAmbienceForMap(lvlRoot, relativeLvlPath);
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
