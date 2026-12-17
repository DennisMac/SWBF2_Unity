using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using SWBF2VR.Loader.Native;

namespace SWBF2VR.Loader
{
    /// <summary>
    /// Converts a LibSWBF2 Terrain into a Unity Mesh + MeshCollider using our stereo-safe URP Terrain shader.
    /// </summary>
    public sealed class TerrainImporter : IDisposable
    {
        private readonly TextureImporter _textures;
        private readonly List<UnityEngine.Object> _ownedAssets = new List<UnityEngine.Object>();

        public TerrainImporter(TextureImporter textures)
        {
            _textures = textures;
        }

        public GameObject Import(IntPtr terrainPtr, Transform parent)
        {
            if (terrainPtr == IntPtr.Zero) return null;

            if (LibSWBF2Native.Terrain_FetchSimpleFields(
                    terrainPtr,
                    out int numTexes,
                    out IntPtr texNamesPtr,
                    out _,
                    out _,
                    out uint numVerts,
                    out IntPtr vBuf,
                    out uint numNormals,
                    out IntPtr nBuf,
                    out _,
                    out _) == 0)
            {
                return null;
            }

            if (numVerts == 0 || vBuf == IntPtr.Zero)
            {
                Debug.LogWarning("[SWBF2VR] Terrain had empty vertex buffer.");
                return null;
            }

            // Copy layer texture names immediately (texNamesPtr points to a static cache in LibSWBF2).
            int layerCount = Mathf.Clamp(numTexes, 0, 16);
            string[] layerTexNames = new string[layerCount];
            if (layerCount > 0 && texNamesPtr != IntPtr.Zero)
            {
                for (int i = 0; i < layerCount; i++)
                {
                    IntPtr namePtr = Marshal.ReadIntPtr(texNamesPtr, i * IntPtr.Size);
                    layerTexNames[i] = SwbfConvert.PtrToAnsiString(namePtr);
                }
            }

            // IMPORTANT: Call Terrain_GetHeightMap BEFORE Terrain_GetIndexBuffer!
            // Inside LibSWBF2, Terrain::GetHeightMap internally calls GetIndexBuffer(), which clears & reallocates
            // m_Indices and would invalidate any previously returned iBuf pointer (causing a native crash).
            LibSWBF2Native.Terrain_GetHeightMap(terrainPtr, out uint gridDim, out uint gridUnitScale, out _);
            float totalSize = Mathf.Max(1f, gridDim * gridUnitScale);
            float halfSize = totalSize * 0.5f;

            // Fetch and immediately copy the index buffer before any further native calls.
            LibSWBF2Native.Terrain_GetIndexBuffer(terrainPtr, out IntPtr iBuf, out uint numInds);
            if (numInds < 3 || iBuf == IntPtr.Zero)
            {
                Debug.LogWarning("[SWBF2VR] Terrain had empty index buffer.");
                return null;
            }

            int[] rawIndices = new int[numInds];
            Marshal.Copy(iBuf, rawIndices, 0, (int)numInds);

            int vec3Size = Marshal.SizeOf<SwbfVec3>();
            Vector3[] verts = new Vector3[numVerts];
            Vector3[] normals = new Vector3[numVerts];
            Vector2[] splatUVs = new Vector2[numVerts];

            for (int i = 0; i < (int)numVerts; i++)
            {
                SwbfVec3 p = Marshal.PtrToStructure<SwbfVec3>(IntPtr.Add(vBuf, i * vec3Size));
                verts[i] = SwbfConvert.ToUnityPos(p);
                splatUVs[i] = new Vector2(
                    Mathf.Clamp01((p.X + halfSize) / totalSize),
                    Mathf.Clamp01((p.Z + halfSize) / totalSize));

                if (i < (int)numNormals && nBuf != IntPtr.Zero)
                {
                    SwbfVec3 n = Marshal.PtrToStructure<SwbfVec3>(IntPtr.Add(nBuf, i * vec3Size));
                    Vector3 un = SwbfConvert.ToUnityNormal(n);
                    normals[i] = un.sqrMagnitude > 1e-6f ? un.normalized : Vector3.up;
                }
                else
                {
                    normals[i] = Vector3.up;
                }
            }

            // Filter any out-of-bounds triangles and flip winding to match the X-axis mirror.
            var validTris = new List<int>(rawIndices.Length);
            int maxVert = (int)numVerts;
            for (int i = 0; i + 2 < rawIndices.Length; i += 3)
            {
                int a = rawIndices[i];
                int b = rawIndices[i + 1];
                int c = rawIndices[i + 2];
                if (a < 0 || a >= maxVert || b < 0 || b >= maxVert || c < 0 || c >= maxVert) continue;
                if (a == b || b == c || a == c) continue;
                validTris.Add(a);
                validTris.Add(c);
                validTris.Add(b);
            }

            if (validTris.Count < 3)
            {
                Debug.LogWarning("[SWBF2VR] Terrain produced no valid triangles.");
                return null;
            }

            var mesh = new Mesh
            {
                name = "SWBF2_Terrain",
                indexFormat = numVerts > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16
            };
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, splatUVs);
            mesh.SetTriangles(validTris, 0);
            mesh.RecalculateBounds();
            _ownedAssets.Add(mesh);

            Material terrainMat = BuildTerrainMaterial(terrainPtr, layerTexNames);

            var go = new GameObject("SWBF2_Terrain");
            go.transform.SetParent(parent, false);
            go.isStatic = true;

            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;

            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = terrainMat;

            var mc = go.AddComponent<MeshCollider>();
            mc.sharedMesh = mesh;

            Debug.Log($"[SWBF2VR] Imported terrain: {numVerts} verts, {validTris.Count / 3} tris, {layerTexNames.Length} texture layers, grid={gridDim}x{gridDim} (unit={gridUnitScale}m).");
            return go;
        }

        private Material BuildTerrainMaterial(IntPtr terrainPtr, string[] layerTexNames)
        {
            Shader shader = Shader.Find("SWBF2VR/TerrainURP")
                            ?? Shader.Find("Universal Render Pipeline/Simple Lit");
            var mat = new Material(shader) { name = "SWBF2_Terrain_Mat" };
            _ownedAssets.Add(mat);

            int layerCount = layerTexNames.Length;
            mat.SetFloat("_LayerCount", layerCount);

            if (layerCount > 0)
            {
                var layerTextures = new List<Texture2D>(layerCount);
                int targetW = 256;
                int targetH = 256;
                bool pickedTargetSize = false;

                for (int i = 0; i < layerCount; i++)
                {
                    Texture2D tex = _textures.GetOrLoad(layerTexNames[i]);
                    if (tex != null && !pickedTargetSize)
                    {
                        targetW = tex.width;
                        targetH = tex.height;
                        pickedTargetSize = true;
                    }
                    layerTextures.Add(tex);
                }

                var texArray = new Texture2DArray(targetW, targetH, layerCount, TextureFormat.RGBA32, mipChain: true, linear: false)
                {
                    name = "SWBF2_TerrainLayers",
                    wrapMode = TextureWrapMode.Repeat,
                    filterMode = FilterMode.Trilinear,
                    anisoLevel = 4
                };

                Color32[] fallbackPixels = new Color32[targetW * targetH];
                Color32 neutral = new Color32(140, 130, 110, 255);
                for (int p = 0; p < fallbackPixels.Length; p++) fallbackPixels[p] = neutral;

                for (int i = 0; i < layerCount; i++)
                {
                    Texture2D src = layerTextures[i];
                    if (src != null && src.width == targetW && src.height == targetH)
                    {
                        texArray.SetPixels32(src.GetPixels32(), i);
                    }
                    else if (src != null)
                    {
                        texArray.SetPixels32(ResampleBilinear(src, targetW, targetH), i);
                    }
                    else
                    {
                        texArray.SetPixels32(fallbackPixels, i);
                    }
                }
                texArray.Apply(updateMipmaps: true, makeNoLongerReadable: true);
                _ownedAssets.Add(texArray);
                mat.SetTexture("_LayerTextures", texArray);
            }

            // Pack LibSWBF2's blend map (dim x dim x numLayers bytes) into up to 4 RGBA splatmaps
            LibSWBF2Native.Terrain_GetBlendMap(terrainPtr, out uint blendDim, out uint blendLayers, out IntPtr blendPtr);
            if (blendDim > 0 && blendLayers > 0 && blendPtr != IntPtr.Zero)
            {
                int totalBytes = (int)(blendDim * blendDim * blendLayers);
                byte[] rawBlend = new byte[totalBytes];
                Marshal.Copy(blendPtr, rawBlend, 0, totalBytes);

                int splatGroups = Mathf.Min(4, Mathf.CeilToInt(blendLayers / 4f));
                for (int g = 0; g < splatGroups; g++)
                {
                    int baseLayer = g * 4;
                    var splat = new Texture2D((int)blendDim, (int)blendDim, TextureFormat.RGBA32, mipChain: false, linear: true)
                    {
                        name = $"SWBF2_Splat_{g}",
                        wrapMode = TextureWrapMode.Clamp,
                        filterMode = FilterMode.Bilinear
                    };

                    Color32[] pixels = new Color32[blendDim * blendDim];
                    for (int idx = 0; idx < pixels.Length; idx++)
                    {
                        int off = idx * (int)blendLayers;
                        byte r = baseLayer + 0 < blendLayers ? rawBlend[off + baseLayer + 0] : (byte)0;
                        byte gg = baseLayer + 1 < blendLayers ? rawBlend[off + baseLayer + 1] : (byte)0;
                        byte b = baseLayer + 2 < blendLayers ? rawBlend[off + baseLayer + 2] : (byte)0;
                        byte a = baseLayer + 3 < blendLayers ? rawBlend[off + baseLayer + 3] : (byte)0;
                        pixels[idx] = new Color32(r, gg, b, a);
                    }
                    splat.SetPixels32(pixels);
                    splat.Apply(updateMipmaps: false, makeNoLongerReadable: true);
                    _ownedAssets.Add(splat);
                    mat.SetTexture($"_Splat{g}", splat);
                }
            }

            return mat;
        }

        private static Color32[] ResampleBilinear(Texture2D src, int width, int height)
        {
            Color32[] dst = new Color32[width * height];
            for (int y = 0; y < height; y++)
            {
                float v = (y + 0.5f) / height;
                for (int x = 0; x < width; x++)
                {
                    float u = (x + 0.5f) / width;
                    dst[y * width + x] = src.GetPixelBilinear(u, v);
                }
            }
            return dst;
        }

        public void Dispose()
        {
            foreach (UnityEngine.Object asset in _ownedAssets)
            {
                if (asset == null) continue;
                if (Application.isPlaying) UnityEngine.Object.Destroy(asset);
                else UnityEngine.Object.DestroyImmediate(asset);
            }
            _ownedAssets.Clear();
        }
    }
}
