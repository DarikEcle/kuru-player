using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace KuruPlayer
{
    /// <summary>Clipboard for the browser's Cut / Copy / Paste.</summary>
    public enum FileClipMode { None, Cut, Copy }

    /// <summary>
    /// One file transfer helper. Everything works on local storage or on
    /// smb:// shares; cross-location transfers (local &lt;-&gt; SMB, SMB -&gt; SMB)
    /// stream through a temporary file. No cloud, no third-party upload.
    /// </summary>
    public static class FileOps
    {
        public static FileClipMode ClipboardMode = FileClipMode.None;
        public static string ClipboardSource = "";
        public static readonly List<string> ClipboardSources = new List<string>();

        public static bool HasClipboard =>
            ClipboardMode != FileClipMode.None && ClipboardSources.Count > 0;

        public static void SetClipboard(IList<string> paths, FileClipMode mode)
        {
            ClipboardSources.Clear();
            if (paths != null)
            {
                foreach (var path in paths)
                {
                    if (string.IsNullOrEmpty(path))
                        continue;

                    var duplicate = false;
                    for (var i = 0; i < ClipboardSources.Count; i++)
                    {
                        if (string.Equals(ClipboardSources[i], path, StringComparison.OrdinalIgnoreCase))
                        {
                            duplicate = true;
                            break;
                        }
                    }
                    if (!duplicate)
                        ClipboardSources.Add(path);
                }
            }

            ClipboardMode = ClipboardSources.Count > 0 ? mode : FileClipMode.None;
            ClipboardSource = ClipboardSources.Count > 0 ? ClipboardSources[0] : "";
        }

        public static void RemoveClipboardSource(string path)
        {
            for (var i = ClipboardSources.Count - 1; i >= 0; i--)
            {
                if (string.Equals(ClipboardSources[i], path, StringComparison.OrdinalIgnoreCase))
                    ClipboardSources.RemoveAt(i);
            }

            ClipboardSource = ClipboardSources.Count > 0 ? ClipboardSources[0] : "";
            if (ClipboardSources.Count == 0)
                ClipboardMode = FileClipMode.None;
        }

        public static void ClearClipboard()
        {
            ClipboardSources.Clear();
            ClipboardSource = "";
            ClipboardMode = FileClipMode.None;
        }

        public static bool IsSmb(string path) => SmbFs.IsSmb(path);
        public static bool IsSftp(string path) => SshFs.IsSftp(path);
        public static bool IsNfs(string path) => NfsFs.IsNfs(path);
        public static bool IsWebDav(string path) => WebDavFs.IsWebDav(path);
        public static bool IsHttp(string path) => HttpFs.IsHttp(path);
        public static bool IsRemote(string path) =>
            SmbFs.IsSmb(path) || SshFs.IsSftp(path) || NfsFs.IsNfs(path) || WebDavFs.IsWebDav(path) ||
            HttpFs.IsHttp(path) || MediaServer.IsVirtual(path);

        public static bool IsImage(string path) => MediaLibrary.IsImagePath(path);

        public static string TransferStatusText => RemoteTransferActivity.Text;
        public static float TransferFraction => RemoteTransferActivity.Fraction;

        // -------------------------------------------------------------- paths
        public static string NameOf(string path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            var p = path.Replace('\\', '/');
            p = p.TrimEnd('/');
            var slash = p.LastIndexOf('/');
            return slash < 0 ? p : p.Substring(slash + 1);
        }

        public static string DirOf(string path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            var p = path.Replace('\\', '/');
            p = p.TrimEnd('/');

            if (IsSftp(p))
            {
                // Never climb above sftp://profileId/.
                return SshFs.DirOf(p);
            }

            if (IsSmb(path))
            {
                var slashSmb = p.LastIndexOf('/');
                if (slashSmb < 0) return string.Empty;
                var dir = p.Substring(0, slashSmb);
                // Never climb above smb://server/share
                var scheme = SmbFs.Scheme;
                var rest = dir.Substring(scheme.Length);
                var segments = rest.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                if (segments.Length < 2) return string.Empty;
                return dir;
            }

            if (IsNfs(p))
            {
                // Never climb above nfs://host (there the exports are listed).
                return NfsFs.DirOf(p);
            }

            if (WebDavFs.IsWebDav(p) || IsHttp(p))
            {
                // Never climb above scheme://[user:pass@]host[:port]
                var sep = p.IndexOf("://", StringComparison.Ordinal);
                if (sep < 0) return string.Empty;
                var authorityStart = sep + 3;
                var firstSlash = p.IndexOf('/', authorityStart);
                if (firstSlash < 0) return string.Empty;
                var lastSlash = p.LastIndexOf('/');
                if (lastSlash < firstSlash) return string.Empty;
                if (lastSlash == firstSlash) return p.Substring(0, firstSlash);   // parent is server root
                return p.Substring(0, lastSlash);
            }

            var slash = p.LastIndexOf('/');
            if (slash < 0) return string.Empty;
            return p.Substring(0, slash);
        }

        public static string Combine(string dir, string name)
        {
            if (string.IsNullOrEmpty(dir)) return name;
            if (string.IsNullOrEmpty(name)) return dir;
            var p = dir.Replace('\\', '/').TrimEnd('/');
            return p + "/" + name.TrimStart('/');
        }

        // -------------------------------------------------------------- query
        public static bool ExistsFile(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return false;
                if (IsSmb(path)) return SmbFs.ExistsFile(path);
                if (IsSftp(path))
                {
                    if (!SshFs.TryParse(path, out var sftpProfile, out var sftpRemote)) return false;
                    var st = SshFs.Stat(sftpProfile, sftpRemote);
                    return st != null && st.ok && st.exists && !st.dir;
                }
                if (IsNfs(path)) return NfsFs.ExistsFile(path);
                if (WebDavFs.IsWebDav(path)) return WebDavFs.ExistsFile(path);
                if (IsHttp(path))
                {
                    var probe = HttpFs.Probe(path);
                    return probe.Ok;
                }
                return File.Exists(path);
            }
            catch { return false; }
        }

        public static bool ExistsDir(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return false;
                if (IsSmb(path)) return SmbFs.ExistsDir(path);
                if (IsSftp(path))
                {
                    if (!SshFs.TryParse(path, out var sftpProfile, out var sftpRemote)) return false;
                    var st = SshFs.Stat(sftpProfile, sftpRemote);
                    return st != null && st.ok && st.exists && st.dir;
                }
                if (IsNfs(path)) return NfsFs.ExistsDir(path);
                if (WebDavFs.IsWebDav(path)) return WebDavFs.ExistsDir(path);
                if (IsHttp(path)) return false;
                return Directory.Exists(path);
            }
            catch { return false; }
        }

        // ------------------------------------------------------------ actions
        public static void Delete(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (IsSmb(path)) SmbFs.DeleteFile(path);
            else if (IsSftp(path))
            {
                if (!SshFs.TryParse(path, out var sftpProfile, out var sftpRemote))
                    throw new IOException("Invalid SFTP path");
                var st = SshFs.Stat(sftpProfile, sftpRemote);
                var sftpResult = SshFs.Delete(sftpProfile, sftpRemote, st != null && st.ok && st.dir);
                if (!sftpResult.ok) throw new IOException(string.IsNullOrEmpty(sftpResult.error) ? "SFTP delete failed" : sftpResult.error);
            }
            else if (IsNfs(path)) NfsFs.DeleteFile(path);
            else if (WebDavFs.IsWebDav(path)) WebDavFs.Delete(path);
            else if (IsHttp(path)) throw new IOException("URL-video source is read-only");
            else File.Delete(path);
        }

        /// <summary>
        /// Rename a file in place. The original extension (including its case)
        /// is always kept; only the name before it changes. A typed trailing
        /// copy of the original extension is not appended a second time.
        /// </summary>
        public static string Rename(string path, string newName)
        {
            var originalName = NameOf(path);
            var originalExtension = ExtOf(originalName);   // includes the dot
            var stem = CleanName(newName);

            if (stem.Length == 0) throw new ArgumentException("Empty name");

            if (originalExtension.Length > 0 &&
                stem.EndsWith(originalExtension, StringComparison.OrdinalIgnoreCase))
            {
                stem = stem.Substring(0, stem.Length - originalExtension.Length);
            }

            var name = stem + originalExtension;

            if (name.Length == 0 || stem.Trim().Length == 0) throw new ArgumentException("Empty name");
            if (InvalidName(name)) throw new ArgumentException("Name not allowed");
            if (string.Equals(originalName, name, StringComparison.Ordinal)) return path;

            var dest = Combine(DirOf(path), name);
            if (ExistsFile(dest) || ExistsDir(dest)) throw new IOException("Name already exists");

            if (IsSmb(path)) SmbFs.Rename(path, name);
            else if (IsSftp(path))
            {
                if (!SshFs.TryParse(path, out var sftpProfile, out var sftpRemote) ||
                    !SshFs.TryParse(dest, out var sftpDestProfile, out var sftpDestRemote))
                    throw new IOException("Invalid SFTP path");
                var sftpResult = SshFs.Rename(sftpProfile, sftpRemote, sftpDestRemote);
                if (!sftpResult.ok) throw new IOException(string.IsNullOrEmpty(sftpResult.error) ? "SFTP rename failed" : sftpResult.error);
            }
            else if (IsNfs(path)) NfsFs.Rename(path, name);
            else if (WebDavFs.IsWebDav(path)) WebDavFs.Rename(path, name);
            else if (IsHttp(path)) throw new IOException("URL-video source is read-only");
            else File.Move(path, dest);

            return dest;
        }

        public static string ExtensionOf(string name) => ExtOf(name);

        /// <summary>Copy a file into destDir, picking a free name. Returns destination.</summary>
        public static string Copy(string source, string destDir) => Transfer(source, destDir, false);

        /// <summary>Move a file into destDir, picking a free name. Returns destination.</summary>
        public static string Move(string source, string destDir) => Transfer(source, destDir, true);

        public static bool SameFolder(string source, string destDir)
        {
            var a = NormalizeDir(DirOf(source));
            var b = NormalizeDir(destDir);
            return a == b;
        }

        private static string NormalizeDir(string d)
        {
            if (string.IsNullOrEmpty(d)) return string.Empty;
            var p = d.Replace('\\', '/').TrimEnd('/');
            if (IsSftp(p) && SshFs.TryParse(p, out var sftpId, out var sftpRemote))
            {
                // Profile ids are case-insensitive; remote paths stay case-sensitive.
                return SshFs.Build(sftpId.ToLowerInvariant(), sftpRemote);
            }
            if (IsSmb(p))
            {
                var scheme = SmbFs.Scheme;
                return scheme + p.Substring(scheme.Length).ToLowerInvariant();
            }
            if (IsNfs(p))
            {
                // Host names are case-insensitive; NFS export paths are case-sensitive.
                var rest = p.Substring(NfsFs.Scheme.Length);
                var slashNfs = rest.IndexOf('/');
                var head = slashNfs < 0 ? rest : rest.Substring(0, slashNfs);
                var tail = slashNfs < 0 ? "" : rest.Substring(slashNfs);
                return NfsFs.Scheme + head.ToLowerInvariant() + tail;
            }
            if (WebDavFs.IsWebDav(p) || IsHttp(p))
            {
                // Host names are case-insensitive; keep the path untouched.
                var sep = p.IndexOf("://", StringComparison.Ordinal);
                if (sep > 0)
                {
                    var authStart = sep + 3;
                    var slash = p.IndexOf('/', authStart);
                    var head = slash < 0 ? p : p.Substring(0, slash);
                    var tail = slash < 0 ? "" : p.Substring(slash);
                    return head.ToLowerInvariant() + tail;
                }
                return p;
            }
            return p.ToLowerInvariant();
        }

        private static string Transfer(string source, string destDir, bool removeSource)
        {
            if (string.IsNullOrEmpty(source)) throw new ArgumentException("No source");
            if (string.IsNullOrEmpty(destDir)) throw new ArgumentException("No destination folder");

            bool srcHttp = IsHttp(source);
            bool dstHttp = IsHttp(destDir);
            if (dstHttp) throw new IOException("URL-video source is read-only");
            if (srcHttp && removeSource) throw new IOException("URL-video source is read-only (copy only)");

            string fileName = NameOf(source);
            string dest = UniqueIn(destDir, fileName);
            bool sameFolder = SameFolder(source, destDir);

            if (removeSource && sameFolder)
                return source;   // Cut + Paste in the same folder is a no-op

            bool srcSmb = IsSmb(source);
            bool dstSmb = IsSmb(destDir);
            bool srcSftp = IsSftp(source);
            bool dstSftp = IsSftp(destDir);
            bool srcNfs = IsNfs(source);
            bool dstNfs = IsNfs(destDir);
            bool srcDav = WebDavFs.IsWebDav(source);
            bool dstDav = WebDavFs.IsWebDav(destDir);
            bool srcLocal = !srcSmb && !srcSftp && !srcNfs && !srcDav && !srcHttp;
            bool dstLocal = !dstSmb && !dstSftp && !dstNfs && !dstDav && !dstHttp;

            if (srcLocal && dstLocal)
            {
                var fullSrc = Path.GetFullPath(source);
                var fullDest = Path.GetFullPath(dest);
                if (removeSource) File.Move(fullSrc, fullDest);
                else File.Copy(fullSrc, fullDest, false);
                return dest;
            }

            // SFTP -> SFTP on the same profile: a cut is a server-side rename.
            if (srcSftp && dstSftp)
            {
                if (removeSource &&
                    SshFs.TryParse(source, out var sftpSrcId, out var sftpSrcRemote) &&
                    SshFs.TryParse(dest, out var sftpDstId, out var sftpDstRemote) &&
                    string.Equals(sftpSrcId, sftpDstId, StringComparison.OrdinalIgnoreCase))
                {
                    var moved = SshFs.Rename(sftpSrcId, sftpSrcRemote, sftpDstRemote);
                    if (!moved.ok) throw new IOException(string.IsNullOrEmpty(moved.error) ? "SFTP move failed" : moved.error);
                    return dest;
                }
                // Copy on the server: SFTP v3 has no COPY, so fall through to the temp-file copy.
            }

            if (srcLocal && dstSftp)
            {
                UploadFromLocal(source, dest);
                if (removeSource) File.Delete(source);
                return dest;
            }

            if (srcSftp && dstLocal)
            {
                DownloadToLocal(source, dest);
                if (removeSource) Delete(source);
                return dest;
            }

            // WebDAV -> WebDAV: prefer native COPY / MOVE; temp file as fallback.
            if (srcDav && dstDav)
            {
                try
                {
                    if (removeSource) WebDavFs.MoveTo(source, dest);
                    else WebDavFs.CopyTo(source, dest);
                    return dest;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[KuruPlayer] WebDAV server-side transfer failed, using temp copy: " +
                                     WebDavFs.CleanError(ex));
                }
            }

            if (srcLocal && dstSmb)
            {
                SmbFs.UploadFromLocal(source, dest);
                if (removeSource) File.Delete(source);
                return dest;
            }

            if (srcSmb && dstLocal)
            {
                SmbFs.DownloadTo(source, dest);
                if (removeSource) SmbFs.DeleteFile(source);
                return dest;
            }

            if (srcLocal && dstNfs)
            {
                NfsFs.UploadFromLocal(source, dest);
                if (removeSource) File.Delete(source);
                return dest;
            }

            if (srcNfs && dstLocal)
            {
                NfsFs.DownloadTo(source, dest);
                if (removeSource) NfsFs.DeleteFile(source);
                return dest;
            }

            if (srcLocal && dstDav)
            {
                WebDavFs.UploadFromLocal(source, dest);
                if (removeSource) File.Delete(source);
                return dest;
            }

            if (srcDav && dstLocal)
            {
                WebDavFs.DownloadTo(source, dest);
                if (removeSource) WebDavFs.Delete(source);
                return dest;
            }

            if (srcHttp && dstLocal)
            {
                HttpFs.DownloadTo(source, dest);
                return dest;
            }

            // Cross-backend (SMB <-> WebDAV, HTTP -> WebDAV, ...): stream through a temp file.
            string tmp = Path.Combine(TempDir(), Guid.NewGuid().ToString("N") + "_" + SanitizeLocal(fileName));
            try
            {
                DownloadToLocal(source, tmp);
                UploadFromLocal(tmp, dest);
                if (removeSource) Delete(source);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
            return dest;
        }

        private static void DownloadToLocal(string source, string localPath)
        {
            if (IsSmb(source)) SmbFs.DownloadTo(source, localPath);
            else if (IsSftp(source))
            {
                if (!SshFs.TryParse(source, out var sftpProfile, out var sftpRemote))
                    throw new IOException("Invalid SFTP path");
                var sftpResult = SshFs.Download(sftpProfile, sftpRemote, localPath);
                if (!sftpResult.ok) throw new IOException(string.IsNullOrEmpty(sftpResult.error) ? "SFTP download failed" : sftpResult.error);
            }
            else if (IsNfs(source)) NfsFs.DownloadTo(source, localPath);
            else if (WebDavFs.IsWebDav(source)) WebDavFs.DownloadTo(source, localPath);
            else if (IsHttp(source)) HttpFs.DownloadTo(source, localPath);
            else
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(localPath));
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.Copy(source, localPath, true);
            }
        }

        private static void UploadFromLocal(string localPath, string dest)
        {
            if (IsSmb(dest)) SmbFs.UploadFromLocal(localPath, dest);
            else if (IsSftp(dest))
            {
                if (!SshFs.TryParse(dest, out var sftpProfile, out var sftpRemote))
                    throw new IOException("Invalid SFTP path");
                var sftpResult = SshFs.Upload(sftpProfile, localPath, sftpRemote);
                if (!sftpResult.ok) throw new IOException(string.IsNullOrEmpty(sftpResult.error) ? "SFTP upload failed" : sftpResult.error);
            }
            else if (IsNfs(dest)) NfsFs.UploadFromLocal(localPath, dest);
            else if (WebDavFs.IsWebDav(dest)) WebDavFs.UploadFromLocal(localPath, dest);
            else if (IsHttp(dest)) throw new IOException("URL-video source is read-only");
            else
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(dest));
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.Copy(localPath, dest, true);
            }
        }

        /// <summary>Free destination name inside destDir; adds " (n)" before the extension.</summary>
        public static string UniqueIn(string destDir, string fileName)
        {
            var wanted = Combine(destDir, fileName);
            if (!ExistsFile(wanted) && !ExistsDir(wanted)) return wanted;

            var stem = StemOf(fileName);
            var ext = ExtOf(fileName);
            for (var i = 1; i < 1000; i++)
            {
                var candidate = Combine(destDir, $"{stem} ({i}){ext}");
                if (!ExistsFile(candidate) && !ExistsDir(candidate)) return candidate;
            }
            throw new IOException("No free name");
        }

        public static string CleanName(string name)
        {
            if (name == null) return string.Empty;
            return name.Trim();
        }

        private static string ExtOf(string name)
        {
            var dot = name.LastIndexOf('.');
            return dot <= 0 ? "" : name.Substring(dot);
        }

        private static string StemOf(string name)
        {
            var dot = name.LastIndexOf('.');
            return dot <= 0 ? name : name.Substring(0, dot);
        }

        public static bool InvalidName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return true;
            if (name == "." || name == "..") return true;
            if (name.TrimEnd(' ', '.').Length == 0) return true;
            var bad = new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*', '\0' };
            foreach (var c in name)
            {
                if (c < 32) return true;
                foreach (var b in bad) if (c == b) return true;
            }
            if (name.IndexOfAny(bad) >= 0) return true;
            // Windows reserved device names
            var stem = StemOf(name).ToUpperInvariant();
            var reserved = new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5",
                "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };
            foreach (var r in reserved) if (stem == r) return true;
            return false;
        }

        private static string SanitizeLocal(string name)
        {
            if (string.IsNullOrEmpty(name)) return "file";
            var invalid = Path.GetInvalidFileNameChars();
            var chars = name.ToCharArray();
            for (var i = 0; i < chars.Length; i++)
                if (Array.IndexOf(invalid, chars[i]) >= 0) chars[i] = '_';
            return new string(chars);
        }

        public static string TempDir()
        {
            string root = Application.isPlaying && !string.IsNullOrEmpty(Application.temporaryCachePath)
                ? Application.temporaryCachePath
                : Path.GetTempPath();
            var dir = Path.Combine(root, "kuruplayer_transfer");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
}
