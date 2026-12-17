using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Unity.XR.CoreUtils;
using SWBF2VR.Conquest;
using SWBF2VR.Core;
using SWBF2VR.Loader;
using SWBF2VR.UI;

namespace SWBF2VR.Editor
{
    /// <summary>
    /// Creates VR-ready URP assets, sets stereo rendering settings, and builds Assets/Scenes/MainVR.unity.
    /// Can be run via Unity menu ("SWBF2 VR / Setup Project & MainVR Scene") or batchmode -executeMethod.
    /// </summary>
    public static class ProjectSetupTool
    {
        private const string SettingsDir = "Assets/Settings";
        private const string ScenesDir = "Assets/Scenes";
        private const string PipelineAssetPath = "Assets/Settings/URP_VR_Pipeline.asset";
        private const string RendererAssetPath = "Assets/Settings/URP_VR_Renderer.asset";
        private const string MainScenePath = "Assets/Scenes/MainVR.unity";

        [MenuItem("SWBF2 VR/Setup Project & MainVR Scene")]
        public static void SetupAll()
        {
            EnsureFolder(SettingsDir);
            EnsureFolder(ScenesDir);

            ConfigurePlayerSettings();
            SetupUrpPipeline();
            CreateMainVrScene();

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[SWBF2VR] Project setup complete! Open Assets/Scenes/MainVR.unity and press Play.");
        }

        [MenuItem("SWBF2 VR/Smoke Test Default Map Load")]
        public static void SmokeTestLoadDefaultMap()
        {
            LocalConfig cfg = LocalConfig.Load();
            string lvlRoot = cfg.GetLvlPcRoot();
            Debug.Log($"[SWBF2VR-TEST] Testing load of '{cfg.defaultMapLvl}' from '{lvlRoot}'...");
            using (LoadedWorldResult world = WorldImporter.LoadMap(lvlRoot, cfg.defaultMapLvl, cfg.loadCollisionMeshes))
            {
                Debug.Log($"[SWBF2VR-TEST] SUCCESS: World='{world.WorldName}', Instances={world.InstanceCount}, CollPrims={world.CollisionPrimitiveCount}, Spawn={world.SuggestedSpawnPoint}");
            }
        }

        [MenuItem("SWBF2 VR/Smoke Test Multi-Map Switch")]
        public static void SmokeTestMultipleMaps()
        {
            LocalConfig cfg = LocalConfig.Load();
            string lvlRoot = cfg.GetLvlPcRoot();
            string[] maps = { "tat/tat2.lvl", "kam/kam1.lvl", "kas/kas2.lvl", "cor/cor1.lvl", "end/end1.lvl" };
            foreach (string map in maps)
            {
                string fullPath = Path.Combine(lvlRoot, map.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(fullPath))
                {
                    Debug.LogWarning($"[SWBF2VR-TEST] Skipping missing map: {map}");
                    continue;
                }
                using (LoadedWorldResult world = WorldImporter.LoadMap(lvlRoot, map, true))
                {
                    Debug.Log($"[SWBF2VR-TEST] OK '{map}': Instances={world.InstanceCount}, CollPrims={world.CollisionPrimitiveCount}, Spawn={world.SuggestedSpawnPoint}");
                }
            }
            Debug.Log("[SWBF2VR-TEST] ALL MULTI-MAP SWITCHES SUCCEEDED!");
        }

        [MenuItem("SWBF2 VR/Smoke Test Weapons & Skydomes")]
        public static void SmokeTestWeaponsAndSky()
        {
            SetupAll();

            LocalConfig cfg = LocalConfig.Load();
            string lvlRoot = cfg.GetLvlPcRoot();

            using (var arsenal = new WeaponArsenalLoader())
            {
                arsenal.Load(lvlRoot);
                Debug.Log($"[SWBF2VR-TEST] Weapons loaded: {arsenal.Weapons.Count}");
                foreach (WeaponDefinition w in arsenal.Weapons)
                {
                    string meshInfo = w.Model != null && w.Model.RenderMesh != null
                        ? $"{w.Model.Name} ({w.Model.RenderMesh.vertexCount} verts)"
                        : "FALLBACK";
                    Debug.Log($"[SWBF2VR-TEST]   Weapon '{w.DisplayName}' -> Mesh={meshInfo}, Clip={w.ClipSize}, Delay={w.ShotDelay:F2}s, Muzzle={w.MuzzleLocalPosition}");
                }
            }

            string[] skyMaps = { "tat/tat2.lvl", "kam/kam1.lvl", "cor/cor1.lvl" };
            foreach (string map in skyMaps)
            {
                using (LoadedWorldResult world = WorldImporter.LoadMap(lvlRoot, map, true))
                {
                    Debug.Log($"[SWBF2VR-TEST] SkyTest '{map}': Instances={world.InstanceCount}, CollPrims={world.CollisionPrimitiveCount}, SkyMeshes={world.SkyMeshCount}");
                }
            }
            Debug.Log("[SWBF2VR-TEST] WEAPONS & SKYDOMES VERIFICATION PASSED!");
        }

        private static void ConfigurePlayerSettings()
        {
            PlayerSettings.companyName = "ClassicFrontVR";
            PlayerSettings.productName = "ClassicFrontVR";
            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.stereoRenderingPath = StereoRenderingPath.Instancing;
        }

        private static void SetupUrpPipeline()
        {
            UniversalRenderPipelineAsset pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(PipelineAssetPath);
            if (pipeline == null)
            {
                UniversalRendererData rendererData = ScriptableObject.CreateInstance<UniversalRendererData>();
                rendererData.name = "URP_VR_Renderer";
                AssetDatabase.CreateAsset(rendererData, RendererAssetPath);

                pipeline = UniversalRenderPipelineAsset.Create(rendererData);
                pipeline.name = "URP_VR_Pipeline";
                pipeline.msaaSampleCount = 4;
                pipeline.supportsHDR = false; // Better VR performance & Quest compatibility
                pipeline.useSRPBatcher = true;
                pipeline.shadowDistance = 120f;
                pipeline.shadowCascadeCount = 2;

                AssetDatabase.CreateAsset(pipeline, PipelineAssetPath);
                AssetDatabase.SaveAssets();
            }

            GraphicsSettings.defaultRenderPipeline = pipeline;
            for (int i = 0; i < QualitySettings.names.Length; i++)
            {
                QualitySettings.SetQualityLevel(i, applyExpensiveChanges: false);
                QualitySettings.renderPipeline = pipeline;
            }
        }

        private static void CreateMainVrScene()
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Sun / Directional Light
            var lightGo = new GameObject("Directional Light");
            var sun = lightGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 1.25f;
            sun.color = new Color(1.0f, 0.96f, 0.88f);
            sun.shadows = LightShadows.Soft;
            lightGo.transform.rotation = Quaternion.Euler(48f, -32f, 0f);

            // Ambient lighting suitable for outdoor SWBF2 maps
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.55f, 0.65f, 0.80f);
            RenderSettings.ambientEquatorColor = new Color(0.45f, 0.42f, 0.38f);
            RenderSettings.ambientGroundColor = new Color(0.25f, 0.22f, 0.18f);
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogColor = new Color(0.76f, 0.72f, 0.65f);
            RenderSettings.fogStartDistance = 120f;
            RenderSettings.fogEndDistance = 420f;

            // XR Origin / VR Player Rig
            var rigGo = new GameObject("XR Origin (VR Player)");
            var xrOrigin = rigGo.AddComponent<XROrigin>();
            var playerRig = rigGo.AddComponent<VRPlayerRig>();

            var cameraOffsetGo = new GameObject("Camera Offset");
            cameraOffsetGo.transform.SetParent(rigGo.transform, false);
            xrOrigin.CameraFloorOffsetObject = cameraOffsetGo;
            xrOrigin.RequestedTrackingOriginMode = XROrigin.TrackingOriginMode.Floor;
            playerRig.CameraOffset = cameraOffsetGo.transform;

            var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
            camGo.transform.SetParent(cameraOffsetGo.transform, false);
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 2000f;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.58f, 0.68f, 0.82f);
            camGo.AddComponent<AudioListener>();
            camGo.AddComponent<UniversalAdditionalCameraData>();

            // Bind OpenXR HMD pose via Input System TrackedPoseDriver
            var tpd = camGo.AddComponent<TrackedPoseDriver>();
            tpd.positionInput = new InputActionProperty(new InputAction("HMD Position", binding: "<XRHMD>/centerEyePosition"));
            tpd.rotationInput = new InputActionProperty(new InputAction("HMD Rotation", binding: "<XRHMD>/centerEyeRotation"));
            tpd.trackingStateInput = new InputActionProperty(new InputAction("HMD TrackingState", binding: "<XRHMD>/trackingState"));

            xrOrigin.Camera = cam;
            playerRig.PlayerCamera = cam;

            // Left & Right Hand anchors (with simple debug controller markers)
            playerRig.LeftHand = CreateHandAnchor("LeftHand Controller", cameraOffsetGo.transform, new Vector3(-0.22f, 1.15f, 0.35f));
            playerRig.RightHand = CreateHandAnchor("RightHand Controller", cameraOffsetGo.transform, new Vector3(0.22f, 1.15f, 0.35f));

            // World Bootstrapper
            var bootGo = new GameObject("SWBF2 World Bootstrapper");
            var bootstrapper = bootGo.AddComponent<WorldBootstrapper>();
            bootstrapper.PlayerRig = playerRig;

            // In-Headset World Space VR Menu
            var menuGo = new GameObject("VR Menu UI");
            var menuUI = menuGo.AddComponent<VRMenuUI>();
            menuUI.Bootstrapper = bootstrapper;
            menuUI.PlayerRig = playerRig;

            // Blaster Bolt Pool & VR Blaster System
            var poolGo = new GameObject("Blaster Bolt Pool");
            var boltPool = poolGo.AddComponent<BlasterBoltPool>();

            var blasterGo = new GameObject("VR Blaster System");
            var blasterSys = blasterGo.AddComponent<VRBlasterSystem>();
            blasterSys.PlayerRig = playerRig;
            blasterSys.MenuUI = menuUI;
            blasterSys.BoltPool = boltPool;

            // Conquest Manager & Diegetic Wrist HUD
            var conqGo = new GameObject("Conquest Manager");
            var conquest = conqGo.AddComponent<ConquestManager>();
            conquest.PlayerRig = playerRig;
            conquest.BoltPool = boltPool;
            conquest.BlasterSystem = blasterSys;

            var hudGo = new GameObject("VR Wrist HUD");
            var wristHud = hudGo.AddComponent<VRWristHUD>();
            wristHud.PlayerRig = playerRig;
            wristHud.Conquest = conquest;

            EditorSceneManager.SaveScene(scene, MainScenePath);
            EditorBuildSettings.scenes = new[]
            {
                new EditorBuildSettingsScene(MainScenePath, true)
            };
        }

        private static Transform CreateHandAnchor(string name, Transform parent, Vector3 defaultOffset)
        {
            var hand = new GameObject(name);
            hand.transform.SetParent(parent, false);
            hand.transform.localPosition = defaultOffset;

            var marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
            marker.name = "Visual";
            marker.transform.SetParent(hand.transform, false);
            marker.transform.localScale = new Vector3(0.05f, 0.05f, 0.14f);
            Object.DestroyImmediate(marker.GetComponent<Collider>());

            return hand.transform;
        }

        private static void EnsureFolder(string assetPath)
        {
            if (AssetDatabase.IsValidFolder(assetPath)) return;
            string parent = Path.GetDirectoryName(assetPath)?.Replace('\\', '/');
            string folderName = Path.GetFileName(assetPath);
            if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent))
            {
                EnsureFolder(parent);
            }
            AssetDatabase.CreateFolder(parent, folderName);
        }
    }
}
