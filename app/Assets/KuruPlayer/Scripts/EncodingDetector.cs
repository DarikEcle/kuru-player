using System;
using System.Text;
using UnityEngine;

namespace KuruPlayer
{
    /// <summary>
    /// Best-effort encoding repair for file names that come back as mojibake
    /// ("квадратики"). Tries strict UTF-8 first, then a built-in Windows-1251
    /// table (netstandard/IL2CPP has no codepage providers, so
    /// Encoding.GetEncoding(1251) throws there), then raw Latin-1 bytes.
    /// <see cref="FixGarbledName"/> is idempotent: a string that already
    /// contains real Unicode (Cyrillic) or pure ASCII is returned untouched,
    /// so wiring it into listings can never corrupt correct names.
    /// </summary>
    public static class EncodingDetector
    {
        // Windows-1251 upper half (bytes 0x80..0xFF). Undefined 0x98 maps to
        // its C1 control code point so garbage bytes stay detectable.
        private const string Cp1251Upper =
            "\u0402\u0403\u201A\u0453\u201E\u2026\u2020\u2021\u20AC\u2030\u0409\u2039\u040A\u040C\u040B\u040F" +
            "\u0452\u2018\u2019\u201C\u201D\u2022\u2013\u2014\u0098\u2122\u0459\u203A\u045A\u045C\u045B\u040F" +
            "\u00A0\u040E\u045E\u0408\u00A4\u0490\u00A6\u00A7\u0401\u00A9\u0404\u00AB\u00AC\u00AD\u00AE\u0407" +
            "\u00B0\u00B1\u0406\u0456\u0491\u00B5\u00B6\u00B7\u0451\u2116\u0454\u00BB\u0458\u0405\u0455\u0457" +
            "\u0410\u0411\u0412\u0413\u0414\u0415\u0416\u0417\u0418\u0419\u041A\u041B\u041C\u041D\u041E\u041F" +
            "\u0420\u0421\u0422\u0423\u0424\u0425\u0426\u0427\u0428\u0429\u042A\u042B\u042C\u042D\u042E\u042F" +
            "\u0430\u0431\u0432\u0433\u0434\u0435\u0436\u0437\u0438\u0439\u043A\u043B\u043C\u043D\u043E\u043F" +
            "\u0440\u0441\u0442\u0443\u0444\u0445\u0446\u0447\u0448\u0449\u044A\u044B\u044C\u044D\u044E\u044F";

        /// <summary>
        /// Decodes raw bytes as UTF-8 when they are strictly valid, otherwise
        /// as Windows-1251, otherwise as Latin-1 (never throws, never empty).
        /// </summary>
        public static string DecodeFileName(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
                return "";

            var utf8 = Encoding.UTF8.GetString(bytes);
            if (IsValidUtf8(bytes) && !ContainsReplacementChars(utf8))
                return utf8;

            var sb = new StringBuilder(bytes.Length);
            foreach (var b in bytes)
                sb.Append(b < 0x80 ? (char)b : Cp1251Upper[b - 0x80]);
            var cp1251 = sb.ToString();
            if (!ContainsReplacementChars(cp1251))
                return cp1251;

            var latin = new char[bytes.Length];
            for (var i = 0; i < bytes.Length; i++)
                latin[i] = (char)bytes[i];
            return new string(latin);
        }

        private static bool IsValidUtf8(byte[] bytes)
        {
            var i = 0;
            while (i < bytes.Length)
            {
                if (bytes[i] <= 0x7F) { i++; continue; }
                if (bytes[i] >= 0xC2 && bytes[i] <= 0xDF)
                {
                    if (i + 1 >= bytes.Length || (bytes[i + 1] & 0xC0) != 0x80) return false;
                    i += 2;
                }
                else if (bytes[i] >= 0xE0 && bytes[i] <= 0xEF)
                {
                    if (i + 2 >= bytes.Length || (bytes[i + 1] & 0xC0) != 0x80 || (bytes[i + 2] & 0xC0) != 0x80)
                        return false;
                    i += 3;
                }
                else if (bytes[i] >= 0xF0 && bytes[i] <= 0xF4)
                {
                    if (i + 3 >= bytes.Length || (bytes[i + 1] & 0xC0) != 0x80 ||
                        (bytes[i + 2] & 0xC0) != 0x80 || (bytes[i + 3] & 0xC0) != 0x80)
                        return false;
                    i += 4;
                }
                else
                {
                    return false;
                }
            }
            return true;
        }

        private static bool ContainsReplacementChars(string s)
        {
            return s.Contains('\uFFFD');
        }

        /// <summary>
        /// Repairs a name that was decoded as Latin-1 instead of UTF-8
        /// ("ÐŸÑ€Ð¸Ð²ÐµÑ‚" -> "Привет"). Strings containing code points above
        /// Latin-1 (real Cyrillic and other Unicode) and pure ASCII names are
        /// returned unchanged.
        /// </summary>
        public static string FixGarbledName(string garbled)
        {
            if (string.IsNullOrEmpty(garbled))
                return garbled;

            var hasHighByte = false;
            foreach (var ch in garbled)
            {
                if (ch > 0xFF)
                    return garbled;   // already proper Unicode, do not re-encode
                if (ch >= 0x80)
                    hasHighByte = true;
            }

            if (!hasHighByte)
                return garbled;   // pure ASCII, nothing to repair

            var bytes = new byte[garbled.Length];
            for (var i = 0; i < garbled.Length; i++)
                bytes[i] = (byte)garbled[i];

            var utf8 = Encoding.UTF8.GetString(bytes);
            if (!ContainsReplacementChars(utf8) && utf8 != garbled)
                return utf8;

            return garbled;
        }
    }
}
