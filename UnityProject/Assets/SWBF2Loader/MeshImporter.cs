using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using SWBF2VR.Loader.Native;

namespace SWBF2VR.Loader
{
    public struct ImportedCollisionPrimitive
    {
        public string Name;
        public ECollisionPrimitiveType Type;
        public Vector3 LocalPosition;
        public Quaternion LocalRotation;
        public float Field1;
        public float Field2;
        public float Field3;
    }

    public struct ImportedBone
    {
        public string Name;
        public int ParentIndex;
        public Vector3 LocalPosition;
        public Quaternion LocalRotation;
        public Matrix4x4 BindPose;
    }

    public sealed class ImportedModel
    {
        public string Name;
        public Mesh RenderMesh;
        public Material[] Materials;
        public Mesh SoldierCollisionMesh;
        public ImportedCollisionPrimitive[] SoldierPrimitives;
        public ImportedBone[] Bones;
        public bool IsSkinned;
        public bool HasDedicatedSoldierCollision =>
            SoldierCollisionMesh != null || (SoldierPrimitives != null && SoldierPrimitives.Length > 0);
    }

    /// <summary>
    /// Converts LibSWBF2 Models (segments, skeleton bone offsets, materials, soldier collision meshes & primitives)
    /// into cached URP-ready Unity Meshes & Materials.
    /// </summary>
    public sealed class MeshImporter : IDisposable
    {
        private readonly LvlSession _session;
        private readonly TextureImporter _textures;
        private readonly Dictionary<string, ImportedModel> _cache = new Dictionary<string, ImportedModel>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Material> _createdMaterials = new List<Material>();
        private readonly Shader _urpLitShader;

        public MeshImporter(LvlSession session, TextureImporter textures)
        {
            _session = session;
            _textures = textures;
            _urpLitShader = Shader.Find("Universal Render Pipeline/Lit")
                            ?? Shader.Find("Universal Render Pipeline/Simple Lit")
                            ?? Shader.Find("Standard");
        }

        public ImportedModel GetOrLoad(string modelName, bool includeCollision)
        {
            if (string.IsNullOrWhiteSpace(modelName)) return null;

            if (_cache.TryGetValue(modelName, out ImportedModel cached))
            {
                return cached;
            }

            IntPtr modelPtr = _session.FindModel(modelName);
            if (modelPtr == IntPtr.Zero)
            {
                _cache[modelName] = null;
                return null;
            }

            if (LibSWBF2Native.Model_FetchSimpleFields(
                    modelPtr,
                    out IntPtr namePtr,
                    out _,
                    out _,
                    out IntPtr segArr,
                    out int segCount,
                    out int segInc,
                    out IntPtr boneArr,
                    out int boneCount,
                    out int boneInc,
                    out IntPtr collMeshPtr) == 0)
            {
                _cache[modelName] = null;
                return null;
            }

            string resolvedName = SwbfConvert.PtrToAnsiString(namePtr);
            if (string.IsNullOrEmpty(resolvedName)) resolvedName = modelName;

            // Build model-space bone matrices immediately (boneArr points to a static cache in LibSWBF2).
            Dictionary<string, Matrix4x4> boneMatrices = BuildBoneMatrices(boneArr, boneCount, boneInc, out ImportedBone[] importedBones, out Matrix4x4[] boneMatricesByIndex);

            var allVerts = new List<Vector3>();
            var allNormals = new List<Vector3>();
            var allUVs = new List<Vector2>();
            var allBoneWeights = new List<BoneWeight>();
            bool hasAnySkinWeights = false;
            var submeshIndices = new List<int[]>();
            var materials = new List<Material>();
            var solidFallbackTris = new List<int>();

            int vec3Size = Marshal.SizeOf<SwbfVec3>();
            int vec2Size = Marshal.SizeOf<SwbfVec2>();
            int vwSize = Marshal.SizeOf<SwbfVertexWeight>();

            for (int s = 0; s < segCount; s++)
            {
                IntPtr segPtr = IntPtr.Add(segArr, s * segInc);
                if (LibSWBF2Native.Segment_FetchAllFields(
                        segPtr,
                        out byte pretx,
                        out IntPtr boneNamePtr,
                        out _,
                        out uint numVerts,
                        out IntPtr pBuf,
                        out IntPtr nBuf,
                        out IntPtr uvBuf,
                        out uint numVWs,
                        out IntPtr vwBuf,
                        out ETopology topo,
                        out uint numInds,
                        out IntPtr iBuf,
                        out IntPtr matPtr) == 0)
                {
                    continue;
                }

                if (numVerts == 0 || numInds == 0 || pBuf == IntPtr.Zero || iBuf == IntPtr.Zero)
                {
                    continue;
                }

                int baseVertex = allVerts.Count;
                int[] tris = ConvertIndicesToTriangles(iBuf, (int)numInds, topo, baseVertex, (int)numVerts, doubleSided: false);
                if (tris.Length == 0)
                {
                    continue;
                }

                bool segHasWeights = numVWs > 0 && vwBuf != IntPtr.Zero && boneMatricesByIndex.Length > 0;
                int weightsPerVert = segHasWeights ? Mathf.Max(1, (int)(numVWs / numVerts)) : 0;
                if (segHasWeights) hasAnySkinWeights = true;

                // Apply single-bone transform if segment is non-skinned and attached to a bone.
                bool useSegBoneMatrix = false;
                Matrix4x4 segBoneMatrix = Matrix4x4.identity;
                int segBoneIdx = 0;
                if (!segHasWeights && pretx == 0)
                {
                    string segBone = SwbfConvert.PtrToAnsiString(boneNamePtr);
                    if (!string.IsNullOrEmpty(segBone) && boneMatrices.TryGetValue(segBone, out segBoneMatrix))
                    {
                        useSegBoneMatrix = true;
                        for (int bi = 0; bi < importedBones.Length; bi++)
                        {
                            if (string.Equals(importedBones[bi].Name, segBone, StringComparison.OrdinalIgnoreCase))
                            {
                                segBoneIdx = bi;
                                break;
                            }
                        }
                    }
                }

                for (int v = 0; v < (int)numVerts; v++)
                {
                    SwbfVec3 p = Marshal.PtrToStructure<SwbfVec3>(IntPtr.Add(pBuf, v * vec3Size));
                    Vector3 up = SwbfConvert.ToUnityPos(p);

                    Vector3 un = Vector3.up;
                    if (nBuf != IntPtr.Zero)
                    {
                        SwbfVec3 n = Marshal.PtrToStructure<SwbfVec3>(IntPtr.Add(nBuf, v * vec3Size));
                        un = SwbfConvert.ToUnityNormal(n);
                    }

                    BoneWeight bw = new BoneWeight { boneIndex0 = segBoneIdx, weight0 = 1f };

                    if (segHasWeights)
                    {
                        int maxBone = boneMatricesByIndex.Length - 1;
                        if (weightsPerVert >= 3 && (v * 3 + 2) < (int)numVWs)
                        {
                            SwbfVertexWeight w0 = Marshal.PtrToStructure<SwbfVertexWeight>(IntPtr.Add(vwBuf, (v * 3 + 0) * vwSize));
                            SwbfVertexWeight w1 = Marshal.PtrToStructure<SwbfVertexWeight>(IntPtr.Add(vwBuf, (v * 3 + 1) * vwSize));
                            SwbfVertexWeight w2 = Marshal.PtrToStructure<SwbfVertexWeight>(IntPtr.Add(vwBuf, (v * 3 + 2) * vwSize));

                            int b0 = Mathf.Clamp(w0.BoneIndex, 0, maxBone);
                            int b1 = Mathf.Clamp(w1.BoneIndex, 0, maxBone);
                            int b2 = Mathf.Clamp(w2.BoneIndex, 0, maxBone);
                            float f0 = Mathf.Max(0f, w0.WeightValue);
                            float f1 = Mathf.Max(0f, w1.WeightValue);
                            float f2 = Mathf.Max(0f, w2.WeightValue);
                            float sum = f0 + f1 + f2;
                            if (sum > 1e-5f)
                            {
                                f0 /= sum; f1 /= sum; f2 /= sum;
                            }
                            else
                            {
                                f0 = 1f; f1 = 0f; f2 = 0f;
                            }

                            bw = new BoneWeight
                            {
                                boneIndex0 = b0, weight0 = f0,
                                boneIndex1 = b1, weight1 = f1,
                                boneIndex2 = b2, weight2 = f2
                            };

                            if (pretx != 0)
                            {
                                up = boneMatricesByIndex[b0].MultiplyPoint3x4(up) * f0
                                   + boneMatricesByIndex[b1].MultiplyPoint3x4(up) * f1
                                   + boneMatricesByIndex[b2].MultiplyPoint3x4(up) * f2;
                                un = boneMatricesByIndex[b0].MultiplyVector(un) * f0
                                   + boneMatricesByIndex[b1].MultiplyVector(un) * f1
                                   + boneMatricesByIndex[b2].MultiplyVector(un) * f2;
                            }
                        }
                        else if (v < (int)numVWs)
                        {
                            SwbfVertexWeight w0 = Marshal.PtrToStructure<SwbfVertexWeight>(IntPtr.Add(vwBuf, v * vwSize));
                            int b0 = Mathf.Clamp(w0.BoneIndex, 0, maxBone);
                            bw = new BoneWeight { boneIndex0 = b0, weight0 = 1f };

                            // Rigid-skinned SWBF2 segments store vertices in bone-local space; move into bind pose
                            if (pretx != 0)
                            {
                                up = boneMatricesByIndex[b0].MultiplyPoint3x4(up);
                                un = boneMatricesByIndex[b0].MultiplyVector(un);
                            }
                        }
                    }
                    else if (useSegBoneMatrix)
                    {
                        up = segBoneMatrix.MultiplyPoint3x4(up);
                        un = segBoneMatrix.MultiplyVector(un);
                    }

                    allVerts.Add(up);
                    allNormals.Add(un.sqrMagnitude > 1e-6f ? un.normalized : Vector3.up);
                    allBoneWeights.Add(bw);

                    if (uvBuf != IntPtr.Zero)
                    {
                        SwbfVec2 uv = Marshal.PtrToStructure<SwbfVec2>(IntPtr.Add(uvBuf, v * vec2Size));
                        allUVs.Add(SwbfConvert.ToUnityUV(uv));
                    }
                    else
                    {
                        allUVs.Add(Vector2.zero);
                    }
                }

                submeshIndices.Add(tris);
                Material builtMat = BuildMaterial(matPtr, out EMaterialFlags matFlags);
                materials.Add(builtMat);

                // Collect solid (non-additive / non-energy) geometry for double-sided fallback collision.
                if (includeCollision && (matFlags & (EMaterialFlags.Additive | EMaterialFlags.Energy)) == 0)
                {
                    for (int t = 0; t + 2 < tris.Length; t += 3)
                    {
                        int a = tris[t];
                        int b = tris[t + 1];
                        int c = tris[t + 2];
                        solidFallbackTris.Add(a);
                        solidFallbackTris.Add(b);
                        solidFallbackTris.Add(c);
                        // Opposite winding so thin/single-sided walls block from both sides
                        solidFallbackTris.Add(a);
                        solidFallbackTris.Add(c);
                        solidFallbackTris.Add(b);
                    }
                }
            }

            if (allVerts.Count == 0 || submeshIndices.Count == 0)
            {
                _cache[modelName] = null;
                return null;
            }

            var renderMesh = new Mesh
            {
                name = resolvedName,
                indexFormat = allVerts.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16
            };
            renderMesh.SetVertices(allVerts);
            renderMesh.SetNormals(allNormals);
            renderMesh.SetUVs(0, allUVs);
            renderMesh.subMeshCount = submeshIndices.Count;
            for (int i = 0; i < submeshIndices.Count; i++)
            {
                renderMesh.SetTriangles(submeshIndices[i], i, calculateBounds: false);
            }
            if (hasAnySkinWeights && importedBones.Length > 0)
            {
                renderMesh.boneWeights = allBoneWeights.ToArray();
                Matrix4x4[] bindposes = new Matrix4x4[importedBones.Length];
                for (int i = 0; i < importedBones.Length; i++)
                {
                    bindposes[i] = importedBones[i].BindPose;
                }
                renderMesh.bindposes = bindposes;
            }
            renderMesh.RecalculateBounds();

            Mesh soldierCollMesh = null;
            ImportedCollisionPrimitive[] soldierPrims = Array.Empty<ImportedCollisionPrimitive>();

            if (includeCollision)
            {
                soldierPrims = BuildCollisionPrimitives(modelPtr, boneMatrices);
                soldierCollMesh = BuildSoldierCollisionMesh(collMeshPtr, resolvedName, boneMatrices);

                // If the model has neither a soldier CollisionMesh nor soldier CollisionPrimitives,
                // synthesize a double-sided collider mesh from its solid render geometry.
                if (soldierCollMesh == null && soldierPrims.Length == 0 && solidFallbackTris.Count >= 3)
                {
                    soldierCollMesh = new Mesh
                    {
                        name = resolvedName + "_FallbackColl",
                        indexFormat = allVerts.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16
                    };
                    soldierCollMesh.SetVertices(allVerts);
                    soldierCollMesh.SetTriangles(solidFallbackTris, 0);
                    soldierCollMesh.RecalculateBounds();
                }
            }

            var imported = new ImportedModel
            {
                Name = resolvedName,
                RenderMesh = renderMesh,
                Materials = materials.ToArray(),
                SoldierCollisionMesh = soldierCollMesh,
                SoldierPrimitives = soldierPrims,
                Bones = importedBones,
                IsSkinned = hasAnySkinWeights && importedBones.Length > 0
            };

            _cache[modelName] = imported;
            return imported;
        }

        /// <summary>
        /// Instantiates a skinned SWBF2 character model with its full Unity Transform bone hierarchy
        /// so legs, torso, arms, and hp_weapons can be animated at runtime.
        /// </summary>
        public static Dictionary<string, Transform> InstantiateSkinned(ImportedModel model, Transform parent, out SkinnedMeshRenderer smr)
        {
            var boneMap = new Dictionary<string, Transform>(StringComparer.OrdinalIgnoreCase);
            smr = null;
            if (model == null || model.RenderMesh == null) return boneMap;

            if (!model.IsSkinned || model.Bones == null || model.Bones.Length == 0)
            {
                var meshGo = new GameObject(model.Name);
                meshGo.transform.SetParent(parent, false);
                meshGo.AddComponent<MeshFilter>().sharedMesh = model.RenderMesh;
                meshGo.AddComponent<MeshRenderer>().sharedMaterials = model.Materials;
                return boneMap;
            }

            Transform[] boneTransforms = new Transform[model.Bones.Length];
            for (int i = 0; i < model.Bones.Length; i++)
            {
                var bGo = new GameObject(string.IsNullOrEmpty(model.Bones[i].Name) ? $"Bone_{i}" : model.Bones[i].Name);
                boneTransforms[i] = bGo.transform;
                if (!string.IsNullOrEmpty(model.Bones[i].Name) && !boneMap.ContainsKey(model.Bones[i].Name))
                {
                    boneMap[model.Bones[i].Name] = bGo.transform;
                }
            }

            for (int i = 0; i < model.Bones.Length; i++)
            {
                int pIdx = model.Bones[i].ParentIndex;
                Transform boneParent = (pIdx >= 0 && pIdx < boneTransforms.Length && pIdx != i) ? boneTransforms[pIdx] : parent;
                boneTransforms[i].SetParent(boneParent, false);
                boneTransforms[i].localPosition = model.Bones[i].LocalPosition;
                boneTransforms[i].localRotation = model.Bones[i].LocalRotation;
            }

            var smrGo = new GameObject(model.Name + "_Skinned");
            smrGo.transform.SetParent(parent, false);
            smr = smrGo.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = model.RenderMesh;
            smr.sharedMaterials = model.Materials;
            smr.bones = boneTransforms;
            smr.rootBone = boneTransforms[0];
            smr.updateWhenOffscreen = true;

            return boneMap;
        }

        private static Dictionary<string, Matrix4x4> BuildBoneMatrices(
            IntPtr boneArr, int boneCount, int boneInc,
            out ImportedBone[] importedBones, out Matrix4x4[] boneMatricesByIndex)
        {
            var result = new Dictionary<string, Matrix4x4>(StringComparer.OrdinalIgnoreCase);
            if (boneArr == IntPtr.Zero || boneCount <= 0 || boneInc <= 0)
            {
                importedBones = Array.Empty<ImportedBone>();
                boneMatricesByIndex = Array.Empty<Matrix4x4>();
                return result;
            }

            var names = new string[boneCount];
            var parents = new string[boneCount];
            var localPositions = new Vector3[boneCount];
            var localRotations = new Quaternion[boneCount];
            var localMatrices = new Matrix4x4[boneCount];

            for (int i = 0; i < boneCount; i++)
            {
                IntPtr bPtr = IntPtr.Add(boneArr, i * boneInc);
                LibSWBF2Native.Bone_FetchAllFields(bPtr, out IntPtr namePtr, out IntPtr parentPtr, out IntPtr locPtr, out IntPtr rotPtr);

                names[i] = SwbfConvert.PtrToAnsiString(namePtr);
                parents[i] = SwbfConvert.PtrToAnsiString(parentPtr);

                Vector3 pos = locPtr != IntPtr.Zero
                    ? SwbfConvert.ToUnityPos(Marshal.PtrToStructure<SwbfVec3>(locPtr))
                    : Vector3.zero;
                Quaternion rot = rotPtr != IntPtr.Zero
                    ? SwbfConvert.ToUnityRot(Marshal.PtrToStructure<SwbfVec4>(rotPtr))
                    : Quaternion.identity;

                localPositions[i] = pos;
                localRotations[i] = rot;
                localMatrices[i] = Matrix4x4.TRS(pos, rot, Vector3.one);
            }

            var nameToIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < boneCount; i++)
            {
                if (!string.IsNullOrEmpty(names[i]) && !nameToIndex.ContainsKey(names[i]))
                {
                    nameToIndex[names[i]] = i;
                }
            }

            Matrix4x4[] resolvedMatrices = new Matrix4x4[boneCount];
            bool[] resolved = new bool[boneCount];

            Matrix4x4 Resolve(int idx, int depth)
            {
                if (resolved[idx]) return resolvedMatrices[idx];
                if (depth > 32) return localMatrices[idx];

                Matrix4x4 m = localMatrices[idx];
                string parentName = parents[idx];
                if (!string.IsNullOrEmpty(parentName) && nameToIndex.TryGetValue(parentName, out int pIdx) && pIdx != idx)
                {
                    m = Resolve(pIdx, depth + 1) * m;
                }

                resolvedMatrices[idx] = m;
                resolved[idx] = true;
                if (!string.IsNullOrEmpty(names[idx]))
                {
                    result[names[idx]] = m;
                }
                return m;
            }

            importedBones = new ImportedBone[boneCount];
            for (int i = 0; i < boneCount; i++)
            {
                Matrix4x4 modelMat = Resolve(i, 0);
                int pIdx = -1;
                if (!string.IsNullOrEmpty(parents[i]) && nameToIndex.TryGetValue(parents[i], out int foundP) && foundP != i)
                {
                    pIdx = foundP;
                }

                importedBones[i] = new ImportedBone
                {
                    Name = names[i],
                    ParentIndex = pIdx,
                    LocalPosition = localPositions[i],
                    LocalRotation = localRotations[i],
                    BindPose = modelMat.inverse
                };
            }

            boneMatricesByIndex = resolvedMatrices;
            return result;
        }

        private static ImportedCollisionPrimitive[] BuildCollisionPrimitives(IntPtr modelPtr, Dictionary<string, Matrix4x4> boneMatrices)
        {
            LibSWBF2Native.Model_GetPrimitivesMasked(modelPtr, (uint)ECollisionMaskFlags.Soldier, out int numPrims, out IntPtr primArrayPtr);
            if (numPrims <= 0 || primArrayPtr == IntPtr.Zero)
            {
                return Array.Empty<ImportedCollisionPrimitive>();
            }

            var list = new List<ImportedCollisionPrimitive>(numPrims);
            for (int i = 0; i < numPrims; i++)
            {
                IntPtr primPtr = Marshal.ReadIntPtr(primArrayPtr, i * IntPtr.Size);
                if (primPtr == IntPtr.Zero) continue;

                LibSWBF2Native.CollisionPrimitive_FetchAllFields(
                    primPtr,
                    out float f1,
                    out float f2,
                    out float f3,
                    out IntPtr namePtr,
                    out IntPtr parentNamePtr,
                    out uint maskFlags,
                    out uint primTypeRaw,
                    out IntPtr posPtr,
                    out IntPtr rotPtr);

                if ((maskFlags & (uint)ECollisionMaskFlags.Soldier) == 0) continue;

                ECollisionPrimitiveType primType = (ECollisionPrimitiveType)primTypeRaw;
                if (primType != ECollisionPrimitiveType.Cube &&
                    primType != ECollisionPrimitiveType.Sphere &&
                    primType != ECollisionPrimitiveType.Cylinder)
                {
                    continue;
                }

                Vector3 pos = posPtr != IntPtr.Zero
                    ? SwbfConvert.ToUnityPos(Marshal.PtrToStructure<SwbfVec3>(posPtr))
                    : Vector3.zero;
                Quaternion rot = rotPtr != IntPtr.Zero
                    ? SwbfConvert.ToUnityRot(Marshal.PtrToStructure<SwbfVec4>(rotPtr))
                    : Quaternion.identity;

                string parentBone = SwbfConvert.PtrToAnsiString(parentNamePtr);
                if (!string.IsNullOrEmpty(parentBone) && boneMatrices.TryGetValue(parentBone, out Matrix4x4 boneMat))
                {
                    pos = boneMat.MultiplyPoint3x4(pos);
                    rot = boneMat.rotation * rot;
                }

                list.Add(new ImportedCollisionPrimitive
                {
                    Name = SwbfConvert.PtrToAnsiString(namePtr),
                    Type = primType,
                    LocalPosition = pos,
                    LocalRotation = rot,
                    Field1 = Mathf.Abs(f1),
                    Field2 = Mathf.Abs(f2),
                    Field3 = Mathf.Abs(f3)
                });
            }

            return list.ToArray();
        }

        private static Mesh BuildSoldierCollisionMesh(IntPtr collMeshPtr, string modelName, Dictionary<string, Matrix4x4> boneMatrices)
        {
            if (collMeshPtr == IntPtr.Zero) return null;

            if (LibSWBF2Native.CollisionMesh_FetchAllFields(
                    collMeshPtr,
                    out uint iCount,
                    out IntPtr iBuf,
                    out uint vCount,
                    out IntPtr vBuf,
                    out uint maskFlags,
                    out _,
                    out IntPtr nodeNamePtr) == 0)
            {
                return null;
            }

            // Ignore ordnance-only or vehicle-only collision meshes for soldier collision.
            if ((maskFlags & (uint)ECollisionMaskFlags.Soldier) == 0)
            {
                return null;
            }

            if (vCount < 3 || iCount < 3 || vBuf == IntPtr.Zero || iBuf == IntPtr.Zero)
            {
                return null;
            }

            string nodeName = SwbfConvert.PtrToAnsiString(nodeNamePtr);
            Matrix4x4 boneMat = Matrix4x4.identity;
            bool useBoneMatrix = !string.IsNullOrEmpty(nodeName) && boneMatrices.TryGetValue(nodeName, out boneMat);

            int vec3Size = Marshal.SizeOf<SwbfVec3>();
            Vector3[] verts = new Vector3[vCount];
            for (int v = 0; v < (int)vCount; v++)
            {
                SwbfVec3 p = Marshal.PtrToStructure<SwbfVec3>(IntPtr.Add(vBuf, v * vec3Size));
                Vector3 up = SwbfConvert.ToUnityPos(p);
                if (useBoneMatrix) up = boneMat.MultiplyPoint3x4(up);
                verts[v] = up;
            }

            // Emit double-sided triangles so inverted SWBF2 coll windings or thin walls cannot be walked through.
            int[] tris = ConvertIndicesToTriangles(iBuf, (int)iCount, ETopology.TriangleList, 0, (int)vCount, doubleSided: true);
            if (tris.Length < 3) return null;

            var mesh = new Mesh
            {
                name = modelName + "_SoldierColl",
                indexFormat = verts.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16
            };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static int[] ConvertIndicesToTriangles(IntPtr iBuf, int count, ETopology topo, int baseVertex, int numVerts, bool doubleSided)
        {
            short[] rawSigned = new short[count];
            Marshal.Copy(iBuf, rawSigned, 0, count);

            var tris = new List<int>(doubleSided ? count * 2 : count);

            void EmitTri(int rawA, int rawB, int rawC)
            {
                if (rawA < 0 || rawA >= numVerts || rawB < 0 || rawB >= numVerts || rawC < 0 || rawC >= numVerts) return;
                if (rawA == rawB || rawB == rawC || rawA == rawC) return;
                int a = baseVertex + rawA;
                int b = baseVertex + rawB;
                int c = baseVertex + rawC;
                tris.Add(a);
                tris.Add(b);
                tris.Add(c);
                if (doubleSided)
                {
                    tris.Add(a);
                    tris.Add(c);
                    tris.Add(b);
                }
            }

            switch (topo)
            {
                case ETopology.TriangleList:
                    for (int i = 0; i + 2 < count; i += 3)
                    {
                        // Flip winding (a, c, b) to match X-axis mirror
                        EmitTri((ushort)rawSigned[i], (ushort)rawSigned[i + 2], (ushort)rawSigned[i + 1]);
                    }
                    break;

                case ETopology.TriangleStrip:
                    for (int i = 0; i + 2 < count; i++)
                    {
                        int a = (ushort)rawSigned[i];
                        int b = (ushort)rawSigned[i + 1];
                        int c = (ushort)rawSigned[i + 2];
                        if ((i & 1) == 0) EmitTri(a, c, b);
                        else EmitTri(a, b, c);
                    }
                    break;

                case ETopology.TriangleFan:
                    int origin = (ushort)rawSigned[0];
                    for (int i = 1; i + 1 < count; i++)
                    {
                        EmitTri(origin, (ushort)rawSigned[i + 1], (ushort)rawSigned[i]);
                    }
                    break;
            }

            return tris.ToArray();
        }

        private Material BuildMaterial(IntPtr matPtr, out EMaterialFlags flags)
        {
            flags = 0;
            var mat = new Material(_urpLitShader);
            mat.enableInstancing = true;
            mat.SetFloat("_Smoothness", 0.15f);
            mat.SetFloat("_Metallic", 0.0f);

            if (matPtr != IntPtr.Zero && LibSWBF2Native.Material_FetchAllFields(
                    matPtr,
                    out _,
                    out IntPtr diffPtr,
                    out IntPtr texPtrs,
                    out int numTexes,
                    out _,
                    out flags,
                    out _,
                    out _,
                    out _) != 0)
            {
                if (diffPtr != IntPtr.Zero)
                {
                    SwbfVec3 d = Marshal.PtrToStructure<SwbfVec3>(diffPtr);
                    Color baseCol = new Color(
                        Mathf.Clamp01(d.X / 255f),
                        Mathf.Clamp01(d.Y / 255f),
                        Mathf.Clamp01(d.Z / 255f),
                        1f);
                    if (baseCol.r + baseCol.g + baseCol.b < 0.05f)
                    {
                        baseCol = Color.white;
                    }
                    mat.SetColor("_BaseColor", baseCol);
                }

                if (numTexes > 0 && texPtrs != IntPtr.Zero)
                {
                    IntPtr firstTexNamePtr = Marshal.ReadIntPtr(texPtrs, 0);
                    string texName = SwbfConvert.PtrToAnsiString(firstTexNamePtr);
                    Texture2D tex = _textures.GetOrLoad(texName);
                    if (tex != null)
                    {
                        mat.SetTexture("_BaseMap", tex);
                        mat.name = texName;
                    }
                }

                if ((flags & EMaterialFlags.Doublesided) != 0)
                {
                    mat.SetFloat("_Cull", 0f);
                }

                if ((flags & EMaterialFlags.Hardedged) != 0)
                {
                    mat.SetFloat("_AlphaClip", 1f);
                    mat.SetFloat("_Cutoff", 0.5f);
                    mat.EnableKeyword("_ALPHATEST_ON");
                    mat.renderQueue = (int)RenderQueue.AlphaTest;
                }
                else if ((flags & (EMaterialFlags.Transparent | EMaterialFlags.Additive)) != 0)
                {
                    mat.SetFloat("_Surface", 1f);
                    mat.SetFloat("_ZWrite", 0f);
                    mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                    mat.SetFloat("_DstBlend", (flags & EMaterialFlags.Additive) != 0
                        ? (float)BlendMode.One
                        : (float)BlendMode.OneMinusSrcAlpha);
                    mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                    mat.renderQueue = (int)RenderQueue.Transparent;
                }
            }

            _createdMaterials.Add(mat);
            return mat;
        }

        public void Dispose()
        {
            foreach (var kv in _cache)
            {
                if (kv.Value == null) continue;
                SafeDestroy(kv.Value.RenderMesh);
                SafeDestroy(kv.Value.SoldierCollisionMesh);
            }
            _cache.Clear();

            foreach (Material mat in _createdMaterials)
            {
                SafeDestroy(mat);
            }
            _createdMaterials.Clear();
        }

        private static void SafeDestroy(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj);
        }
    }
}
