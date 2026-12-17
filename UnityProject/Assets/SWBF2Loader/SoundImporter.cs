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

        /// <summary>
        /// Opens sound/common.bnk (or any SampleBank LVL) in a temporary container, decodes ONLY the
        /// requested named sound effects to AudioClips, and immediately frees the 74 MB raw bank buffer.
        /// </summary>
        public int LoadSelectiveSoundsFromBank(string lvlPcRoot, string relativeBankPath, IEnumerable<string> soundNames)
        {
            if (string.IsNullOrWhiteSpace(lvlPcRoot) || string.IsNullOrWhiteSpace(relativeBankPath) || soundNames == null)
                return 0;

            var wantedHashes = new HashSet<uint>();
            foreach (string name in soundNames)
            {
                if (!string.IsNullOrWhiteSpace(name))
                    wantedHashes.Add(SwbfConvert.FnvHash(name));
            }
            if (wantedHashes.Count == 0) return 0;

            int loaded = 0;
            try
            {
                using (var tempSession = new LvlSession(lvlPcRoot))
                {
                    ushort handle = tempSession.QueueLvlRelative(relativeBankPath);
                    if (handle == ushort.MaxValue) return 0;

                    tempSession.LoadQueuedBlocking();
                    IntPtr lvlPtr = tempSession.GetLevel(handle);
                    if (lvlPtr == IntPtr.Zero) return 0;

                    IntPtr banksPtr = LibSWBF2Native.Level_GetWrappers(lvlPtr, WrapperType.SoundBank, out uint numBanks, out uint bankSize);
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
                                    if (TryImportSound(sPtr, wantedHashes)) loaded++;
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SWBF2VR] Failed to load selective sound bank '{relativeBankPath}': {ex.Message}");
            }

            if (loaded > 0)
            {
                Debug.Log($"[SWBF2VR] Decoded {loaded} authentic SWBF2 sound effects from '{relativeBankPath}'.");
            }
            return loaded;
        }

        public AudioClip FindClip(string soundName)
        {
            if (string.IsNullOrWhiteSpace(soundName)) return null;
            uint hash = SwbfConvert.FnvHash(soundName);
            return _clipsByHash.TryGetValue(hash, out AudioClip clip) ? clip : null;
        }

        public AudioClip FindFirstClip(params string[] soundNames)
        {
            if (soundNames == null) return null;
            for (int i = 0; i < soundNames.Length; i++)
            {
                AudioClip clip = FindClip(soundNames[i]);
                if (clip != null) return clip;
            }
            return null;
        }

        public AudioClip[] FindClips(params string[] soundNames)
        {
            if (soundNames == null || soundNames.Length == 0) return Array.Empty<AudioClip>();
            var list = new List<AudioClip>(soundNames.Length);
            for (int i = 0; i < soundNames.Length; i++)
            {
                AudioClip clip = FindClip(soundNames[i]);
                if (clip != null) list.Add(clip);
            }
            return list.ToArray();
        }

        private bool TryImportSound(IntPtr soundPtr, HashSet<uint> filterHashes = null)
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

            if (filterHashes != null && !filterHashes.Contains(nameHash))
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

        public AudioClip CreateSaberIgniteClip(string name = "SFX_SaberIgnite")
        {
            const int sr = 44100;
            int count = Mathf.RoundToInt(sr * 0.48f);
            float[] data = new float[count];
            var rng = new System.Random(1138);
            float phase = 0f;

            for (int i = 0; i < count; i++)
            {
                float t = (float)i / count;
                float snap = ((float)rng.NextDouble() * 2f - 1f) * Mathf.Exp(-t * 14f) * 0.9f;
                float freq = Mathf.Lerp(55f, 118f, Mathf.Pow(t, 0.45f));
                phase += (2f * Mathf.PI * freq) / sr;
                float hum = (Mathf.Sin(phase) * 0.6f + Mathf.Sin(phase * 2.01f) * 0.3f + Mathf.Sin(phase * 3.03f) * 0.15f)
                            * Mathf.Sin(t * Mathf.PI * 0.85f);
                data[i] = Mathf.Clamp((snap + hum * 0.7f) * 0.75f, -1f, 1f);
            }

            AudioClip clip = AudioClip.Create(name, count, 1, sr, false);
            clip.SetData(data, 0);
            _ownedClips.Add(clip);
            return clip;
        }

        public AudioClip CreateSaberRetractClip(string name = "SFX_SaberRetract")
        {
            const int sr = 44100;
            int count = Mathf.RoundToInt(sr * 0.36f);
            float[] data = new float[count];
            var rng = new System.Random(2187);
            float phase = 0f;

            for (int i = 0; i < count; i++)
            {
                float t = (float)i / count;
                float freq = Mathf.Lerp(115f, 42f, t);
                phase += (2f * Mathf.PI * freq) / sr;
                float hum = (Mathf.Sin(phase) * 0.65f + Mathf.Sin(phase * 2f) * 0.25f) * (1f - t);
                float hiss = ((float)rng.NextDouble() * 2f - 1f) * (1f - t) * 0.22f;
                data[i] = Mathf.Clamp((hum + hiss) * 0.65f, -1f, 1f);
            }

            AudioClip clip = AudioClip.Create(name, count, 1, sr, false);
            clip.SetData(data, 0);
            _ownedClips.Add(clip);
            return clip;
        }

        public AudioClip CreateSaberHumClip(string name = "SFX_SaberHum")
        {
            const int sr = 44100;
            // Choose exact integer cycles over 2.0 seconds so the loop is completely click-free
            int count = sr * 2;
            float[] data = new float[count];

            for (int i = 0; i < count; i++)
            {
                float t = (float)i / sr;
                float f1 = Mathf.Sin(2f * Mathf.PI * 74f * t);
                float f2 = Mathf.Sin(2f * Mathf.PI * 75.5f * t); // gentle 1.5 Hz beating warmth
                float f3 = Mathf.Sin(2f * Mathf.PI * 148f * t) * 0.32f;
                float f4 = Mathf.Sin(2f * Mathf.PI * 222f * t) * 0.12f;
                data[i] = Mathf.Clamp((f1 * 0.45f + f2 * 0.45f + f3 + f4) * 0.45f, -1f, 1f);
            }

            AudioClip clip = AudioClip.Create(name, count, 1, sr, false);
            clip.SetData(data, 0);
            _ownedClips.Add(clip);
            return clip;
        }

        public AudioClip CreateSaberDeflectClip(string name = "SFX_SaberDeflect")
        {
            const int sr = 44100;
            int count = Mathf.RoundToInt(sr * 0.24f);
            float[] data = new float[count];
            var rng = new System.Random(501);
            float phase = 0f;

            for (int i = 0; i < count; i++)
            {
                float t = (float)i / count;
                float freq = Mathf.Lerp(2900f, 380f, Mathf.Pow(t, 0.3f));
                phase += (2f * Mathf.PI * freq) / sr;
                float zap = (Mathf.Sin(phase) + Mathf.Sin(phase * 1.49f) * 0.5f) * Mathf.Exp(-t * 9f);
                float crackle = ((float)rng.NextDouble() * 2f - 1f) * Mathf.Exp(-t * 18f) * 0.6f;
                data[i] = Mathf.Clamp((zap * 0.65f + crackle) * 0.85f, -1f, 1f);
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
