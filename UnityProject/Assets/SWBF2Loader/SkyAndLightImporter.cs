using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using SWBF2VR.Loader.Native;

namespace SWBF2VR.Loader
{
    /// <summary>
    /// Keeps the imported SWBF2 skydome centered on the active VR camera so it appears infinitely far away.
    /// </summary>
    public class SkydomeFollower : MonoBehaviour
    {
        private void LateUpdate()
        {
            Camera cam = Camera.main;
            if (cam != null)
            {
                transform.position = cam.transform.position;
            }
        }
    }

    /// <summary>
    /// Imports SWBF2 Skydome geometry, sky/fog colors, and Directional/Ambient Lighting from LibSWBF2 Config chunks.
    /// </summary>
    public sealed class SkyAndLightImporter : IDisposable
    {
        private readonly MeshImporter _meshes;
        private readonly List<Material> _skyMaterials = new List<Material>();
        private readonly Shader _unlitShader;

        private static readonly uint HashGeometry = SwbfConvert.FnvHash("Geometry");
        private static readonly uint HashDomeModel = SwbfConvert.FnvHash("DomeModel");
        private static readonly uint HashSkyObject = SwbfConvert.FnvHash("SkyObject");
        private static readonly uint HashFogColor = SwbfConvert.FnvHash("FogColor");
        private static readonly uint HashFogRange = SwbfConvert.FnvHash("FogRange");
        private static readonly uint HashBottomColor = SwbfConvert.FnvHash("BottomColor");
        private static readonly uint HashGlobalLights = SwbfConvert.FnvHash("GlobalLights");
        private static readonly uint HashTop = SwbfConvert.FnvHash("Top");
        private static readonly uint HashBottom = SwbfConvert.FnvHash("Bottom");
        private static readonly uint HashLight = SwbfConvert.FnvHash("Light");
        private static readonly uint HashType = SwbfConvert.FnvHash("Type");
        private static readonly uint HashColor = SwbfConvert.FnvHash("Color");
        private static readonly uint HashRotation = SwbfConvert.FnvHash("Rotation");

        public int SkyMeshCount { get; private set; }

        public SkyAndLightImporter(MeshImporter meshes)
        {
            _meshes = meshes;
            _unlitShader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Texture");
        }

        public GameObject ImportSkyAndLighting(IntPtr mapLevelPtr, string skyName, Transform parent)
        {
            var skyRoot = new GameObject($"SWBF2_Sky_{skyName}");
            skyRoot.transform.SetParent(parent, false);
            skyRoot.AddComponent<SkydomeFollower>();

            ApplyDefaultLighting();

            if (mapLevelPtr == IntPtr.Zero) return skyRoot;

            // 1. Parse Skydome Configs
            IntPtr skyCfgsPtr = LibSWBF2Native.Level_GetConfigs(mapLevelPtr, (uint)EConfigType.Skydome, out int numSkyCfgs);
            if (skyCfgsPtr != IntPtr.Zero && numSkyCfgs > 0)
            {
                // Copy config pointers immediately (static cache in LibSWBF2)
                IntPtr[] skyCfgs = new IntPtr[numSkyCfgs];
                for (int i = 0; i < numSkyCfgs; i++)
                {
                    skyCfgs[i] = Marshal.ReadIntPtr(skyCfgsPtr, i * IntPtr.Size);
                }

                var loadedSkyGeoms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (IntPtr cfg in skyCfgs)
                {
                    if (cfg == IntPtr.Zero) continue;
                    ParseSkyContainer(cfg, isScope: false, skyRoot.transform, loadedSkyGeoms, depth: 0);
                }
            }

            // 2. Parse Lighting Configs
            IntPtr lightCfgsPtr = LibSWBF2Native.Level_GetConfigs(mapLevelPtr, (uint)EConfigType.Lighting, out int numLightCfgs);
            if (lightCfgsPtr != IntPtr.Zero && numLightCfgs > 0)
            {
                IntPtr[] lightCfgs = new IntPtr[numLightCfgs];
                for (int i = 0; i < numLightCfgs; i++)
                {
                    lightCfgs[i] = Marshal.ReadIntPtr(lightCfgsPtr, i * IntPtr.Size);
                }

                foreach (IntPtr cfg in lightCfgs)
                {
                    if (cfg == IntPtr.Zero) continue;
                    ParseLightingConfig(cfg);
                }
            }

            Debug.Log($"[SWBF2VR] Sky & Lighting imported for '{skyName}': {SkyMeshCount} sky meshes.");
            return skyRoot;
        }

        private void ParseSkyContainer(IntPtr ptr, bool isScope, Transform skyRoot, HashSet<string> loadedGeoms, int depth, bool insideDomeModel = false)
        {
            if (ptr == IntPtr.Zero || depth > 5) return;

            IntPtr[] fields = FetchAllFieldsCopy(ptr, isScope);
            for (int i = 0; i < fields.Length; i++)
            {
                IntPtr f = fields[i];
                if (f == IntPtr.Zero) continue;

                uint hash = LibSWBF2Native.Field_GetNameHash(f);
                byte numVals = LibSWBF2Native.Field_GetNumValues(f);

                // Skip SkyObject blocks (distant orbiting ships with separate height/distance offsets)
                if (hash == HashSkyObject) continue;

                if (hash == HashGeometry && insideDomeModel && numVals >= 1)
                {
                    string geomName = SwbfConvert.PtrToAnsiString(LibSWBF2Native.Field_GetString(f, 0));
                    if (!string.IsNullOrEmpty(geomName) && loadedGeoms.Add(geomName))
                    {
                        SpawnSkyModel(geomName, skyRoot);
                    }
                }
                else if (hash == HashFogColor && numVals >= 3)
                {
                    Color fogCol = ReadRgbColor(f);
                    RenderSettings.fog = true;
                    RenderSettings.fogColor = fogCol;
                    if (Camera.main != null)
                    {
                        Camera.main.backgroundColor = fogCol;
                    }
                }
                else if (hash == HashFogRange && numVals >= 2)
                {
                    float fogNear = LibSWBF2Native.Field_GetFloat(f, 0);
                    float fogFar = LibSWBF2Native.Field_GetFloat(f, 1);
                    if (fogFar > fogNear && fogFar > 10f)
                    {
                        RenderSettings.fog = true;
                        RenderSettings.fogMode = FogMode.Linear;
                        RenderSettings.fogStartDistance = Mathf.Max(20f, fogNear);
                        RenderSettings.fogEndDistance = Mathf.Max(RenderSettings.fogStartDistance + 50f, fogFar);
                    }
                }
                else if (hash == HashBottomColor && numVals >= 3)
                {
                    Color col = ReadRgbColor(f);
                    if (Camera.main != null) Camera.main.backgroundColor = col;
                }

                // Recurse into child Scope (SkyInfo, DomeInfo, DomeModel, Fog, etc.)
                if (LibSWBF2Native.Field_FetchAllFields(f, out IntPtr childScope) != 0 && childScope != IntPtr.Zero)
                {
                    ParseSkyContainer(childScope, isScope: true, skyRoot, loadedGeoms, depth + 1, insideDomeModel || hash == HashDomeModel);
                }
            }
        }

        private void SpawnSkyModel(string geomName, Transform skyRoot)
        {
            ImportedModel model = _meshes.GetOrLoad(geomName, includeCollision: false);
            if (model == null || model.RenderMesh == null) return;

            var go = new GameObject($"SkyMesh_{geomName}");
            go.transform.SetParent(skyRoot, false);
            // Scale slightly to comfortably sit inside farClipPlane (1500-2000m) while enclosing map
            Bounds b = model.RenderMesh.bounds;
            float maxExtent = Mathf.Max(b.extents.x, b.extents.y, b.extents.z);
            float scale = maxExtent > 1f ? Mathf.Clamp(600f / maxExtent, 1f, 25f) : 10f;
            go.transform.localScale = Vector3.one * scale;

            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = model.RenderMesh;

            var mr = go.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;

            Material[] skyMats = new Material[model.Materials.Length];
            for (int i = 0; i < model.Materials.Length; i++)
            {
                Material src = model.Materials[i];
                var skyMat = new Material(_unlitShader)
                {
                    name = (src != null ? src.name : geomName) + "_Sky",
                    renderQueue = (int)RenderQueue.Background + 100
                };
                if (src != null)
                {
                    Texture baseTex = src.GetTexture("_BaseMap");
                    if (baseTex != null) skyMat.SetTexture("_BaseMap", baseTex);
                    if (src.HasProperty("_BaseColor")) skyMat.SetColor("_BaseColor", src.GetColor("_BaseColor"));
                    if (src.HasProperty("_Cull")) skyMat.SetFloat("_Cull", 0f); // Render sky domes double-sided
                }
                skyMat.SetFloat("_ZWrite", 0f);
                skyMat.SetFloat("_Fog", 0f);
                _skyMaterials.Add(skyMat);
                skyMats[i] = skyMat;
            }
            mr.sharedMaterials = skyMats;
            SkyMeshCount++;
        }

        private static void ParseLightingConfig(IntPtr cfgPtr)
        {
            Light sun = FindDirectionalLight();
            bool appliedSun = false;

            IntPtr[] topFields = FetchAllFieldsCopy(cfgPtr, isScope: false);
            for (int i = 0; i < topFields.Length; i++)
            {
                IntPtr f = topFields[i];
                if (f == IntPtr.Zero) continue;

                uint fHash = LibSWBF2Native.Field_GetNameHash(f);
                if (LibSWBF2Native.Field_FetchAllFields(f, out IntPtr scope) == 0 || scope == IntPtr.Zero)
                {
                    continue;
                }

                if (fHash == HashGlobalLights)
                {
                    IntPtr[] glFields = FetchAllFieldsCopy(scope, isScope: true);
                    foreach (IntPtr gf in glFields)
                    {
                        uint gHash = LibSWBF2Native.Field_GetNameHash(gf);
                        byte nVals = LibSWBF2Native.Field_GetNumValues(gf);
                        if (nVals < 3) continue;

                        if (gHash == HashTop)
                        {
                            Color top = ReadRgbColor(gf);
                            RenderSettings.ambientSkyColor = top;
                            RenderSettings.ambientEquatorColor = Color.Lerp(top, RenderSettings.ambientGroundColor, 0.45f);
                        }
                        else if (gHash == HashBottom)
                        {
                            Color bottom = ReadRgbColor(gf);
                            RenderSettings.ambientGroundColor = bottom;
                            RenderSettings.ambientEquatorColor = Color.Lerp(RenderSettings.ambientSkyColor, bottom, 0.45f);
                        }
                    }
                }
                else if (fHash == HashLight && sun != null && !appliedSun)
                {
                    IntPtr[] lFields = FetchAllFieldsCopy(scope, isScope: true);
                    bool isDirectional = false;
                    Color lightColor = sun.color;
                    Quaternion lightRot = sun.transform.rotation;
                    bool hasRot = false;

                    foreach (IntPtr lf in lFields)
                    {
                        uint lHash = LibSWBF2Native.Field_GetNameHash(lf);
                        byte nVals = LibSWBF2Native.Field_GetNumValues(lf);

                        if (lHash == HashType && nVals >= 1)
                        {
                            // ELightType.Dir == 1
                            int t = Mathf.RoundToInt(LibSWBF2Native.Field_GetFloat(lf, 0));
                            if (t == 1) isDirectional = true;
                        }
                        else if (lHash == HashColor && nVals >= 3)
                        {
                            lightColor = ReadRgbColor(lf);
                        }
                        else if (lHash == HashRotation && nVals >= 4)
                        {
                            IntPtr v4Ptr = LibSWBF2Native.Field_GetVec4(lf);
                            if (v4Ptr != IntPtr.Zero)
                            {
                                SwbfVec4 q = Marshal.PtrToStructure<SwbfVec4>(v4Ptr);
                                Quaternion uq = SwbfConvert.ToUnityRot(q);
                                if (uq.x != 0f || uq.y != 0f || uq.z != 0f || uq.w != 0f)
                                {
                                    lightRot = Quaternion.Normalize(uq);
                                    hasRot = true;
                                }
                            }
                        }
                    }

                    if (isDirectional)
                    {
                        sun.color = lightColor;
                        if (hasRot) sun.transform.rotation = lightRot;
                        sun.intensity = 1.25f;
                        appliedSun = true;
                    }
                }
            }
        }

        private static Color ReadRgbColor(IntPtr fieldPtr)
        {
            float r = LibSWBF2Native.Field_GetFloat(fieldPtr, 0);
            float g = LibSWBF2Native.Field_GetFloat(fieldPtr, 1);
            float b = LibSWBF2Native.Field_GetFloat(fieldPtr, 2);
            // SWBF2 configs store colors either in 0..255 or 0..1
            if (r > 1.01f || g > 1.01f || b > 1.01f)
            {
                r /= 255f;
                g /= 255f;
                b /= 255f;
            }
            return new Color(Mathf.Clamp01(r), Mathf.Clamp01(g), Mathf.Clamp01(b), 1f);
        }

        private static IntPtr[] FetchAllFieldsCopy(IntPtr ptr, bool isScope)
        {
            IntPtr arrPtr = LibSWBF2Native.ConfigScope_GetFields(ptr, 0u, (byte)(isScope ? 1 : 0), out uint count);
            if (arrPtr == IntPtr.Zero || count == 0) return Array.Empty<IntPtr>();

            IntPtr[] copy = new IntPtr[count];
            for (int i = 0; i < (int)count; i++)
            {
                copy[i] = Marshal.ReadIntPtr(arrPtr, i * IntPtr.Size);
            }
            return copy;
        }

        private static void ApplyDefaultLighting()
        {
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.55f, 0.65f, 0.80f);
            RenderSettings.ambientEquatorColor = new Color(0.45f, 0.42f, 0.38f);
            RenderSettings.ambientGroundColor = new Color(0.25f, 0.22f, 0.18f);
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogColor = new Color(0.76f, 0.72f, 0.65f);
            RenderSettings.fogStartDistance = 120f;
            RenderSettings.fogEndDistance = 420f;

            Light sun = FindDirectionalLight();
            if (sun != null)
            {
                sun.color = new Color(1.0f, 0.96f, 0.88f);
                sun.intensity = 1.25f;
                sun.transform.rotation = Quaternion.Euler(48f, -32f, 0f);
            }
        }

        private static Light FindDirectionalLight()
        {
            Light[] lights = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None);
            for (int i = 0; i < lights.Length; i++)
            {
                if (lights[i].type == LightType.Directional) return lights[i];
            }
            return null;
        }

        public void Dispose()
        {
            foreach (Material mat in _skyMaterials)
            {
                if (mat == null) continue;
                if (Application.isPlaying) UnityEngine.Object.Destroy(mat);
                else UnityEngine.Object.DestroyImmediate(mat);
            }
            _skyMaterials.Clear();
        }
    }
}
