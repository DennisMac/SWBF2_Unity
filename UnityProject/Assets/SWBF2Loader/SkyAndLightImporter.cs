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

        private static Material _savedDefaultSkybox;
        private static bool _savedDefaultSkyboxInit;

        public int SkyMeshCount { get; private set; }

        public SkyAndLightImporter(MeshImporter meshes)
        {
            _meshes = meshes;
            _unlitShader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Texture");
            if (!_savedDefaultSkyboxInit)
            {
                _savedDefaultSkybox = RenderSettings.skybox;
                _savedDefaultSkyboxInit = true;
            }
        }

        public GameObject ImportSkyAndLighting(
            IntPtr mapLevelPtr,
            string skyName,
            Transform parent,
            bool isSpaceMap = false,
            IntPtr spaceSkyLevelPtr = default)
        {
            var skyRoot = new GameObject($"SWBF2_Sky_{skyName}");
            skyRoot.transform.SetParent(parent, false);
            skyRoot.AddComponent<SkydomeFollower>();

            ApplyDefaultLighting(isSpaceMap);

            if (mapLevelPtr == IntPtr.Zero && spaceSkyLevelPtr == IntPtr.Zero) return skyRoot;

            // 1. Parse Skydome Configs (prefer SPA/spa_sky.lvl on Space Battles where the planet & star domes live)
            var loadedSkyGeoms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (spaceSkyLevelPtr != IntPtr.Zero)
            {
                ImportSkydomeConfigsFromLevel(spaceSkyLevelPtr, skyRoot.transform, loadedSkyGeoms, isSpaceMap);
            }
            if (mapLevelPtr != IntPtr.Zero)
            {
                ImportSkydomeConfigsFromLevel(mapLevelPtr, skyRoot.transform, loadedSkyGeoms, isSpaceMap);
            }

            // 2. Parse Lighting Configs from the map LVL
            if (mapLevelPtr != IntPtr.Zero)
            {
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
            }

            // 3. Space Battle atmosphere polish: strictly zero fog, pitch-black sky background, and crisp 3D starfield
            if (isSpaceMap)
            {
                RenderSettings.fog = false;
                RenderSettings.skybox = null;
                Color spaceBlack = new Color(0.004f, 0.006f, 0.016f, 1f);
                ApplyCameraSkyClear(CameraClearFlags.SolidColor, spaceBlack);
                BuildProceduralStarfield(skyRoot.transform);
                SkyMeshCount = Mathf.Max(1, SkyMeshCount);
            }

            Debug.Log($"[SWBF2VR] Sky & Lighting imported for '{skyName}' (space={isSpaceMap}): {SkyMeshCount} sky meshes.");
            return skyRoot;
        }

        private void ImportSkydomeConfigsFromLevel(IntPtr levelPtr, Transform skyRoot, HashSet<string> loadedSkyGeoms, bool isSpaceMap)
        {
            IntPtr skyCfgsPtr = LibSWBF2Native.Level_GetConfigs(levelPtr, (uint)EConfigType.Skydome, out int numSkyCfgs);
            if (skyCfgsPtr == IntPtr.Zero || numSkyCfgs <= 0) return;

            IntPtr[] skyCfgs = new IntPtr[numSkyCfgs];
            for (int i = 0; i < numSkyCfgs; i++)
            {
                skyCfgs[i] = Marshal.ReadIntPtr(skyCfgsPtr, i * IntPtr.Size);
            }

            foreach (IntPtr cfg in skyCfgs)
            {
                if (cfg == IntPtr.Zero) continue;
                ParseSkyContainer(cfg, isScope: false, skyRoot, loadedSkyGeoms, depth: 0, insideDomeModel: false, isSpaceMap: isSpaceMap);
            }
        }

        private void ParseSkyContainer(IntPtr ptr, bool isScope, Transform skyRoot, HashSet<string> loadedGeoms, int depth, bool insideDomeModel = false, bool isSpaceMap = false)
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
                        SpawnSkyModel(geomName, skyRoot, isSpaceMap);
                    }
                }
                else if (!isSpaceMap && hash == HashFogColor && numVals >= 3)
                {
                    Color fogCol = ReadRgbColor(f);
                    RenderSettings.fog = true;
                    RenderSettings.fogColor = fogCol;
                    ApplyCameraSkyClear(CameraClearFlags.SolidColor, fogCol);
                }
                else if (!isSpaceMap && hash == HashFogRange && numVals >= 2)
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
                else if (!isSpaceMap && hash == HashBottomColor && numVals >= 3)
                {
                    Color col = ReadRgbColor(f);
                    ApplyCameraSkyClear(CameraClearFlags.SolidColor, col);
                }

                // Recurse into child Scope (SkyInfo, DomeInfo, DomeModel, Fog, etc.)
                if (LibSWBF2Native.Field_FetchAllFields(f, out IntPtr childScope) != 0 && childScope != IntPtr.Zero)
                {
                    ParseSkyContainer(childScope, isScope: true, skyRoot, loadedGeoms, depth + 1, insideDomeModel || hash == HashDomeModel, isSpaceMap);
                }
            }
        }

        private void SpawnSkyModel(string geomName, Transform skyRoot, bool isSpaceMap)
        {
            ImportedModel model = _meshes.GetOrLoad(geomName, includeCollision: false);
            if (model == null || model.RenderMesh == null) return;

            var go = new GameObject($"SkyMesh_{geomName}");
            go.transform.SetParent(skyRoot, false);
            // Scale to sit inside farClipPlane (6500m on space maps, 2000m on planetary maps) while enclosing the map
            Bounds b = model.RenderMesh.bounds;
            float maxExtent = Mathf.Max(b.extents.x, b.extents.y, b.extents.z);
            float targetRadius = isSpaceMap ? 3200f : 600f;
            float scale = maxExtent > 1f ? Mathf.Clamp(targetRadius / maxExtent, 1f, isSpaceMap ? 60f : 25f) : 10f;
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
                bool isTransparent = src != null && src.renderQueue >= (int)RenderQueue.Transparent;
                var skyMat = new Material(_unlitShader)
                {
                    name = (src != null ? src.name : geomName) + "_Sky",
                    renderQueue = (int)RenderQueue.Background + (isTransparent ? 120 : 100)
                };
                if (src != null)
                {
                    Texture baseTex = src.GetTexture("_BaseMap");
                    if (baseTex != null) skyMat.SetTexture("_BaseMap", baseTex);
                    if (src.HasProperty("_BaseColor")) skyMat.SetColor("_BaseColor", src.GetColor("_BaseColor"));
                    if (src.HasProperty("_Cull")) skyMat.SetFloat("_Cull", 0f); // Render sky domes double-sided
                    if (isTransparent)
                    {
                        skyMat.SetFloat("_Surface", 1f);
                        skyMat.SetFloat("_SrcBlend", src.HasProperty("_SrcBlend") ? src.GetFloat("_SrcBlend") : (float)BlendMode.SrcAlpha);
                        skyMat.SetFloat("_DstBlend", src.HasProperty("_DstBlend") ? src.GetFloat("_DstBlend") : (float)BlendMode.OneMinusSrcAlpha);
                        skyMat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                    }
                }
                skyMat.SetFloat("_ZWrite", 0f);
                skyMat.SetFloat("_Fog", 0f);
                _skyMaterials.Add(skyMat);
                skyMats[i] = skyMat;
            }
            mr.sharedMaterials = skyMats;
            SkyMeshCount++;
        }

        private void BuildProceduralStarfield(Transform skyRoot)
        {
            const int starCount = 480;
            const float radius = 4200f;

            var mesh = new Mesh { name = "SpaceStarfield" };
            var verts = new Vector3[starCount * 4];
            var colors = new Color[starCount * 4];
            var tris = new int[starCount * 6];

            var rng = new System.Random(1977);
            for (int i = 0; i < starCount; i++)
            {
                // Uniform random direction on unit sphere
                double u = rng.NextDouble() * 2.0 - 1.0;
                double theta = rng.NextDouble() * Math.PI * 2.0;
                double s = Math.Sqrt(Math.Max(0.0, 1.0 - u * u));
                Vector3 dir = new Vector3((float)(s * Math.Cos(theta)), (float)u, (float)(s * Math.Sin(theta)));

                Vector3 center = dir * radius;
                Vector3 up = Mathf.Abs(dir.y) > 0.95f ? Vector3.right : Vector3.up;
                Vector3 right = Vector3.Cross(up, dir).normalized;
                Vector3 quadUp = Vector3.Cross(dir, right).normalized;

                float size = (float)(4.5 + rng.NextDouble() * 11.5);
                int v = i * 4;
                verts[v + 0] = center - right * size - quadUp * size;
                verts[v + 1] = center + right * size - quadUp * size;
                verts[v + 2] = center + right * size + quadUp * size;
                verts[v + 3] = center - right * size + quadUp * size;

                float brightness = (float)(0.55 + rng.NextDouble() * 0.45);
                double tint = rng.NextDouble();
                Color c = tint < 0.15
                    ? new Color(0.75f, 0.88f, 1.0f, 1f) * brightness
                    : (tint < 0.25 ? new Color(1.0f, 0.92f, 0.78f, 1f) * brightness : Color.white * brightness);
                colors[v + 0] = c;
                colors[v + 1] = c;
                colors[v + 2] = c;
                colors[v + 3] = c;

                int t = i * 6;
                tris[t + 0] = v + 0;
                tris[t + 1] = v + 2;
                tris[t + 2] = v + 1;
                tris[t + 3] = v + 0;
                tris[t + 4] = v + 3;
                tris[t + 5] = v + 2;
            }

            mesh.vertices = verts;
            mesh.colors = colors;
            mesh.triangles = tris;
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * (radius * 2.2f));

            var go = new GameObject("Space_Starfield");
            go.transform.SetParent(skyRoot, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;

            Shader starShader = Shader.Find("Sprites/Default") ?? _unlitShader;
            var starMat = new Material(starShader)
            {
                name = "SpaceStarfield_Mat",
                renderQueue = (int)RenderQueue.Background + 50
            };
            if (starMat.HasProperty("_ZWrite")) starMat.SetFloat("_ZWrite", 0f);
            if (starMat.HasProperty("_Cull")) starMat.SetFloat("_Cull", 0f);
            _skyMaterials.Add(starMat);
            mr.sharedMaterial = starMat;
        }

        private static void ApplyCameraSkyClear(CameraClearFlags flags, Color bgColor)
        {
            Camera[] cams = UnityEngine.Object.FindObjectsByType<Camera>(FindObjectsSortMode.None);
            for (int i = 0; i < cams.Length; i++)
            {
                if (cams[i] == null || cams[i].targetTexture != null) continue;
                cams[i].clearFlags = flags;
                cams[i].backgroundColor = bgColor;
            }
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

        private static void ApplyDefaultLighting(bool isSpaceMap)
        {
            RenderSettings.ambientMode = AmbientMode.Trilight;
            if (isSpaceMap)
            {
                RenderSettings.ambientSkyColor = new Color(0.24f, 0.28f, 0.38f);
                RenderSettings.ambientEquatorColor = new Color(0.18f, 0.20f, 0.26f);
                RenderSettings.ambientGroundColor = new Color(0.12f, 0.13f, 0.16f);
                RenderSettings.fog = false;
                RenderSettings.skybox = null;
                ApplyCameraSkyClear(CameraClearFlags.SolidColor, new Color(0.004f, 0.006f, 0.016f, 1f));
            }
            else
            {
                RenderSettings.ambientSkyColor = new Color(0.55f, 0.65f, 0.80f);
                RenderSettings.ambientEquatorColor = new Color(0.45f, 0.42f, 0.38f);
                RenderSettings.ambientGroundColor = new Color(0.25f, 0.22f, 0.18f);
                RenderSettings.fog = true;
                RenderSettings.fogMode = FogMode.Linear;
                RenderSettings.fogColor = new Color(0.76f, 0.72f, 0.65f);
                RenderSettings.fogStartDistance = 120f;
                RenderSettings.fogEndDistance = 420f;
                RenderSettings.skybox = _savedDefaultSkybox;
                ApplyCameraSkyClear(_savedDefaultSkybox != null ? CameraClearFlags.Skybox : CameraClearFlags.SolidColor, RenderSettings.fogColor);
            }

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
