using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR;

namespace SWBF2VR.Core
{
    public enum FoveationPreset
    {
        Off = 0,
        Medium = 1,
        High = 2
    }

    /// <summary>
    /// Manages OpenXR Fixed Foveated Rendering (Vulkan subsampled / non-uniform raster on Meta Quest 3),
    /// dynamic shadow toggles for heavy maps (Coruscant, Kashyyyk), and live FPS telemetry.
    /// </summary>
    public sealed class QuestPerformanceOptimizer : MonoBehaviour
    {
        public FoveationPreset Foveation { get; private set; } = FoveationPreset.Medium;
        public bool ShadowsEnabled { get; private set; } = true;
        public int CurrentFps { get; private set; } = 72;

        private float _fpsAccum;
        private int _fpsFrames;
        private float _foveationRetryTimer;
        private bool _foveationApplied;
        private Light _sunLight;

        private void Start()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            Foveation = FoveationPreset.Medium;
#else
            Foveation = FoveationPreset.Off;
#endif
            ApplyFoveation();
            ApplyShadowSetting();
        }

        private void Update()
        {
            // Smoothed FPS counter updated twice per second
            _fpsAccum += Time.unscaledDeltaTime;
            _fpsFrames++;
            if (_fpsAccum >= 0.5f)
            {
                CurrentFps = Mathf.RoundToInt(_fpsFrames / _fpsAccum);
                _fpsAccum = 0f;
                _fpsFrames = 0;
            }

            // Re-apply once OpenXR display subsystem finishes starting
            if (!_foveationApplied)
            {
                _foveationRetryTimer += Time.unscaledDeltaTime;
                if (_foveationRetryTimer >= 1.0f)
                {
                    _foveationRetryTimer = 0f;
                    ApplyFoveation();
                }
            }
        }

        public void CycleFoveation()
        {
            Foveation = Foveation switch
            {
                FoveationPreset.Off => FoveationPreset.Medium,
                FoveationPreset.Medium => FoveationPreset.High,
                _ => FoveationPreset.Off
            };
            _foveationApplied = false;
            ApplyFoveation();
            Debug.Log($"[SWBF2VR] OpenXR Foveated Rendering set to: {Foveation}");
        }

        public void ToggleShadows()
        {
            ShadowsEnabled = !ShadowsEnabled;
            ApplyShadowSetting();
            Debug.Log($"[SWBF2VR] Dynamic Shadows: {(ShadowsEnabled ? "ON" : "OFF")}");
        }

        public string GetFoveationLabel()
        {
            return Foveation switch
            {
                FoveationPreset.High => "Foveation: High",
                FoveationPreset.Medium => "Foveation: Med",
                _ => "Foveation: Off"
            };
        }

        private void ApplyFoveation()
        {
            float level = Foveation switch
            {
                FoveationPreset.High => 0.90f,
                FoveationPreset.Medium => 0.65f,
                _ => 0.0f
            };

            var displays = new List<XRDisplaySubsystem>();
            SubsystemManager.GetSubsystems(displays);
            for (int i = 0; i < displays.Count; i++)
            {
                XRDisplaySubsystem disp = displays[i];
                if (!disp.running) continue;
                disp.foveatedRenderingFlags = XRDisplaySubsystem.FoveatedRenderingFlags.None;
                disp.foveatedRenderingLevel = level;
                _foveationApplied = true;
            }
        }

        private void ApplyShadowSetting()
        {
            if (_sunLight == null)
            {
                Light[] lights = FindObjectsByType<Light>(FindObjectsSortMode.None);
                for (int i = 0; i < lights.Length; i++)
                {
                    if (lights[i].type == LightType.Directional)
                    {
                        _sunLight = lights[i];
                        break;
                    }
                }
            }

            if (_sunLight != null)
            {
                _sunLight.shadows = ShadowsEnabled ? LightShadows.Soft : LightShadows.None;
            }

            if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp)
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                urp.shadowDistance = ShadowsEnabled ? 55f : 0f;
#else
                urp.shadowDistance = ShadowsEnabled ? 110f : 0f;
#endif
            }
        }
    }
}
