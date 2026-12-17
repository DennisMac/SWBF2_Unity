using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using SWBF2VR.Loader.Native;

namespace SWBF2VR.Loader
{
    /// <summary>
    /// Imports and caches SWBF2 RGBA textures as mipmapped Unity Texture2D assets.
    /// </summary>
    public sealed class TextureImporter : IDisposable
    {
        private readonly LvlSession _session;
        private readonly Dictionary<string, Texture2D> _cache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);

        public TextureImporter(LvlSession session)
        {
            _session = session;
        }

        public Texture2D GetOrLoad(string textureName)
        {
            if (string.IsNullOrWhiteSpace(textureName)) return null;

            if (_cache.TryGetValue(textureName, out Texture2D existing))
            {
                return existing;
            }

            IntPtr texPtr = _session.FindTexture(textureName);
            if (texPtr == IntPtr.Zero)
            {
                _cache[textureName] = null;
                return null;
            }

            if (LibSWBF2Native.Texture_FetchAllFields(texPtr, out ushort width, out ushort height, out IntPtr bufPtr, out IntPtr namePtr) == 0
                || bufPtr == IntPtr.Zero || width == 0 || height == 0)
            {
                _cache[textureName] = null;
                return null;
            }

            int rowBytes = width * 4;
            int totalBytes = rowBytes * height;
            byte[] src = new byte[totalBytes];
            Marshal.Copy(bufPtr, src, 0, totalBytes);

            // Flip rows vertically: SWBF2/Direct3D textures start at top-left, Unity expects bottom-left.
            byte[] flipped = new byte[totalBytes];
            for (int y = 0; y < height; y++)
            {
                int srcOffset = y * rowBytes;
                int dstOffset = (height - 1 - y) * rowBytes;
                Buffer.BlockCopy(src, srcOffset, flipped, dstOffset, rowBytes);
            }

            var tex = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: true, linear: false)
            {
                name = SwbfConvert.PtrToAnsiString(namePtr),
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4
            };
            tex.SetPixelData(flipped, mipLevel: 0);
            tex.Apply(updateMipmaps: true, makeNoLongerReadable: false);

            _cache[textureName] = tex;
            return tex;
        }

        public void Dispose()
        {
            foreach (var kv in _cache)
            {
                if (kv.Value != null)
                {
                    if (Application.isPlaying) UnityEngine.Object.Destroy(kv.Value);
                    else UnityEngine.Object.DestroyImmediate(kv.Value);
                }
            }
            _cache.Clear();
        }
    }
}
