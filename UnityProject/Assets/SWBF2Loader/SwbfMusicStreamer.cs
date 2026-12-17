using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using SWBF2VR.Loader.Native;

namespace SWBF2VR.Loader
{
    /// <summary>
    /// Streams authentic SWBF2 (2005) stereo IMA-ADPCM music (from sound/shell.lvl -> shell_music)
    /// and planet ambience (from sound/<planet>.lvl) directly off disk in pure managed C#.
    /// Bypasses LibSWBF2::Wrappers::SoundStream's copy/destructor bug and uses < 128 KB RAM on Quest.
    /// </summary>
    public sealed class SwbfMusicStreamer : MonoBehaviour
    {
        [Range(0f, 1f)] public float MusicVolume = 0.28f;
        [Range(0f, 1f)] public float AmbienceVolume = 0.20f;
        public bool MusicEnabled { get; private set; } = true;
        public string ActiveMusicStatus { get; private set; } = "No Music";
        public string ActiveAmbienceStatus { get; private set; } = "None";

        private PureSwbfAudioStream _musicChannel;
        private PureSwbfAudioStream _ambienceChannel;
        private AudioSource _musicSource;
        private AudioSource _ambienceSource;

        private void Awake()
        {
            _musicSource = gameObject.AddComponent<AudioSource>();
            _musicSource.spatialBlend = 0f;
            _musicSource.loop = true;
            _musicSource.playOnAwake = false;
            _musicSource.volume = MusicVolume;

            _ambienceSource = gameObject.AddComponent<AudioSource>();
            _ambienceSource.spatialBlend = 0f;
            _ambienceSource.loop = true;
            _ambienceSource.playOnAwake = false;
            _ambienceSource.volume = AmbienceVolume;
        }

        public void InitializeMusic(string lvlPcRoot)
        {
            if (string.IsNullOrWhiteSpace(lvlPcRoot)) return;
            if (_musicChannel != null) return;

            string shellSoundPath = ResolveSoundFile(lvlPcRoot, "shell.lvl");
            if (string.IsNullOrEmpty(shellSoundPath))
            {
                ActiveMusicStatus = "Push sound/shell.lvl";
                return;
            }

            _musicChannel = PureSwbfAudioStream.TryOpen(shellSoundPath, new[] { "shell_music" }, shuffle: true);
            if (_musicChannel != null)
            {
                _musicSource.clip = _musicChannel.Clip;
                _musicSource.volume = MusicEnabled ? MusicVolume : 0f;
                if (MusicEnabled) _musicSource.Play();
                ActiveMusicStatus = $"SWBF2 Music ({_musicChannel.SegmentCount} tracks)";
                Debug.Log($"[SWBF2VR] Streaming authentic SWBF2 music from '{shellSoundPath}' ({_musicChannel.SegmentCount} stereo tracks).");
            }
        }

        public void StartAmbienceForMap(string lvlPcRoot, string mapLvlRelativePath)
        {
            StopAmbience();
            if (string.IsNullOrWhiteSpace(lvlPcRoot) || string.IsNullOrWhiteSpace(mapLvlRelativePath)) return;

            string normalized = mapLvlRelativePath.Replace('\\', '/');
            int slash = normalized.IndexOf('/');
            string planet = slash > 0 ? normalized.Substring(0, slash).ToLowerInvariant() : string.Empty;
            string mapStem = Path.GetFileNameWithoutExtension(normalized).ToLowerInvariant();
            if (string.IsNullOrEmpty(planet)) return;

            string planetSoundPath = ResolveSoundFile(lvlPcRoot, $"{planet}.lvl");
            if (string.IsNullOrEmpty(planetSoundPath)) return;

            _ambienceChannel = PureSwbfAudioStream.TryOpen(planetSoundPath, new[] { mapStem, planet, $"{mapStem}_amb", $"{planet}_amb" }, shuffle: false);
            if (_ambienceChannel != null)
            {
                _ambienceSource.clip = _ambienceChannel.Clip;
                _ambienceSource.volume = MusicEnabled ? AmbienceVolume : 0f;
                if (MusicEnabled) _ambienceSource.Play();
                ActiveAmbienceStatus = $"{planet} ({_ambienceChannel.SegmentCount} amb)";
                Debug.Log($"[SWBF2VR] Streaming planet ambience '{mapStem}' from '{planetSoundPath}' ({_ambienceChannel.SegmentCount} segments).");
            }
        }

        public void ToggleMusic()
        {
            MusicEnabled = !MusicEnabled;
            if (_musicSource != null)
            {
                _musicSource.volume = MusicEnabled ? MusicVolume : 0f;
                if (MusicEnabled && _musicSource.clip != null && !_musicSource.isPlaying) _musicSource.Play();
                else if (!MusicEnabled && _musicSource.isPlaying) _musicSource.Pause();
            }
            if (_ambienceSource != null)
            {
                _ambienceSource.volume = MusicEnabled ? AmbienceVolume : 0f;
                if (MusicEnabled && _ambienceSource.clip != null && !_ambienceSource.isPlaying) _ambienceSource.Play();
                else if (!MusicEnabled && _ambienceSource.isPlaying) _ambienceSource.Pause();
            }
        }

        public void NextTrack()
        {
            _musicChannel?.AdvanceToNextSegment();
        }

        private void StopAmbience()
        {
            if (_ambienceSource != null)
            {
                _ambienceSource.Stop();
                _ambienceSource.clip = null;
            }
            _ambienceChannel?.Dispose();
            _ambienceChannel = null;
            ActiveAmbienceStatus = "None";
        }

        private void OnDestroy()
        {
            if (_musicSource != null)
            {
                _musicSource.Stop();
                _musicSource.clip = null;
            }
            _musicChannel?.Dispose();
            _musicChannel = null;
            StopAmbience();
        }

        private static string ResolveSoundFile(string lvlPcRoot, string fileName)
        {
            string soundDir = Path.Combine(lvlPcRoot, "sound");
            if (!Directory.Exists(soundDir)) return null;
            string direct = Path.Combine(soundDir, fileName);
            if (File.Exists(direct)) return direct;

            foreach (string f in Directory.GetFiles(soundDir))
            {
                if (string.Equals(Path.GetFileName(f), fileName, StringComparison.OrdinalIgnoreCase))
                    return f;
            }
            return null;
        }

        /// <summary>
        /// Pure C# SWBF2 sound LVL Stream indexer + streaming IMA-ADPCM / PCM16 decoder.
        /// </summary>
        private sealed class PureSwbfAudioStream : IDisposable
        {
            private static readonly int[] ImaIndexTable =
            {
                -1, -1, -1, -1, 2, 4, 6, 8,
                -1, -1, -1, -1, 2, 4, 6, 8
            };

            private static readonly int[] ImaStepTable =
            {
                7, 8, 9, 10, 11, 12, 13, 14, 16, 17,
                19, 21, 23, 25, 28, 31, 34, 37, 41, 45,
                50, 55, 60, 66, 73, 80, 88, 97, 107, 118,
                130, 143, 157, 173, 190, 209, 230, 253, 279, 307,
                337, 371, 408, 449, 494, 544, 598, 658, 724, 796,
                876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066,
                2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358,
                5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899,
                15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767
            };

            private struct SegmentInfo
            {
                public uint NameHash;
                public int SampleRate;
                public long DataOffset;
                public int DataLength;
                public int Padding;
                public uint Alias;
            }

            private readonly object _lock = new object();
            private FileStream _file;
            private readonly List<SegmentInfo> _segments = new List<SegmentInfo>();
            private int _channels;
            private uint _format; // 2 = PCM16, 5 = IMAADPCM
            private int _currentSegIndex;
            private long _segBytesRemaining;

            // Decoded FIFO ring buffer (one ADPCM block = 64 frames = 64 or 128 floats)
            private readonly byte[] _blockBuf = new byte[72];
            private readonly float[] _decodedBlock = new float[128];
            private int _decodedOffset;
            private int _decodedCount;
            private bool _disposed;

            public AudioClip Clip { get; private set; }
            public int SegmentCount => _segments.Count;

            public static PureSwbfAudioStream TryOpen(string filePath, string[] candidateStreamNames, bool shuffle)
            {
                FileStream fs = null;
                try
                {
                    fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
                    var targetHashes = new HashSet<uint>();
                    foreach (string name in candidateStreamNames)
                    {
                        if (!string.IsNullOrWhiteSpace(name))
                            targetHashes.Add(SwbfConvert.FnvHash(name));
                    }

                    if (!FindStreamChunk(fs, targetHashes, out uint foundNameHash, out uint format, out int channels, out List<SegmentInfo> segments))
                    {
                        fs.Dispose();
                        return null;
                    }

                    if (segments.Count == 0 || (format != 5u && format != 2u))
                    {
                        fs.Dispose();
                        return null;
                    }

                    if (shuffle && segments.Count > 1)
                    {
                        var rng = new System.Random();
                        for (int i = segments.Count - 1; i > 0; i--)
                        {
                            int j = rng.Next(i + 1);
                            SegmentInfo tmp = segments[i];
                            segments[i] = segments[j];
                            segments[j] = tmp;
                        }
                    }

                    int sampleRate = segments[0].SampleRate >= 8000 && segments[0].SampleRate <= 48000
                        ? segments[0].SampleRate
                        : 44100;

                    var stream = new PureSwbfAudioStream
                    {
                        _file = fs,
                        _channels = Mathf.Clamp(channels, 1, 2),
                        _format = format
                    };
                    stream._segments.AddRange(segments);
                    stream.SeekToSegmentLocked(0);

                    stream.Clip = AudioClip.Create(
                        $"SWBF2_Stream_{foundNameHash:X8}",
                        sampleRate * 60,
                        stream._channels,
                        sampleRate,
                        stream: true,
                        pcmreadercallback: stream.OnPcmRead);

                    return stream;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[SWBF2VR] PureSwbfAudioStream open failed for '{filePath}': {ex.Message}");
                    fs?.Dispose();
                    return null;
                }
            }

            public void AdvanceToNextSegment()
            {
                lock (_lock)
                {
                    if (_disposed || _segments.Count == 0) return;
                    SeekToSegmentLocked((_currentSegIndex + 1) % _segments.Count);
                }
            }

            private void SeekToSegmentLocked(int index)
            {
                _currentSegIndex = index;
                SegmentInfo seg = _segments[index];
                _file.Seek(seg.DataOffset, SeekOrigin.Begin);
                _segBytesRemaining = seg.DataLength;
                _decodedOffset = 0;
                _decodedCount = 0;
            }

            private void OnPcmRead(float[] data)
            {
                if (data == null || data.Length == 0) return;
                lock (_lock)
                {
                    if (_disposed || _file == null || _segments.Count == 0)
                    {
                        Array.Clear(data, 0, data.Length);
                        return;
                    }

                    int dst = 0;
                    int blockSize = _format == 5u ? (_channels == 2 ? 72 : 36) : (_channels * 2);
                    int safety = 0;

                    while (dst < data.Length && safety++ < 4096)
                    {
                        if (_decodedOffset < _decodedCount)
                        {
                            int avail = _decodedCount - _decodedOffset;
                            int take = Math.Min(avail, data.Length - dst);
                            Array.Copy(_decodedBlock, _decodedOffset, data, dst, take);
                            _decodedOffset += take;
                            dst += take;
                            continue;
                        }

                        if (_segBytesRemaining < blockSize)
                        {
                            SeekToSegmentLocked((_currentSegIndex + 1) % _segments.Count);
                            if (_segBytesRemaining < blockSize) break;
                        }

                        int read = ReadExact(_file, _blockBuf, blockSize);
                        if (read < blockSize)
                        {
                            SeekToSegmentLocked((_currentSegIndex + 1) % _segments.Count);
                            continue;
                        }
                        _segBytesRemaining -= blockSize;

                        if (_format == 5u)
                        {
                            _decodedCount = DecodeImaAdpcmBlock(_blockBuf, _channels, _decodedBlock);
                            _decodedOffset = 0;
                        }
                        else
                        {
                            const float inv = 1f / 32768f;
                            for (int c = 0; c < _channels; c++)
                            {
                                short s = (short)(_blockBuf[c * 2] | (_blockBuf[c * 2 + 1] << 8));
                                _decodedBlock[c] = s * inv;
                            }
                            _decodedCount = _channels;
                            _decodedOffset = 0;
                        }
                    }

                    if (dst < data.Length)
                    {
                        Array.Clear(data, dst, data.Length - dst);
                    }
                }
            }

            private static int DecodeImaAdpcmBlock(byte[] src, int channels, float[] dst)
            {
                const float inv = 1f / 32768f;
                if (channels == 1)
                {
                    int pred = (short)(src[0] | (src[1] << 8));
                    int stepIdx = Math.Clamp((int)(short)(src[2] | (src[3] << 8)), 0, 88);
                    int outIdx = 0;
                    for (int i = 4; i < 36; i++)
                    {
                        byte b = src[i];
                        DecodeNibble(b & 0x0F, ref stepIdx, ref pred);
                        dst[outIdx++] = pred * inv;
                        DecodeNibble((b >> 4) & 0x0F, ref stepIdx, ref pred);
                        dst[outIdx++] = pred * inv;
                    }
                    return 64;
                }
                else
                {
                    int pred0 = (short)(src[0] | (src[1] << 8));
                    int step0 = Math.Clamp((int)(short)(src[2] | (src[3] << 8)), 0, 88);
                    int pred1 = (short)(src[4] | (src[5] << 8));
                    int step1 = Math.Clamp((int)(short)(src[6] | (src[7] << 8)), 0, 88);

                    int outBase = 0;
                    for (int blk = 8; blk < 72; blk += 8)
                    {
                        for (int j = 0; j < 4; j++)
                        {
                            byte bL = src[blk + j];
                            DecodeNibble(bL & 0x0F, ref step0, ref pred0);
                            dst[outBase + 4 * j] = pred0 * inv;
                            DecodeNibble((bL >> 4) & 0x0F, ref step0, ref pred0);
                            dst[outBase + 4 * j + 2] = pred0 * inv;
                        }
                        for (int j = 0; j < 4; j++)
                        {
                            byte bR = src[blk + 4 + j];
                            DecodeNibble(bR & 0x0F, ref step1, ref pred1);
                            dst[outBase + 4 * j + 1] = pred1 * inv;
                            DecodeNibble((bR >> 4) & 0x0F, ref step1, ref pred1);
                            dst[outBase + 4 * j + 3] = pred1 * inv;
                        }
                        outBase += 16;
                    }
                    return 128;
                }
            }

            private static void DecodeNibble(int nibble, ref int stepIndex, ref int predicted)
            {
                int step = ImaStepTable[stepIndex];
                stepIndex += ImaIndexTable[nibble];
                if (stepIndex < 0) stepIndex = 0;
                else if (stepIndex > 88) stepIndex = 88;

                int delta = step >> 3;
                if ((nibble & 4) != 0) delta += step;
                if ((nibble & 2) != 0) delta += step >> 1;
                if ((nibble & 1) != 0) delta += step >> 2;

                if ((nibble & 8) != 0) predicted -= delta;
                else predicted += delta;

                if (predicted > 32767) predicted = 32767;
                else if (predicted < -32768) predicted = -32768;
            }

            private static int ReadExact(FileStream fs, byte[] buf, int count)
            {
                int total = 0;
                while (total < count)
                {
                    int r = fs.Read(buf, total, count - total);
                    if (r <= 0) break;
                    total += r;
                }
                return total;
            }

            private static bool FindStreamChunk(
                FileStream fs,
                HashSet<uint> targetStreamHashes,
                out uint outStreamNameHash,
                out uint outFormat,
                out int outChannels,
                out List<SegmentInfo> outSegments)
            {
                outStreamNameHash = 0;
                outFormat = 0;
                outChannels = 2;
                outSegments = new List<SegmentInfo>();

                uint hStream = SwbfConvert.FnvHash("Stream");
                uint hInfo = SwbfConvert.FnvHash("Info");
                uint hData = SwbfConvert.FnvHash("Data");
                uint hStreamList = SwbfConvert.FnvHash("StreamList");
                uint hSampleBankList = SwbfConvert.FnvHash("SoundBankList");
                uint hSampleBank = SwbfConvert.FnvHash("SampleBank");
                uint hName = SwbfConvert.FnvHash("Name");
                uint hFormat = SwbfConvert.FnvHash("Format");
                uint hNumChannels = SwbfConvert.FnvHash("NumChannels");
                uint hSegmentInfo = SwbfConvert.FnvHash("SegmentInfo");
                uint hSample = SwbfConvert.FnvHash("Sample");
                uint hSampleEnd = SwbfConvert.FnvHash("SampleEnd");
                uint hId = SwbfConvert.FnvHash("ID");
                uint hFreq = SwbfConvert.FnvHash("Frequency");
                uint hSize = SwbfConvert.FnvHash("Size");
                uint hSizeSamples = SwbfConvert.FnvHash("SizeSamples");
                uint hPadding = SwbfConvert.FnvHash("Padding");
                uint hAlias = SwbfConvert.FnvHash("Alias");

                const uint hdrUcfb = 0x62666375u; // "ucfb"
                const uint hdrLvl = 0x5f6c766cu;  // "lvl_"

                using (var br = new BinaryReader(fs, System.Text.Encoding.ASCII, leaveOpen: true))
                {
                    fs.Seek(0, SeekOrigin.Begin);
                    long fileLen = fs.Length;

                    bool hasFallback = false;
                    uint fbName = 0, fbFormat = 0;
                    int fbChannels = 2;
                    List<SegmentInfo> fbSegs = null;

                    while (fs.Position + 8 <= fileLen)
                    {
                        long chunkStart = fs.Position;
                        uint hdr = br.ReadUInt32();

                        if (hdr == hdrUcfb || hdr == hStreamList)
                        {
                            br.ReadUInt32(); // enter container
                            continue;
                        }
                        if (hdr == hdrLvl)
                        {
                            // lvl_ has size + nameHash + sizeLeft before children
                            if (fs.Position + 12 <= fileLen)
                            {
                                br.ReadUInt32();
                                br.ReadUInt32();
                                br.ReadUInt32();
                                continue;
                            }
                            break;
                        }
                        if (hdr == hSampleBankList || hdr == hSampleBank)
                        {
                            uint sz = br.ReadUInt32();
                            long next = chunkStart + 8 + ((sz + 3L) / 4L) * 4L;
                            if (next > chunkStart && next <= fileLen)
                            {
                                fs.Seek(next, SeekOrigin.Begin);
                                continue;
                            }
                        }

                        if (hdr == hStream)
                        {
                            uint size = br.ReadUInt32();
                            long alignedSize = ((size + 3L) / 4L) * 4L;
                            long nextChunkPos = chunkStart + 8 + alignedSize;
                            if (nextChunkPos <= chunkStart || nextChunkPos > fileLen)
                            {
                                continue;
                            }

                            uint stName = 0, stFmt = 0;
                            int stCh = 2;
                            var segs = new List<SegmentInfo>();
                            long dataStart = -1;
                            long dataEnd = -1;

                            while (fs.Position + 8 <= nextChunkPos)
                            {
                                long subStart = fs.Position;
                                uint subHdr = br.ReadUInt32();
                                if (subHdr == hInfo)
                                {
                                    uint subSize = br.ReadUInt32();
                                    long subEnd = Math.Min(nextChunkPos, subStart + 8 + ((subSize + 3L) / 4L) * 4L);
                                    while (fs.Position + 4 <= subEnd)
                                    {
                                        uint tag = br.ReadUInt32();
                                        if (tag == hName && fs.Position + 4 <= subEnd) stName = br.ReadUInt32();
                                        else if (tag == hFormat && fs.Position + 4 <= subEnd) stFmt = br.ReadUInt32();
                                        else if (tag == hNumChannels && fs.Position + 4 <= subEnd) stCh = (int)br.ReadUInt32();
                                        else if (tag == hPadding && fs.Position + 4 <= subEnd)
                                        {
                                            uint pad = br.ReadUInt32();
                                            if (pad > 4 && fs.Position + (pad - 4) <= subEnd) fs.Seek(pad - 4, SeekOrigin.Current);
                                        }
                                        else if (tag == hSegmentInfo)
                                        {
                                            while (fs.Position + 4 <= subEnd)
                                            {
                                                uint nextTag = br.ReadUInt32();
                                                if (nextTag != hSample)
                                                {
                                                    fs.Seek(-4, SeekOrigin.Current);
                                                    break;
                                                }
                                                var seg = new SegmentInfo { SampleRate = 44100 };
                                                while (fs.Position + 4 <= subEnd)
                                                {
                                                    uint field = br.ReadUInt32();
                                                    if (field == hSampleEnd) break;
                                                    if (field == hId && fs.Position + 4 <= subEnd) seg.NameHash = br.ReadUInt32();
                                                    else if (field == hFreq && fs.Position + 4 <= subEnd) seg.SampleRate = (int)br.ReadUInt32();
                                                    else if (field == hSize && fs.Position + 4 <= subEnd) seg.DataLength = (int)br.ReadUInt32();
                                                    else if (field == hSizeSamples && fs.Position + 4 <= subEnd) br.ReadUInt32();
                                                    else if (field == hPadding && fs.Position + 4 <= subEnd) seg.Padding = (int)br.ReadUInt32();
                                                    else if (field == hAlias && fs.Position + 4 <= subEnd) seg.Alias = br.ReadUInt32();
                                                }
                                                segs.Add(seg);
                                            }
                                        }
                                    }
                                    fs.Seek(subEnd, SeekOrigin.Begin);
                                }
                                else if (subHdr == hData)
                                {
                                    uint subSize = br.ReadUInt32();
                                    long subEnd = Math.Min(nextChunkPos, subStart + 8 + ((subSize + 3L) / 4L) * 4L);
                                    dataStart = subStart + 8;
                                    dataEnd = subEnd;
                                    fs.Seek(subEnd, SeekOrigin.Begin);
                                }
                            }

                            if (dataStart >= 0 && segs.Count > 0)
                            {
                                long curPos = dataStart;
                                var validSegs = new List<SegmentInfo>(segs.Count);
                                for (int i = 0; i < segs.Count; i++)
                                {
                                    SegmentInfo s = segs[i];
                                    if (s.Alias != 0 || s.DataLength <= 0) continue;
                                    if (curPos + s.DataLength > dataEnd) break;
                                    s.DataOffset = curPos;
                                    validSegs.Add(s);
                                    curPos += s.DataLength + s.Padding;
                                }

                                if (validSegs.Count > 0)
                                {
                                    if (targetStreamHashes.Contains(stName))
                                    {
                                        outStreamNameHash = stName;
                                        outFormat = stFmt;
                                        outChannels = stCh;
                                        outSegments = validSegs;
                                        return true;
                                    }
                                    if (!hasFallback)
                                    {
                                        hasFallback = true;
                                        fbName = stName;
                                        fbFormat = stFmt;
                                        fbChannels = stCh;
                                        fbSegs = validSegs;
                                    }
                                }
                            }

                            fs.Seek(nextChunkPos, SeekOrigin.Begin);
                            continue;
                        }
                        // Unmatched 4-byte word: already advanced 4 bytes by br.ReadUInt32()
                    }

                    if (hasFallback && fbSegs != null && fbSegs.Count > 0)
                    {
                        outStreamNameHash = fbName;
                        outFormat = fbFormat;
                        outChannels = fbChannels;
                        outSegments = fbSegs;
                        return true;
                    }
                }

                return false;
            }

            public void Dispose()
            {
                lock (_lock)
                {
                    if (_disposed) return;
                    _disposed = true;

                    if (Clip != null)
                    {
                        if (Application.isPlaying) UnityEngine.Object.Destroy(Clip);
                        else UnityEngine.Object.DestroyImmediate(Clip);
                        Clip = null;
                    }

                    _file?.Dispose();
                    _file = null;
                    _segments.Clear();
                }
            }
        }
    }
}
