using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace KuruPlayer
{
    /// <summary>
    /// SMB shares (SMBJ on Android) inside the same browser. Paths look like
    /// smb://server/share/folder. Credentials are session-only; nothing is
    /// written to disk. Reads and writes stream; there is no background sync.
    /// </summary>
    public static class SmbFs
    {
        public const string Scheme = "smb://";

        public static string User = "";
        public static string Password = "";
        public static string Domain = "";

        [Serializable]
        public sealed class SmbDevice
        {
            public string Name;
            public string Host;
            public string Address;
            public int Port = 445;
        }

        [Serializable]
        public sealed class SmbDeviceJson
        {
            public string name = "";
            public string host = "";
            public string address = "";
            public int port = 445;
        }

        [Serializable]
        public sealed class SmbDevicesReply
        {
            public bool ok;
            public string error = "";
            public string hint = "";
            public List<SmbDeviceJson> devices = new List<SmbDeviceJson>();
        }

        [Serializable]
        public sealed class SmbEntryJson
        {
            public string name = "";
            public bool isDirectory;
            public long size;
        }

        [Serializable]
        public sealed class SmbListReply
        {
            public bool ok;
            public string error = "";
            public List<SmbEntryJson> entries = new List<SmbEntryJson>();
        }

        [Serializable]
        public sealed class SmbResult
        {
            public bool ok;
            public string error = "";
        }

        [Serializable]
        public sealed class SmbSharesReply
        {
            public bool ok;
            public string error = "";
            public List<string> shares = new List<string>();
            public string method = "";
            public bool authRequired;
        }

        private static readonly object BridgeLock = new object();
        private static AndroidJavaClass _cls;
        private static string _lastError = "";
        private static bool _lastAuthRequired;
        // server (host[:port]) -> disk share names; used by the explorer's
        // smb://host/ top directory so it can show the shares without blocking
        // the main thread on every navigation.
        private static readonly Dictionary<string, List<string>> ShareCache =
            new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        public static string LastError => _lastError;
        public static bool LastAuthRequired => _lastAuthRequired;

        public static bool Supported =>
#if UNITY_ANDROID
            Application.platform == RuntimePlatform.Android
#else
            false
#endif
            ;

        public static bool IsSmb(string path) =>
            !string.IsNullOrEmpty(path) && path.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Resolves the Java bridge on the Unity main thread before SMB work is
        /// handed to a worker thread. AndroidJavaClass.FindClass on a thread that
        /// is not attached to the JVM returns a wrapper with a null jclass; the
        /// failure must not be cached here or later CallStatic calls crash.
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
                var created = new AndroidJavaClass("AmbientSmb");
                // FindClass can yield a zero jclass without throwing when there
                // is no valid JNIEnv. Reject that wrapper instead of caching it.
                if (created.GetRawClass() == IntPtr.Zero)
                {
                    created.Dispose();
                    throw new InvalidOperationException("SMB bridge class is unavailable");
                }
                _cls = created;
                return _cls;
            }
        }

        // ------------------------------------------------------------ parsing
        public static bool TryParse(string smbPath, out string server, out string share, out string rel, out string error)
        {
            server = share = rel = error = "";
            if (!IsSmb(smbPath)) { error = "Not an SMB path"; return false; }

            var rest = smbPath.Substring(Scheme.Length).TrimStart('/');
            rest = rest.Replace('\\', '/');
            var slash1 = rest.IndexOf('/');
            if (slash1 < 0)
            {
                server = rest; error = "Share name required"; return false;
            }
            server = rest.Substring(0, slash1);
            var afterServer = rest.Substring(slash1 + 1);
            var slash2 = afterServer.IndexOf('/');
            if (slash2 < 0)
            {
                share = afterServer; rel = ""; return true;
            }
            share = afterServer.Substring(0, slash2);
            rel = afterServer.Substring(slash2 + 1).Trim('/');
            return server.Length > 0 && share.Length > 0;
        }

        public static string Build(string server, string share, string rel)
        {
            var p = Scheme + server + "/" + share;
            rel = (rel ?? "").Replace('\\', '/').Trim('/');
            return rel.Length == 0 ? p : p + "/" + rel;
        }

        /// <summary>smb://host/ — the virtual top directory that lists shares.</summary>
        public static string BuildHostRoot(string server) =>
            Scheme + (server ?? "").Trim().Trim('/') + "/";

        /// <summary>True for smb://host or smb://host/ (no share component).</summary>
        public static bool TryParseHost(string smbPath, out string server)
        {
            server = "";
            if (!IsSmb(smbPath)) return false;
            var rest = smbPath.Substring(Scheme.Length).Trim('/').Replace('\\', '/');
            if (rest.Length == 0 || rest.IndexOf('/') >= 0) return false;
            server = rest;
            return true;
        }

        public static bool IsHostRoot(string smbPath) => TryParseHost(smbPath, out _);

        private static void CacheShares(string server, List<string> shares)
        {
            if (string.IsNullOrEmpty(server)) return;
            var copy = new List<string>();
            if (shares != null)
            {
                foreach (var s in shares)
                    if (!string.IsNullOrEmpty(s) && !copy.Contains(s)) copy.Add(s);
            }
            lock (ShareCache) ShareCache[server] = copy;
        }

        private static bool TryGetCachedShares(string server, out List<string> shares)
        {
            lock (ShareCache)
            {
                if (ShareCache.TryGetValue(server ?? "", out var found))
                {
                    shares = new List<string>(found);
                    return true;
                }
            }
            shares = null;
            return false;
        }

        public static string NormalizeDir(string path)
        {
            var p = (path ?? "").Trim();
            p = p.Replace('\\', '/').TrimEnd('/');
            return p;
        }

        /// <summary>Accepts smb://host/share/..., \\host\share\..., //host/share/...</summary>
        public static string ConvertToSmb(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var p = raw.Trim();
            if (IsSmb(p)) return NormalizeDir(p);
            if (p.StartsWith("\\\\") || p.StartsWith("//"))
            {
                var rest = p.TrimStart('\\', '/').Replace('\\', '/').TrimEnd('/');
                return Scheme + rest;
            }
            // bare host[/share]
            return Scheme + p.Replace('\\', '/').Trim('/');
        }

        public static string ParentOf(string path)
        {
            var p = NormalizeDir(path);
            // find share root
            if (!TryParse(p, out var server, out var share, out var rel, out _))
                return p;
            var root = Build(server, share, "");
            // Up from a share root goes to the host's share list, not stuck
            // on the same directory.
            if (rel.Length == 0) return BuildHostRoot(server);
            var idx = p.LastIndexOf('/');
            var parent = idx < 0 ? root : p.Substring(0, idx);
            if (parent.Length < root.Length) return root;
            return parent;
        }

        // ------------------------------------------------------------ queries
        public static List<string> ListDirectories(string smbPath)
        {
            var result = new List<string>();
            if (!Supported) return result;
            _lastError = "";

            // smb://host/ is the host's top directory: its shares become
            // folders in the explorer. Probe on a cache miss (guest by default).
            if (TryParseHost(smbPath, out var hostOnly))
            {
                if (!TryGetCachedShares(hostOnly, out var shares))
                {
                    ProbeShares(hostOnly);
                    if (!TryGetCachedShares(hostOnly, out shares))
                        shares = new List<string>();
                }
                foreach (var shareName in shares)
                {
                    if (string.IsNullOrEmpty(shareName)) continue;
                    result.Add(Build(hostOnly, shareName, ""));
                }
                result.Sort(StringComparer.OrdinalIgnoreCase);
                return result;
            }

            if (!TryParse(smbPath, out var server, out var share, out var rel, out var err))
            { _lastError = err; return result; }

            string json;
            try
            {
                json = Bridge().CallStatic<string>("list",
                    server, share, User ?? "", Password ?? "", Domain ?? "",
                    rel.Replace('/', '\\'));
            }
            catch (Exception ex) { _lastError = ex.Message; return result; }

            var reply = ParseReply(json);
            if (!reply.ok) { _lastError = reply.error; return result; }

            var basePath = smbPath.TrimEnd('/');
            foreach (var e in reply.entries)
            {
                if (e == null || !e.isDirectory) continue;
                if (e.name == "." || e.name == "..") continue;
                result.Add(basePath + "/" + EncodingDetector.FixGarbledName(e.name));
            }
            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        public static List<MediaItem> ListVideos(string smbPath)
        {
            var result = new List<MediaItem>();
            if (!Supported) return result;
            if (IsHostRoot(smbPath)) return result;   // share list has no files
            if (!TryParse(smbPath, out var server, out var share, out var rel, out var err))
            { _lastError = err; return result; }

            string json;
            try
            {
                json = Bridge().CallStatic<string>("list",
                    server, share, User ?? "", Password ?? "", Domain ?? "",
                    rel.Replace('/', '\\'));
            }
            catch (Exception ex) { _lastError = ex.ToString(); return result; }

            var reply = ParseReply(json);
            if (!reply.ok) { _lastError = reply.error; return result; }

            var basePath = smbPath.TrimEnd('/');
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

        public static bool ExistsFile(string smbPath)
        {
            if (!Supported) return false;
            if (!TryParse(smbPath, out var server, out var share, out var rel, out _)) return false;
            if (rel.Length == 0) return false;
            try { return Bridge().CallStatic<bool>("fileExists", server, share, User ?? "", Password ?? "", Domain ?? "", rel.Replace('/', '\\')); }
            catch { return false; }
        }

        public static bool ExistsDir(string smbPath)
        {
            if (!Supported) return false;
            if (!TryParse(smbPath, out var server, out var share, out var rel, out _)) return false;
            try { return Bridge().CallStatic<bool>("folderExists", server, share, User ?? "", Password ?? "", Domain ?? "", rel.Replace('/', '\\')); }
            catch { return false; }
        }

        // ------------------------------------------------------------ actions
        public static void DeleteFile(string smbPath)
        {
            Require(smbPath, out var server, out var share, out var rel);
            CallResult("deleteFile", server, share, rel.Replace('/', '\\'));
        }

        public static void Rename(string smbPath, string newName)
        {
            Require(smbPath, out var server, out var share, out var rel);
            CallResult("rename", server, share, rel.Replace('/', '\\'), newName);
        }

        /// <summary>Register SMB media for loopback seekable streaming; no temp copy.</summary>
        public static string GetStreamUrl(string smbPath)
        {
            Require(smbPath, out var server, out var share, out var rel);
            try
            {
                return Bridge().CallStatic<string>("streamUrl",
                    server, share, User ?? "", Password ?? "", Domain ?? "",
                    rel.Replace('/', '\\')) ?? "";
            }
            catch (Exception ex)
            {
                _lastError = ex.ToString();
                throw new IOException(ex.ToString());
            }
        }

        public static void DownloadTo(string smbPath, string localPath)
        {
            Require(smbPath, out var server, out var share, out var rel);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(localPath)));
            CallResult("download", server, share, rel.Replace('/', '\\'), localPath);
        }

        public static void UploadFromLocal(string localPath, string smbPath)
        {
            Require(smbPath, out var server, out var share, out var rel);
            if (!File.Exists(localPath)) throw new FileNotFoundException(localPath);
            CallResult("upload", server, share, rel.Replace('/', '\\'), localPath);
        }

        public static string DownloadToCache(string smbPath)
        {
            return DownloadToCache(smbPath, null);
        }

        /// <summary>
        /// Copies the remote file into &lt;tempRoot&gt;\smb. &lt;tempRoot&gt; must
        /// already be resolved (FileOps.TempDir reads Unity state, which is
        /// main-thread only); null falls back to FileOps.TempDir. The copy
        /// itself runs on any thread.
        /// </summary>
        public static string DownloadToCache(string smbPath, string tempRoot)
        {
            var name = FileOps.NameOf(smbPath);
            var safe = Sanitize(name);
            var root = string.IsNullOrEmpty(tempRoot) ? FileOps.TempDir() : tempRoot;
            var dir = Path.Combine(root, "smb");
            Directory.CreateDirectory(dir);
            var local = Path.Combine(dir, Guid.NewGuid().ToString("N").Substring(0, 8) + "_" + safe);
            DownloadTo(smbPath, local);
            return local;
        }

        public sealed class SmbDownloadJob
        {
            public string JobId = "";
            public string LocalPath = "";
        }

        [Serializable]
        private sealed class SmbDownloadStartReply
        {
            public bool ok;
            public string error = "";
            public string jobId = "";
        }

        [Serializable]
        private sealed class SmbDownloadResultReply
        {
            public bool ok;
            public bool done;
            public string error = "";
            public string result = "";
            public long bytes;      // transferred so far
            public long total;      // remote file size, 0 unknown
            public long elapsedMs;
            public string phase = "";
        }

        /// <summary>Human progress for the Processing... plaque.</summary>
        public static string DownloadProgressText { get; private set; } = "";

        /// <summary>
        /// Kicks off a share copy inside Java. All Unity bridge calls happen on
        /// the calling (main) thread; only the file transfer runs in the Java
        /// worker. Returns immediately. Poll with <see cref="PollDownloadToCache"/>.
        /// </summary>
        public static SmbDownloadJob StartDownloadToCache(string smbPath, string tempRoot)
        {
            Require(smbPath, out var server, out var share, out var rel);

            var name = FileOps.NameOf(smbPath);
            var safe = Sanitize(name);
            var root = string.IsNullOrEmpty(tempRoot) ? FileOps.TempDir() : tempRoot;
            var dir = Path.Combine(root, "smb");
            Directory.CreateDirectory(dir);
            var local = Path.Combine(dir, Guid.NewGuid().ToString("N").Substring(0, 8) + "_" + safe);

            string json;
            try
            {
                json = Bridge().CallStatic<string>("downloadAsync",
                    server, share, User ?? "", Password ?? "", Domain ?? "",
                    rel.Replace('/', '\\'), local);
            }
            catch (Exception ex)
            {
                _lastError = ex.ToString();
                throw new IOException(ex.ToString());
            }

            SmbDownloadStartReply start;
            try { start = JsonUtility.FromJson<SmbDownloadStartReply>(json ?? ""); }
            catch (Exception ex)
            {
                DumpBadReply(json, ex);
                _lastError = "Bad SMB reply: " + Truncate(json, 120);
                throw new IOException(_lastError);
            }

            if (start == null)
            {
                DumpBadReply(json, null);
                _lastError = "Bad SMB reply" + (json == null ? "" : ": " + Truncate(json, 120));
                throw new IOException(_lastError);
            }
            if (!start.ok)
            {
                _lastError = start.error ?? "SMB download failed";
                throw new IOException(_lastError);
            }
            if (string.IsNullOrEmpty(start.jobId))
            {
                DumpBadReply(json, null);
                _lastError = "Bad SMB reply: no jobId";
                throw new IOException(_lastError);
            }

            return new SmbDownloadJob { JobId = start.jobId, LocalPath = local };
        }

        private static string FormatDownloadProgress(long bytes, long total, long elapsedMs)
        {
            var safeBytes = Math.Max(0L, bytes);
            var elapsedSec = Math.Max(0.001, elapsedMs / 1000.0);
            var bytesPerSec = safeBytes / elapsedSec;   // recent average; server+WiFi bounded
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

        /// <summary>True when the share copy finished; false while pending. Throws on failure.</summary>
        public static bool PollDownloadToCache(SmbDownloadJob job)
        {
            if (job == null || string.IsNullOrEmpty(job.JobId))
                throw new ArgumentException("No SMB download job");

            string json;
            try { json = Bridge().CallStatic<string>("downloadResult", job.JobId); }
            catch (Exception ex)
            {
                _lastError = ex.ToString();
                throw new IOException(ex.ToString());
            }

            SmbDownloadResultReply poll;
            try { poll = JsonUtility.FromJson<SmbDownloadResultReply>(json ?? ""); }
            catch (Exception ex)
            {
                DumpBadReply(json, ex);
                _lastError = "Bad SMB reply: " + Truncate(json, 120);
                throw new IOException(_lastError);
            }

            if (poll == null)
            {
                DumpBadReply(json, null);
                _lastError = "Bad SMB reply" + (json == null ? "" : ": " + Truncate(json, 120));
                throw new IOException(_lastError);
            }
            if (!poll.ok)
            {
                _lastError = poll.error ?? "SMB download failed";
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
                _lastError = reply.error ?? "SMB download failed";
                throw new IOException(_lastError);
            }
            return true;
        }

        // ------------------------------------------------------------ share probe
        /// <summary>Try common share names on a bare host; return the ones that accept a connection.</summary>
        public static List<string> ProbeShares(string server, string[] candidates = null)
        {
            var result = new List<string>();
            if (!Supported || string.IsNullOrEmpty(server)) return result;
            _lastError = "";
            _lastAuthRequired = false;

            string json;
            try
            {
                json = Bridge().CallStatic<string>("probeShares",
                    server, User ?? "", Password ?? "", Domain ?? "",
                    candidates ?? new string[0]);
            }
            catch (Exception ex) { _lastError = ex.ToString(); return result; }

            SmbSharesReply reply;
            try { reply = JsonUtility.FromJson<SmbSharesReply>(json ?? ""); }
            catch { _lastError = "Bad share probe reply"; return result; }

            if (reply == null) return result;
            if (!reply.ok)
            {
                _lastAuthRequired = reply.authRequired;
                if (!string.IsNullOrEmpty(reply.error)) _lastError = reply.error;
                return result;
            }
            if (reply.shares != null) result.AddRange(reply.shares);
            CacheShares(server, result);
            return result;
        }

        // ------------------------------------------------------------ discovery
        public static List<SmbDevice> Discover(int timeoutMs)
        {
            var result = new List<SmbDevice>();
            if (!Supported) return result;
            string json;
            try { json = Bridge().CallStatic<string>("discoverSmb", timeoutMs); }
            catch (Exception ex) { _lastError = ex.ToString(); return result; }

            SmbDevicesReply reply;
            try { reply = JsonUtility.FromJson<SmbDevicesReply>(json ?? ""); }
            catch { _lastError = "Bad discovery reply"; return result; }

            if (reply == null) return result;
            if (!reply.ok) { _lastError = reply.error; return result; }
            if (result.Count == 0 && !string.IsNullOrEmpty(reply.hint))
                _lastError = reply.hint;
            foreach (var d in reply.devices ?? new List<SmbDeviceJson>())
            {
                if (d == null) continue;
                result.Add(new SmbDevice
                {
                    Name = d.name,
                    Host = d.host,
                    Address = d.address,
                    Port = d.port == 0 ? 445 : d.port
                });
            }
            return result;
        }

        // ------------------------------------------------------------ internals
        private static void Require(string smbPath, out string server, out string share, out string rel)
        {
            server = share = rel = "";
            if (!Supported) throw new InvalidOperationException("SMB is only supported on Android");
            if (!TryParse(smbPath, out server, out share, out rel, out var err)) throw new IOException(err);
            if (rel.Length == 0) throw new IOException("No file inside a share");
        }

        private static void CallResult(string method, params object[] args)
        {
            // rebuild args: server share + credentials + rest
            var full = new List<object> { args[0], args[1], User ?? "", Password ?? "", Domain ?? "" };
            for (var i = 2; i < args.Length; i++) full.Add(args[i]);
            string json;
            try { json = Bridge().CallStatic<string>(method, full.ToArray()); }
            catch (Exception ex) { _lastError = ex.ToString(); throw new IOException(ex.ToString()); }

            var reply = ParseReply(json);
            if (!reply.ok) { _lastError = reply.error; throw new IOException(reply.error); }
        }

        private static SmbListReply ParseReply(string json)
        {
            var errorReply = new SmbListReply { ok = false, error = "Bad SMB reply" + (json == null ? "" : ": " + Truncate(json, 120)) };
            try
            {
                var reply = JsonUtility.FromJson<SmbListReply>(json ?? "");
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

        /// <summary>Full raw payload + parser exception to a pullable file + console; never hidden.</summary>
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
                File.WriteAllText(Path.Combine(dir, "ambient_smb_reply_dump.txt"), dump.ToString());
                Debug.LogWarning("[KuruPlayer] Bad SMB reply dump:\n" + dump);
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
