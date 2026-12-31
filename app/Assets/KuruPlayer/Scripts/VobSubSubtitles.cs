using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace KuruPlayer
{
    /// <summary>One language track decoded from a VobSub (.idx + .sub) pair.</summary>
    public sealed class VobSubTrack
    {
        public string Language = string.Empty;
        public string Name = string.Empty;
        public List<PgsDisplaySet> Sets = new List<PgsDisplaySet>();
    }

    /// <summary>
    /// External DVD VobSub (.idx index + .sub MPEG-PS SPU packets) decoder.
    /// Bitmap SPU packets are decoded into the same PgsDisplaySet structures
    /// used by the PGS overlay, so VobSub subtitles get scaling, tinting,
    /// delay and the screen-depth placement without a second overlay.
    ///
    /// SPU decoding follows the standard DVD subpicture layout: a 16-entry
    /// palette from the .idx, 2-bit RLE nibble runs, odd rows in the first
    /// field and even rows in the second field, and the command sequence
    /// carrying colormap/alpha/coordinates/offsets.
    /// </summary>
    public static class VobSubParser
    {
        private sealed class Entry
        {
            public double Time;
            public long FilePos;
            public int StreamIndex;
        }

        private sealed class Language
        {
            public int StreamIndex;
            public string Id = string.Empty;
            public string Alt = string.Empty;
            public int[] Palette;
            public readonly List<Entry> Entries = new List<Entry>();
        }

        public static bool IsIndexPath(string path)
        {
            return !string.IsNullOrEmpty(path) &&
                   string.Equals(Path.GetExtension(path), ".idx", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Finds the .sub file that belongs to an .idx index.</summary>
        public static string FindSubPath(string idxPath)
        {
            if (string.IsNullOrEmpty(idxPath))
                return null;

            try
            {
                var dir = Path.GetDirectoryName(idxPath) ?? string.Empty;
                var baseName = Path.GetFileNameWithoutExtension(idxPath);
                var lower = Path.Combine(dir, baseName + ".sub");
                if (File.Exists(lower))
                    return lower;
                var upper = Path.Combine(dir, baseName + ".SUB");
                if (File.Exists(upper))
                    return upper;
                var exact = Path.ChangeExtension(idxPath, ".sub");
                if (!string.Equals(exact, lower, StringComparison.OrdinalIgnoreCase) && File.Exists(exact))
                    return exact;
            }
            catch
            {
                // An unreadable folder simply yields no VobSub track.
            }

            return null;
        }

        /// <summary>
        /// Parses the .idx and decodes every timestamp entry from the paired
        /// .sub. Returns one track per language in the index (the default
        /// language from langidx first).
        /// </summary>
        public static List<VobSubTrack> ParseFile(string idxPath)
        {
            var result = new List<VobSubTrack>();
            if (string.IsNullOrEmpty(idxPath) || !File.Exists(idxPath))
                return result;

            var subPath = FindSubPath(idxPath);
            if (string.IsNullOrEmpty(subPath))
                return result;

            List<Language> languages;
            int canvasWidth;
            int canvasHeight;
            int defaultIndex;

            try
            {
                ParseIndex(idxPath, out languages, out canvasWidth, out canvasHeight, out defaultIndex);
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning($"[KuruPlayer] VobSub index '{Path.GetFileName(idxPath)}' failed: {ex.Message}");
                return result;
            }

            if (languages.Count == 0)
                return result;

            // Prepare the file, then read each timestamp's SPU packet from
            // the .sub up to the next known pack offset. The offsets of all
            // languages are interleaved in one .sub file.
            var allPositions = new List<long>();
            foreach (var lang in languages)
            {
                foreach (var entry in lang.Entries)
                {
                    if (entry.FilePos >= 0)
                        allPositions.Add(entry.FilePos);
                }
            }
            allPositions.Sort();

            long fileLength = 0;
            try
            {
                fileLength = new FileInfo(subPath).Length;
            }
            catch
            {
                return result;
            }

            var ordered = new List<Language>(languages);
            if (defaultIndex >= 0 && defaultIndex < ordered.Count)
            {
                var def = ordered[defaultIndex];
                ordered.RemoveAt(defaultIndex);
                ordered.Insert(0, def);
            }

            var fileBase = Path.GetFileNameWithoutExtension(idxPath);

            try
            {
                using (var fs = new FileStream(subPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024))
                {
                    foreach (var lang in ordered)
                    {
                        if (lang.Entries.Count == 0)
                            continue;

                        lang.Entries.Sort((a, b) => a.Time.CompareTo(b.Time));
                        var sets = new List<PgsDisplaySet>(lang.Entries.Count);

                        foreach (var entry in lang.Entries)
                        {
                            if (entry.FilePos < 0 || entry.FilePos >= fileLength)
                                continue;

                            var nextPos = NextPosition(allPositions, entry.FilePos, fileLength);
                            var spu = ReadSpu(fs, entry.FilePos, nextPos, lang.StreamIndex);
                            var set = new PgsDisplaySet
                            {
                                Start = entry.Time,
                                Width = canvasWidth,
                                Height = canvasHeight
                            };

                            if (spu != null && spu.Length >= 10)
                                DecodeSpu(spu, lang.Palette, set);

                            sets.Add(set);
                        }

                        if (sets.Count == 0)
                            continue;

                        sets.Sort((a, b) => a.Start.CompareTo(b.Start));
                        for (var i = 0; i < sets.Count; i++)
                        {
                            var end = i + 1 < sets.Count ? sets[i + 1].Start : sets[i].Start + 10.0;
                            if (end <= sets[i].Start + 0.001)
                                end = sets[i].Start + 10.0;
                            sets[i].End = end;
                        }

                        var name = fileBase;
                        var label = !string.IsNullOrEmpty(lang.Alt) ? lang.Alt : lang.Id;
                        if (!string.IsNullOrEmpty(label))
                            name = fileBase + " (" + label + ")";

                        result.Add(new VobSubTrack
                        {
                            Language = lang.Id ?? string.Empty,
                            Name = name,
                            Sets = sets
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning($"[KuruPlayer] VobSub read '{Path.GetFileName(subPath)}' failed: {ex.Message}");
            }

            return result;
        }

        private static long NextPosition(List<long> positions, long current, long fileLength)
        {
            var lo = 0;
            var hi = positions.Count - 1;
            var best = -1;
            while (lo <= hi)
            {
                var mid = (lo + hi) / 2;
                if (positions[mid] <= current)
                {
                    lo = mid + 1;
                }
                else
                {
                    best = mid;
                    hi = mid - 1;
                }
            }

            var next = best >= 0 ? positions[best] : fileLength;
            if (next <= current)
                next = Math.Min(fileLength, current + 65536);
            if (next - current > 256 * 1024)
                next = current + 256 * 1024;
            return next;
        }

        private static void ParseIndex(string idxPath, out List<Language> languages,
            out int width, out int height, out int defaultIndex)
        {
            languages = new List<Language>();
            width = 720;
            height = 576;
            defaultIndex = 0;

            var text = EncodingDetector.DecodeFileName(File.ReadAllBytes(idxPath))
                .Replace("\r\n", "\n").Replace('\r', '\n');
            Language current = null;
            int[] globalPalette = null;

            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#')
                    continue;

                if (line.StartsWith("size:", StringComparison.OrdinalIgnoreCase))
                {
                    var value = line.Substring("size:".Length).Trim();
                    var sep = value.IndexOf('x');
                    if (sep > 0 &&
                        int.TryParse(value.Substring(0, sep).Trim(), NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out var w) &&
                        int.TryParse(value.Substring(sep + 1).Trim(), NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out var h) &&
                        w > 0 && h > 0)
                    {
                        width = w;
                        height = h;
                    }
                    continue;
                }

                if (line.StartsWith("langidx:", StringComparison.OrdinalIgnoreCase))
                {
                    int.TryParse(line.Substring("langidx:".Length).Trim(), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out defaultIndex);
                    continue;
                }

                if (line.StartsWith("palette:", StringComparison.OrdinalIgnoreCase))
                {
                    var palette = ParsePalette(line.Substring("palette:".Length));
                    if (palette == null)
                        continue;
                    if (current == null)
                        globalPalette = palette;
                    else
                        current.Palette = palette;
                    continue;
                }

                if (line.StartsWith("id:", StringComparison.OrdinalIgnoreCase))
                {
                    current = new Language { Palette = globalPalette };
                    // id: en, index: 0
                    var body = line.Substring("id:".Length);
                    var comma = body.IndexOf(',');
                    var idPart = (comma >= 0 ? body.Substring(0, comma) : body).Trim();
                    current.Id = idPart;

                    var indexAt = body.IndexOf("index:", StringComparison.OrdinalIgnoreCase);
                    if (indexAt >= 0)
                    {
                        var indexPart = body.Substring(indexAt + "index:".Length).Trim();
                        int.TryParse(indexPart, NumberStyles.Integer, CultureInfo.InvariantCulture,
                            out current.StreamIndex);
                    }
                    else
                    {
                        current.StreamIndex = languages.Count;
                    }

                    languages.Add(current);
                    continue;
                }

                if (line.StartsWith("alt:", StringComparison.OrdinalIgnoreCase))
                {
                    if (current != null)
                        current.Alt = line.Substring("alt:".Length).Trim();
                    continue;
                }

                if (line.StartsWith("timestamp:", StringComparison.OrdinalIgnoreCase))
                {
                    var body = line.Substring("timestamp:".Length).Trim();
                    var comma = body.IndexOf(',');
                    if (comma <= 0)
                        continue;
                    var timePart = body.Substring(0, comma).Trim();
                    var rest = body.Substring(comma + 1).Trim();
                    var fpAt = rest.IndexOf("filepos:", StringComparison.OrdinalIgnoreCase);
                    if (fpAt < 0)
                        continue;
                    var fpText = rest.Substring(fpAt + "filepos:".Length).Trim();

                    if (!TryParseTimestamp(timePart, out var time))
                        continue;
                    if (!long.TryParse(fpText, NumberStyles.HexNumber, CultureInfo.InvariantCulture,
                            out var filePos))
                        continue;

                    if (current == null)
                    {
                        current = new Language { Palette = globalPalette };
                        languages.Add(current);
                    }

                    current.Entries.Add(new Entry
                    {
                        Time = time,
                        FilePos = filePos,
                        StreamIndex = current.StreamIndex
                    });
                }
            }

            if (defaultIndex < 0 || defaultIndex >= languages.Count)
                defaultIndex = 0;
        }

        private static int[] ParsePalette(string value)
        {
            var parts = value.Split(new[] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries);
            var palette = new int[16];
            var count = Math.Min(16, parts.Length);
            for (var i = 0; i < count; i++)
            {
                var token = parts[i].Trim();
                if (!int.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
                    rgb = 0xFFFFFF;
                palette[i] = rgb & 0xFFFFFF;
            }
            return palette;
        }

        private static bool TryParseTimestamp(string text, out double seconds)
        {
            seconds = 0;
            var parts = text.Split(':');
            if (parts.Length < 3)
                return false;
            if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var h) ||
                !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) ||
                !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var s))
                return false;

            var ms = 0;
            if (parts.Length >= 4)
                int.TryParse(parts[3].PadRight(3, '0').Substring(0, 3), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out ms);

            seconds = h * 3600.0 + m * 60.0 + s + ms / 1000.0;
            return true;
        }

        private static byte[] ReadSpu(FileStream fs, long start, long end, int streamIndex)
        {
            if (end <= start || start < 0 || start >= fs.Length)
                return null;

            var length = (int)Math.Min(end - start, 512 * 1024);
            var data = new byte[length];
            fs.Position = start;
            var read = 0;
            while (read < length)
            {
                var n = fs.Read(data, read, length - read);
                if (n <= 0)
                    break;
                read += n;
            }
            if (read <= 0)
                return null;

            var spu = new MemoryStream();
            var pos = 0;

            while (pos + 4 <= read)
            {
                // Find the next 00 00 01 xx start code.
                var found = false;
                while (pos + 4 <= read)
                {
                    if (data[pos] == 0 && data[pos + 1] == 0 && data[pos + 2] == 1)
                    {
                        found = true;
                        break;
                    }
                    pos++;
                }
                if (!found)
                    break;

                var code = data[pos + 3];
                if (code == 0xBA)
                {
                    // MPEG-2 pack header: 14 bytes + stuffing; MPEG-1: 12 bytes.
                    var next = pos + 12;
                    if (pos + 14 <= read && (data[pos + 4] & 0xC0) == 0x40)
                        next = pos + 14 + (data[pos + 13] & 0x07);
                    pos = Math.Max(pos + 4, next);
                    continue;
                }

                if (code == 0xBD)
                {
                    if (pos + 6 > read)
                        break;
                    var pesLen = (data[pos + 4] << 8) | data[pos + 5];
                    var pesEnd = pesLen > 0 ? Math.Min(read, pos + 6 + pesLen) : read;
                    var header = pos + 6;

                    if (header + 3 <= pesEnd && (data[header] & 0xC0) == 0x80)
                    {
                        var headerLen = data[header + 2];
                        var payload = header + 3 + headerLen;
                        if (payload < pesEnd)
                        {
                            var subId = data[payload] & 0xFF;
                            if ((subId & 0xE0) == 0x20 && (subId & 0x1F) == streamIndex)
                            {
                                var copyLen = pesEnd - (payload + 1);
                                if (copyLen > 0)
                                    spu.Write(data, payload + 1, copyLen);
                            }
                        }
                    }
                    else if (header + 1 <= pesEnd)
                    {
                        // MPEG-1 PES: skip stuffing then PTS/DTS.
                        var p = header;
                        while (p < pesEnd && data[p] == 0xFF)
                            p++;
                        if (p < pesEnd)
                        {
                            var flags = data[p++];
                            if ((flags & 0xC0) == 0x40)
                                p += 2;
                            if ((flags & 0x20) != 0)
                                p += 4;
                            if ((flags & 0x10) != 0)
                                p += 5;
                            if (p < pesEnd && (data[p] & 0xE0) == 0x20)
                            {
                                var subId = data[p] & 0xFF;
                                if ((subId & 0x1F) == streamIndex)
                                {
                                    var copyLen = pesEnd - (p + 1);
                                    if (copyLen > 0)
                                        spu.Write(data, p + 1, copyLen);
                                }
                            }
                        }
                    }

                    pos = Math.Max(pos + 4, pesEnd);
                    continue;
                }

                if (code == 0xB9)
                    break;

                if (pos + 6 <= read && (code == 0xBB || code == 0xBE || code == 0xBF ||
                                        code == 0xBC || code == 0xFD))
                {
                    var len = (data[pos + 4] << 8) | data[pos + 5];
                    pos = Math.Max(pos + 4, pos + 6 + len);
                    continue;
                }

                pos += 4;
            }

            return spu.Length > 0 ? spu.ToArray() : null;
        }

        private static int Be16(byte[] data, int offset)
        {
            if (offset < 0 || offset + 1 >= data.Length)
                return 0;
            return (data[offset] << 8) | data[offset + 1];
        }

        private static void DecodeSpu(byte[] spu, int[] indexPalette, PgsDisplaySet set)
        {
            var cmdPos = Be16(spu, 2);
            if (cmdPos <= 0 || cmdPos + 4 > spu.Length)
                return;

            var guard = 0;
            while (cmdPos > 0 && cmdPos + 4 <= spu.Length && guard++ < 1024)
            {
                var nextCmdPos = Be16(spu, cmdPos + 2);
                var pos = cmdPos + 4;
                int offset1 = -1, offset2 = -1;
                int x1 = 0, y1 = 0, x2 = 0, y2 = 0;
                var colormap = new byte[] { 0, 1, 2, 3 };
                var alpha = new byte[] { 0x0F, 0x0F, 0x0F, 0x0F };

                while (pos < spu.Length)
                {
                    var cmd = spu[pos++];
                    if (cmd == 0xFF)
                        break;
                    if (cmd == 0x00 || cmd == 0x01 || cmd == 0x02)
                        continue;
                    if (cmd == 0x03)
                    {
                        if (pos + 2 > spu.Length)
                            break;
                        colormap[3] = (byte)(spu[pos] >> 4);
                        colormap[2] = (byte)(spu[pos] & 0x0F);
                        colormap[1] = (byte)(spu[pos + 1] >> 4);
                        colormap[0] = (byte)(spu[pos + 1] & 0x0F);
                        pos += 2;
                        continue;
                    }
                    if (cmd == 0x04)
                    {
                        if (pos + 2 > spu.Length)
                            break;
                        alpha[3] = (byte)(spu[pos] >> 4);
                        alpha[2] = (byte)(spu[pos] & 0x0F);
                        alpha[1] = (byte)(spu[pos + 1] >> 4);
                        alpha[0] = (byte)(spu[pos + 1] & 0x0F);
                        pos += 2;
                        continue;
                    }
                    if (cmd == 0x05 || cmd == 0x85)
                    {
                        if (pos + 6 > spu.Length)
                            break;
                        x1 = (spu[pos] << 4) | (spu[pos + 1] >> 4);
                        x2 = ((spu[pos + 1] & 0x0F) << 8) | spu[pos + 2];
                        y1 = (spu[pos + 3] << 4) | (spu[pos + 4] >> 4);
                        y2 = ((spu[pos + 4] & 0x0F) << 8) | spu[pos + 5];
                        pos += 6;
                        continue;
                    }
                    if (cmd == 0x06)
                    {
                        if (pos + 4 > spu.Length)
                            break;
                        offset1 = Be16(spu, pos);
                        offset2 = Be16(spu, pos + 2);
                        pos += 4;
                        continue;
                    }
                    if (cmd == 0x86)
                    {
                        if (pos + 8 > spu.Length)
                            break;
                        offset1 = (int)(((uint)spu[pos] << 24) | ((uint)spu[pos + 1] << 16) |
                                        ((uint)spu[pos + 2] << 8) | spu[pos + 3]);
                        offset2 = (int)(((uint)spu[pos + 4] << 24) | ((uint)spu[pos + 5] << 16) |
                                        ((uint)spu[pos + 6] << 8) | spu[pos + 7]);
                        pos += 8;
                        continue;
                    }
                    if (cmd == 0x83)
                    {
                        pos += 768;
                        if (pos > spu.Length)
                            break;
                        continue;
                    }
                    if (cmd == 0x84)
                    {
                        pos += 256;
                        if (pos > spu.Length)
                            break;
                        continue;
                    }

                    break;
                }

                if (offset1 >= 0 && offset2 >= 0 && offset1 < spu.Length && offset2 < spu.Length)
                {
                    var w = x2 - x1 + 1;
                    var h = y2 - y1 + 1;
                    if (w > 0 && h > 1 && w <= 4096 && h <= 4096 && set.Objects.Count == 0)
                    {
                        var bitmap = new byte[w * h];
                        var topOk = DecodeRle(bitmap, w, 0, (h + 1) / 2, spu, offset1);
                        var bottomOk = DecodeRle(bitmap, w, 1, h / 2, spu, offset2);
                        if (topOk || bottomOk)
                        {
                            var rgba = new byte[w * h * 4];
                            var colors = new int[4];
                            for (var c = 0; c < 4; c++)
                            {
                                var rgb = indexPalette != null && colormap[c] < indexPalette.Length
                                    ? indexPalette[colormap[c]]
                                    : 0xFFFFFF;
                                var a = Math.Min(255, alpha[c] * 17);
                                colors[c] = (a << 24) | (rgb & 0xFFFFFF);
                            }

                            for (var row = 0; row < h; row++)
                            {
                                // PGS textures are bottom-up; flip the scanned
                                // rows so the shared overlay UVs show them upright.
                                var dstRow = h - 1 - row;
                                var srcBase = row * w;
                                var dstBase = dstRow * w * 4;
                                for (var x = 0; x < w; x++)
                                {
                                    var c = bitmap[srcBase + x] & 3;
                                    var packed = colors[c];
                                    var o = dstBase + x * 4;
                                    rgba[o] = (byte)((packed >> 16) & 0xFF);
                                    rgba[o + 1] = (byte)((packed >> 8) & 0xFF);
                                    rgba[o + 2] = (byte)(packed & 0xFF);
                                    rgba[o + 3] = (byte)((packed >> 24) & 0xFF);
                                }
                            }

                            set.Objects.Add(new PgsPlacedObject
                            {
                                Object = new PgsObject
                                {
                                    Width = w,
                                    Height = h,
                                    Rgba = rgba
                                },
                                X = x1,
                                Y = y1,
                                Palette = null
                            });
                        }
                    }
                }

                if (nextCmdPos <= cmdPos || nextCmdPos >= spu.Length)
                    break;
                cmdPos = nextCmdPos;
            }
        }

        /// <summary>
        /// Decodes one field of 2-bit nibble RLE rows. Rows alternate between
        /// the two fields (rowStart 0 = odd rows, 1 = even rows).
        /// </summary>
        private static bool DecodeRle(byte[] bitmap, int width, int rowStart, int rowCount,
            byte[] data, int start)
        {
            if (rowCount <= 0 || start < 0 || start >= data.Length)
                return false;

            long bitPos = (long)start * 8;
            var totalBits = (long)data.Length * 8;
            var wrote = false;

            for (var row = 0; row < rowCount; row++)
            {
                int x = 0;
                var targetRow = rowStart + row * 2;
                if (targetRow >= 0 && targetRow * width < bitmap.Length)
                    wrote = true;

                while (x < width)
                {
                    if (bitPos + 4 > totalBits)
                        return wrote;

                    var v = 0;
                    for (var t = 1; v < t && t <= 0x40; t <<= 2)
                    {
                        if (bitPos + 4 > totalBits)
                            return wrote;
                        v = (v << 4) | ReadNibble(data, ref bitPos);
                    }

                    var color = v & 3;
                    var len = v < 4 ? int.MaxValue : (v >> 2);
                    if (len != int.MaxValue && len > width - x)
                        return wrote;
                    if (len > width - x)
                        len = width - x;

                    var rowOffset = targetRow * width;
                    if (rowOffset >= 0 && rowOffset + x + len <= bitmap.Length)
                    {
                        for (var i = 0; i < len; i++)
                            bitmap[rowOffset + x + i] = (byte)color;
                    }
                    x += len;
                }

                // Each field row starts on a byte boundary.
                bitPos = (bitPos + 7) & ~7L;
            }

            return wrote;
        }

        private static int ReadNibble(byte[] data, ref long bitPos)
        {
            var index = (int)(bitPos >> 3);
            var shift = (int)(bitPos & 7);
            bitPos += 4;
            if (index < 0 || index >= data.Length)
                return 0;
            var b = data[index];
            return shift == 0 ? (b >> 4) & 0x0F : b & 0x0F;
        }
    }
}
