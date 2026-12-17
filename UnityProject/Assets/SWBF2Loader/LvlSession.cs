using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using UnityEngine;
using SWBF2VR.Loader.Native;

namespace SWBF2VR.Loader
{
    /// <summary>
    /// Manages a LibSWBF2 native Container and the loaded .lvl files for a single map session.
    /// </summary>
    public sealed class LvlSession : IDisposable
    {
        public IntPtr ContainerPtr { get; private set; }
        public string LvlPcRoot { get; }

        private readonly List<ushort> _handles = new List<ushort>();
        private bool _disposed;

        public LvlSession(string lvlPcRoot)
        {
            LvlPcRoot = lvlPcRoot;
            LibSWBF2Native.LOG_SetLogfileLevel(ELogType.Warning);
            ContainerPtr = LibSWBF2Native.Container_Initialize();
            if (ContainerPtr == IntPtr.Zero)
            {
                throw new InvalidOperationException("LibSWBF2 Container_Initialize() returned null.");
            }
        }

        public ushort QueueLvlRelative(string relativePath)
        {
            string fullPath = ResolveLvlPath(relativePath);
            if (string.IsNullOrEmpty(fullPath))
            {
                Debug.LogWarning($"[SWBF2VR] LVL not found, skipping: {Path.Combine(LvlPcRoot, relativePath)}");
                return ushort.MaxValue;
            }

            ushort handle = LibSWBF2Native.Container_AddLevel(ContainerPtr, fullPath);
            if (handle != ushort.MaxValue)
            {
                _handles.Add(handle);
            }
            return handle;
        }

        public ushort QueueLvlFiltered(string relativePath, string[] subLvls)
        {
            string fullPath = ResolveLvlPath(relativePath);
            if (string.IsNullOrEmpty(fullPath))
            {
                Debug.LogWarning($"[SWBF2VR] LVL not found, skipping: {Path.Combine(LvlPcRoot, relativePath)}");
                return ushort.MaxValue;
            }

            ushort handle = subLvls != null && subLvls.Length > 0
                ? LibSWBF2Native.Container_AddLevelFiltered(ContainerPtr, fullPath, subLvls, (uint)subLvls.Length)
                : LibSWBF2Native.Container_AddLevel(ContainerPtr, fullPath);
            if (handle != ushort.MaxValue)
            {
                _handles.Add(handle);
            }
            return handle;
        }

        /// <summary>
        /// Resolves a relative .lvl path under LvlPcRoot with a case-insensitive fallback for Android/Linux filesystems.
        /// </summary>
        private string ResolveLvlPath(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath) || string.IsNullOrWhiteSpace(LvlPcRoot))
                return null;

            string direct = Path.Combine(LvlPcRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(direct))
                return direct;

            string current = LvlPcRoot;
            string[] parts = relativePath.Replace('\\', '/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                if (!Directory.Exists(current)) return null;
                bool isLast = i == parts.Length - 1;
                string match = null;
                foreach (string entry in isLast ? Directory.GetFiles(current) : Directory.GetDirectories(current))
                {
                    if (string.Equals(Path.GetFileName(entry), parts[i], StringComparison.OrdinalIgnoreCase))
                    {
                        match = entry;
                        break;
                    }
                }
                if (match == null) return null;
                current = match;
            }
            return File.Exists(current) ? current : null;
        }

        /// <summary>
        /// Starts LibSWBF2 loading and waits synchronously until all queued LVLs finish.
        /// </summary>
        public void LoadQueuedBlocking(int timeoutMs = 60000)
        {
            if (_handles.Count == 0) return;

            LibSWBF2Native.Container_LoadLevels(ContainerPtr);
            int waited = 0;
            const int stepMs = 15;
            while (!LibSWBF2Native.Container_IsDone(ContainerPtr))
            {
                Thread.Sleep(stepMs);
                waited += stepMs;
                if (waited >= timeoutMs)
                {
                    Debug.LogError("[SWBF2VR] Timed out waiting for LibSWBF2 Container_LoadLevels.");
                    break;
                }
            }

            FlushNativeLogs();
        }

        public IntPtr GetLevel(ushort handle)
        {
            if (handle == ushort.MaxValue) return IntPtr.Zero;
            ELoadStatus status = LibSWBF2Native.Container_GetStatus(ContainerPtr, handle);
            if (status != ELoadStatus.Loaded)
            {
                Debug.LogWarning($"[SWBF2VR] LVL handle {handle} has status {status}.");
                return IntPtr.Zero;
            }
            return LibSWBF2Native.Container_GetLevel(ContainerPtr, handle);
        }

        public IntPtr FindModel(string name)
        {
            if (string.IsNullOrEmpty(name)) return IntPtr.Zero;
            return LibSWBF2Native.Container_GetWrapper(ContainerPtr, WrapperType.Model, name);
        }

        public IntPtr FindTexture(string name)
        {
            if (string.IsNullOrEmpty(name)) return IntPtr.Zero;
            return LibSWBF2Native.Container_GetWrapper(ContainerPtr, WrapperType.Texture, name);
        }

        public IntPtr FindEntityClass(string name)
        {
            if (string.IsNullOrEmpty(name)) return IntPtr.Zero;
            return LibSWBF2Native.Container_GetWrapper(ContainerPtr, WrapperType.EntityClass, name);
        }

        public List<IntPtr> GetWorlds(IntPtr levelPtr)
        {
            var result = new List<IntPtr>();
            if (levelPtr == IntPtr.Zero) return result;

            IntPtr arrayPtr = LibSWBF2Native.Level_GetWrappers(levelPtr, WrapperType.World, out uint count, out uint elemSize);
            if (arrayPtr == IntPtr.Zero || count == 0 || elemSize == 0) return result;

            for (uint i = 0; i < count; i++)
            {
                result.Add(IntPtr.Add(arrayPtr, (int)(i * elemSize)));
            }
            return result;
        }

        public static void FlushNativeLogs(int maxEntries = 200)
        {
            int count = 0;
            while (count++ < maxEntries && LibSWBF2Native.LOG_GetNextLog(out IntPtr msgPtr, out ELogType level, out uint line, out IntPtr filePtr) != 0)
            {
                string msg = SwbfConvert.PtrToAnsiString(msgPtr);
                string file = SwbfConvert.PtrToAnsiString(filePtr);
                switch (level)
                {
                    case ELogType.Error:
                        Debug.LogError($"[LibSWBF2] {msg} ({file}:{line})");
                        break;
                    case ELogType.Warning:
                        Debug.LogWarning($"[LibSWBF2] {msg} ({file}:{line})");
                        break;
                    default:
                        // Keep info logs quiet by default to avoid Console spam
                        break;
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (ContainerPtr != IntPtr.Zero)
            {
                LibSWBF2Native.Container_FreeAll(ContainerPtr, 1);
                LibSWBF2Native.Container_Delete(ContainerPtr);
                ContainerPtr = IntPtr.Zero;
            }
        }
    }
}
