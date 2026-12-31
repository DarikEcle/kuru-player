using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using UnityEngine;
using WebDav;

namespace KuruPlayer
{
    /// <summary>
    /// WebDAV client (WebDav.Client 2.9.0 on HttpClient) with paths shaped
    /// like webdav://user:pass@host:port/dir or webdavs://... (HTTPS).
    /// PROPFIND lists folders/files; media streams through
    /// <see cref="LoopbackStreamProxy"/> with Range requests; uploads use PUT,
    /// folder creation MKCOL and rename MOVE. Passwords and bearer tokens are
    /// kept out of logs and stored only obfuscated in the recent list.
    /// </summary>
    public static class WebDavFs
    {
        public const string Scheme = "webdav://";
        public const string SecureScheme = "webdavs://";
        public const string BackendName = "WebDav.Client";
        public const string BackendVersion = "2.9.0";
        public const string BackendLicence = "MIT";

        /// <summary>Current panel credentials used when a path has none.</summary>
        public static string User = "";
        public static string Password = "";
        public static string Token = "";
        public static bool UseBearer = false;
        public static bool TrustSelfSigned = false;

        private static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(20);
        private static readonly object RecentLock = new object();

        public static string LastError { get; private set; } = "";

        public sealed class Target
        {
            public bool Secure;
            public bool HasCredentials;
            public string User = "";
            public string Password = "";
            public string Host = "";
            public int Port;
            public bool PortSpecified;

            /// <summary>Decoded URL path, always starting with '/', no trailing slash except "/".</summary>
            public string Path = "/";

            public string Scheme => Secure ? "https" : "http";
            public string RawScheme => Secure ? SecureScheme : Scheme;
            public string Authority => Host + (Port > 0 ? ":" + Port.ToString(System.Globalization.CultureInfo.InvariantCulture) : "");

            public string BuildDisplayPath(string remotePath)
            {
                var cred = "";
                if (!string.IsNullOrEmpty(User))
                    cred = string.IsNullOrEmpty(Password) ? User + "@" : User + ":" + Password + "@";
                var p = string.IsNullOrEmpty(remotePath) || remotePath == "/"
                    ? ""
                    : remotePath.TrimEnd('/');
                return RawScheme + cred + Authority + p;
            }

            /// <summary>Address without credentials, as shown in recents.</summary>
            public string SafeAddress(string remotePath)
            {
                var p = string.IsNullOrEmpty(remotePath) || remotePath == "/"
                    ? ""
                    : remotePath.TrimEnd('/');
                return RawScheme + Authority + p;
            }
        }

        public sealed class Listing
        {
            public readonly List<string> Directories = new List<string>();
            public readonly List<MediaItem> Videos = new List<MediaItem>();
            public string Error = "";
        }

        [Serializable]
        public sealed class RecentLocation
        {
            public string Address = "";
            public string User = "";
            public string Password = "";
            public string Token = "";
            public bool UseBearer;
            public bool TrustSelfSigned;
        }

        // ------------------------------------------------------------ parsing
        public static bool IsWebDav(string path)
        {
            return !string.IsNullOrEmpty(path) &&
                   (path.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith(SecureScheme, StringComparison.OrdinalIgnoreCase));
        }

        public static string NormalizeDir(string path)
        {
            var p = (path ?? "").Trim().Replace('\\', '/');
            if (p.Length == 0) return p;
            var schemeSep = p.IndexOf("://", StringComparison.Ordinal);
            if (schemeSep > 0 && p.Length > schemeSep + 3)
            {
                var head = p.Substring(0, schemeSep + 3);
                var tail = p.Substring(schemeSep + 3).TrimEnd('/');
                return head + tail;
            }
            return p.TrimEnd('/');
        }

        public static bool TryParse(string webdavPath, out Target target, out string error)
        {
            target = new Target();
            error = "";
            if (string.IsNullOrEmpty(webdavPath))
            {
                error = "Empty WebDAV address";
                return false;
            }

            var p = webdavPath.Trim();
            var sep = p.IndexOf("://", StringComparison.Ordinal);
            if (sep <= 0)
            {
                error = "Address must start with webdav:// or webdavs://";
                return false;
            }
            var scheme = p.Substring(0, sep).ToLowerInvariant();
            if (scheme != "webdav" && scheme != "webdavs")
            {
                error = "Address must start with webdav:// or webdavs://";
                return false;
            }

            var rest = p.Substring(sep + 3);
            var slash = rest.IndexOf('/');
            var authority = slash < 0 ? rest : rest.Substring(0, slash);
            var rawPath = slash < 0 ? "" : rest.Substring(slash);

            var user = "";
            var pass = "";
            var hasCreds = false;
            var at = authority.LastIndexOf('@');
            if (at >= 0)
            {
                hasCreds = true;
                var creds = authority.Substring(0, at);
                authority = authority.Substring(at + 1);
                var colon = creds.IndexOf(':');
                if (colon < 0) user = creds;
                else
                {
                    user = creds.Substring(0, colon);
                    pass = creds.Substring(colon + 1);
                }
            }
            if (authority.Length == 0)
            {
                error = "Host required";
                return false;
            }

            var host = authority;
            var port = 0;
            var portSpecified = false;
            if (host.StartsWith("[", StringComparison.Ordinal))
            {
                var close = host.IndexOf(']');
                if (close < 0)
                {
                    error = "Bad IPv6 host";
                    return false;
                }
                var after = host.Substring(close + 1);
                host = host.Substring(0, close + 1);
                if (after.StartsWith(":", StringComparison.Ordinal))
                {
                    if (!int.TryParse(after.Substring(1), System.Globalization.NumberStyles.Integer,
                            System.Globalization.CultureInfo.InvariantCulture, out port) ||
                        port <= 0 || port > 65535)
                    {
                        error = "Invalid port (use 1-65535)";
                        return false;
                    }
                    portSpecified = true;
                }
            }
            else
            {
                var colon = host.LastIndexOf(':');
                if (colon > 0 && host.IndexOf(':') == colon)
                {
                    if (!int.TryParse(host.Substring(colon + 1), System.Globalization.NumberStyles.Integer,
                            System.Globalization.CultureInfo.InvariantCulture, out port) ||
                        port <= 0 || port > 65535)
                    {
                        error = "Invalid port (use 1-65535)";
                        return false;
                    }
                    portSpecified = true;
                    host = host.Substring(0, colon);
                }
            }
            if (host.Length == 0)
            {
                error = "Host required";
                return false;
            }

            var path = SafeUnescape(rawPath).Replace('\\', '/');
            path = CollapseSlashes(path);
            if (path.Length == 0) path = "/";
            if (path.Length > 1) path = path.TrimEnd('/');
            if (path.Length == 0) path = "/";

            target.Secure = scheme == "webdavs";
            target.HasCredentials = hasCreds;
            target.User = user;
            target.Password = pass;
            target.Host = host;
            target.Port = port;
            target.PortSpecified = portSpecified;
            target.Path = path;

            if (string.IsNullOrEmpty(target.User) && !string.IsNullOrEmpty(User))
            {
                target.User = User;
                target.Password = Password;
            }
            return true;
        }

        /// <summary>
        /// Builds a browser path in the form webdav(s)://user:pass@host/path.
        /// The password is inserted verbatim (never URL-encoded), matching the
        /// app's own parser.
        /// </summary>
        public static string BuildUrl(string baseAddress, string user, string password, string remotePath = null)
        {
            if (string.IsNullOrWhiteSpace(baseAddress)) return "";
            var raw = baseAddress.Trim();
            var scheme = SecureScheme;
            var sep = raw.IndexOf("://", StringComparison.Ordinal);
            if (sep > 0)
            {
                var s = raw.Substring(0, sep + 3).ToLowerInvariant();
                if (s == Scheme || s == SecureScheme) scheme = s;
                raw = raw.Substring(sep + 3);
            }

            var slash = raw.IndexOf('/');
            var authority = slash < 0 ? raw : raw.Substring(0, slash);
            var pathPart = slash < 0 ? "" : raw.Substring(slash);
            var existingUser = "";
            var existingPass = "";
            var at = authority.LastIndexOf('@');
            if (at >= 0)
            {
                var creds = authority.Substring(0, at);
                authority = authority.Substring(at + 1);
                var colon = creds.IndexOf(':');
                if (colon < 0) existingUser = creds;
                else
                {
                    existingUser = creds.Substring(0, colon);
                    existingPass = creds.Substring(colon + 1);
                }
            }

            var u = string.IsNullOrEmpty(user) ? existingUser : user;
            var pw = string.IsNullOrEmpty(user) ? existingPass : (password ?? "");
            authority = authority.Trim().Trim('/');
            if (authority.Length == 0) return "";

            var cred = "";
            if (!string.IsNullOrEmpty(u))
                cred = string.IsNullOrEmpty(pw) ? u + "@" : u + ":" + pw + "@";

            var path = remotePath != null ? remotePath : pathPart;
            path = (path ?? "").Replace('\\', '/');
            if (path.Length > 0 && path[0] != '/') path = "/" + path;
            path = CollapseSlashes(path);
            path = path.TrimEnd('/');

            return scheme + cred + authority + path;
        }

        /// <summary>Removes user:pass@ from any webdav:// text for display/logs.</summary>
        public static string ScrubCredentials(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            try
            {
                return Regex.Replace(text, @"(webdavs?://)[^/@\s]+@", "$1", RegexOptions.IgnoreCase);
            }
            catch { return text; }
        }

        public static string ParentOf(string webdavPath)
        {
            var norm = NormalizeDir(webdavPath);
            if (!TryParse(norm, out var t, out _)) return norm;
            if (t.Path == "/" || t.Path.Length == 0) return norm;
            var slash = t.Path.LastIndexOf('/');
            var parent = slash <= 0 ? "/" : t.Path.Substring(0, slash);
            return t.BuildDisplayPath(parent);
        }

        public static bool IsAtServerRoot(string webdavPath)
        {
            if (!TryParse(webdavPath, out var t, out _)) return false;
            return t.Path == "/" || t.Path.Length == 0;
        }

        public static string Combine(string dir, string name)
        {
            var d = NormalizeDir(dir);
            var n = (name ?? "").Trim('/');
            if (n.Length == 0) return d;
            return d.Length == 0 ? n : d + "/" + n;
        }

        // ------------------------------------------------------------ listing
        public static List<string> ListDirectories(string webdavPath)
        {
            return List(webdavPath).Directories;
        }

        public static List<MediaItem> ListVideos(string webdavPath)
        {
            return List(webdavPath).Videos;
        }

        /// <summary>One PROPFIND Depth 1 returns both sub-folders and playable media.</summary>
        public static Listing List(string webdavPath)
        {
            var result = new Listing();
            LastError = "";
            if (!TryParse(webdavPath, out var t, out var err))
            {
                LastError = err;
                result.Error = err;
                return result;
            }

            var statusCode = 0;
            var timedOut = false;
            try
            {
                using (var http = MakeHttp(t, MetadataTimeout))
                using (var client = new WebDavClient(http))
                {
                    var parameters = new PropfindParameters
                    {
                        ApplyTo = WebDav.ApplyTo.Propfind.ResourceAndChildren,
                        RequestType = PropfindRequestType.AllProperties
                    };
                    var response = WithConnectionRetry(() =>
                        client.Propfind(ResourceUri(t, t.Path), parameters).GetAwaiter().GetResult());
                    if (response == null)
                        throw new IOException("empty PROPFIND response");
                    if (!response.IsSuccessful)
                    {
                        statusCode = response.StatusCode;
                        throw new IOException(StatusText(response.StatusCode, response.Description));
                    }

                    var requestPath = t.Path.TrimEnd('/');
                    if (requestPath.Length == 0) requestPath = "/";
                    var resources = response.Resources;
                    if (resources != null)
                    {
                        foreach (var r in resources)
                        {
                            if (r == null) continue;
                            if (IsSelfResource(r, t, requestPath)) continue;
                            var name = ResourceName(r, t);
                            if (string.IsNullOrEmpty(name) || name == "." || name == ".." || name == "/") continue;

                            if (r.IsCollection)
                            {
                                result.Directories.Add(Combine(webdavPath, name));
                            }
                            else if (MediaLibrary.IsListedMediaPath(name))
                            {
                                result.Videos.Add(new MediaItem
                                {
                                    Path = Combine(webdavPath, name),
                                    DisplayName = Path.GetFileNameWithoutExtension(name),
                                    SizeBytes = r.ContentLength ?? 0,
                                    IsImage = MediaLibrary.IsImagePath(name),
                                    IsText = MediaLibrary.IsTextPath(name)
                                });
                            }
                        }
                    }
                }

                result.Directories.Sort(StringComparer.OrdinalIgnoreCase);
                result.Videos.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex)
            {
                timedOut = IsTimeoutException(ex);
                var msg = BuildFailureMessage(t, CleanError(ex), statusCode, timedOut);
                LastError = msg;
                result.Error = msg;
                result.Directories.Clear();
                result.Videos.Clear();
            }
            return result;
        }

        // ------------------------------------------------------------ queries
        public static bool ExistsFile(string webdavPath)
        {
            return TryStat(webdavPath, out var exists, out var isDir, out _, out _, out _, out _, out _) &&
                   exists && !isDir;
        }

        public static bool ExistsDir(string webdavPath)
        {
            return TryStat(webdavPath, out var exists, out var isDir, out _, out _, out _, out _, out _) &&
                   exists && isDir;
        }

        private static bool TryStat(string webdavPath, out bool exists, out bool isDir, out long size,
            out string contentType, out string error, out int statusCode, out bool timedOut)
        {
            exists = false;
            isDir = false;
            size = -1;
            contentType = "";
            error = "";
            statusCode = 0;
            timedOut = false;
            if (!TryParse(webdavPath, out var t, out error))
                return false;
            try
            {
                using (var http = MakeHttp(t, MetadataTimeout))
                using (var client = new WebDavClient(http))
                {
                    var parameters = new PropfindParameters
                    {
                        ApplyTo = WebDav.ApplyTo.Propfind.ResourceOnly,
                        RequestType = PropfindRequestType.AllProperties
                    };
                    var response = WithConnectionRetry(() =>
                        client.Propfind(ResourceUri(t, t.Path), parameters).GetAwaiter().GetResult());
                    if (response == null)
                    {
                        error = "empty PROPFIND response";
                        return false;
                    }
                    if (!response.IsSuccessful)
                    {
                        statusCode = response.StatusCode;
                        if (response.StatusCode == 404 || response.StatusCode == 410)
                        {
                            exists = false;
                            return true;
                        }
                        error = StatusText(response.StatusCode, response.Description);
                        return false;
                    }
                    var resources = response.Resources;
                    if (resources == null || resources.Count == 0)
                    {
                        exists = false;
                        return true;
                    }
                    foreach (var r in resources)
                    {
                        if (r == null) continue;
                        exists = true;
                        isDir = r.IsCollection;
                        size = r.ContentLength ?? -1;
                        contentType = r.ContentType ?? "";
                        break;
                    }
                    return true;
                }
            }
            catch (Exception ex)
            {
                error = CleanError(ex);
                timedOut = IsTimeoutException(ex);
                statusCode = 0;
                return false;
            }
        }

        /// <summary>Read-only URL stream used by PlayRemoteStream / image buffering.</summary>
        public static string GetStreamUrl(string webdavPath)
        {
            return GetStreamUrlCore(webdavPath, out _);
        }

        /// <summary>Same as GetStreamUrl, also reporting the file size.</summary>
        public static string GetStreamUrl(string webdavPath, out long contentLength)
        {
            return GetStreamUrlCore(webdavPath, out contentLength);
        }

        private static string GetStreamUrlCore(string webdavPath, out long contentLength)
        {
            contentLength = -1;
            if (!TryParse(webdavPath, out var t, out var err))
                throw new IOException(err);
            if (t.Path == "/" || t.Path.Length == 0)
                throw new IOException("Not a file");

            long total;
            var contentType = "";
            var statOk = TryStat(webdavPath, out var exists, out var isDir, out var size, out contentType,
                out var statErr, out var statStatus, out var statTimedOut);
            if (!statOk)
            {
                // Fail fast with the metadata error and address hints. Starting
                // an infinite-timeout GET here used to leave the UI hanging.
                throw new IOException(BuildFailureMessage(t,
                    string.IsNullOrEmpty(statErr) ? "metadata request failed" : statErr,
                    statStatus, statTimedOut));
            }
            if (!exists)
                throw new IOException(BuildFailureMessage(t,
                    StatusText(404, null), 404, false));
            if (isDir)
                throw new IOException("Path is a folder: " + t.SafeAddress(t.Path));
            total = size;
            contentLength = total > 0 ? total : -1;
            if (string.IsNullOrEmpty(contentType))
                contentType = LoopbackStreamProxy.GuessContentType(t.Path);

            var uri = ResourceUri(t, t.Path);
            var http = MakeHttp(t, System.Threading.Timeout.InfiniteTimeSpan);
            var client = new WebDavClient(http);

            var url = LoopbackStreamProxy.Instance.Register((start, end) =>
            {
                var range = "bytes=" + start.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-" +
                            (end.HasValue ? end.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "");
                var parameters = new GetFileParameters
                {
                    Headers = new[] { new KeyValuePair<string, string>("Range", range) }
                };
                var response = client.GetRawFile(uri, parameters).GetAwaiter().GetResult();
                if (response == null)
                    throw new IOException("empty WebDAV response");
                if (!response.IsSuccessful || response.Stream == null)
                {
                    try { response?.Stream?.Dispose(); } catch { }
                    throw new IOException(StatusText(response.StatusCode, response.Description));
                }
                if (start > 0 && response.StatusCode == 200)
                {
                    // Server ignored Range and sent the full file: skip to the offset.
                    SkipBytes(response.Stream, start);
                }
                return response.Stream;
            }, total, contentType, () =>
            {
                try { client.Dispose(); } catch { }
                try { http.Dispose(); } catch { }
            });

            if (string.IsNullOrEmpty(url))
            {
                try { client.Dispose(); } catch { }
                try { http.Dispose(); } catch { }
                throw new IOException("Loopback proxy is unavailable");
            }
            return LoopbackStreamProxy.WithNameHint(url, t.Path);
        }

        // ------------------------------------------------------------ actions
        public static void DeleteFile(string webdavPath)
        {
            Delete(webdavPath);
        }

        public static void Delete(string webdavPath)
        {
            if (!TryParse(webdavPath, out var t, out var err))
                throw new IOException(err);
            if (t.Path == "/" || t.Path.Length == 0)
                throw new IOException("Refusing to delete the WebDAV root");
            using (var http = MakeHttp(t, MetadataTimeout))
            using (var client = new WebDavClient(http))
            {
                var response = client.Delete(ResourceUri(t, t.Path)).GetAwaiter().GetResult();
                Check(response, "DELETE");
            }
        }

        public static void Mkcol(string dirPath)
        {
            ExecuteMkcol(dirPath);
        }

        private static void ExecuteMkcol(string dirPath)
        {
            if (!TryParse(dirPath, out var t, out var err))
                throw new IOException(err);
            using (var http = MakeHttp(t, MetadataTimeout))
            using (var client = new WebDavClient(http))
            {
                var response = client.Mkcol(ResourceUri(t, t.Path)).GetAwaiter().GetResult();
                if (response == null)
                    throw new IOException("empty MKCOL response");
                // 405 = already exists on most servers.
                if (!response.IsSuccessful && response.StatusCode != 405)
                    throw new IOException("MKCOL failed: " + StatusText(response.StatusCode, response.Description));
            }
        }

        public static void Rename(string webdavPath, string newName)
        {
            if (string.IsNullOrEmpty(newName)) throw new ArgumentException("Empty name");
            if (!TryParse(webdavPath, out var t, out var err))
                throw new IOException(err);
            var slash = t.Path.TrimEnd('/').LastIndexOf('/');
            var parent = slash <= 0 ? "/" : t.Path.Substring(0, slash);
            var destPath = (parent == "/" ? "/" : parent + "/") + newName;
            MoveTo(webdavPath, t.BuildDisplayPath(destPath));
        }

        public static void MoveTo(string sourcePath, string destPath)
        {
            if (!TryParse(sourcePath, out var src, out var err)) throw new IOException(err);
            if (!TryParse(destPath, out var dst, out err)) throw new IOException(err);
            EnsureParentCollections(dst);
            using (var http = MakeHttp(src, TimeSpan.FromSeconds(60)))
            using (var client = new WebDavClient(http))
            {
                var parameters = new MoveParameters { Overwrite = false };
                var response = client.Move(ResourceUri(src, src.Path), ResourceUri(dst, dst.Path), parameters)
                    .GetAwaiter().GetResult();
                Check(response, "MOVE");
            }
        }

        public static void CopyTo(string sourcePath, string destPath)
        {
            if (!TryParse(sourcePath, out var src, out var err)) throw new IOException(err);
            if (!TryParse(destPath, out var dst, out err)) throw new IOException(err);
            EnsureParentCollections(dst);
            using (var http = MakeHttp(src, TimeSpan.FromSeconds(60)))
            using (var client = new WebDavClient(http))
            {
                var parameters = new CopyParameters { Overwrite = false };
                var response = client.Copy(ResourceUri(src, src.Path), ResourceUri(dst, dst.Path), parameters)
                    .GetAwaiter().GetResult();
                Check(response, "COPY");
            }
        }

        private static void EnsureParentCollections(Target t)
        {
            if (t.Path == "/" || t.Path.Length == 0) return;
            var segments = t.Path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length <= 1) return;
            var prefix = "";
            using (var http = MakeHttp(t, MetadataTimeout))
            using (var client = new WebDavClient(http))
            {
                for (var i = 0; i < segments.Length - 1; i++)
                {
                    prefix += "/" + segments[i];
                    try
                    {
                        var response = client.Mkcol(ResourceUri(t, prefix)).GetAwaiter().GetResult();
                        // 405 = collection exists; 301/302 from some gateways; ignore those.
                        if (response != null && !response.IsSuccessful &&
                            response.StatusCode != 405 && response.StatusCode != 301 && response.StatusCode != 302)
                            throw new IOException("Cannot create folder '" + segments[i] + "': " +
                                                  StatusText(response.StatusCode, response.Description));
                    }
                    catch (IOException) { throw; }
                    catch (Exception ex) { throw new IOException(CleanError(ex)); }
                }
            }
        }

        // ------------------------------------------------------------ transfers
        /// <summary>
        /// Downloads a WebDAV file to a local path on the calling thread.
        /// When <paramref name="maxBytes"/> is greater than zero, the download
        /// is refused (before the transfer and again in the read loop, so a
        /// lying Content-Length cannot bypass it) once it would exceed the cap.
        /// </summary>
        public static void DownloadTo(string webdavPath, string localPath, long maxBytes = 0)
        {
            DownloadInternal(webdavPath, localPath, null, maxBytes);
        }

        /// <summary>
        /// Copies a WebDAV file into the local transfer cache on a worker
        /// thread; poll <see cref="RemoteTransferJob"/> for progress. Used for
        /// image buffering, where a temporary file is required.
        /// </summary>
        public static RemoteTransferJob StartDownloadToCache(string webdavPath, string tempRoot, long sizeHint = 0)
        {
            var root = string.IsNullOrEmpty(tempRoot) ? FileOps.TempDir() : tempRoot;
            var dir = Path.Combine(root, "webdav");
            Directory.CreateDirectory(dir);
            var local = Path.Combine(dir,
                Guid.NewGuid().ToString("N").Substring(0, 8) + "_" + Sanitize(FileOps.NameOf(webdavPath)));
            var job = new RemoteTransferJob(webdavPath, local, sizeHint);
            job.Phase = "Connecting...";
            var worker = new Thread(() =>
            {
                try
                {
                    DownloadInternal(webdavPath, local, job);
                }
                catch (Exception ex)
                {
                    job.Error = CleanError(ex);
                }
                finally
                {
                    job.Done = true;
                    RemoteTransferActivity.Clear();
                }
            })
            { IsBackground = true, Name = "KuruWebDavDownload" };
            worker.Start();
            return job;
        }

        private static void DownloadInternal(string webdavPath, string localPath, RemoteTransferJob job,
            long maxBytes = 0)
        {
            if (!TryParse(webdavPath, out var t, out var err))
                throw new IOException(err);
            if (t.Path == "/" || t.Path.Length == 0)
                throw new IOException("Not a file");

            long total = job != null ? job.Total : 0;
            if (!TryStat(webdavPath, out var exists, out var isDir, out var size, out _, out var statErr,
                    out var statStatus, out var statTimedOut))
            {
                throw new IOException(BuildFailureMessage(t,
                    string.IsNullOrEmpty(statErr) ? "metadata request failed" : statErr,
                    statStatus, statTimedOut));
            }
            if (!exists) throw new FileNotFoundException(BuildFailureMessage(t, StatusText(404, null), 404, false));
            if (isDir) throw new IOException("Path is a folder: " + t.SafeAddress(t.Path));
            if (size > 0) total = size;
            if (maxBytes > 0 && total > maxBytes)
                throw new IOException("File too large (over " + (maxBytes / (1024 * 1024)) + " MB)");

            var dir = Path.GetDirectoryName(Path.GetFullPath(localPath));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var http = MakeHttp(t, System.Threading.Timeout.InfiniteTimeSpan);
            try
            {
                using (var client = new WebDavClient(http))
                {
                    var response = client.GetRawFile(ResourceUri(t, t.Path)).GetAwaiter().GetResult();
                    if (response == null) throw new IOException("empty WebDAV response");
                    if (!response.IsSuccessful || response.Stream == null)
                    {
                        try { response?.Stream?.Dispose(); } catch { }
                        throw new IOException(StatusText(response.StatusCode, response.Description));
                    }
                    using (var source = response.Stream)
                    using (var file = new FileStream(localPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        if (total <= 0)
                        {
                            try { if (source.CanSeek) total = source.Length; } catch { }
                        }
                        if (job != null)
                        {
                            Interlocked.Exchange(ref job.Total, total);
                            job.Phase = "Downloading...";
                        }
                        var buffer = new byte[64 * 1024];
                        long done = 0;
                        var started = DateTime.UtcNow;
                        while (true)
                        {
                            var read = source.Read(buffer, 0, buffer.Length);
                            if (read <= 0) break;
                            file.Write(buffer, 0, read);
                            done += read;
                            if (maxBytes > 0 && done > maxBytes)
                                throw new IOException("File too large (over " + (maxBytes / (1024 * 1024)) + " MB)");
                            if (job != null)
                            {
                                Interlocked.Exchange(ref job.Bytes, done);
                                Interlocked.Exchange(ref job.Total, total);
                            }
                            else
                            {
                                var frac = total > 0 ? Math.Min(1f, done / (float)total) : 0f;
                                var ms = Math.Max(1.0, (DateTime.UtcNow - started).TotalMilliseconds);
                                RemoteTransferActivity.Report(RemoteTransferJob.Format(done, total, ms), frac);
                            }
                        }
                        file.Flush();
                    }
                }
            }
            finally
            {
                try { http.Dispose(); } catch { }
                if (job == null) RemoteTransferActivity.Clear();
            }
        }

        public static void UploadFromLocal(string localPath, string webdavPath)
        {
            if (!File.Exists(localPath)) throw new FileNotFoundException(localPath);
            if (!TryParse(webdavPath, out var t, out var err))
                throw new IOException(err);
            if (t.Path == "/" || t.Path.Length == 0)
                throw new IOException("Not a file");

            EnsureParentCollections(t);
            var size = 0L;
            try { size = new FileInfo(localPath).Length; } catch { }
            RemoteTransferActivity.Report("Uploading...  " + FileOps.NameOf(webdavPath), 0f);

            var http = MakeHttp(t, System.Threading.Timeout.InfiniteTimeSpan);
            try
            {
                using (var client = new WebDavClient(http))
                using (var file = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var parameters = new PutFileParameters
                    {
                        ContentType = new MediaTypeHeaderValue(LoopbackStreamProxy.GuessContentType(localPath))
                    };
                    var response = client.PutFile(ResourceUri(t, t.Path), file, parameters).GetAwaiter().GetResult();
                    Check(response, "PUT");
                }
            }
            finally
            {
                try { http.Dispose(); } catch { }
                RemoteTransferActivity.Report("Uploading...  " + FileOps.NameOf(webdavPath), size > 0 ? 1f : 0f);
            }
        }

        // ------------------------------------------------------------ recents / obfuscation
        private const string RecentKey = "kuruplayer_webdav_recent_v1";
        public const int RecentMax = 4;

        private static bool TryAddRecent(List<RecentLocation> result, WebDavRecentLocation item)
        {
            if (result == null || item == null || string.IsNullOrEmpty(item.Address)) return false;
            var address = ScrubCredentials(item.Address).Trim();
            if (!IsWebDav(address)) return false;
            for (var i = 0; i < result.Count; i++)
            {
                if (string.Equals(result[i].Address, address, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            result.Add(new RecentLocation
            {
                Address = address,
                User = item.User ?? "",
                Password = Deobfuscate(item.Password ?? ""),
                Token = Deobfuscate(item.Token ?? ""),
                UseBearer = item.UseBearer,
                TrustSelfSigned = item.TrustSelfSigned
            });
            return true;
        }

        public static List<RecentLocation> LoadRecent()
        {
            var result = new List<RecentLocation>();
            lock (RecentLock)
            {
                try
                {
                    var stored = PlayerPrefs.GetString(RecentKey, "");
                    if (string.IsNullOrEmpty(stored)) return result;
                    var trimmed = stored.Trim();
                    if (trimmed.StartsWith("{", StringComparison.Ordinal))
                    {
                        // Legacy single-object format {"items":[...]}. It used a
                        // private nested wrapper type, which JsonUtility could
                        // not round-trip on IL2CPP; keep reading it for migration.
                        var file = JsonUtility.FromJson<WebDavRecentFile>(trimmed);
                        if (file != null && file.items != null)
                        {
                            foreach (var item in file.items)
                            {
                                if (TryAddRecent(result, item) && result.Count >= RecentMax) break;
                            }
                        }
                        return result;
                    }

                    // Current format: one JSON object per line, like the SMB
                    // recents. Each record is a top-level [Serializable] type.
                    foreach (var raw in stored.Split('\n'))
                    {
                        var line = raw.Trim();
                        if (line.Length == 0) continue;
                        WebDavRecentLocation entry = null;
                        if (line.StartsWith("{", StringComparison.Ordinal))
                        {
                            try { entry = JsonUtility.FromJson<WebDavRecentLocation>(line); }
                            catch { entry = null; }
                        }
                        if (entry == null)
                            entry = new WebDavRecentLocation { Address = line };
                        if (TryAddRecent(result, entry) && result.Count >= RecentMax) break;
                    }
                }
                catch { }
            }
            return result;
        }

        public static void SaveRecent(List<RecentLocation> list)
        {
            lock (RecentLock)
            {
                try
                {
                    var lines = new List<string>();
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (list != null)
                    {
                        foreach (var item in list)
                        {
                            if (item == null || string.IsNullOrEmpty(item.Address)) continue;
                            var address = ScrubCredentials(item.Address).Trim();
                            if (!IsWebDav(address)) continue;
                            if (!seen.Add(address)) continue;
                            lines.Add(JsonUtility.ToJson(new WebDavRecentLocation
                            {
                                Address = address,
                                User = item.User ?? "",
                                Password = Obfuscate(item.Password ?? ""),
                                Token = Obfuscate(item.Token ?? ""),
                                UseBearer = item.UseBearer,
                                TrustSelfSigned = item.TrustSelfSigned
                            }));
                            if (lines.Count >= RecentMax) break;
                        }
                    }
                    PlayerPrefs.SetString(RecentKey, string.Join("\n", lines.ToArray()));
                    PlayerPrefs.Save();
                }
                catch { }
            }
        }

        public static void RememberRecent(string fullPath, string user, string password, string token,
            bool useBearer, bool trustSelfSigned)
        {
            if (!TryParse(fullPath, out var t, out _)) return;
            var address = t.SafeAddress(t.Path);
            var list = LoadRecent();
            for (var i = list.Count - 1; i >= 0; i--)
            {
                if (string.Equals(list[i].Address, address, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(list[i].User ?? "", user ?? "", StringComparison.Ordinal))
                    list.RemoveAt(i);
            }
            list.Insert(0, new RecentLocation
            {
                Address = address,
                User = user ?? "",
                Password = password ?? "",
                Token = token ?? "",
                UseBearer = useBearer,
                TrustSelfSigned = trustSelfSigned
            });
            while (list.Count > RecentMax)
                list.RemoveAt(list.Count - 1);
            SaveRecent(list);
        }

        private static readonly byte[] ObfKey =
        {
            0x4B, 0x75, 0x72, 0x75, 0x50, 0x6C, 0x61, 0x79,
            0x65, 0x72, 0x32, 0x30, 0x32, 0x36, 0x57, 0x44
        };
        private const string ObfPrefix = "ob1:";

        /// <summary>Simple reversible obfuscation for PlayerPrefs secrets.</summary>
        public static string Obfuscate(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            try
            {
                var data = Encoding.UTF8.GetBytes(plain);
                for (var i = 0; i < data.Length; i++)
                    data[i] ^= (byte)(ObfKey[i % ObfKey.Length] ^ (byte)((i * 31 + 17) & 0xFF));
                return ObfPrefix + Convert.ToBase64String(data);
            }
            catch { return ""; }
        }

        public static string Deobfuscate(string stored)
        {
            if (string.IsNullOrEmpty(stored)) return "";
            if (!stored.StartsWith(ObfPrefix, StringComparison.Ordinal)) return stored;
            try
            {
                var data = Convert.FromBase64String(stored.Substring(ObfPrefix.Length));
                for (var i = 0; i < data.Length; i++)
                    data[i] ^= (byte)(ObfKey[i % ObfKey.Length] ^ (byte)((i * 31 + 17) & 0xFF));
                return Encoding.UTF8.GetString(data);
            }
            catch { return ""; }
        }

        // ------------------------------------------------------------ internals
        private static HttpClient MakeHttp(Target t, TimeSpan timeout)
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                UseProxy = false
            };
            if (TrustSelfSigned)
                handler.ServerCertificateCustomValidationCallback = (req, cert, chain, errors) => true;

            var http = new HttpClient(handler, true) { Timeout = timeout };
            if (UseBearer && !string.IsNullOrEmpty(Token))
            {
                http.DefaultRequestHeaders.Authorization =
                    new AuthenticationHeaderValue("Bearer", Token);
            }
            else if (!string.IsNullOrEmpty(t.User))
            {
                var token = Convert.ToBase64String(Encoding.UTF8.GetBytes(t.User + ":" + t.Password));
                http.DefaultRequestHeaders.Authorization =
                    new AuthenticationHeaderValue("Basic", token);
            }
            try { http.DefaultRequestHeaders.UserAgent.ParseAdd("KuruPlayer/1.0"); } catch { }
            return http;
        }

        private static Uri ResourceUri(Target t, string decodedPath)
        {
            var baseUri = new Uri(t.Scheme + "://" + t.Authority + "/");
            var sb = new StringBuilder();
            var segments = (decodedPath ?? "/").Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < segments.Length; i++)
            {
                sb.Append('/');
                sb.Append(Uri.EscapeDataString(segments[i]));
            }
            if (sb.Length == 0) sb.Append('/');
            return new Uri(baseUri, sb.ToString());
        }

        private static bool IsSelfResource(WebDavResource r, Target t, string requestPath)
        {
            var path = ResourcePath(r != null ? r.Uri : null, t);
            if (path.Length == 0) return false;
            path = path.TrimEnd('/');
            if (path.Length == 0) path = "/";
            return string.Equals(path, requestPath, StringComparison.OrdinalIgnoreCase);
        }

        private static string ResourceName(WebDavResource r, Target t)
        {
            if (r == null) return "";
            var path = ResourcePath(r.Uri, t);
            var trimmed = path.TrimEnd('/');
            var slash = trimmed.LastIndexOf('/');
            var name = slash >= 0 ? trimmed.Substring(slash + 1) : trimmed;
            if (string.IsNullOrEmpty(name)) name = r.DisplayName ?? "";
            return name;
        }

        private static string ResourcePath(string resourceUri, Target t)
        {
            if (string.IsNullOrEmpty(resourceUri)) return "";
            try
            {
                if (Uri.TryCreate(resourceUri, UriKind.Absolute, out var abs))
                    return SafeUnescape(abs.AbsolutePath);
                var baseUri = new Uri(t.Scheme + "://" + t.Authority + "/");
                if (Uri.TryCreate(baseUri, resourceUri, out var rel))
                    return SafeUnescape(rel.AbsolutePath);
            }
            catch { }
            return SafeUnescape(resourceUri);
        }

        private static void Check(WebDavResponse response, string operation)
        {
            if (response == null)
                throw new IOException(operation + " failed: empty response");
            if (!response.IsSuccessful)
                throw new IOException(operation + " failed: " + StatusText(response.StatusCode, response.Description));
        }

        // One automatic retry for connection-level drops: a metadata PROPFIND
        // is cheap and idempotent, and phone Wi-Fi drops connections silently
        // (the request never reaches the server, the client just waits out the
        // timeout). Timeouts and HTTP error statuses are not retried: the
        // first means a dead link, the second a real server answer.
        private static T WithConnectionRetry<T>(Func<T> call)
        {
            try { return call(); }
            catch (HttpRequestException)
            {
                Thread.Sleep(350);
                return call();
            }
        }

        private static string StatusText(int status, string description)
        {
            if (status == 404)
                return "HTTP 404 Not Found: the path does not exist on the server";
            var d = (description ?? "").Trim();
            return d.Length == 0
                ? "HTTP " + status.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : "HTTP " + status.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + d;
        }

        /// <summary>
        /// Multi-line, actionable message for a failed WebDAV operation. The
        /// first line names the effective target; follow-up lines explain the
        /// usual address mistakes (server root vs. URL path, default port).
        /// </summary>
        public static string BuildFailureMessage(Target t, string error, int statusCode, bool timedOut)
        {
            var target = t != null ? t.SafeAddress(t.Path) : "";
            var first = string.IsNullOrEmpty(error) ? "Unknown error" : error;
            var firstLineEnd = first.IndexOf('\n');
            if (firstLineEnd >= 0) first = first.Substring(0, firstLineEnd);
            var sb = new StringBuilder();
            sb.Append("Cannot open ").Append(target).Append(": ").Append(first);
            if (t == null)
                return sb.ToString();

            if (statusCode == 404 || statusCode == 410)
            {
                sb.Append('\n')
                  .Append("The WebDAV address is relative to the server root. With wsgidav --root=SHARE the share root is the address root: drop /SHARE and use webdav://HOST:PORT.");
            }
            else if (statusCode == 401)
            {
                sb.Append('\n')
                  .Append("The server requires a login: fill User/Password, or enable the Bearer token option.");
            }
            else if (statusCode == 403)
            {
                sb.Append('\n')
                  .Append("Access denied: check the share permissions and the credentials.");
            }
            else if (statusCode == 405 || statusCode == 501)
            {
                sb.Append('\n')
                  .Append("The server rejected PROPFIND. Check that the address points to a WebDAV endpoint, not a regular web page.");
            }

            if (!t.PortSpecified)
            {
                var defaultPort = t.Secure ? "443 (webdavs)" : "80 (webdav)";
                sb.Append('\n')
                  .Append("No port was given, so the URL uses port ").Append(defaultPort)
                  .Append(". If the server runs on 8080 (wsgidav --port=8080), include :8080 in the address.");
            }
            else if (timedOut || statusCode == 0)
            {
                sb.Append('\n')
                  .Append("Check that the server is reachable from the headset at ").Append(t.Authority).Append('.');
            }
            return sb.ToString();
        }

        private static bool IsTimeoutException(Exception ex)
        {
            if (ex == null) return false;
            var root = ex is AggregateException agg && agg.InnerException != null ? agg.InnerException : ex;
            var baseEx = root.GetBaseException() ?? root;
            if (baseEx is OperationCanceledException || baseEx is TimeoutException)
                return true;
            var msg = baseEx.Message ?? "";
            return msg.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   msg.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string CleanError(Exception ex)
        {
            if (ex == null) return "Unknown error";
            var root = ex is AggregateException agg && agg.InnerException != null ? agg.InnerException : ex;
            var baseEx = root.GetBaseException() != null ? root.GetBaseException() : root;
            var message = baseEx.Message;
            // HttpClient timeouts surface as TaskCanceledException with a
            // generic "canceled" text; say what actually happened instead.
            if (baseEx is OperationCanceledException)
                message = "Request timed out: the server did not respond";
            if (string.IsNullOrEmpty(message)) message = root.Message ?? "Unknown error";
            message = ScrubCredentials(message).Replace("\r\n", "\n").Replace('\r', '\n');
            var lines = message.Split('\n');
            var sb = new StringBuilder(message.Length);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (line.Length == 0) continue;
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(line);
            }
            message = sb.Length > 0 ? sb.ToString() : "Unknown error";
            var limit = message.IndexOf('\n') >= 0 ? 700 : 240;
            if (message.Length > limit) message = message.Substring(0, limit) + "...";
            return message;
        }

        private static string SafeUnescape(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            try { return Uri.UnescapeDataString(value); }
            catch { return value; }
        }

        private static string CollapseSlashes(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            var sb = new StringBuilder(path.Length);
            var lastSlash = false;
            for (var i = 0; i < path.Length; i++)
            {
                var c = path[i];
                if (c == '/')
                {
                    if (lastSlash) continue;
                    lastSlash = true;
                }
                else lastSlash = false;
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static void SkipBytes(Stream stream, long count)
        {
            var buffer = new byte[64 * 1024];
            while (count > 0)
            {
                var want = (int)Math.Min(buffer.Length, count);
                var read = stream.Read(buffer, 0, want);
                if (read <= 0) break;
                count -= read;
            }
        }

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

    /// <summary>
    /// One recent WebDAV location, persisted one JSON object per line in
    /// PlayerPrefs. Top-level public type (like SmbRecentLocation) so Unity's
    /// JsonUtility serializes it reliably under IL2CPP.
    /// </summary>
    [Serializable]
    public sealed class WebDavRecentLocation
    {
        public string Address = "";
        public string User = "";
        public string Password = "";
        public string Token = "";
        public bool UseBearer;
        public bool TrustSelfSigned;
    }

    /// <summary>Legacy wrapper {"items":[...]} kept only for loading old recents.</summary>
    [Serializable]
    public sealed class WebDavRecentFile
    {
        public List<WebDavRecentLocation> items = new List<WebDavRecentLocation>();
    }
}
