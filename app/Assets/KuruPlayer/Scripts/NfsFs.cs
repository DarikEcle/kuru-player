using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace KuruPlayer
{
    /// <summary>
    /// NFS v3 exports (ONC RPC / XDR client in AmbientNfs.java) inside the
    /// same browser. Paths look like nfs://host/export/folder; a bare
    /// nfs://host lists the exports announced by the server's mountd.
    /// Credentials are reduced to uid/gid and kept session-only.
    /// </summary>
    public static class NfsFs
    {
        public const string Scheme = "nfs://";

        /// <summary>AUTH_SYS uid/gid sent to the NFS server (default root / anonymous).</summary>
        public static string Uid = "0";
        public static string Gid = "0";

        [Serializable]
        public sealed class NfsDevice
        {
            public string Name;
            public string Host;
            public string Address;
            public int Port = 2049;
        }

        [Serializable]
        public sealed class NfsDeviceJson
        {
            public string name = "";
            public string host = "";
            public string address = "";
            public int port = 2049;
        }

        [Serializable]
        public sealed class NfsDevicesReply
        {
            public bool ok;
            public string error = "";
            public string hint = "";
            public List<NfsDeviceJson> devices = new List<NfsDeviceJson>();
        }

        [Serializable]
        public sealed class NfsEntryJson
        {
            public string name = "";
            public bool isDirectory;
            public long size;
        }

        [Serializable]
        public sealed class NfsListReply
        {
            public bool ok;
            public string error = "";
            public string export = "";
            public List<NfsEntryJson> entries = new List<NfsEntryJson>();
        }

        [Serializable]
        public sealed class NfsResult
        {
            public bool ok;
            public string error = "";
        }

        [Serializable]
        public sealed class NfsExportsReply
        {
            public bool ok;
            public string error = "";
            public string hint = "";
            public List<string> exports = new List<string>();
        }

        private static readonly object BridgeLock = new object();
        private static AndroidJavaClass _cls;
        private static string _lastError = "";

        public static string LastError => _lastError;

        public static bool Supported =>
#if UNITY_ANDROID
            Application.platform == RuntimePlatform.Android
#else
            false
#endif
            ;

        public static bool IsNfs(string path) =>
            !string.IsNullOrEmpty(path) && path.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Resolves the Java bridge on the Unity main thread before NFS work is
        /// handed to a worker thread (see SmbFs.Prepare).
        /// </summary>
        public static void Prepare()
        {
            if (!Supported) return;
            try { Bridge(); }
            catch (Exception ex) { _lastError = ex.ToString(); }
        }

        private static AndroidJavaClass Bridge()
        {
            var existing = _cls;
            if (existing != null) return existing;
            lock (BridgeLock)
            {
                if (_cls != null) return _cls;
                var created = new AndroidJavaClass("AmbientNfs");
                if (created.GetRawClass() == IntPtr.Zero)
                {
                    created.Dispose();
                    throw new InvalidOperationException("NFS bridge class is unavailable");
                }
                _cls = created;
                return _cls;
            }
        }

        // ------------------------------------------------------------ parsing
        // nfs://host                -> host root (exports list), absPath = ""
        // nfs://host/export/sub/... -> absPath = "/export/sub/..."
        public static bool TryParse(string nfsPath, out string host, out string absPath, out string error)
        {
            host = absPath = error = "";
            if (!IsNfs(nfsPath)) { error = "Not an NFS path"; return false; }

            var rest = nfsPath.Substring(Scheme.Length).Replace('\\', '/');
            while (rest.IndexOf("//", StringComparison.Ordinal) >= 0)
                rest = rest.Replace("//", "/");
            rest = rest.TrimStart('/');
            if (rest.Length == 0) { error = "NFS host is required"; return false; }

            var slash = rest.IndexOf('/');
            if (slash < 0)
            {
                host = rest;
                absPath = "";
                return true;
            }

            host = rest.Substring(0, slash);
            var tail = rest.Substring(slash + 1).Trim('/');
            absPath = tail.Length == 0 ? "" : "/" + tail;
            return host.Length > 0;
        }

        public static bool IsHostRoot(string nfsPath)
        {
            return TryParse(nfsPath, out _, out var abs, out _) && abs.Length == 0;
        }

        public static string Build(string host, string absPath)
        {
            var h = (host ?? "").Trim().Trim('/');
            if (h.Length == 0) return Scheme;
            var p = (absPath ?? "").Replace('\\', '/').Trim();
            while (p.IndexOf("//", StringComparison.Ordinal) >= 0)
                p = p.Replace("//", "/");
            if (p.Length > 0 && !p.StartsWith("/", StringComparison.Ordinal)) p = "/" + p;
            p = p.TrimEnd('/');
            return Scheme + h + p;
        }

        public static string NormalizeDir(string path)
        {
            var p = (path ?? "").Trim();
            if (p.Length == 0) return "";
            if (!IsNfs(p))
            {
                p = p.Replace('\\', '/');
                return p.TrimEnd('/');
            }

            var rest = p.Substring(Scheme.Length).Replace('\\', '/');
            while (rest.IndexOf("//", StringComparison.Ordinal) >= 0)
                rest = rest.Replace("//", "/");
            rest = rest.TrimStart('/');
            var slash = rest.IndexOf('/');
            var host = slash < 0 ? rest : rest.Substring(0, slash);
            var tail = slash < 0 ? "" : rest.Substring(slash);
            return Scheme + host + tail.TrimEnd('/');
        }

        /// <summary>
        /// Accepts nfs://host/export/..., host:/export/..., \\host\export\...
        /// and a bare host (or host/export).
        /// </summary>
        public static string ConvertToNfs(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var p = raw.Trim();
            if (IsNfs(p)) return NormalizeDir(p);
            if (p.StartsWith("\\\\", StringComparison.Ordinal) || p.StartsWith("//", StringComparison.Ordinal))
                return NormalizeDir(Scheme + p.TrimStart('\\', '/'));
            var colon = p.IndexOf(':');
            var slash = p.IndexOf('/');
            if (colon > 0 && (slash < 0 || colon < slash))
            {
                var host = p.Substring(0, colon);
                var tail = p.Substring(colon + 1).TrimStart('/');
                return NormalizeDir(Scheme + host + (tail.Length > 0 ? "/" + tail : ""));
            }
            return NormalizeDir(Scheme + p.TrimStart('/'));
        }

        public static string ParentOf(string path)
        {
            var p = NormalizeDir(path);
            if (!TryParse(p, out var host, out var abs, out _)) return p;
            if (abs.Length == 0) return Build(host, "");
            var slash = abs.LastIndexOf('/');
            var parent = slash <= 0 ? "" : abs.Substring(0, slash);
            return Build(host, parent);
        }

        /// <summary>Directory holding a file; never climbs above the host root.</summary>
        public static string DirOf(string path)
        {
            if (!TryParse(path ?? "", out var host, out var abs, out _)) return "";
            var slash = abs.LastIndexOf('/');
            var parent = slash <= 0 ? "" : abs.Substring(0, slash);
            return Build(host, parent);
        }

        // ------------------------------------------------------------ queries
        public static List<string> ListDirectories(string nfsPath)
        {
            var result = new List<string>();
            if (!Supported) return result;
            _lastError = "";

            var normalized = NormalizeDir(nfsPath);
            if (!TryParse(normalized, out var host, out var abs, out var err))
            { _lastError = err; return result; }

            if (abs.Length == 0)
            {
                // Host root: list the exports announced by mountd.
                var exports = ProbeExports(host);
                foreach (var export in exports)
                    result.Add(Build(host, export));
                result.Sort(StringComparer.OrdinalIgnoreCase);
                return result;
            }

            string json;
            try
            {
                json = Bridge().CallStatic<string>("list", host, abs, Uid ?? "0", Gid ?? "0");
            }
            catch (Exception ex) { _lastError = ex.Message; return result; }

            var reply = ParseReply(json);
            if (!reply.ok) { _lastError = reply.error; return result; }

            var basePath = Build(host, abs);
            foreach (var e in reply.entries)
            {
                if (e == null || !e.isDirectory) continue;
                if (e.name == "." || e.name == "..") continue;
                result.Add(basePath + "/" + EncodingDetector.FixGarbledName(e.name));
            }
            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        public static List<MediaItem> ListVideos(string nfsPath)
        {
            var result = new List<MediaItem>();
            if (!Supported) return result;
            _lastError = "";

            var normalized = NormalizeDir(nfsPath);
            if (!TryParse(normalized, out var host, out var abs, out var err))
            { _lastError = err; return result; }
            if (abs.Length == 0) return result;

            string json;
            try
            {
                json = Bridge().CallStatic<string>("list", host, abs, Uid ?? "0", Gid ?? "0");
            }
            catch (Exception ex) { _lastError = ex.ToString(); return result; }

            var reply = ParseReply(json);
            if (!reply.ok) { _lastError = reply.error; return result; }

            var basePath = Build(host, abs);
            foreach (var e in reply.entries)
            {
                if (e == null || e.isDirectory) continue;
                var name = EncodingDetector.FixGarbledName(e.name);
                if (!MediaLibrary.IsListedMediaPath(name)) continue;
                result.Add(new MediaItem
                {
                    Path = basePath + "/" + name,
                    DisplayName = Path.GetFileNameWithoutExtension(name),
                    SizeBytes = e.size,
                    IsImage = MediaLibrary.IsImagePath(name),
                    IsText = MediaLibrary.IsTextPath(name),
                    IsAudio = MediaLibrary.IsAudioPath(name)
                });
            }
            result.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        public static bool ExistsFile(string nfsPath)
        {
            if (!Supported) return false;
            if (!TryParse(nfsPath, out var host, out var abs, out _)) return false;
            if (abs.Length == 0) return false;
            try
            {
                return Bridge().CallStatic<bool>("fileExists", host, abs, Uid ?? "0", Gid ?? "0");
            }
            catch { return false; }
        }

        public static bool ExistsDir(string nfsPath)
        {
            if (!Supported) return false;
            if (!TryParse(nfsPath, out var host, out var abs, out _)) return false;
            if (abs.Length == 0) return true;
            try
            {
                return Bridge().CallStatic<bool>("folderExists", host, abs, Uid ?? "0", Gid ?? "0");
            }
            catch { return false; }
        }

        public static long GetFileSize(string nfsPath)
        {
            if (!Supported) return -1;
            if (!TryParse(nfsPath, out var host, out var abs, out _)) return -1;
            if (abs.Length == 0) return -1;
            try { return Bridge().CallStatic<long>("fileSize", host, abs, Uid ?? "0", Gid ?? "0"); }
            catch { return -1; }
        }

        // ------------------------------------------------------------ actions
        public static void DeleteFile(string nfsPath)
        {
            Require(nfsPath, out var host, out var abs);
            CallResult("deleteFile", host, abs);
        }

        public static void Rename(string nfsPath, string newName)
        {
            Require(nfsPath, out var host, out var abs);
            CallResult("rename", host, abs, newName);
        }

        /// <summary>Register NFS media for loopback seekable streaming; no temp copy.</summary>
        public static string GetStreamUrl(string nfsPath)
        {
            Require(nfsPath, out var host, out var abs);
            try
            {
                return Bridge().CallStatic<string>("streamUrl", host, abs, Uid ?? "0", Gid ?? "0") ?? "";
            }
            catch (Exception ex)
            {
                _lastError = ex.ToString();
                throw new IOException(ex.ToString());
            }
        }

        public static void DownloadTo(string nfsPath, string localPath)
        {
            Require(nfsPath, out var host, out var abs);
            var dir = Path.GetDirectoryName(Path.GetFullPath(localPath));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            CallResult("download", host, abs, localPath);
        }

        public static void UploadFromLocal(string localPath, string nfsPath)
        {
            Require(nfsPath, out var host, out var abs);
            if (!File.Exists(localPath)) throw new FileNotFoundException(localPath);
            CallResult("upload", host, abs, localPath);
        }

        public static string DownloadToCache(string nfsPath)
        {
            return DownloadToCache(nfsPath, null);
        }

        public static string DownloadToCache(string nfsPath, string tempRoot)
        {
            var name = FileOps.NameOf(nfsPath);
            var safe = Sanitize(name);
            var root = string.IsNullOrEmpty(tempRoot) ? FileOps.TempDir() : tempRoot;
            var dir = Path.Combine(root, "nfs");
            Directory.CreateDirectory(dir);
            var local = Path.Combine(dir, Guid.NewGuid().ToString("N").Substring(0, 8) + "_" + safe);
            DownloadTo(nfsPath, local);
            return local;
        }

        public sealed class NfsDownloadJob
        {
            public string JobId = "";
            public string LocalPath = "";
        }

        [Serializable]
        private sealed class NfsDownloadStartReply
        {
            public bool ok;
            public string error = "";
            public string jobId = "";
        }

        [Serializable]
        private sealed class NfsDownloadResultReply
        {
            public bool ok;
            public bool done;
            public string error = "";
            public string result = "";
            public long bytes;
            public long total;
            public long elapsedMs;
            public string phase = "";
        }

        /// <summary>Human progress for the Processing... plaque.</summary>
        public static string DownloadProgressText { get; private set; } = "";

        public static NfsDownloadJob StartDownloadToCache(string nfsPath, string tempRoot)
        {
            Require(nfsPath, out var host, out var abs);

            var name = FileOps.NameOf(nfsPath);
            var safe = Sanitize(name);
            var root = string.IsNullOrEmpty(tempRoot) ? FileOps.TempDir() : tempRoot;
            var dir = Path.Combine(root, "nfs");
            Directory.CreateDirectory(dir);
            var local = Path.Combine(dir, Guid.NewGuid().ToString("N").Substring(0, 8) + "_" + safe);

            string json;
            try
            {
                json = Bridge().CallStatic<string>("downloadAsync", host, abs, Uid ?? "0", Gid ?? "0", local);
            }
            catch (Exception ex)
            {
                _lastError = ex.ToString();
                throw new IOException(ex.ToString());
            }

            NfsDownloadStartReply start;
            try { start = JsonUtility.FromJson<NfsDownloadStartReply>(json ?? ""); }
            catch (Exception ex)
            {
                DumpBadReply(json, ex);
                _lastError = "Bad NFS reply: " + Truncate(json, 120);
                throw new IOException(_lastError);
            }

            if (start == null)
            {
                DumpBadReply(json, null);
                _lastError = "Bad NFS reply" + (json == null ? "" : ": " + Truncate(json, 120));
                throw new IOException(_lastError);
            }
            if (!start.ok)
            {
                _lastError = start.error ?? "NFS download failed";
                throw new IOException(_lastError);
            }
            if (string.IsNullOrEmpty(start.jobId))
            {
                DumpBadReply(json, null);
                _lastError = "Bad NFS reply: no jobId";
                throw new IOException(_lastError);
            }

            return new NfsDownloadJob { JobId = start.jobId, LocalPath = local };
        }

        private static string FormatDownloadProgress(long bytes, long total, long elapsedMs)
        {
            var safeBytes = Math.Max(0L, bytes);
            var elapsedSec = Math.Max(0.001, elapsedMs / 1000.0);
            var bytesPerSec = safeBytes / elapsedSec;
            var mib = 1024.0 * 1024.0;
            var speedMib = bytesPerSec / mib;
            var eta = "";

            if (total > safeBytes && bytesPerSec > 1024.0)
            {
                var remainingSec = (total - safeBytes) / bytesPerSec;
                eta = "  ETA " + TimeSpan.FromSeconds(remainingSec).ToString(@"mm\:ss");
            }

            if (total > 0)
            {
                var pct = Math.Min(100.0, safeBytes * 100.0 / total);
                var doneMib = safeBytes / mib;
                var totalMib = total / mib;
                return "Processing...  " + pct.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%   " +
                       doneMib.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " / " +
                       totalMib.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB   " +
                       speedMib.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB/s" + eta;
            }

            return "Processing...  " +
                   (safeBytes / mib).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) +
                   " MB   " + speedMib.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB/s";
        }

        public static bool PollDownloadToCache(NfsDownloadJob job)
        {
            if (job == null || string.IsNullOrEmpty(job.JobId))
                throw new ArgumentException("No NFS download job");

            string json;
            try { json = Bridge().CallStatic<string>("downloadResult", job.JobId); }
            catch (Exception ex)
            {
                _lastError = ex.ToString();
                throw new IOException(ex.ToString());
            }

            NfsDownloadResultReply poll;
            try { poll = JsonUtility.FromJson<NfsDownloadResultReply>(json ?? ""); }
            catch (Exception ex)
            {
                DumpBadReply(json, ex);
                _lastError = "Bad NFS reply: " + Truncate(json, 120);
                throw new IOException(_lastError);
            }

            if (poll == null)
            {
                DumpBadReply(json, null);
                _lastError = "Bad NFS reply" + (json == null ? "" : ": " + Truncate(json, 120));
                throw new IOException(_lastError);
            }
            if (!poll.ok)
            {
                _lastError = poll.error ?? "NFS download failed";
                throw new IOException(_lastError);
            }
            if (!poll.done)
            {
                DownloadProgressText = FormatDownloadProgress(poll.bytes, poll.total, poll.elapsedMs);
                return false;
            }

            DownloadProgressText = "";
            var reply = ParseReply(poll.result ?? "");
            if (!reply.ok)
            {
                _lastError = reply.error ?? "NFS download failed";
                throw new IOException(_lastError);
            }
            return true;
        }

        // ------------------------------------------------------------ export probe
        /// <summary>List the exports announced by mountd (MOUNT v3 EXPORT / DUMP).</summary>
        public static List<string> ProbeExports(string host)
        {
            var result = new List<string>();
            if (!Supported || string.IsNullOrEmpty(host)) return result;
            _lastError = "";

            string json;
            try
            {
                json = Bridge().CallStatic<string>("probeExports", host.Trim(), Uid ?? "0", Gid ?? "0");
            }
            catch (Exception ex) { _lastError = ex.ToString(); return result; }

            NfsExportsReply reply;
            try { reply = JsonUtility.FromJson<NfsExportsReply>(json ?? ""); }
            catch { _lastError = "Bad NFS export reply"; return result; }

            if (reply == null) return result;
            if (!reply.ok)
            {
                _lastError = reply.error ?? "NFS export probe failed";
                return result;
            }

            foreach (var e in reply.exports ?? new List<string>())
            {
                var norm = (e ?? "").Replace('\\', '/').Trim();
                if (norm.Length == 0) continue;
                if (!norm.StartsWith("/", StringComparison.Ordinal)) norm = "/" + norm;
                norm = norm.TrimEnd('/');
                if (norm.Length == 0) norm = "/";
                if (!result.Contains(norm)) result.Add(norm);
            }

            if (result.Count == 0 && !string.IsNullOrEmpty(reply.hint))
                _lastError = reply.hint;
            return result;
        }

        // ------------------------------------------------------------ discovery
        public static List<NfsDevice> Discover(int timeoutMs)
        {
            var result = new List<NfsDevice>();
            if (!Supported) return result;
            string json;
            try { json = Bridge().CallStatic<string>("discoverNfs", timeoutMs); }
            catch (Exception ex) { _lastError = ex.ToString(); return result; }

            NfsDevicesReply reply;
            try { reply = JsonUtility.FromJson<NfsDevicesReply>(json ?? ""); }
            catch { _lastError = "Bad discovery reply"; return result; }

            if (reply == null) return result;
            if (!reply.ok) { _lastError = reply.error; return result; }
            if (result.Count == 0 && !string.IsNullOrEmpty(reply.hint))
                _lastError = reply.hint;
            foreach (var d in reply.devices ?? new List<NfsDeviceJson>())
            {
                if (d == null) continue;
                result.Add(new NfsDevice
                {
                    Name = d.name,
                    Host = d.host,
                    Address = d.address,
                    Port = d.port == 0 ? 2049 : d.port
                });
            }
            return result;
        }

        // ------------------------------------------------------------ internals
        private static void Require(string nfsPath, out string host, out string absPath)
        {
            host = absPath = "";
            if (!Supported) throw new InvalidOperationException("NFS is only supported on Android");
            if (!TryParse(NormalizeDir(nfsPath), out host, out absPath, out var err)) throw new IOException(err);
            if (absPath.Length == 0) throw new IOException("No file inside an NFS export");
        }

        private static void CallResult(string method, string host, string absPath, params object[] extra)
        {
            var full = new List<object> { host, absPath, Uid ?? "0", Gid ?? "0" };
            if (extra != null) full.AddRange(extra);
            string json;
            try { json = Bridge().CallStatic<string>(method, full.ToArray()); }
            catch (Exception ex) { _lastError = ex.ToString(); throw new IOException(ex.ToString()); }

            var reply = ParseReply(json);
            if (!reply.ok) { _lastError = reply.error; throw new IOException(reply.error); }
        }

        private static NfsListReply ParseReply(string json)
        {
            var errorReply = new NfsListReply
            {
                ok = false,
                error = "Bad NFS reply" + (json == null ? "" : ": " + Truncate(json, 120))
            };
            try
            {
                var reply = JsonUtility.FromJson<NfsListReply>(json ?? "");
                if (reply != null) return reply;
            }
            catch (Exception ex)
            {
                DumpBadReply(json, ex);
                return errorReply;
            }
            DumpBadReply(json, null);
            return errorReply;
        }

        private static void DumpBadReply(string json, Exception ex)
        {
            try
            {
                var dump = new System.Text.StringBuilder();
                dump.AppendLine(DateTime.Now.ToString("u"));
                dump.AppendLine("Exception: " + (ex == null ? "(none; FromJson returned null or empty)" : ex.ToString()));
                dump.AppendLine("Length: " + (json == null ? -1 : json.Length));
                dump.AppendLine("--- raw JSON ---");
                dump.Append(json == null ? "(null)" : json);
                dump.AppendLine();
                var dir = Application.persistentDataPath;
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "ambient_nfs_reply_dump.txt"), dump.ToString());
                Debug.LogWarning("[KuruPlayer] Bad NFS reply dump:\n" + dump);
            }
            catch { }
        }

        private static string Truncate(string s, int n) => s == null ? "" : (s.Length <= n ? s : s.Substring(0, n));

        private static string Sanitize(string name)
        {
            if (string.IsNullOrEmpty(name)) return "file";
            var invalid = Path.GetInvalidFileNameChars();
            var chars = name.ToCharArray();
            for (var i = 0; i < chars.Length; i++)
                if (Array.IndexOf(invalid, chars[i]) >= 0) chars[i] = '_';
            return new string(chars);
        }
    }
}
