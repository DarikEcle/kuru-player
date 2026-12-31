using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace KuruPlayer
{
    /// <summary>
    /// Minimal Matroska/WebM (EBML) reader used when Android's MediaExtractor
    /// cannot see tracks. Horizon OS / Quest 3 do not expose AC-3, E-AC-3,
    /// Dolby Atmos-JOC or Matroska text-subtitle tracks through
    /// android.media.MediaExtractor (it reports only the video track), so
    /// KuruPlayer parses the container itself for track enumeration and
    /// embedded subtitle extraction. Audio is still decoded by ExoPlayer;
    /// this only reads metadata and raw text cues.
    /// </summary>
    public static class MatroskaMedia
    {
        // EBML / Matroska element ids.
        private const uint IdEbmlHeader = 0x1A45DFA3;
        private const uint IdSegment = 0x18538067;
        private const uint IdSeekHead = 0x114D9B74;
        private const uint IdSeek = 0x4DBB;
        private const uint IdInfo = 0x1549A966;
        private const uint IdTimecodeScale = 0x2AD7B1;
        private const uint IdTracks = 0x1654AE6B;
        private const uint IdTrackEntry = 0xAE;
        private const uint IdTrackNumber = 0xD7;
        private const uint IdTrackType = 0x83;
        private const uint IdFlagEnabled = 0xB9;
        private const uint IdName = 0x536E;
        private const uint IdLanguage = 0x22B59C;
        private const uint IdCodecId = 0x86;
        private const uint IdAudio = 0xE1;
        private const uint IdSamplingFrequency = 0xB5;
        private const uint IdOutputSamplingFrequency = 0x78B5;
        private const uint IdChannels = 0x9F;
        private const uint IdCluster = 0x1F43B675;
        private const uint IdTimecode = 0xE7;
        private const uint IdSimpleBlock = 0xA3;
        private const uint IdBlockGroup = 0xA0;
        private const uint IdBlock = 0xA1;
        private const uint IdBlockDuration = 0x9B;

        private const int TrackTypeAudio = 2;
        private const int TrackTypeSubtitle = 17;
        private const int ProbePrefixBytes = 8 * 1024 * 1024;

        public static bool LooksLikeMatroska(string path)
        {
            var ext = Path.GetExtension(path ?? string.Empty).ToLowerInvariant();
            return ext == ".mkv" || ext == ".mka" || ext == ".mk3d" || ext == ".webm";
        }

        /// <summary>True when the file or stream has an EBML/Matroska header.</summary>
        public static bool IsMatroska(string path)
        {
            try
            {
                var header = ReadPrefix(path, 4);
                if (header == null || header.Length < 4)
                    return false;

                return header[0] == 0x1A && header[1] == 0x45 &&
                       header[2] == 0xDF && header[3] == 0xA3;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Enumerate audio and text-subtitle tracks from a Matroska file.</summary>
        public static List<MediaTrackInfo> Probe(string path){ var result = new List<MediaTrackInfo>(); try { var bytes = ReadPrefix(path, ProbePrefixBytes);
                if (bytes == null)
                    return result;

                var audioOrdinal = 0;
                var subtitleOrdinal = 0;
                CollectTracks(bytes, 0, bytes.Length, result, ref audioOrdinal, ref subtitleOrdinal);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[KuruPlayer] Matroska probe failed: {ex.Message}");
            }

            return result;
        }

        private static void CollectTracks(byte[] bytes, int start, int end,
            List<MediaTrackInfo> result, ref int audioOrdinal, ref int subtitleOrdinal)
        {
            var pos = start;
            while (pos + 2 <= end)
            {
                if (!ReadElement(bytes, ref pos, end, out var id, out var dataOffset, out var dataLength))
                    break;

                var childEnd = ClampEnd(dataOffset, dataLength, end);

                if (id == IdTracks)
                {
                    ParseTracks(bytes, dataOffset, childEnd, result, ref audioOrdinal, ref subtitleOrdinal);
                }
                else if (id == IdSegment || id == IdSeekHead || id == IdSeek || id == IdInfo)
                {
                    CollectTracks(bytes, dataOffset, childEnd, result, ref audioOrdinal, ref subtitleOrdinal);
                }

                pos = childEnd;
            }
        }

        private static void ParseTracks(byte[] bytes, int start, int end,
            List<MediaTrackInfo> result, ref int audioOrdinal, ref int subtitleOrdinal)
        {
            var pos = start;
            while (pos + 2 <= end)
            {
                if (!ReadElement(bytes, ref pos, end, out var id, out var dataOffset, out var dataLength))
                    break;

                var childEnd = ClampEnd(dataOffset, dataLength, end);

                if (id == IdTrackEntry)
                    ParseTrackEntry(bytes, dataOffset, childEnd, result, ref audioOrdinal, ref subtitleOrdinal);

                pos = childEnd;
            }
        }

        private static void ParseTrackEntry(byte[] bytes, int start, int end,
            List<MediaTrackInfo> result, ref int audioOrdinal, ref int subtitleOrdinal)
        {
            var trackNumber = 0;
            var trackType = 0;
            var codec = string.Empty;
            var language = string.Empty;
            var name = string.Empty;
            var channels = 0;
            var sampleRate = 0;
            var enabled = true;

            var pos = start;
            while (pos + 2 <= end)
            {
                if (!ReadElement(bytes, ref pos, end, out var id, out var dataOffset, out var dataLength))
                    break;

                var childEnd = ClampEnd(dataOffset, dataLength, end);

                switch (id)
                {
                    case IdTrackNumber: trackNumber = (int)ReadUInt(bytes, dataOffset, dataLength); break;
                    case IdTrackType: trackType = (int)ReadUInt(bytes, dataOffset, dataLength); break;
                    case IdCodecId: codec = ReadString(bytes, dataOffset, dataLength); break;
                    case IdLanguage: language = ReadString(bytes, dataOffset, dataLength); break;
                    case IdName: name = ReadString(bytes, dataOffset, dataLength); break;
                    case IdFlagEnabled: enabled = ReadUInt(bytes, dataOffset, dataLength) != 0; break;
                    case IdAudio: ParseAudio(bytes, dataOffset, childEnd, out channels, out sampleRate); break;
                }

                pos = childEnd;
            }

            if (!enabled || trackNumber <= 0)
                return;

            if (trackType == TrackTypeAudio)
            {
                var mime = MimeForAudio(codec);
                if (mime == null)
                    return;

                result.Add(new MediaTrackInfo
                {
                    IsAudio = true,
                    ExtractorIndex = trackNumber,
                    Ordinal = audioOrdinal++,
                    Mime = mime,
                    Language = language,
                    Title = name,
                    Channels = channels,
                    SampleRate = sampleRate
                });
            }
            else if (trackType == TrackTypeSubtitle)
            {
                var mime = MimeForSubtitle(codec);
                if (mime == null)
                    return; // image/XML subtitles carry no plain-text cues

                result.Add(new MediaTrackInfo
                {
                    IsAudio = false,
                    ExtractorIndex = trackNumber,
                    Ordinal = subtitleOrdinal++,
                    Mime = mime,
                    Language = language,
                    Title = name
                });
            }
        }

        private static void ParseAudio(byte[] bytes, int start, int end, out int channels, out int sampleRate)
        {
            channels = 0;
            sampleRate = 0;

            var pos = start;
            while (pos + 2 <= end)
            {
                if (!ReadElement(bytes, ref pos, end, out var id, out var dataOffset, out var dataLength))
                    break;

                var childEnd = ClampEnd(dataOffset, dataLength, end);

                if (id == IdChannels)
                {
                    channels = (int)ReadUInt(bytes, dataOffset, dataLength);
                }
                else if (id == IdSamplingFrequency || id == IdOutputSamplingFrequency)
                {
                    var rate = ReadFloat(bytes, dataOffset, dataLength);
                    if (rate > 0)
                        sampleRate = (int)Math.Round(rate);
                }

                pos = childEnd;
            }
        }

        private static string MimeForAudio(string codec)
        {
            var c = (codec ?? string.Empty).Trim();

            if (c.StartsWith("A_AC3", StringComparison.OrdinalIgnoreCase)) return "audio/ac3";
            if (c.StartsWith("A_EAC3", StringComparison.OrdinalIgnoreCase)) return "audio/eac3";

            switch (c)
            {
                case "A_TRUEHD": return "audio/true-hd";
                case "A_MLP": return "audio/mlp";
                case "A_DTS": return "audio/dts";
                case "A_DTS-HD":
                case "A_DTS/HD":
                case "A_DTS/HD-MA": return "audio/dts-hd";
                case "A_AAC":
                case "A_AAC/MPEG4/LC":
                case "A_AAC/MPEG2/LC":
                case "A_AAC/MPEG4/LC/SBR":
                case "A_AAC/MPEG4/SSR":
                case "A_AAC/MPEG4/LTP": return "audio/mp4a-latm";
                case "A_MPEG/L3": return "audio/mpeg";
                case "A_OPUS": return "audio/opus";
                case "A_VORBIS": return "audio/vorbis";
                case "A_FLAC": return "audio/flac";
                case "A_PCM/INT/LIT":
                case "A_PCM/INT/BIG":
                case "A_PCM/FLOAT/IEEE": return "audio/raw";
                default: return null;
            }
        }

        private static string MimeForSubtitle(string codec)
        {
            switch ((codec ?? string.Empty).Trim())
            {
                case "S_TEXT/UTF8": return "application/x-subrip";
                case "S_TEXT/ASS":
                case "S_TEXT/SSA":
                case "S_ASS":
                case "S_SSA": return "text/x-ssa";
                case "S_TEXT/WEBVTT": return "text/vtt";
                case "S_HDMV/PGS": return "subtitle/pgs";
                default: return null;
            }
        }

        /// <summary>Extract plain-text embedded subtitle cues for a Matroska track number.</summary>
        public static List<SubtitleCue> ExtractSubtitles(string path, int trackNumber)
        {
            var cues = new List<SubtitleCue>();

            try
            {
                var prefix = ReadPrefix(path, ProbePrefixBytes);
                if (prefix == null)
                    return cues;

                var timecodeScale = FindTimecodeScale(prefix);
                var ass = IsAssTrack(prefix, trackNumber);
                var blocks = CollectSubtitleBlocksStreaming(path, trackNumber, timecodeScale);

                blocks.Sort((a, b) => a.StartMs.CompareTo(b.StartMs));

                for (var i = 0; i < blocks.Count; i++)
                {
                    var text = CleanCueText(blocks[i].Text, ass);
                    if (text.Length == 0)
                        continue;

                    var start = blocks[i].StartMs;
                    long end;
                    if (blocks[i].DurationMs > 0)
                    {
                        end = start + blocks[i].DurationMs;
                    }
                    else if (i + 1 < blocks.Count && blocks[i + 1].StartMs > start)
                    {
                        end = blocks[i + 1].StartMs;
                        if (end - start > 8000L) end = start + 8000L;
                    }
                    else
                    {
                        end = start + 3000L;
                    }

                    cues.Add(new SubtitleCue { Start = start / 1000.0, End = end / 1000.0, Text = text });
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[KuruPlayer] Matroska subtitles failed: {ex.Message}");
            }

            return cues;
        }

        private struct SubBlock
        {
            public long StartMs;
            public long DurationMs;
            public string Text;
            public byte[] Raw;
        }

        private static void CollectSubtitleBlocks(byte[] bytes, int start, int end, int trackNumber,
            long timecodeScale, long clusterTimecode, List<SubBlock> blocks)
        {
            var pos = start;
            while (pos + 2 <= end)
            {
                if (!ReadElement(bytes, ref pos, end, out var id, out var dataOffset, out var dataLength))
                    break;

                var childEnd = ClampEnd(dataOffset, dataLength, end);

                if (id == IdCluster)
                {
                    var clusterTc = ReadClusterTimecode(bytes, dataOffset, childEnd, clusterTimecode);
                    CollectSubtitleBlocks(bytes, dataOffset, childEnd, trackNumber, timecodeScale, clusterTc, blocks);
                }
                else if (id == IdSegment)
                {
                    CollectSubtitleBlocks(bytes, dataOffset, childEnd, trackNumber, timecodeScale, clusterTimecode, blocks);
                }
                else if (id == IdSimpleBlock)
                {
                    TryReadBlock(bytes, dataOffset, childEnd, trackNumber, timecodeScale, clusterTimecode, -1, blocks);
                }
                else if (id == IdBlockGroup)
                {
                    ReadBlockGroup(bytes, dataOffset, childEnd, trackNumber, timecodeScale, clusterTimecode, blocks);
                }

                pos = childEnd;
            }
        }

        private static long ReadClusterTimecode(byte[] bytes, int start, int end, long fallback)
        {
            var pos = start;
            while (pos + 2 <= end)
            {
                if (!ReadElement(bytes, ref pos, end, out var id, out var dataOffset, out var dataLength))
                    break;

                var childEnd = ClampEnd(dataOffset, dataLength, end);

                if (id == IdTimecode)
                    return (long)ReadUInt(bytes, dataOffset, dataLength);

                // Timecode is normally the first child; don't descend into blocks.
                if (id == IdSimpleBlock || id == IdBlockGroup)
                    break;

                pos = childEnd;
            }

            return fallback;
        }

        private static void ReadBlockGroup(byte[] bytes, int start, int end, int trackNumber,
            long timecodeScale, long clusterTimecode, List<SubBlock> blocks)
        {
            var durationUnits = -1L;

            // First pass: BlockDuration.
            var pos = start;
            while (pos + 2 <= end)
            {
                if (!ReadElement(bytes, ref pos, end, out var id, out var dataOffset, out var dataLength))
                    break;

                var childEnd = ClampEnd(dataOffset, dataLength, end);

                if (id == IdBlockDuration)
                {
                    durationUnits = (long)ReadUInt(bytes, dataOffset, dataLength);
                    break;
                }

                pos = childEnd;
            }

            // Second pass: Block payload.
            pos = start;
            while (pos + 2 <= end)
            {
                if (!ReadElement(bytes, ref pos, end, out var id, out var dataOffset, out var dataLength))
                    break;

                var childEnd = ClampEnd(dataOffset, dataLength, end);

                if (id == IdBlock)
                    TryReadBlock(bytes, dataOffset, childEnd, trackNumber, timecodeScale, clusterTimecode, durationUnits, blocks);

                pos = childEnd;
            }
        }

        private static void TryReadBlock(byte[] bytes, int start, int end, int trackNumber,
            long timecodeScale, long clusterTimecode, long durationUnits, List<SubBlock> blocks)
        {
            if (start >= end)
                return;

            var pos = start;

            if (!ReadVint(bytes, ref pos, end, out var track, out _))
                return;

            if (track != trackNumber)
                return;

            if (pos + 3 > end)
                return;

            short offset = (short)((bytes[pos] << 8) | bytes[pos + 1]);
            pos += 2;

            var flags = bytes[pos++];
            var lacing = (flags >> 1) & 0x3;
            if (lacing != 0)
                return; // laced subtitle frames are rare; skip safely

            if (pos >= end)
                return;

            var payload = new byte[end - pos];
            Array.Copy(bytes, pos, payload, 0, payload.Length);

            var startUnits = clusterTimecode + offset;
            var startMs = startUnits * timecodeScale / 1000000L;
            var durationMs = durationUnits > 0 ? durationUnits * timecodeScale / 1000000L : 0L;

            blocks.Add(new SubBlock
            {
                StartMs = Math.Max(0, startMs),
                DurationMs = durationMs,
                Text = Encoding.UTF8.GetString(payload),
                Raw = payload
            });
        }

        /// <summary>
        /// Extracts a Matroska PGS subtitle track as the same record stream the
        /// TS/ISO extractor writes (LE int64 ptsUs, LE int32 length, raw PGS
        /// segment including its type and size bytes).
        /// </summary>
        public static bool ExtractPgsRecords(string path, int trackNumber, string outputPath)
        {
            try
            {
                var prefix = ReadPrefix(path, ProbePrefixBytes);
                if (prefix == null)
                    return false;
                var timeScale = FindTimecodeScale(prefix);
                var blocks = CollectSubtitleBlocksStreaming(path, trackNumber, timeScale);
                if (blocks.Count == 0)
                    return false;

                using (var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 256 * 1024))
                using (var bw = new BinaryWriter(fs))
                {
                    foreach (var block in blocks)
                    {
                        var raw = block.Raw;
                        if (raw == null || raw.Length == 0)
                            continue;
                        long ptsUs = (long)Math.Round(block.StartMs * 1000.0);
                        var pos = 0;
                        while (pos + 3 <= raw.Length)
                        {
                            int size = (raw[pos + 1] << 8) | raw[pos + 2];
                            int total = 3 + size;
                            if (pos + total > raw.Length)
                                break;
                            bw.Write(ptsUs);
                            bw.Write(total);
                            bw.Write(raw, pos, total);
                            pos += total;
                        }
                    }
                }
                return new FileInfo(outputPath).Length > 0;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] Matroska PGS extraction failed: " + ex.Message);
                return false;
            }
        }

        private static bool IsAssTrack(byte[] bytes, int trackNumber)
        {
            return FindCodec(bytes, 0, bytes.Length, trackNumber, out var codec) &&
                   (codec == "S_TEXT/ASS" || codec == "S_TEXT/SSA" || codec == "S_ASS" || codec == "S_SSA");
        }

        private static bool FindCodec(byte[] bytes, int start, int end, int trackNumber, out string codec)
        {
            codec = string.Empty;

            var pos = start;
            while (pos + 2 <= end)
            {
                if (!ReadElement(bytes, ref pos, end, out var id, out var dataOffset, out var dataLength))
                    break;

                var childEnd = ClampEnd(dataOffset, dataLength, end);

                if (id == IdTracks)
                {
                    var p = dataOffset;
                    while (p + 2 <= childEnd)
                    {
                        if (!ReadElement(bytes, ref p, childEnd, out var eid, out var eOff, out var eLen))
                            break;

                        var eEnd = ClampEnd(eOff, eLen, childEnd);

                        if (eid == IdTrackEntry)
                        {
                            var num = 0;
                            var c = string.Empty;
                            var q = eOff;

                            while (q + 2 <= eEnd)
                            {
                                if (!ReadElement(bytes, ref q, eEnd, out var xid, out var xOff, out var xLen))
                                    break;

                                var xEnd = ClampEnd(xOff, xLen, eEnd);

                                if (xid == IdTrackNumber) num = (int)ReadUInt(bytes, xOff, xLen);
                                else if (xid == IdCodecId) c = ReadString(bytes, xOff, xLen);

                                q = xEnd;
                            }

                            if (num == trackNumber)
                            {
                                codec = c;
                                return true;
                            }
                        }

                        p = eEnd;
                    }
                }
                else if (id == IdSegment)
                {
                    if (FindCodec(bytes, dataOffset, childEnd, trackNumber, out codec))
                        return true;
                }

                pos = childEnd;
            }

            return false;
        }

        private static long FindTimecodeScale(byte[] bytes)
        {
            var scale = FindUInt(bytes, 0, bytes.Length, IdTimecodeScale, out var value) ? value : 1000000L;
            return scale <= 0 ? 1000000L : scale;
        }

        private static bool FindUInt(byte[] bytes, int start, int end, uint targetId, out long value)
        {
            value = 0;

            var pos = start;
            while (pos + 2 <= end)
            {
                if (!ReadElement(bytes, ref pos, end, out var id, out var dataOffset, out var dataLength))
                    break;

                var childEnd = ClampEnd(dataOffset, dataLength, end);

                if (id == targetId)
                {
                    value = (long)ReadUInt(bytes, dataOffset, dataLength);
                    return true;
                }

                if (id == IdSegment || id == IdInfo || id == IdSeekHead || id == IdSeek)
                {
                    if (FindUInt(bytes, dataOffset, childEnd, targetId, out value))
                        return true;
                }

                pos = childEnd;
            }

            return false;
        }


        // Streaming variant: scan the file once for subtitle blocks without
        // loading it (BR.mkv is multi-gigabyte; .NET caps File.ReadAllBytes
        // at 2 GB). Video/audio payloads are skipped by seeking over them.
        private static List<SubBlock> CollectSubtitleBlocksStreaming(string path, int trackNumber, long timecodeScale)
        {
            var blocks = new List<SubBlock>();

            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    CollectSubtitleStream(fs, fs.Length, trackNumber, timecodeScale, 0L, blocks);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] Matroska stream subtitles failed: " + ex.Message);
            }

            return blocks;
        }

        private static void CollectSubtitleStream(Stream s, long end, int trackNumber, long timecodeScale, long clusterTimecode, List<SubBlock> blocks)
        {
            while (s.Position + 2 <= end)
            {
                if (!ReadElementStream(s, end, out var id, out var dataOffset, out var dataLength))
                    break;

                var childEnd = dataLength < 0 ? end : Math.Min(end, dataOffset + dataLength);

                if (id == IdCluster)
                {
                    var clusterTc = ReadClusterTimecodeStream(s, childEnd, clusterTimecode);
                    CollectSubtitleStream(s, childEnd, trackNumber, timecodeScale, clusterTc, blocks);
                }
                else if (id == IdSegment)
                {
                    CollectSubtitleStream(s, childEnd, trackNumber, timecodeScale, clusterTimecode, blocks);
                }
                else if (id == IdSimpleBlock)
                {
                    TryReadBlockStream(s, childEnd, trackNumber, timecodeScale, clusterTimecode, -1, blocks);
                }
                else if (id == IdBlockGroup)
                {
                    ReadBlockGroupStream(s, childEnd, trackNumber, timecodeScale, clusterTimecode, blocks);
                }
                else
                {
                    // skip payload (video/audio/other)
                    s.Position = Math.Min(childEnd, s.Length);
                }
            }
        }

        private static long ReadClusterTimecodeStream(Stream s, long end, long fallback)
        {
            var start = s.Position;
            long result = fallback;
            try
            {
                while (s.Position + 2 <= end)
                {
                    if (!ReadElementStream(s, end, out var id, out var dataOffset, out var dataLength))
                        break;

                    var childEnd = dataLength < 0 ? end : Math.Min(end, dataOffset + dataLength);

                    if (id == IdTimecode)
                    {
                        result = (long)ReadUIntStream(s, dataLength);
                        break;
                    }

                    if (id == IdSimpleBlock || id == IdBlockGroup)
                        break;

                    s.Position = Math.Min(childEnd, s.Length);
                }
            }
            catch { }

            // caller continues scanning from current position; it's inside the
            // cluster, which the recursion then walks. We must not skip past
            // the timecode. Rewind to just after the timecode element.
            s.Position = start;
            // Re-read just to consume timecode so the caller's recursion sees
            // the rest; caller re-scans anyway, so leaving at start is fine.
            return result;
        }

        private static void ReadBlockGroupStream(Stream s, long end, int trackNumber, long timecodeScale, long clusterTimecode, List<SubBlock> blocks)
        {
            var groupStart = s.Position;
            long durationUnits = -1L;
            try
            {
                var p = groupStart;
                while (p + 2 <= end)
                {
                    var save = s.Position;
                    s.Position = p;
                    if (!ReadElementStream(s, end, out var id, out var dataOffset, out var dataLength))
                        break;
                    var childEnd = dataLength < 0 ? end : Math.Min(end, dataOffset + dataLength);
                    if (id == IdBlockDuration)
                    {
                        durationUnits = (long)ReadUIntStream(s, dataLength);
                        break;
                    }
                    p = childEnd;
                }
            }
            catch { }

            s.Position = groupStart;
            while (s.Position + 2 <= end)
            {
                if (!ReadElementStream(s, end, out var id, out var dataOffset, out var dataLength))
                    break;
                var childEnd = dataLength < 0 ? end : Math.Min(end, dataOffset + dataLength);
                if (id == IdBlock)
                    TryReadBlockStream(s, childEnd, trackNumber, timecodeScale, clusterTimecode, durationUnits, blocks);
                else
                    s.Position = Math.Min(childEnd, s.Length);
            }
        }

        private static void TryReadBlockStream(Stream s, long end, int trackNumber, long timecodeScale, long clusterTimecode, long durationUnits, List<SubBlock> blocks)
        {
            try
            {
                if (!ReadVintStream(s, out var track, out _) || track != trackNumber)
                {
                    s.Position = Math.Min(end, s.Length);
                    return;
                }

                // int16 timestamp offset
                int hi = s.ReadByte();
                int lo = s.ReadByte();
                if (hi < 0 || lo < 0) { s.Position = end; return; }
                short offset = (short)((hi << 8) | lo);

                int flags = s.ReadByte();
                if (flags < 0) { s.Position = end; return; }
                var lacing = (flags >> 1) & 0x3;

                if (lacing != 0 || s.Position >= end)
                {
                    s.Position = Math.Min(end, s.Length);
                    return;
                }

                var len = (int)Math.Min(end - s.Position, 256 * 1024);
                var payload = new byte[len];
                var read = s.Read(payload, 0, len);

                var startUnits = clusterTimecode + offset;
                var startMs = startUnits * timecodeScale / 1000000L;
                var durationMs = durationUnits > 0 ? durationUnits * timecodeScale / 1000000L : 0L;

                var raw = new byte[read];
                if (read > 0)
                    Array.Copy(payload, 0, raw, 0, read);
                blocks.Add(new SubBlock
                {
                    StartMs = Math.Max(0, startMs),
                    DurationMs = durationMs,
                    Text = Encoding.UTF8.GetString(payload, 0, read),
                    Raw = raw
                });
            }
            catch
            {
            }

            s.Position = Math.Min(end, s.Length);
        }

        private static bool ReadElementStream(Stream s, long end, out uint id, out long dataOffset, out long dataLength)
        {
            id = 0; dataOffset = 0; dataLength = 0;

            if (!ReadIdStream(s, end, out id))
                return false;

            if (!ReadVintStream(s, out var size, out _))
                return false;

            dataOffset = s.Position;
            dataLength = size < 0 ? -1 : Math.Min(size, end - dataOffset);
            return true;
        }

        private static bool ReadIdStream(Stream s, long end, out uint id)
        {
            id = 0;
            if (s.Position >= end) return false;

            int first = s.ReadByte();
            if (first < 0) return false;

            int length = first >= 0x80 ? 1 : first >= 0x40 ? 2 : first >= 0x20 ? 3 : first >= 0x10 ? 4 : 0;
            if (length == 0) return false;
            if (s.Position + (length - 1) > end) return false;

            uint value = (uint)first;
            for (var i = 1; i < length; i++)
            {
                int b = s.ReadByte();
                if (b < 0) return false;
                value = (value << 8) | (uint)b;
            }

            id = value;
            return true;
        }

        private static bool ReadVintStream(Stream s, out long value, out int length)
        {
            value = 0; length = 0;
            int first = s.ReadByte();
            if (first < 0) return false;

            int len; int mask;
            if ((first & 0x80) != 0) { len = 1; mask = 0x7F; }
            else if ((first & 0x40) != 0) { len = 2; mask = 0x3F; }
            else if ((first & 0x20) != 0) { len = 3; mask = 0x1F; }
            else if ((first & 0x10) != 0) { len = 4; mask = 0x0F; }
            else if ((first & 0x08) != 0) { len = 5; mask = 0x07; }
            else if ((first & 0x04) != 0) { len = 6; mask = 0x03; }
            else if ((first & 0x02) != 0) { len = 7; mask = 0x01; }
            else if ((first & 0x01) != 0) { len = 8; mask = 0x00; }
            else return false;

            long v = first & mask;
            bool unknown = (first & mask) == mask;
            for (var i = 1; i < len; i++)
            {
                int b = s.ReadByte();
                if (b < 0) return false;
                v = (v << 8) | (uint)b;
                if (unknown && b != 0xFF) unknown = false;
            }

            length = len;
            value = unknown ? -1 : v;
            return true;
        }

        private static ulong ReadUIntStream(Stream s, long length)
        {
            ulong v = 0;
            var n = (int)Math.Min(length, 8);
            for (var i = 0; i < n; i++)
            {
                int b = s.ReadByte();
                if (b < 0) break;
                v = (v << 8) | (uint)b;
            }
            // skip remaining bytes if length > 8
            for (var i = n; i < length; i++) { if (s.ReadByte() < 0) break; }
            return v;
        }

        private static bool IsHttpPath(string path)
        {
            return !string.IsNullOrEmpty(path) &&
                   (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
        }

        private static byte[] ReadPrefix(string path, int cap)
        {
            try
            {
                if (cap <= 0)
                    return new byte[0];

                if (IsHttpPath(path))
                    return ReadPrefixHttp(path, cap);

                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    return null;

                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var len = (int)Math.Min(fs.Length, cap);
                    var buf = new byte[len];
                    var total = 0;
                    while (total < len)
                    {
                        var r = fs.Read(buf, total, len - total);
                        if (r <= 0) break;
                        total += r;
                    }

                    if (total == len)
                        return buf;

                    var trimmed = new byte[total];
                    Array.Copy(buf, trimmed, total);
                    return trimmed;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] cannot read '" + path + "': " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// Reads a range-capable streaming URL. Encrypted vault sources are
        /// served with HTTP Range; no full-file temporary copy is needed.
        /// </summary>
        private static byte[] ReadPrefixHttp(string path, int cap)
        {
            var request = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(path);
            request.Method = "GET";
            request.Timeout = 10000;
            request.ReadWriteTimeout = 10000;
            request.AddRange(0, cap - 1);
            request.Headers[System.Net.HttpRequestHeader.CacheControl] = "no-cache";

            System.Net.WebResponse response = null;

            try
            {
                response = request.GetResponse();

                using (var stream = response.GetResponseStream())
                {
                    var output = new MemoryStream();
                    var chunk = new byte[Math.Min(64 * 1024, cap)];

                    while (output.Length < cap)
                    {
                        var wanted = (int)Math.Min(chunk.Length, cap - output.Length);
                        var read = stream.Read(chunk, 0, wanted);
                        if (read <= 0) break;
                        output.Write(chunk, 0, read);
                    }

                    return output.ToArray();
                }
            }
            finally
            {
                if (response != null)
                    response.Close();
            }
        }

        // ---- EBML primitives ----

        private static int ClampEnd(int dataOffset, int dataLength, int end)
        {
            if (dataLength < 0)
                return end;

            var childEnd = (long)dataOffset + dataLength;
            if (childEnd < dataOffset || childEnd > end)
                return end;

            return (int)childEnd;
        }

        private static bool ReadElement(byte[] bytes, ref int pos, int end, out uint id, out int dataOffset, out int dataLength)
        {
            id = 0;
            dataOffset = 0;
            dataLength = 0;

            if (!ReadId(bytes, ref pos, end, out id))
                return false;

            if (!ReadVint(bytes, ref pos, end, out var size, out _))
                return false;

            dataOffset = pos;

            if (size < 0)
                dataLength = Math.Max(0, end - pos); // unknown size
            else
                dataLength = (int)Math.Min(size, end - pos);

            return true;
        }

        private static bool ReadId(byte[] bytes, ref int pos, int end, out uint id)
        {
            id = 0;
            if (pos >= end)
                return false;

            int first = bytes[pos];
            int length = first >= 0x80 ? 1 : first >= 0x40 ? 2 : first >= 0x20 ? 3 : first >= 0x10 ? 4 : 0;
            if (length == 0 || pos + length > end)
                return false;

            uint value = 0;
            for (var i = 0; i < length; i++)
                value = (value << 8) | bytes[pos + i];

            pos += length;
            id = value;
            return true;
        }

        private static bool ReadVint(byte[] bytes, ref int pos, int end, out long value, out int length)
        {
            value = 0;
            length = 0;
            if (pos >= end)
                return false;

            int first = bytes[pos];
            int len;
            int mask;
            if ((first & 0x80) != 0) { len = 1; mask = 0x7F; }
            else if ((first & 0x40) != 0) { len = 2; mask = 0x3F; }
            else if ((first & 0x20) != 0) { len = 3; mask = 0x1F; }
            else if ((first & 0x10) != 0) { len = 4; mask = 0x0F; }
            else if ((first & 0x08) != 0) { len = 5; mask = 0x07; }
            else if ((first & 0x04) != 0) { len = 6; mask = 0x03; }
            else if ((first & 0x02) != 0) { len = 7; mask = 0x01; }
            else if ((first & 0x01) != 0) { len = 8; mask = 0x00; }
            else return false;

            if (pos + len > end)
                return false;

            long v = first & mask;
            for (var i = 1; i < len; i++)
                v = (v << 8) | bytes[pos + i];

            // all-ones value = unknown size
            var unknown = (first & mask) == mask;
            for (var i = 1; i < len && unknown; i++)
                unknown = bytes[pos + i] == 0xFF;

            pos += len;
            length = len;
            value = unknown ? -1 : v;
            return true;
        }

        private static ulong ReadUInt(byte[] bytes, int offset, int length)
        {
            if (length <= 0 || offset < 0 || offset + length > bytes.Length)
                return 0;

            ulong v = 0;
            var n = Math.Min(length, 8);
            for (var i = 0; i < n; i++)
                v = (v << 8) | bytes[offset + i];

            return v;
        }

        private static double ReadFloat(byte[] bytes, int offset, int length)
        {
            if (offset < 0 || offset + length > bytes.Length)
                return 0;

            if (length == 4)
            {
                var tmp = new byte[4];
                Array.Copy(bytes, offset, tmp, 0, 4);
                Array.Reverse(tmp); // EBML floats are big-endian
                return BitConverter.ToSingle(tmp, 0);
            }

            if (length == 8)
            {
                var tmp = new byte[8];
                Array.Copy(bytes, offset, tmp, 0, 8);
                Array.Reverse(tmp);
                return BitConverter.ToDouble(tmp, 0);
            }

            return 0;
        }

        private static string ReadString(byte[] bytes, int offset, int length)
        {
            if (length <= 0 || offset < 0 || offset + length > bytes.Length)
                return string.Empty;

            return Encoding.UTF8.GetString(bytes, offset, length).TrimEnd('\0');
        }

        private static byte[] ReadWholeFile(string path, long maxBytes)
        {
            try
            {
                if (!File.Exists(path))
                    return null;

                var length = new FileInfo(path).Length;
                if (length > maxBytes)
                    return null;

                return File.ReadAllBytes(path);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[KuruPlayer] cannot read '{path}': {ex.Message}");
                return null;
            }
        }

        private static string CleanCueText(string raw, bool ass)
        {
            var text = (raw ?? string.Empty).Trim();
            if (text.Length == 0)
                return string.Empty;

            if (ass)
            {
                // S_TEXT/ASS payload: ReadOrder,Layer,Style,Name,MarginL,MarginR,MarginV,Effect,Text
                var commas = 0;
                var pos = 0;
                while (pos < text.Length && commas < 8)
                {
                    if (text[pos] == ',') commas++;
                    pos++;
                }

                if (commas == 8)
                    text = text.Substring(pos);
            }

            text = text.Replace("\\N", "\n").Replace("\\n", "\n").Replace("\\h", " ");

            // strip {override} tags
            var sb = new StringBuilder(text.Length);
            var depth = 0;
            foreach (var ch in text)
            {
                if (ch == '{') { depth++; continue; }
                if (ch == '}') { if (depth > 0) depth--; continue; }
                if (depth == 0) sb.Append(ch);
            }

            return sb.ToString().Trim();
        }
    }
}
