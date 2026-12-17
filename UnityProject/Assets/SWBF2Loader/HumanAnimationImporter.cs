using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using SWBF2VR.Loader.Native;

namespace SWBF2VR.Loader
{
    public sealed class SwbfBoneTrack
    {
        public uint BoneCRC;
        public Quaternion[] Rotations; // length == FrameCount (in Unity bone-local space)
        public Vector3[] Positions;    // length == FrameCount, or null if bone has no non-zero translation
    }

    public sealed class SwbfAnimClip
    {
        public string Name;
        public int FrameCount;
        public float FrameRate = 30f;
        public float AuthoredMoveSpeed; // m/s measured from baked bone_root XZ displacement before stripping
        public float Duration => FrameCount > 1 ? (FrameCount - 1) / FrameRate : 0.033f;
        public Dictionary<uint, SwbfBoneTrack> Tracks = new Dictionary<uint, SwbfBoneTrack>();
    }

    public sealed class SwbfHumanAnimLibrary
    {
        public SwbfAnimClip RifleIdle;
        public SwbfAnimClip RifleRunForward;
        public SwbfAnimClip RifleRunBackward;
        public SwbfAnimClip RifleSprint;
        public SwbfAnimClip RifleShoot;
        public SwbfAnimClip RifleHit;
        public SwbfAnimClip BazookaIdle;
        public SwbfAnimClip BazookaRun;
        public SwbfAnimClip BazookaShoot;
        public List<SwbfAnimClip> Deaths = new List<SwbfAnimClip>();

        public bool IsValid => RifleIdle != null || RifleRunForward != null;
    }

    /// <summary>
    /// Decodes SWBF2 ZAABIN human animation clips from ingame.lvl into dense 30 FPS keyframe tracks
    /// ready for zero-GC runtime playback and crossfading on skinned Stormtrooper / Clone rigs.
    /// </summary>
    public static class HumanAnimationImporter
    {
        private static readonly uint RootBoneCRC = SwbfConvert.Crc32Lower("bone_root");
        private static readonly uint DummyRootCRC = SwbfConvert.Crc32Lower("dummyroot");

        public static SwbfHumanAnimLibrary LoadFromLevel(IntPtr ingameLevelPtr)
        {
            var lib = new SwbfHumanAnimLibrary();
            if (ingameLevelPtr == IntPtr.Zero) return lib;

            IntPtr banksPtr = LibSWBF2Native.Level_GetWrappers(ingameLevelPtr, WrapperType.AnimationBank, out uint numBanks, out uint bankStride);
            if (banksPtr == IntPtr.Zero || numBanks == 0 || bankStride == 0)
            {
                Debug.LogWarning("[SWBF2VR] No AnimationBanks found in ingame.lvl.");
                return lib;
            }

            var banks = new IntPtr[numBanks];
            for (uint i = 0; i < numBanks; i++)
            {
                banks[i] = IntPtr.Add(banksPtr, (int)(i * bankStride));
            }

            lib.RifleIdle = TryDecodeFirst(banks, "human_rifle_standalert_idle_emote_full", "human_rifle_stand_idle_emote_full");
            lib.RifleRunForward = TryDecodeFirst(banks, "human_rifle_standalert_runforward", "human_rifle_stand_runforward");
            lib.RifleRunBackward = TryDecodeFirst(banks, "human_rifle_standalert_runbackward", "human_rifle_stand_runbackward");
            lib.RifleSprint = TryDecodeFirst(banks, "human_rifle_sprint_full", "human_rifle_stand_runforward");
            lib.RifleShoot = TryDecodeFirst(banks, "human_rifle_stand_shoot_full");
            lib.RifleHit = TryDecodeFirst(banks, "human_rifle_stand_hitfront", "human_rifle_stand_hitback");

            lib.BazookaIdle = TryDecodeFirst(banks, "human_bazooka_standalert_idle_emote", "human_bazooka_stand_idle_emote");
            lib.BazookaRun = TryDecodeFirst(banks, "human_bazooka_standalert_runforward", "human_bazooka_stand_runforward");
            lib.BazookaShoot = TryDecodeFirst(banks, "human_bazooka_stand_shoot_full");

            TryAddDeath(lib.Deaths, banks, "human_rifle_stand_death_backward");
            TryAddDeath(lib.Deaths, banks, "human_rifle_stand_death_forward");
            TryAddDeath(lib.Deaths, banks, "human_rifle_stand_death_left");
            TryAddDeath(lib.Deaths, banks, "human_rifle_stand_death_right");

            Debug.Log($"[SWBF2VR] HumanAnimationImporter ready: Idle={(lib.RifleIdle != null)}, Run={(lib.RifleRunForward != null)}, Shoot={(lib.RifleShoot != null)}, Deaths={lib.Deaths.Count}, Bazooka={(lib.BazookaShoot != null)}.");
            return lib;
        }

        private static void TryAddDeath(List<SwbfAnimClip> deaths, IntPtr[] banks, string animName)
        {
            SwbfAnimClip clip = TryDecodeFirst(banks, stripRootMotionXZ: false, animName);
            if (clip != null) deaths.Add(clip);
        }

        private static SwbfAnimClip TryDecodeFirst(IntPtr[] banks, params string[] candidateNames)
        {
            return TryDecodeFirst(banks, stripRootMotionXZ: true, candidateNames);
        }

        private static SwbfAnimClip TryDecodeFirst(IntPtr[] banks, bool stripRootMotionXZ, params string[] candidateNames)
        {
            for (int n = 0; n < candidateNames.Length; n++)
            {
                string name = candidateNames[n];
                uint animCRC = SwbfConvert.Crc32Lower(name);

                for (int b = 0; b < banks.Length; b++)
                {
                    if (LibSWBF2Native.AnimationBank_GetAnimationMetadata(banks[b], animCRC, out int numFrames, out int numBones)
                        && numFrames > 0 && numBones > 0)
                    {
                        return DecodeClip(banks[b], name, animCRC, numFrames, stripRootMotionXZ);
                    }
                }
            }
            return null;
        }

        private static SwbfAnimClip DecodeClip(IntPtr bankPtr, string name, uint animCRC, int numFrames, bool stripRootMotionXZ)
        {
            var clip = new SwbfAnimClip
            {
                Name = name,
                FrameCount = numFrames,
                FrameRate = 30f
            };

            IntPtr boneCrcsPtr = LibSWBF2Native.AnimationBank_GetBoneCRCs(bankPtr, animCRC, out int boneCount);
            if (boneCrcsPtr == IntPtr.Zero || boneCount <= 0) return clip;

            // Copy bone CRCs immediately (static cache in LibSWBF2)
            int[] rawBoneCrcs = new int[boneCount];
            Marshal.Copy(boneCrcsPtr, rawBoneCrcs, 0, boneCount);

            float[] qx = new float[numFrames];
            float[] qy = new float[numFrames];
            float[] qz = new float[numFrames];
            float[] qw = new float[numFrames];
            float[] tx = new float[numFrames];
            float[] ty = new float[numFrames];
            float[] tz = new float[numFrames];

            for (int i = 0; i < boneCount; i++)
            {
                uint boneCRC = (uint)rawBoneCrcs[i];

                bool hasRot =
                    SampleCurveDense(bankPtr, animCRC, boneCRC, 0, numFrames, qx, 0f) |
                    SampleCurveDense(bankPtr, animCRC, boneCRC, 1, numFrames, qy, 0f) |
                    SampleCurveDense(bankPtr, animCRC, boneCRC, 2, numFrames, qz, 0f) |
                    SampleCurveDense(bankPtr, animCRC, boneCRC, 3, numFrames, qw, 1f);

                bool hasPos =
                    SampleCurveDense(bankPtr, animCRC, boneCRC, 4, numFrames, tx, 0f) |
                    SampleCurveDense(bankPtr, animCRC, boneCRC, 5, numFrames, ty, 0f) |
                    SampleCurveDense(bankPtr, animCRC, boneCRC, 6, numFrames, tz, 0f);

                if (!hasRot && !hasPos) continue;

                var track = new SwbfBoneTrack { BoneCRC = boneCRC };

                if (hasRot)
                {
                    track.Rotations = new Quaternion[numFrames];
                    for (int f = 0; f < numFrames; f++)
                    {
                        Quaternion q = SwbfConvert.ToUnityRot(new SwbfVec4 { X = qx[f], Y = qy[f], Z = qz[f], W = qw[f] });
                        float magSq = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
                        track.Rotations[f] = magSq > 1e-6f ? Quaternion.Normalize(q) : Quaternion.identity;
                    }
                }

                // Only apply translation curves on bone_root (height/bounce/death drop) or bones with non-zero motion
                if (hasPos)
                {
                    bool nonZero = (boneCRC == RootBoneCRC);
                    if (!nonZero)
                    {
                        for (int f = 0; f < numFrames; f++)
                        {
                            if (tx[f] * tx[f] + ty[f] * ty[f] + tz[f] * tz[f] > 1e-5f)
                            {
                                nonZero = true;
                                break;
                            }
                        }
                    }

                    if (nonZero)
                    {
                        bool zeroXZ = stripRootMotionXZ && (boneCRC == RootBoneCRC || boneCRC == DummyRootCRC);

                        // Measure authored ground speed from bone_root horizontal travel before stripping root motion
                        if (boneCRC == RootBoneCRC && numFrames > 1)
                        {
                            float totalHorizDist = 0f;
                            Vector3 prevRaw = SwbfConvert.ToUnityPos(new SwbfVec3 { X = tx[0], Y = ty[0], Z = tz[0] });
                            for (int f = 1; f < numFrames; f++)
                            {
                                Vector3 curRaw = SwbfConvert.ToUnityPos(new SwbfVec3 { X = tx[f], Y = ty[f], Z = tz[f] });
                                Vector2 stepXZ = new Vector2(curRaw.x - prevRaw.x, curRaw.z - prevRaw.z);
                                totalHorizDist += stepXZ.magnitude;
                                prevRaw = curRaw;
                            }
                            float speedMps = totalHorizDist / Mathf.Max(0.05f, clip.Duration);
                            if (speedMps > 0.5f)
                            {
                                clip.AuthoredMoveSpeed = speedMps;
                            }
                        }

                        track.Positions = new Vector3[numFrames];
                        for (int f = 0; f < numFrames; f++)
                        {
                            Vector3 pos = SwbfConvert.ToUnityPos(new SwbfVec3 { X = tx[f], Y = ty[f], Z = tz[f] });
                            if (zeroXZ)
                            {
                                pos.x = 0f;
                                pos.z = 0f;
                            }
                            track.Positions[f] = pos;
                        }
                    }
                }

                clip.Tracks[boneCRC] = track;
            }

            return clip;
        }

        private static bool SampleCurveDense(IntPtr bankPtr, uint animCRC, uint boneCRC, uint comp, int numFrames, float[] dest, float defaultVal)
        {
            for (int f = 0; f < numFrames; f++) dest[f] = defaultVal;

            if (!LibSWBF2Native.AnimationBank_GetCurve(bankPtr, animCRC, boneCRC, comp, out IntPtr idxPtr, out IntPtr valPtr, out int numKeys)
                || numKeys <= 0 || idxPtr == IntPtr.Zero || valPtr == IntPtr.Zero)
            {
                return false;
            }

            short[] rawIdx = new short[numKeys];
            float[] vals = new float[numKeys];
            Marshal.Copy(idxPtr, rawIdx, 0, numKeys);
            Marshal.Copy(valPtr, vals, 0, numKeys);

            // Fill dense frames with linear interpolation between sparse decompressed keyframes
            int prevFrame = Mathf.Clamp((ushort)rawIdx[0], 0, numFrames - 1);
            float prevVal = vals[0];
            for (int f = 0; f <= prevFrame; f++) dest[f] = prevVal;

            for (int k = 1; k < numKeys; k++)
            {
                int curFrame = Mathf.Clamp((ushort)rawIdx[k], 0, numFrames - 1);
                float curVal = vals[k];
                if (curFrame > prevFrame)
                {
                    int span = curFrame - prevFrame;
                    for (int f = prevFrame + 1; f <= curFrame; f++)
                    {
                        dest[f] = Mathf.Lerp(prevVal, curVal, (float)(f - prevFrame) / span);
                    }
                }
                else
                {
                    dest[curFrame] = curVal;
                }
                prevFrame = curFrame;
                prevVal = curVal;
            }

            for (int f = prevFrame + 1; f < numFrames; f++) dest[f] = prevVal;
            return true;
        }
    }
}
