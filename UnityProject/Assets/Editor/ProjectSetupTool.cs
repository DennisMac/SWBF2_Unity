using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEditor.XR.OpenXR.Features;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;
using Unity.XR.CoreUtils;
using SWBF2VR.Conquest;
using SWBF2VR.Core;
using SWBF2VR.Loader;
using SWBF2VR.UI;

namespace SWBF2VR.Editor
{
    /// <summary>
    /// Creates VR-ready URP assets, sets stereo rendering settings, builds Assets/Scenes/MainVR.unity,
    /// and configures/builds standalone Meta Quest (Android ARM64 + Vulkan + OpenXR) APKs.
    /// </summary>
    public static class ProjectSetupTool
    {
        private const string SettingsDir = "Assets/Settings";
        private const string ScenesDir = "Assets/Scenes";
        private const string ShaderKeepAliveDir = "Assets/Resources/SWBF2ShaderKeepAlive";
        private const string PipelineAssetPath = "Assets/Settings/URP_VR_Pipeline.asset";
        private const string RendererAssetPath = "Assets/Settings/URP_VR_Renderer.asset";
        private const string MainScenePath = "Assets/Scenes/MainVR.unity";
        private const string GalleryScenePath = "Assets/Scenes/CharacterGallery.unity";
        private const string AndroidPluginAssetPath = "Assets/Plugins/Android/arm64-v8a/libSWBF2.so";
        public const string QuestPackageId = "com.BF2XR.BF2XR";

        [MenuItem("SWBF2 VR/Setup Project & MainVR Scene")]
        public static void SetupAll()
        {
            EnsureFolder(SettingsDir);
            EnsureFolder(ScenesDir);

            // Use Direct3D 11 on Windows PCVR: avoids Unity 6 D3D12 + Oculus d3d11on12 Render Thread crashes
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });
            ConfigurePlayerSettings();
            SetupUrpPipeline();
            ConfigureRuntimeShadersForBuilds();
            CreateMainVrScene();

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[SWBF2VR] Project setup complete! Open Assets/Scenes/MainVR.unity and press Play.");
        }

        [MenuItem("SWBF2 VR/Log Saved Vehicle Camera Offsets")]
        public static void LogSavedVehicleCameraOffsets()
        {
            string[] vehicleIds =
            {
                "imp_hover_speederbike",
                "rep_hover_barcspeeder",
                "cis_hover_stap",
                "rep_hover_fightertank",
                "imp_hover_fightertank",
                "all_hover_combatspeeder",
                "cis_hover_aat",
                "cis_tread_hailfire",
                "cis_tread_snailtank",
                "imp_walk_atst",
                "imp_walk_atat",
                "rep_walk_oneman_atst",
                "rep_walk_atte",
                "cis_walk_spider",
                "all_walk_tauntaun",
                "all_fly_xwing",
                "all_fly_ywing",
                "all_fly_awing",
                "all_fly_snowspeeder",
                "imp_fly_tiefighter",
                "imp_fly_tieinterceptor",
                "imp_fly_tiebomber",
                "imp_fly_trooptrans",
                "rep_fly_anakinstarfighter",
                "rep_fly_arc170fighter",
                "rep_fly_vwing",
                "rep_fly_gunship",
                "cis_fly_droidfighter",
                "cis_fly_tridroidfighter",
                "cis_fly_greviousfighter",
                "cis_fly_droidgunship",
                "cis_fly_maf"
            };

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("=== BF2XR Saved Vehicle Camera Offsets ===");
            int customCount = 0;

            foreach (string id in vehicleIds)
            {
                string k1 = $"CFVR_VehCam_{id}_1P";
                string k3 = $"CFVR_VehCam_{id}_3P";
                string f1 = $"CFVR_VehCamFinal_{id}_1P";
                string f3 = $"CFVR_VehCamFinal_{id}_3P";

                bool has1 = PlayerPrefs.HasKey(k1 + "_Y");
                bool has3 = PlayerPrefs.HasKey(k3 + "_Y");
                if (!has1 && !has3) continue;

                customCount++;
                Vector3 d1 = new Vector3(PlayerPrefs.GetFloat(k1 + "_X", 0f), PlayerPrefs.GetFloat(k1 + "_Y", 0f), PlayerPrefs.GetFloat(k1 + "_Z", 0f));
                Vector3 d3 = new Vector3(PlayerPrefs.GetFloat(k3 + "_X", 0f), PlayerPrefs.GetFloat(k3 + "_Y", 0f), PlayerPrefs.GetFloat(k3 + "_Z", 0f));

                string final1Str = PlayerPrefs.HasKey(f1 + "_Y")
                    ? $"({PlayerPrefs.GetFloat(f1 + "_X", 0f):F2}, {PlayerPrefs.GetFloat(f1 + "_Y", 0f):F2}, {PlayerPrefs.GetFloat(f1 + "_Z", 0f):F2})"
                    : "n/a";
                string final3Str = PlayerPrefs.HasKey(f3 + "_Y")
                    ? $"({PlayerPrefs.GetFloat(f3 + "_X", 0f):F2}, {PlayerPrefs.GetFloat(f3 + "_Y", 0f):F2}, {PlayerPrefs.GetFloat(f3 + "_Z", 0f):F2})"
                    : "n/a";

                sb.AppendLine($"{id}: 1P={final1Str} (delta {d1.y:+0.00;-0.00;0.00}Y, {d1.z:+0.00;-0.00;0.00}Z) | 3P={final3Str} (delta {d3.y:+0.00;-0.00;0.00}Y, {d3.z:+0.00;-0.00;0.00}Z)");
            }

            if (customCount == 0)
            {
                sb.AppendLine("(No custom vehicle camera offsets saved yet. Board a vehicle, hold Left X + Sticks or use I/K/J/L, then release/exit.)");
            }

            string report = sb.ToString();
            GUIUtility.systemCopyBuffer = report;
            Debug.Log(report + "\n[Copied to clipboard! Paste directly to bake these into defaults.]");
        }

        [MenuItem("SWBF2 VR/Setup Character Gallery Scene")]
        public static void SetupCharacterGalleryScene()
        {
            EnsureFolder(SettingsDir);
            EnsureFolder(ScenesDir);
            SetupUrpPipeline();
            ConfigureRuntimeShadersForBuilds();

            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var lightGo = new GameObject("Directional Light");
            var sun = lightGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 1.15f;
            sun.color = new Color(1.0f, 0.98f, 0.95f);
            sun.shadows = LightShadows.Soft;
            lightGo.transform.rotation = Quaternion.Euler(45f, -35f, 0f);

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
            cam.farClipPlane = 400f;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.24f, 0.28f, 0.34f);
            camGo.AddComponent<AudioListener>();
            camGo.AddComponent<UniversalAdditionalCameraData>();

            var tpd = camGo.AddComponent<TrackedPoseDriver>();
            tpd.positionInput = new InputActionProperty(new InputAction("HMD Position", binding: "<XRHMD>/centerEyePosition"));
            tpd.rotationInput = new InputActionProperty(new InputAction("HMD Rotation", binding: "<XRHMD>/centerEyeRotation"));
            tpd.trackingStateInput = new InputActionProperty(new InputAction("HMD TrackingState", binding: "<XRHMD>/trackingState"));

            xrOrigin.Camera = cam;
            playerRig.PlayerCamera = cam;

            playerRig.LeftHand = CreateHandAnchor("LeftHand Controller", cameraOffsetGo.transform, new Vector3(-0.22f, 1.15f, 0.35f));
            playerRig.RightHand = CreateHandAnchor("RightHand Controller", cameraOffsetGo.transform, new Vector3(0.22f, 1.15f, 0.35f));

            var galGo = new GameObject("Character Gallery Manager");
            var gallery = galGo.AddComponent<CharacterGalleryManager>();
            gallery.PlayerRig = playerRig;
            gallery.AutoBuildOnStart = true;

            EditorSceneManager.SaveScene(scene, GalleryScenePath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log($"[SWBF2VR] Character Gallery scene created at {GalleryScenePath}! Press Play to inspect all 12 faction characters.");
        }

        [MenuItem("SWBF2 VR/Switch to PCVR (Windows Editor)")]
        public static void SwitchToPcvrWindows()
        {
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64)
            {
                Debug.Log("[SWBF2VR] Switching active build target back to Windows Standalone (PCVR)...");
                EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64);
            }

            // Use Direct3D 11 on Windows PCVR: avoids Unity 6 D3D12 + Oculus d3d11on12 Render Thread crashes
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });
            ConfigurePlayerSettings();

            if (EditorBuildSettings.TryGetConfigObject(XRGeneralSettings.k_SettingsKey, out XRGeneralSettingsPerBuildTarget xrPerTarget))
            {
                if (!xrPerTarget.HasSettingsForBuildTarget(BuildTargetGroup.Standalone))
                {
                    xrPerTarget.CreateDefaultSettingsForBuildTarget(BuildTargetGroup.Standalone);
                }

                XRGeneralSettings winGeneral = xrPerTarget.SettingsForBuildTarget(BuildTargetGroup.Standalone);
                if (winGeneral != null)
                {
                    winGeneral.InitManagerOnStart = true;
                    EditorUtility.SetDirty(winGeneral);
                }

                XRManagerSettings winManager = xrPerTarget.ManagerSettingsForBuildTarget(BuildTargetGroup.Standalone);
                if (winManager != null)
                {
                    bool hasOpenXr = false;
                    foreach (XRLoader loader in winManager.activeLoaders)
                    {
                        if (loader is OpenXRLoader) { hasOpenXr = true; break; }
                    }
                    if (!hasOpenXr)
                    {
                        XRPackageMetadataStore.AssignLoader(winManager, typeof(OpenXRLoader).FullName, BuildTargetGroup.Standalone);
                    }
                    EditorUtility.SetDirty(winManager);
                }
                EditorUtility.SetDirty(xrPerTarget);
            }

            OpenXRSettings winOpenXr = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Standalone);
            if (winOpenXr != null)
            {
                winOpenXr.renderMode = OpenXRSettings.RenderMode.SinglePassInstanced;
                EditorUtility.SetDirty(winOpenXr);
            }

            FeatureHelpers.RefreshFeatures(BuildTargetGroup.Standalone);
            string[] pcvrFeatures =
            {
                "com.unity.openxr.feature.input.oculustouch",
                "com.unity.openxr.feature.input.metaquestplus",
                "com.unity.openxr.feature.input.metaquestpro"
            };
            foreach (string fid in pcvrFeatures)
            {
                OpenXRFeature f = FeatureHelpers.GetFeatureWithIdForBuildTarget(BuildTargetGroup.Standalone, fid);
                if (f != null)
                {
                    f.enabled = true;
                    EditorUtility.SetDirty(f);
                }
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[SWBF2VR] Switched to PCVR (Windows Standalone + OpenXR)! Connect Quest Link / Air Link / Virtual Desktop and press Play.");
        }

        [MenuItem("SWBF2 VR/Configure Meta Quest (Android) Build")]
        public static void ConfigureMetaQuestAndroid()
        {
            EnsureFolder(SettingsDir);
            EnsureFolder(ScenesDir);

            // Use Direct3D 11 on Windows PCVR: avoids Unity 6 D3D12 + Oculus d3d11on12 Render Thread crashes
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });
            ConfigurePlayerSettings();
            SetupUrpPipeline();
            ConfigureRuntimeShadersForBuilds();

            // Android PlayerSettings for Meta Quest 2 / 3 / 3S / Pro
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, QuestPackageId);
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel29;
            PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevelAuto;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan });
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.LandscapeLeft;
            // Required so the built-in LAN Wi-Fi Game File Transfer server (port 8080) works on Meta Quest
            PlayerSettings.Android.forceInternetPermission = true;

            // Android / Quest requires single Active Input Handling: Input System Package (New) = 1
            Object playerSettingsObj = AssetDatabase.LoadAssetAtPath<Object>("ProjectSettings/ProjectSettings.asset");
            if (playerSettingsObj != null)
            {
                var psSo = new SerializedObject(playerSettingsObj);
                SerializedProperty inputProp = psSo.FindProperty("activeInputHandler");
                if (inputProp != null && inputProp.intValue != 1)
                {
                    inputProp.intValue = 1;
                    psSo.ApplyModifiedPropertiesWithoutUndo();
                    Debug.Log("[SWBF2VR] Set Active Input Handling to 'Input System Package (New)' (restart Unity if prompted).");
                }
            }

            // Configure native arm64-v8a libSWBF2.so plugin importer if present
            PluginImporter plugin = AssetImporter.GetAtPath(AndroidPluginAssetPath) as PluginImporter;
            if (plugin != null)
            {
                plugin.SetCompatibleWithAnyPlatform(false);
                plugin.SetCompatibleWithEditor(false);
                plugin.SetCompatibleWithPlatform(BuildTarget.Android, true);
                plugin.SetPlatformData(BuildTarget.Android, "CPU", "ARM64");
                plugin.SaveAndReimport();
                Debug.Log($"[SWBF2VR] Configured Android ARM64 native plugin: {AndroidPluginAssetPath}");
            }
            else
            {
                Debug.LogWarning($"[SWBF2VR] Android native library not found at {AndroidPluginAssetPath}. Run Scripts/BuildLibsAndroid.ps1 first.");
            }

            // Configure XR Plug-in Management -> Android -> OpenXR Loader
            if (EditorBuildSettings.TryGetConfigObject(XRGeneralSettings.k_SettingsKey, out XRGeneralSettingsPerBuildTarget xrPerTarget))
            {
                if (!xrPerTarget.HasSettingsForBuildTarget(BuildTargetGroup.Android))
                {
                    xrPerTarget.CreateDefaultSettingsForBuildTarget(BuildTargetGroup.Android);
                }

                XRGeneralSettings androidGeneral = xrPerTarget.SettingsForBuildTarget(BuildTargetGroup.Android);
                if (androidGeneral != null)
                {
                    androidGeneral.InitManagerOnStart = true;
                    EditorUtility.SetDirty(androidGeneral);
                }

                XRManagerSettings androidManager = xrPerTarget.ManagerSettingsForBuildTarget(BuildTargetGroup.Android);
                if (androidManager != null)
                {
                    bool hasOpenXr = false;
                    foreach (XRLoader loader in androidManager.activeLoaders)
                    {
                        if (loader is OpenXRLoader)
                        {
                            hasOpenXr = true;
                            break;
                        }
                    }

                    if (!hasOpenXr)
                    {
                        bool assigned = XRPackageMetadataStore.AssignLoader(
                            androidManager,
                            typeof(OpenXRLoader).FullName,
                            BuildTargetGroup.Android);
                        Debug.Log($"[SWBF2VR] Assigned OpenXRLoader for Android: {assigned}");
                    }
                    EditorUtility.SetDirty(androidManager);
                }
                EditorUtility.SetDirty(xrPerTarget);
            }
            else
            {
                Debug.LogWarning("[SWBF2VR] XRGeneralSettingsPerBuildTarget not found. Open Project Settings -> XR Plug-in Management -> Android and enable OpenXR.");
            }

            // Configure Android OpenXR RenderMode & Meta Quest features + controller profiles
            OpenXRSettings androidOpenXr = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Android);
            if (androidOpenXr != null)
            {
                androidOpenXr.renderMode = OpenXRSettings.RenderMode.SinglePassInstanced;
                EditorUtility.SetDirty(androidOpenXr);
            }

            FeatureHelpers.RefreshFeatures(BuildTargetGroup.Android);
            string[] questFeatureIds =
            {
                "com.unity.openxr.feature.metaquest",
                "com.unity.openxr.feature.foveatedrendering",
                "com.unity.openxr.feature.input.oculustouch",
                "com.unity.openxr.feature.input.metaquestplus",
                "com.unity.openxr.feature.input.metaquestpro"
            };

            foreach (string featureId in questFeatureIds)
            {
                OpenXRFeature feature = FeatureHelpers.GetFeatureWithIdForBuildTarget(BuildTargetGroup.Android, featureId);
                if (feature != null)
                {
                    feature.enabled = true;
                    EditorUtility.SetDirty(feature);
                    Debug.Log($"[SWBF2VR] Enabled Android OpenXR feature: {featureId}");
                }
            }

            // Disable deprecated OculusQuestFeature if MetaQuestFeature is enabled to avoid conflict
            OpenXRFeature legacyOculus = FeatureHelpers.GetFeatureWithIdForBuildTarget(BuildTargetGroup.Android, "com.unity.openxr.feature.oculusquest");
            if (legacyOculus != null && legacyOculus.enabled)
            {
                legacyOculus.enabled = false;
                EditorUtility.SetDirty(legacyOculus);
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log($"[SWBF2VR] Meta Quest (Android ARM64 + Vulkan + OpenXR) configured! Package ID: {QuestPackageId}");
        }

        [MenuItem("SWBF2 VR/Build Quest APK")]
        public static void BuildQuestApk()
        {
            string fullPluginPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", AndroidPluginAssetPath));
            if (!File.Exists(fullPluginPath))
            {
                Debug.LogError($"[SWBF2VR] Missing Android native library: {fullPluginPath}. Run Scripts/BuildLibsAndroid.ps1 before building the Quest APK.");
                return;
            }

            if (!File.Exists(Path.GetFullPath(Path.Combine(Application.dataPath, "..", MainScenePath))))
            {
                SetupAll();
            }

            ConfigureMetaQuestAndroid();

            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
            {
                Debug.Log("[SWBF2VR] Switching active build target to Android...");
                if (!EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android))
                {
                    Debug.LogError("[SWBF2VR] Failed to switch build target to Android. Ensure Android Build Support is installed in Unity Hub.");
                    return;
                }
            }

            EditorUserBuildSettings.buildAppBundle = false;
            EditorBuildSettings.scenes = new[]
            {
                new EditorBuildSettingsScene(MainScenePath, true)
            };

            string apkPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "Builds", "Quest", "BF2XR.apk"));
            Directory.CreateDirectory(Path.GetDirectoryName(apkPath));

            var options = new BuildPlayerOptions
            {
                scenes = new[] { MainScenePath },
                locationPathName = apkPath,
                target = BuildTarget.Android,
                targetGroup = BuildTargetGroup.Android,
                options = BuildOptions.None
            };

            Debug.Log($"[SWBF2VR] Building standalone Meta Quest APK -> {apkPath}");
            BuildReport report = BuildPipeline.BuildPlayer(options);
            if (report.summary.result == BuildResult.Succeeded)
            {
                float mb = report.summary.totalSize / (1024f * 1024f);
                Debug.Log($"[SWBF2VR] Quest APK build SUCCEEDED ({mb:F1} MB): {apkPath}\nNext step: run .\\Scripts\\InstallToQuest.ps1 to sideload APK + retail SWBF2 LVL files to your Quest.");
            }
            else
            {
                Debug.LogError($"[SWBF2VR] Quest APK build FAILED: {report.summary.result} ({report.summary.totalErrors} errors).");
            }
        }

        internal static void ConfigureRuntimeShadersForBuilds()
        {
            // Keep runtime-loaded shaders from being stripped in standalone PC / Quest builds
            string[] alwaysIncludeNames =
            {
                "SWBF2VR/TerrainURP",
                "SWBF2VR/CollisionDebug",
                "Universal Render Pipeline/Lit",
                "Universal Render Pipeline/Unlit",
                "Universal Render Pipeline/Simple Lit",
                "Sprites/Default",
                "UI/Default"
            };

            Object graphicsSettingsObj = AssetDatabase.LoadAssetAtPath<Object>("ProjectSettings/GraphicsSettings.asset");
            if (graphicsSettingsObj != null)
            {
                var serialized = new SerializedObject(graphicsSettingsObj);
                SerializedProperty prop = serialized.FindProperty("m_AlwaysIncludedShaders");
                if (prop != null && prop.isArray)
                {
                    bool changed = false;
                    foreach (string shaderName in alwaysIncludeNames)
                    {
                        Shader shader = Shader.Find(shaderName);
                        if (shader == null) continue;

                        bool exists = false;
                        for (int i = 0; i < prop.arraySize; i++)
                        {
                            if (prop.GetArrayElementAtIndex(i).objectReferenceValue == shader)
                            {
                                exists = true;
                                break;
                            }
                        }

                        if (!exists)
                        {
                            int idx = prop.arraySize;
                            prop.InsertArrayElementAtIndex(idx);
                            prop.GetArrayElementAtIndex(idx).objectReferenceValue = shader;
                            changed = true;
                        }
                    }

                    if (changed)
                    {
                        serialized.ApplyModifiedPropertiesWithoutUndo();
                    }
                }
            }

            // Create tiny keep-alive materials in Resources so URP Lit / Simple Lit variants
            // (Opaque, Cutout, Transparent, Emission) stay compiled for runtime Shader.Find() without bloating variants
            EnsureFolder("Assets/Resources");
            EnsureFolder(ShaderKeepAliveDir);

            CreateKeepAliveMaterial("KeepAlive_URP_Lit_Opaque", "Universal Render Pipeline/Lit", mat =>
            {
                mat.SetFloat("_Surface", 0f);
                mat.SetFloat("_AlphaClip", 0f);
            });
            CreateKeepAliveMaterial("KeepAlive_URP_Lit_Cutout", "Universal Render Pipeline/Lit", mat =>
            {
                mat.SetFloat("_Surface", 0f);
                mat.SetFloat("_AlphaClip", 1f);
                mat.EnableKeyword("_ALPHATEST_ON");
            });
            CreateKeepAliveMaterial("KeepAlive_URP_Lit_Transparent", "Universal Render Pipeline/Lit", mat =>
            {
                mat.SetFloat("_Surface", 1f);
                mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                mat.SetInt("_ZWrite", 0);
            });
            CreateKeepAliveMaterial("KeepAlive_URP_Lit_Emission", "Universal Render Pipeline/Lit", mat =>
            {
                mat.EnableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", Color.white);
            });
            CreateKeepAliveMaterial("KeepAlive_URP_SimpleLit", "Universal Render Pipeline/Simple Lit", null);
            CreateKeepAliveMaterial("KeepAlive_URP_Unlit", "Universal Render Pipeline/Unlit", null);
            CreateKeepAliveMaterial("KeepAlive_TerrainURP", "SWBF2VR/TerrainURP", null);
            CreateKeepAliveMaterial("KeepAlive_CollisionDebug", "SWBF2VR/CollisionDebug", null);
        }

        private static void CreateKeepAliveMaterial(string fileName, string shaderName, System.Action<Material> configure)
        {
            Shader shader = Shader.Find(shaderName);
            if (shader == null) return;

            string path = $"{ShaderKeepAliveDir}/{fileName}.mat";
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(shader) { name = fileName };
                configure?.Invoke(mat);
                AssetDatabase.CreateAsset(mat, path);
            }
            else if (mat.shader != shader)
            {
                mat.shader = shader;
                configure?.Invoke(mat);
                EditorUtility.SetDirty(mat);
            }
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
            PlayerSettings.companyName = "BF2XR";
            PlayerSettings.productName = "BF2XR";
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

    /// <summary>
    /// Ensures runtime-loaded shaders (TerrainURP, URP Lit/Unlit/Simple Lit) are never stripped
    /// even when building via Unity's built-in File -> Build And Run.
    /// </summary>
    public sealed class BF2XRBuildPreprocessor : IPreprocessBuildWithReport
    {
        public int callbackOrder => -100;

        public void OnPreprocessBuild(BuildReport report)
        {
            if (report.summary.platform == BuildTarget.StandaloneWindows64)
            {
                PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
                PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });
            }
            ProjectSetupTool.ConfigureRuntimeShadersForBuilds();
            AssetDatabase.SaveAssets();
        }
    }
}
