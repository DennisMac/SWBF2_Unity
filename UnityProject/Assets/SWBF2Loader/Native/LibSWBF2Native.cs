using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace SWBF2VR.Loader.Native
{
    public enum ELogType : byte
    {
        Info = 0,
        Warning = 1,
        Error = 2
    }

    public enum ETopology : int
    {
        PointList = 1,
        LineList = 2,
        LineStrip = 3,
        TriangleList = 4,
        TriangleStrip = 5,
        TriangleFan = 6
    }

    [Flags]
    public enum EMaterialFlags : uint
    {
        Normal = 1,
        Hardedged = 2,
        Transparent = 4,
        Glossmap = 8,
        Glow = 16,
        BumpMap = 32,
        Additive = 64,
        Specular = 128,
        EnvMap = 256,
        VertexLighting = 512,
        TiledNormalmap = 2048,
        Doublesided = 65536,
        Scrolling = 16777216,
        Energy = 33554432,
        Animated = 67108864,
        AttachedLight = 134217728
    }

    public enum ELoadStatus : byte
    {
        Uninitialized = 0,
        Loading = 1,
        Loaded = 2,
        Failed = 3
    }

    [Flags]
    public enum ECollisionMaskFlags : uint
    {
        None = 0,
        Ordnance = 1,
        Vehicle = 2,
        Building = 4,
        Terrain = 8,
        Soldier = 16,
        Flag = 32,
        All = 0xffffffff
    }

    public enum ECollisionPrimitiveType : uint
    {
        Sphere = 1,
        Cylinder = 2,
        Empty = 3,
        Cube = 4
    }

    public enum EConfigType : uint
    {
        All = 0xffffffff,
        Lighting = 0x7468676c,
        Effect = 0x5f5f7866,
        Boundary = 0x5f646e62,
        Skydome = 0x5f796b73,
        Path = 0x68746170,
        Combo = 0x626d6f63,
        Music = 0x5f73756d,
        FoleyFX = 0x5f786666,
        Sound = 0x5f646e73,
        TriggerSoundRegion = 0x5f727374,
        HUD = 0x5f647568
    }

    public enum WrapperType : uint
    {
        Terrain = 0,
        Model = 1,
        Texture = 2,
        World = 3,
        EntityClass = 4,
        AnimationBank = 5,
        Script = 6,
        Sound = 7,
        Localization = 8,
        AnimationSkeleton = 9,
        SoundBank = 10,
        SoundStream = 11,
        PlanSet = 12
    }

    public enum ESoundFormat : uint
    {
        PCM8 = 1,
        PCM16 = 2,
        VAG = 3,
        XADPCM = 4,
        IMAADPCM = 5,
        Unity = 6
    }

    public enum WorldChildList : byte
    {
        Instances = 0,
        Regions = 1,
        Animations = 2,
        AnimationGroups = 3,
        AnimationHierarchies = 4,
        Barriers = 5,
        HintNodes = 6
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SwbfVec2
    {
        public float X;
        public float Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SwbfVec3
    {
        public float X;
        public float Y;
        public float Z;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SwbfVec4
    {
        public float X;
        public float Y;
        public float Z;
        public float W;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct SwbfVertexWeight
    {
        public float WeightValue;
        public byte BoneIndex;
    }

    /// <summary>
    /// Coordinate and marshaling helpers converting SWBF2 (right-handed) data into Unity (left-handed).
    /// Negating X converts right-handed coordinates to left-handed; triangle winding is flipped in MeshImporter/TerrainImporter.
    /// </summary>
    public static class SwbfConvert
    {
        public static Vector3 ToUnityPos(SwbfVec3 v) => new Vector3(-v.X, v.Y, v.Z);
        public static Vector3 ToUnityNormal(SwbfVec3 v) => new Vector3(-v.X, v.Y, v.Z);
        public static Quaternion ToUnityRot(SwbfVec4 q) => new Quaternion(q.X, -q.Y, -q.Z, q.W);
        // TextureImporter flips Direct3D top-down texture rows into Unity bottom-up rows,
        // so V must also be inverted (1 - V) to sample the exact original texel.
        public static Vector2 ToUnityUV(SwbfVec2 uv) => new Vector2(uv.X, 1f - uv.Y);

        public static string PtrToAnsiString(IntPtr ptr)
        {
            return ptr == IntPtr.Zero ? string.Empty : (Marshal.PtrToStringAnsi(ptr) ?? string.Empty);
        }

        /// <summary>
        /// Lowercase FNV-1a hash matching LibSWBF2::FNV::Hash.
        /// </summary>
        public static uint FnvHash(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            const uint prime = 16777619u;
            uint hash = 2166136261u;
            for (int i = 0; i < text.Length; i++)
            {
                byte c = (byte)text[i];
                c |= 0x20;
                hash ^= c;
                hash *= prime;
            }
            return hash;
        }

        private static uint[] _crc32Table;

        /// <summary>
        /// Lowercase CRC-32 matching LibSWBF2::CRC::CalcLowerCRC (used by ZAABIN animation & bone CRCs).
        /// </summary>
        public static uint Crc32Lower(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            if (_crc32Table == null)
            {
                _crc32Table = new uint[256];
                for (uint i = 0; i < 256; i++)
                {
                    uint c = i << 24;
                    for (int j = 0; j < 8; j++)
                    {
                        c = (c & 0x80000000u) != 0 ? ((c << 1) ^ 0x04C11DB7u) : (c << 1);
                    }
                    _crc32Table[i] = c;
                }
            }

            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch >= 'A' && ch <= 'Z') ch = (char)(ch + 32);
                crc = (crc << 8) ^ _crc32Table[((crc >> 24) ^ (byte)ch) & 0xFF];
            }
            return ~crc;
        }
    }

    /// <summary>
    /// Direct P/Invoke bindings to LibSWBF2's extern "C" API (Native/LibSWBF2/include/LibSWBF2/API.h).
    /// </summary>
    public static class LibSWBF2Native
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        private const string DllName = "SWBF2";
#else
        private const string DllName = "LibSWBF2";
#endif

        // Logging
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern byte LOG_GetNextLog(out IntPtr msg, out ELogType level, out uint line, out IntPtr file);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void LOG_SetLogfileLevel(ELogType logfileLevel);

        // Container
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr Container_Initialize();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern ushort Container_AddLevel(IntPtr container, string path);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern ushort Container_AddLevelFiltered(IntPtr container, string path, string[] subLVLs, uint subLVLCount);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void Container_LoadLevels(IntPtr container);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool Container_IsDone(IntPtr container);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern float Container_GetOverallProgress(IntPtr container);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern ELoadStatus Container_GetStatus(IntPtr container, uint handle);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr Container_GetLevel(IntPtr container, uint handle);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern IntPtr Container_GetWrapper(IntPtr container, WrapperType type, string name);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void Container_FreeAll(IntPtr container, byte force);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool Container_Delete(IntPtr container);

        // Level
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr Level_GetName(IntPtr level);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern byte Level_IsWorldLevel(IntPtr level);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr Level_GetWrappers(IntPtr level, WrapperType type, out uint numWrappers, out uint wrapperSize);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern IntPtr Level_GetWrapper(IntPtr level, WrapperType type, string name);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr Level_GetConfigs(IntPtr level, uint header, out int numConfigs);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr Level_GetConfig(IntPtr level, uint header, uint hash);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr Container_GetConfig(IntPtr container, uint type, uint nameHash);

        // Config / Scope / Field
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern byte Config_FetchSimpleFields(IntPtr cfg, out uint nameHash);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr ConfigScope_GetFields(IntPtr ptr, uint hash, byte isScope, out uint count);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern byte Field_FetchAllFields(IntPtr field, out IntPtr scopeOut);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint Field_GetNameHash(IntPtr field);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern byte Field_GetNumValues(IntPtr field);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern float Field_GetFloat(IntPtr field, byte index);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint Field_GetUInt32(IntPtr field, byte index);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr Field_GetVec2(IntPtr field);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr Field_GetVec3(IntPtr field);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr Field_GetVec4(IntPtr field);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr Field_GetString(IntPtr field, byte index);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr Field_GetName(IntPtr field);

        // Sound & SoundBank
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern byte Sound_FetchAllFields(
            IntPtr soundPtr,
            out uint format,
            out int numChannels,
            out int sampleRate,
            out int numSamples,
            out uint alias,
            out byte hasData,
            out uint name,
            out uint numBytes);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern byte Sound_FillDataBuffer(IntPtr sound, IntPtr buffer);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern byte SoundBank_GetSounds(IntPtr bank, out IntPtr soundsOut, out uint numSounds, out uint soundInc);

        // AnimationBank (ZAABIN)
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr AnimationBank_GetAnimationCRCs(IntPtr bankPtr, out int numCRCs);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr AnimationBank_GetBoneCRCs(IntPtr bankPtr, uint animCRC, out int numCRCs);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool AnimationBank_GetAnimationMetadata(IntPtr bankPtr, uint animCRC, out int numFrames, out int numBones);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool AnimationBank_GetCurve(
            IntPtr bankPtr,
            uint animCRC,
            uint boneCRC,
            uint component,
            out IntPtr indicesBuffer,
            out IntPtr valuesBuffer,
            out int numKeys);

        // World
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern byte World_FetchAllFields(IntPtr world, out IntPtr nameOut, out IntPtr skyNameOut, out IntPtr terrPtr);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool World_GetChildrenList(IntPtr world, WorldChildList listId, out IntPtr listPtr, out int listCount, out int wrapperSize);

        // Terrain
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern byte Terrain_FetchSimpleFields(
            IntPtr terrain,
            out int numTexes,
            out IntPtr texNames,
            out float heightUpper,
            out float heightLower,
            out uint numVerts,
            out IntPtr vBuf,
            out uint numNormals,
            out IntPtr nBuf,
            out uint numUVs,
            out IntPtr uvBuf);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void Terrain_GetHeightMap(IntPtr terrain, out uint dim, out uint dimScale, out IntPtr heightData);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void Terrain_GetBlendMap(IntPtr terrain, out uint width, out uint numLayers, out IntPtr data);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void Terrain_GetIndexBuffer(IntPtr terrain, out IntPtr indices, out uint numInds);

        // Texture
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern byte Texture_FetchAllFields(IntPtr tex, out ushort widthOut, out ushort heightOut, out IntPtr bufOut, out IntPtr nameOut);

        // Model
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern byte Model_FetchSimpleFields(
            IntPtr model,
            out IntPtr name,
            out byte skinned,
            out byte skelBroken,
            out IntPtr segArr,
            out int segCount,
            out int segInc,
            out IntPtr boneArr,
            out int boneCount,
            out int boneInc,
            out IntPtr collMeshPtr);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void Model_GetPrimitivesMasked(
            IntPtr model,
            uint mask,
            out int numPrims,
            out IntPtr primArrayPtr);

        // Bone
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void Bone_FetchAllFields(
            IntPtr bone,
            out IntPtr name,
            out IntPtr parentName,
            out IntPtr loc,
            out IntPtr rot);

        // CollisionPrimitive
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void CollisionPrimitive_FetchAllFields(
            IntPtr primPtr,
            out float f1,
            out float f2,
            out float f3,
            out IntPtr name,
            out IntPtr parentName,
            out uint maskFlags,
            out uint primitiveType,
            out IntPtr pos,
            out IntPtr rot);

        // Segment
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern byte Segment_FetchAllFields(
            IntPtr seg,
            out byte pretx,
            out IntPtr boneName,
            out IntPtr tag,
            out uint numVerts,
            out IntPtr pBuf,
            out IntPtr nBuf,
            out IntPtr uvBuf,
            out uint numVWs,
            out IntPtr vwBuf,
            out ETopology topo,
            out uint numInds,
            out IntPtr iBuf,
            out IntPtr mat);

        // Material
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern byte Material_FetchAllFields(
            IntPtr matPtr,
            out IntPtr specular,
            out IntPtr diffuse,
            out IntPtr texPtrs,
            out int numTexes,
            out IntPtr attachedLightName,
            out EMaterialFlags matFlags,
            out uint specExp,
            out uint param1,
            out uint param2);

        // CollisionMesh
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern byte CollisionMesh_FetchAllFields(
            IntPtr cmPtr,
            out uint iCount,
            out IntPtr iBuf,
            out uint vCount,
            out IntPtr vBuf,
            out uint maskFlags,
            out IntPtr namePtr,
            out IntPtr nodeNamePtr);

        // Instance & EntityClass
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern byte Instance_FetchSimpleFields(
            IntPtr instPtr,
            out IntPtr name,
            out IntPtr rot,
            out IntPtr pos,
            out IntPtr ecName,
            out IntPtr ec);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern byte Instance_GetPropertyFromName(IntPtr instPtr, string propName, out IntPtr value);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void EntityClass_FetchAllFields(
            IntPtr ec,
            out IntPtr name,
            out byte classType,
            out IntPtr baseClass,
            out IntPtr baseClassName);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern byte EntityClass_GetPropertyFromName(IntPtr ec, string propName, out IntPtr value);

        // Region
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern byte Region_FetchAllFields(
            IntPtr reg,
            out IntPtr sizeOut,
            out IntPtr posOut,
            out IntPtr rotOut,
            out IntPtr nameOut,
            out IntPtr typeOut);

        // FileReader & Streaming Level (SoundStream music / planet ambience)
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern IntPtr FileReader_FromFile(string path, [MarshalAs(UnmanagedType.I1)] bool useMemoryMapping);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void FileReader_Delete(IntPtr readerPtr);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr Level_FromStream(IntPtr streamReader);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr Level_FindAndIndexSoundStream(IntPtr level, IntPtr streamReader, uint streamNameHash);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void Level_Destroy(IntPtr level);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern byte SoundStream_FetchAllFields(
            IntPtr str,
            out uint nameOut,
            out byte hasDataOut,
            out uint formatOut,
            out uint numChannelsOut,
            out uint numSubstreamsOut,
            out uint substreamInterleaveOut);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern byte SoundStream_GetSounds(
            IntPtr str,
            out IntPtr soundsOut,
            out uint numSounds,
            out uint soundInc);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool SoundStream_SetFileReader(IntPtr str, IntPtr readerPtr);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool SoundStream_SetStreamBuffer(IntPtr str, IntPtr bufferPtr, int bufferLength);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool SoundStream_SetSegment(IntPtr str, uint segmentNameHash);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int SoundStream_SampleReadMethod(
            IntPtr str,
            IntPtr samplesBuf,
            int samplesBufLengthBytes,
            int numToRead,
            ESoundFormat format,
            out int numBytesRead,
            [MarshalAs(UnmanagedType.I1)] bool readSamples);
    }
}
