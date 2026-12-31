using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace KuruPlayer
{
    /// <summary>One entry found by the vault scanner.</summary>
    public sealed class VaultEntry
    {
        public string Path;
        /// <summary>Decrypted original name, empty while the file is locked.</summary>
        public string Name;
        public long SizeBytes;

        public bool Locked => string.IsNullOrEmpty(Name);
    }

    /// <summary>
    /// JNI wrapper around AmbientVault.java. Fails soft: in the editor or on a
    /// build without the plugin every call reports "unavailable" and the UI
    /// stays on its normal path.
    /// </summary>
    public static class VaultBridge
    {
        public static bool IsAvailable { get; private set; }
        public static string LastError { get; private set; } = string.Empty;

        private static AndroidJavaClass _vault;

        static VaultBridge()
        {
            if (Application.platform != RuntimePlatform.Android || Application.isEditor)
                return;

            try
            {
                _vault = new AndroidJavaClass("AmbientVault");
                IsAvailable = _vault != null;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Debug.LogWarning($"[KuruPlayer] vault bridge unavailable: {ex.Message}");
            }
        }

        public static bool HasAllFilesAccess()
        {
            if (!IsAvailable)
                return false;

            try
            {
                return _vault.CallStatic<bool>("hasAllFilesAccess");
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
        }

        public static bool RequestAccess()
        {
            if (!IsAvailable)
                return false;

            try
            {
                return _vault.CallStatic<bool>("requestAllFilesAccess");
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
        }

        public static string Scan(string folder, string codesCsv)
        {
            if (!IsAvailable || string.IsNullOrEmpty(folder))
                return string.Empty;

            try
            {
                var codes = codesCsv ?? string.Empty;
                _vault.CallStatic("setSessionCodesCsv", codes);
                return _vault.CallStatic<string>("scanWithNames", folder, codes);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return string.Empty;
            }
        }

        public static string HeaderContentUri(string path)
        {
            // Unity's Android player opens http(s) as seekable media; it does
            // not pass ContentProvider URIs through to MediaExtractor here.
            // AmbientVaultStream serves random ranges from the original vault
            // file on loopback, with no copy, source path or code in the URL.
            if (!IsAvailable || string.IsNullOrEmpty(path))
                return string.Empty;

            try
            {
                var codes = VaultSession.CodesCsv;
                _vault.CallStatic("setSessionCodesCsv", codes);
                var code = _vault.CallStatic<string>("codeForPath", path, codes);

                if (string.IsNullOrEmpty(code))
                    return string.Empty;

                return _vault.CallStatic<string>("streamUrl", path, code);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return string.Empty;
            }
        }

        public static string StartEncrypt(string path, string destinationFolder, string code,
            bool fullEncryption)
        {
            if (!IsAvailable)
                return "unavailable";

            try
            {
                return _vault.CallStatic<string>("startEncrypt", path, destinationFolder, code,
                    fullEncryption);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return "error";
            }
        }

        public static string StartDecrypt(string path, string code, string destinationFolder,
            bool deleteSource)
        {
            if (!IsAvailable)
                return "unavailable";

            try
            {
                return _vault.CallStatic<string>("startDecrypt", path, code, destinationFolder,
                    deleteSource);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return "error";
            }
        }

        /// <summary>Which remembered code opens this vault file; empty if none.</summary>
        public static string CodeFor(string path)
        {
            if (!IsAvailable || string.IsNullOrEmpty(path))
                return string.Empty;

            try
            {
                var codes = VaultSession.CodesCsv;
                _vault.CallStatic("setSessionCodesCsv", codes);
                return _vault.CallStatic<string>("codeForPath", path, codes);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return string.Empty;
            }
        }

        /// <summary>state|progress|message (message may carry extra fields).</summary>
        public static string JobStatus()
        {
            if (!IsAvailable)
                return "idle\u001f0\u001fnone";

            try
            {
                return _vault.CallStatic<string>("jobStatus");
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return "idle\u001f0\u001fnone";
            }
        }

        public static bool IsRunning()
        {
            if (!IsAvailable)
                return false;

            try
            {
                return _vault.CallStatic<bool>("isRunning");
            }
            catch
            {
                return false;
            }
        }

        public static void Cancel()
        {
            if (!IsAvailable)
                return;

            try
            {
                _vault.CallStatic("cancelJob");
            }
            catch
            {
                // Nothing to cancel.
            }
        }
    }

    /// <summary>
    /// Session state for the 4-digit vault codes. Codes live in memory only:
    /// closing the app re-locks every file unless it was fully decrypted.
    /// </summary>
    public static class VaultSession
    {
        private static readonly List<string> Codes = new List<string>();

        public static string TempFolder =>
            Path.Combine(Application.persistentDataPath, "vault-temp");

        public static bool AnyUnlocked => Codes.Count > 0;

        public static string CodesCsv => string.Join(",", Codes);

        public static bool IsCode(string value)
        {
            if (value == null || value.Length != 4)
                return false;

            return value.All(c => c >= '0' && c <= '9');
        }

        public static bool IsUnlocked(string code) => Codes.Contains(code);

        /// <summary>The session code that opens a specific vault file.</summary>
        public static string CodeFor(string path) => VaultBridge.CodeFor(path);

        /// <summary>
        /// Adds a code and returns how many files it opened in the given
        /// folder. A code that matches nothing is still kept for the session
        /// because it may belong to another folder or drive.
        /// </summary>
        public static int Unlock(string code, string folder)
        {
            if (!IsCode(code))
                return -1;

            var before = List(folder);

            if (!Codes.Contains(code))
                Codes.Add(code);

            var after = List(folder);

            var newly = after.Count(entry => !entry.Locked) - before.Count(entry => !entry.Locked);
            return Mathf.Max(0, newly);
        }

        public static void ForgetAll()
        {
            Codes.Clear();
        }

        /// <summary>Vault files inside a folder, locked and unlocked alike.</summary>
        public static List<VaultEntry> List(string folder)
        {
            var result = new List<VaultEntry>();

            if (string.IsNullOrEmpty(folder) || !VaultBridge.IsAvailable)
                return result;

            try
            {
                var files = Directory.GetFiles(folder, "*.a180");
                var headerFiles = Directory.GetFiles(folder, "*.a180h");

                if (files.Length == 0 && headerFiles.Length == 0)
                    return result;
            }
            catch
            {
                return result;
            }

            var raw = VaultBridge.Scan(folder, CodesCsv);

            if (string.IsNullOrEmpty(raw))
                return result;

            foreach (var record in raw.Split('\u001e'))
            {
                if (string.IsNullOrEmpty(record))
                    continue;

                var fields = record.Split('\u001f');

                if (fields.Length < 4)
                    continue;

                long.TryParse(fields[3], out var size);

                result.Add(new VaultEntry
                {
                    Path = fields[0],
                    Name = fields[2],
                    SizeBytes = size
                });
            }

            return result;
        }

        public static void Invalidate()
        {
            // Listing is not cached; kept for callers that want to signal a
            // refresh after a job without knowing the folder.
        }

        /// <summary>Removes decrypted copies left by a previous session.</summary>
        public static void CleanTemp()
        {
            try
            {
                if (!Directory.Exists(TempFolder))
                    return;

                foreach (var file in Directory.GetFiles(TempFolder))
                {
                    try
                    {
                        File.Delete(file);
                    }
                    catch
                    {
                        // A file still open by the player; the next launch retries.
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[KuruPlayer] could not clean the vault temp folder: {ex.Message}");
            }
        }

        public static bool IsTempPath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;

            return path.StartsWith(TempFolder, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Folders the vault may write to. Everything under the app's own
        /// Android/data tree and the Android system tree is refused: those are
        /// either invisible to other apps or unsafe to rewrite.
        /// </summary>
        public static bool IsSafeDestination(string folder)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                return false;

            var full = folder.Replace('\\', '/');

            if (full.IndexOf("/Android/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                full.EndsWith("/Android", StringComparison.OrdinalIgnoreCase))
                return false;

            if (full.StartsWith("/data/", StringComparison.OrdinalIgnoreCase) ||
                full.StartsWith("/system", StringComparison.OrdinalIgnoreCase))
                return false;

            return MediaLibrary.IsInsideStorage(folder);
        }
    }
}
