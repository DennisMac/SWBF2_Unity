using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using SWBF2VR.Loader.Native;

namespace SWBF2VR.Loader
{
    /// <summary>
    /// Decodes SWBF2 Sound clips from LibSWBF2 PCM16 buffers into Unity AudioClips,
    /// with crisp procedural sci-fi fallbacks when a sound resides only in external streamed banks.
    /// </summary>
    public sealed class SoundImporter : IDisposable
    {
        private readonly Dictionary<uint, AudioClip> _clipsByHash = new Dictionary<uint, AudioClip>();
        private readonly List<AudioClip> _ownedClips = new List<AudioClip>();

        public int LoadSoundsFromLevel(IntPtr levelPtr)
        {
            if (levelPtr == IntPtr.Zero) return 0;
            int loaded = 0;

            IntPtr soundsPtr = LibSWBF2Native.Level_GetWrappers(levelPtr, WrapperType.Sound, out uint numSounds, out uint soundSize);
            if (soundsPtr != IntPtr.Zero && numSounds > 0 && soundSize > 0)
            {
                for (uint i = 0; i < numSounds; i++)
                {
                    IntPtr sPtr = IntPtr.Add(soundsPtr, (int)(i * soundSize));
                    if (TryImportSound(sPtr)) loaded++;
                }
            }

            IntPtr banksPtr = LibSWBF2Native.Level_GetWrappers(levelPtr, WrapperType.SoundBank, out uint numBanks, out uint bankSize);
            if (banksPtr != IntPtr.Zero && numBanks > 0 && bankSize > 0)
            {
                for (uint b = 0; b < numBanks; b++)
                {
                    IntPtr bankPtr = IntPtr.Add(banksPtr, (int)(b * bankSize));
                    if (LibSWBF2Native.SoundBank_GetSounds(bankPtr, out IntPtr bankSoundsPtr, out uint count, out uint inc) != 0
                        && bankSoundsPtr != IntPtr.Zero && count > 0 && inc > 0)
                    {
                        for (uint s = 0; s < count; s++)
                        {
                            IntPtr sPtr = IntPtr.Add(bankSoundsPtr, (int)(s * inc));
                            if (TryImportSound(sPtr)) loaded++;
                        }
                    }
                }
            }

            return loaded;
        }

        public AudioClip FindClip(string soundName)
        {
            if (string.IsNullOrWhiteSpace(soundName)) return null;
            uint hash = SwbfConvert.FnvHash(soundName);
            return _clipsByHash.TryGetValue(hash, out AudioClip clip) ? clip : null;
        }

        private bool TryImportSound(IntPtr soundPtr)
        {
            if (soundPtr == IntPtr.Zero) return false;

            if (LibSWBF2Native.Sound_FetchAllFields(
                    soundPtr,
                    out _,
                    out int channels,
                    out int sampleRate,
                    out int numSamples,
                    out _,
                    out byte hasData,
                    out uint nameHash,
                    out _) == 0)
            {
                return false;
            }

            if (hasData == 0 || channels <= 0 || sampleRate <= 0 || numSamples <= 0 || numSamples > 48000 * 15)
            {
                return false;
            }

            if (_clipsByHash.ContainsKey(nameHash)) return false;

            int totalSamples = numSamples * channels;
            short[] pcm16 = new short[totalSamples];
            GCHandle pin = GCHandle.Alloc(pcm16, GCHandleType.Pinned);
            bool ok;
            try
            {
                ok = LibSWBF2Native.Sound_FillDataBuffer(soundPtr, pin.AddrOfPinnedObject()) != 0;
            }
            finally
            {
                pin.Free();
            }

            if (!ok) return false;

            float[] samples = new float[totalSamples];
            const float inv = 1f / 32768f;
            for (int i = 0; i < totalSamples; i++)
            {
                samples[i] = pcm16[i] * inv;
            }

            AudioClip clip = AudioClip.Create($"SWBF2_Snd_{nameHash:X8}", numSamples, channels, sampleRate, false);
            clip.SetData(samples, 0);
            _clipsByHash[nameHash] = clip;
            _ownedClips.Add(clip);
            return true;
        }

        /// <summary>
        /// Generates a punchy procedural laser blaster sound clip as a guaranteed fallback.
        /// </summary>
        public AudioClip CreateProceduralBlasterClip(string name, float startFreq, float endFreq, float duration, float noiseMix)
        {
            const int sr = 44100;
            int count = Mathf.Max(256, Mathf.RoundToInt(sr * duration));
            float[] data = new float[count];
            float phase = 0f;
            var rng = new System.Random(name.GetHashCode());

            for (int i = 0; i < count; i++)
            {
                float t = (float)i / count;
                float env = Mathf.Pow(1f - t, 1.8f) * Mathf.Min(1f, i / 120f);
                float freq = Mathf.Lerp(startFreq, endFreq, Mathf.Pow(t, 0.35f));
                phase += (2f * Mathf.PI * freq) / sr;
                float tone = Mathf.Sin(phase) * 0.7f + Mathf.Sin(phase * 2.02f) * 0.3f;
                float noise = ((float)rng.NextDouble() * 2f - 1f) * noiseMix * Mathf.Pow(1f - t, 3f);
                data[i] = Mathf.Clamp((tone * (1f - noiseMix * 0.5f) + noise) * env * 0.65f, -1f, 1f);
            }

            AudioClip clip = AudioClip.Create(name, count, 1, sr, false);
            clip.SetData(data, 0);
            _ownedClips.Add(clip);
            return clip;
        }

        public AudioClip CreateProceduralExplosionClip(string name, float duration = 0.85f)
        {
            const int sr = 44100;
            int count = Mathf.RoundToInt(sr * duration);
            float[] data = new float[count];
            var rng = new System.Random(name.GetHashCode());
            float lowpass = 0f;

            for (int i = 0; i < count; i++)
            {
                float t = (float)i / count;
                float env = Mathf.Pow(1f - t, 1.5f);
                float white = (float)rng.NextDouble() * 2f - 1f;
                lowpass = Mathf.Lerp(lowpass, white, 0.08f + (1f - t) * 0.12f);
                float boom = Mathf.Sin(2f * Mathf.PI * Mathf.Lerp(95f, 28f, t) * (i / (float)sr)) * 0.6f;
                data[i] = Mathf.Clamp((lowpass * 1.4f + boom) * env * 0.85f, -1f, 1f);
            }

            AudioClip clip = AudioClip.Create(name, count, 1, sr, false);
            clip.SetData(data, 0);
            _ownedClips.Add(clip);
            return clip;
        }

        public void Dispose()
        {
            foreach (AudioClip clip in _ownedClips)
            {
                if (clip == null) continue;
                if (Application.isPlaying) UnityEngine.Object.Destroy(clip);
                else UnityEngine.Object.DestroyImmediate(clip);
            }
            _ownedClips.Clear();
            _clipsByHash.Clear();
        }
    }
}
