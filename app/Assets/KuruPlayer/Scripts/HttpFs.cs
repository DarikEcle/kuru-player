using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace KuruPlayer
{
    /// <summary>
    /// Direct HTTP / HTTPS media URLs. A plain URL is handed to the player
    /// untouched (ExoPlayer streams it directly); a URL with Basic
    /// credentials (user:pass@host) is streamed through
    /// <see cref="LoopbackStreamProxy"/>, which adds the Authorization header
    /// and supports Range. HEAD probing feeds the URL-video panel status.
    /// </summary>
    public static class HttpFs
    {
        private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(15);
        private const int CopyBuffer = 64 * 1024;

        /// <summary>Accept self-signed HTTPS certificates for probe and proxy.</summary>
        public static bool TrustSelfSigned = false;

        public sealed class ProbeResult
        {
            public bool Ok;
            public int StatusCode;
            public long ContentLength = -1;
            public string ContentType = "";
            public bool AcceptRanges;
            public string FinalUrl = "";
            public string Error = "";
        }

        public static bool IsHttp(string path)
        {
            return !string.IsNullOrEmpty(path) &&
                   (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Splits user:pass@ out of an http(s) URL. The password is kept raw
        /// (never URL-decoded/encoded) to match how addresses are built.
        /// </summary>
        public static bool TryParseAuth(string url, out string cleanUrl,
            out string user, out string password, out bool hasAuth)
        {
            cleanUrl = url ?? "";
            user = "";
            password = "";
            hasAuth = false;
            if (string.IsNullOrWhiteSpace(url)) return false;
            try
            {
                var uri = new Uri(url.Trim());
                if (!string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
                    return false;
                var info = uri.UserInfo;
                if (!string.IsNullOrEmpty(info))
                {
                    hasAuth = true;
                    var colon = info.IndexOf(':');
                    if (colon < 0) user = info;
                    else
                    {
                        user = info.Substring(0, colon);
                        password = info.Substring(colon + 1);
                    }
                }
                cleanUrl = uri.Scheme + "://" + uri.Authority + uri.PathAndQuery;
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Inserts user:pass@ verbatim when the URL has no credentials yet.</summary>
        public static string WithCredentials(string rawUrl, string user, string password)
        {
            var u = (rawUrl ?? "").Trim();
            if (u.Length == 0) return "";
            if (!TryParseAuth(u, out var cleanUrl, out _, out _, out var hasAuth))
                return u;
            if (hasAuth || string.IsNullOrEmpty(user))
                return u;
            var sep = cleanUrl.IndexOf("://", StringComparison.Ordinal);
            if (sep < 0) return u;
            var cred = string.IsNullOrEmpty(password) ? user + "@" : user + ":" + password + "@";
            return cleanUrl.Substring(0, sep + 3) + cred + cleanUrl.Substring(sep + 3);
        }

        public static string ScrubCredentials(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            try
            {
                return Regex.Replace(text, @"(https?://)[^/@\s]+@", "$1", RegexOptions.IgnoreCase);
            }
            catch { return text; }
        }

        /// <summary>HEAD probe (falls back to GET Range: bytes=0-0 when HEAD is rejected).</summary>
        public static ProbeResult Probe(string rawUrl)
        {
            var result = new ProbeResult { FinalUrl = ScrubCredentials(rawUrl ?? "") };
            if (!TryParseAuth(rawUrl, out var cleanUrl, out var user, out var password, out var hasAuth))
            {
                result.Error = "Invalid URL (http:// or https:// required)";
                return result;
            }

            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                UseProxy = false
            };
            if (TrustSelfSigned)
                handler.ServerCertificateCustomValidationCallback = (a, b, c, d) => true;

            using (var http = new HttpClient(handler, true) { Timeout = ProbeTimeout })
            {
                if (hasAuth)
                {
                    var token = Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + password));
                    http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", token);
                }
                try { http.DefaultRequestHeaders.UserAgent.ParseAdd("KuruPlayer/1.0"); } catch { }

                ProbeResult head = null;
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Head, cleanUrl))
                    {
                        var resp = http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
                        head = new ProbeResult();
                        FillFromResponse(head, resp, cleanUrl);
                        resp.Dispose();
                    }
                }
                catch (Exception ex)
                {
                    result.Error = CleanError(ex);
                    result.FinalUrl = ScrubCredentials(cleanUrl);
                }

                if (head != null && head.Ok)
                    return head;

                // Some servers reject HEAD (405/501/403); try a single-byte Range GET.
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, cleanUrl))
                    {
                        req.Headers.Range = new RangeHeaderValue(0, 0);
                        var resp = http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
                        var get = new ProbeResult();
                        FillFromResponse(get, resp, cleanUrl);
                        var contentRange = resp.Content.Headers.ContentRange;
                        if (contentRange != null && contentRange.Length.HasValue)
                            get.ContentLength = contentRange.Length.Value;
                        else if (get.StatusCode == 200)
                            get.ContentLength = resp.Content.Headers.ContentLength ?? -1;
                        if (get.StatusCode == 206)
                            get.AcceptRanges = true;
                        resp.Dispose();
                        if (get.Ok)
                            return get;
                        if (head != null && !string.IsNullOrEmpty(head.Error))
                            return head;
                        return get;
                    }
                }
                catch (Exception ex)
                {
                    if (head != null && !string.IsNullOrEmpty(head.Error))
                        return head;
                    result.Error = CleanError(ex);
                    result.FinalUrl = ScrubCredentials(cleanUrl);
                    return result;
                }
            }
        }

        private static void FillFromResponse(ProbeResult target, HttpResponseMessage resp, string cleanUrl)
        {
            var code = (int)resp.StatusCode;
            target.StatusCode = code;
            target.Ok = resp.IsSuccessStatusCode;
            target.ContentLength = resp.Content.Headers.ContentLength ?? -1;
            target.ContentType = resp.Content.Headers.ContentType != null
                ? resp.Content.Headers.ContentType.MediaType ?? ""
                : "";
            target.AcceptRanges = resp.Headers.AcceptRanges != null &&
                                  resp.Headers.AcceptRanges.Any(v => string.Equals(v, "bytes", StringComparison.OrdinalIgnoreCase));
            var finalUri = resp.RequestMessage != null ? resp.RequestMessage.RequestUri : null;
            target.FinalUrl = ScrubCredentials(finalUri != null ? finalUri.AbsoluteUri : cleanUrl);
            if (!target.Ok)
            {
                var reason = (resp.ReasonPhrase ?? "").Trim();
                target.Error = "HTTP " + code.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                               (reason.Length > 0 ? " " + reason : "");
            }
        }

        /// <summary>
        /// Returns what the player should open: the original URL when it has
        /// no credentials (direct streaming), otherwise a loopback proxy URL
        /// that forwards Authorization and Range. One token per call; release
        /// with LoopbackStreamProxy.ReleaseUrl.
        /// </summary>
        public static string GetStreamUrl(string rawUrl)
        {
            return GetStreamUrlCore(rawUrl, false, out _);
        }

        /// <summary>
        /// Same as GetStreamUrl, but also reports the remote file size when
        /// the server announces it. Used for the name + size resume key.
        /// </summary>
        public static string GetStreamUrl(string rawUrl, out long contentLength)
        {
            return GetStreamUrlCore(rawUrl, true, out contentLength);
        }

        private static string GetStreamUrlCore(string rawUrl, bool needLength, out long contentLength)
        {
            contentLength = -1;
            if (!TryParseAuth(rawUrl, out var cleanUrl, out var user, out var password, out var hasAuth))
                throw new IOException("Invalid URL (http:// or https:// required)");
            if (!hasAuth && !needLength)
                return rawUrl.Trim();

            // A URL without credentials streams directly. Probe only to learn
            // the size for the resume key; a failed probe must not block it.
            var probe = Probe(rawUrl);
            contentLength = probe.Ok && probe.ContentLength > 0 ? probe.ContentLength : -1;
            if (!hasAuth)
                return rawUrl.Trim();
            if (!probe.Ok)
                throw new IOException(string.IsNullOrEmpty(probe.Error) ? "URL check failed" : probe.Error);

            var total = probe.ContentLength > 0 ? probe.ContentLength : -1;
            var contentType = string.IsNullOrEmpty(probe.ContentType)
                ? LoopbackStreamProxy.GuessContentType(cleanUrl)
                : probe.ContentType;
            var authHeader = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + password));
            var finalUrl = cleanUrl;

            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                UseProxy = false
            };
            if (TrustSelfSigned)
                handler.ServerCertificateCustomValidationCallback = (a, b, c, d) => true;
            var http = new HttpClient(handler, true) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
            try { http.DefaultRequestHeaders.UserAgent.ParseAdd("KuruPlayer/1.0"); } catch { }

            var url = LoopbackStreamProxy.Instance.Register((start, end) =>
            {
                var req = new HttpRequestMessage(HttpMethod.Get, finalUrl);
                req.Headers.TryAddWithoutValidation("Authorization", authHeader);
                var range = "bytes=" + start.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-" +
                            (end.HasValue ? end.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "");
                req.Headers.TryAddWithoutValidation("Range", range);
                var resp = http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
                int code = (int)resp.StatusCode;
                if (resp.StatusCode != System.Net.HttpStatusCode.OK &&
                    resp.StatusCode != System.Net.HttpStatusCode.PartialContent)
                {
                    resp.Dispose();
                    throw new IOException("HTTP " + code.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                var stream = resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult();
                if (start > 0 && code == 200)
                    SkipBytes(stream, start);
                return new ResponseStream(resp, stream);
            }, total, contentType, () => { try { http.Dispose(); } catch { } });

            if (string.IsNullOrEmpty(url))
            {
                try { http.Dispose(); } catch { }
                throw new IOException("Loopback proxy is unavailable");
            }
            return LoopbackStreamProxy.WithNameHint(url, cleanUrl);
        }

        /// <summary>
        /// URL for UnityWebRequestTexture: the cleaned URL when public, a
        /// loopback proxy URL when the address carries Basic credentials.
        /// Release a proxy result with LoopbackStreamProxy.ReleaseUrl after
        /// the texture has arrived.
        /// </summary>
        public static string GetImageUrl(string rawUrl)
        {
            if (!TryParseAuth(rawUrl, out var cleanUrl, out _, out _, out var hasAuth))
                throw new IOException("Invalid URL (http:// or https:// required)");
            return hasAuth ? GetStreamUrl(rawUrl) : cleanUrl;
        }

        /// <summary>Downloads an http(s) file (with optional Basic auth) to a local path.</summary>
        public static void DownloadTo(string rawUrl, string localPath)
        {
            if (!TryParseAuth(rawUrl, out var cleanUrl, out var user, out var password, out var hasAuth))
                throw new IOException("Invalid URL (http:// or https:// required)");

            var dir = Path.GetDirectoryName(Path.GetFullPath(localPath));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                UseProxy = false
            };
            if (TrustSelfSigned)
                handler.ServerCertificateCustomValidationCallback = (a, b, c, d) => true;
            using (var http = new HttpClient(handler, true) { Timeout = System.Threading.Timeout.InfiniteTimeSpan })
            {
                var req = new HttpRequestMessage(HttpMethod.Get, cleanUrl);
                if (hasAuth)
                {
                    var token = Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + password));
                    req.Headers.TryAddWithoutValidation("Authorization", "Basic " + token);
                }
                try { http.DefaultRequestHeaders.UserAgent.ParseAdd("KuruPlayer/1.0"); } catch { }
                using (var resp = http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
                {
                    int code = (int)resp.StatusCode;
                    if (!resp.IsSuccessStatusCode)
                        throw new IOException("HTTP " + code.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    var total = resp.Content.Headers.ContentLength ?? -1;
                    using (var source = resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                    using (var file = new FileStream(localPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        var buffer = new byte[CopyBuffer];
                        long done = 0;
                        var started = DateTime.UtcNow;
                        while (true)
                        {
                            var read = source.Read(buffer, 0, buffer.Length);
                            if (read <= 0) break;
                            file.Write(buffer, 0, read);
                            done += read;
                            var ms = Math.Max(1.0, (DateTime.UtcNow - started).TotalMilliseconds);
                            var frac = total > 0 ? Math.Min(1f, done / (float)total) : 0f;
                            RemoteTransferActivity.Report(RemoteTransferJob.Format(done, total, ms), frac);
                        }
                        file.Flush();
                    }
                }
            }
            RemoteTransferActivity.Clear();
        }

        // ------------------------------------------------------------ recents
        private const string RecentKey = "kuruplayer_http_recent_v1";
        public const int RecentMax = 4;

        [Serializable]
        public sealed class RecentLocation
        {
            public string Address = "";
            public string User = "";
            public string Password = "";
        }

        private static readonly object RecentLock = new object();

        private static bool TryAddRecent(List<RecentLocation> result, HttpRecentLocation item)
        {
            if (result == null || item == null || string.IsNullOrEmpty(item.Address)) return false;
            var address = ScrubCredentials(item.Address).Trim();
            if (!IsHttp(address)) return false;
            for (var i = 0; i < result.Count; i++)
            {
                if (string.Equals(result[i].Address, address, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            result.Add(new RecentLocation
            {
                Address = address,
                User = item.User ?? "",
                Password = WebDavFs.Deobfuscate(item.Password ?? "")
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
                    var stored = UnityEngine.PlayerPrefs.GetString(RecentKey, "");
                    if (string.IsNullOrEmpty(stored)) return result;
                    var trimmed = stored.Trim();
                    if (trimmed.StartsWith("{", StringComparison.Ordinal))
                    {
                        // Legacy single-object format {"items":[...]}.
                        var file = UnityEngine.JsonUtility.FromJson<HttpRecentFile>(trimmed);
                        if (file != null && file.items != null)
                        {
                            foreach (var item in file.items)
                            {
                                if (TryAddRecent(result, item) && result.Count >= RecentMax) break;
                            }
                        }
                        return result;
                    }

                    // Current format: one JSON object per line, like the SMB recents.
                    foreach (var raw in stored.Split('\n'))
                    {
                        var line = raw.Trim();
                        if (line.Length == 0) continue;
                        HttpRecentLocation entry = null;
                        if (line.StartsWith("{", StringComparison.Ordinal))
                        {
                            try { entry = UnityEngine.JsonUtility.FromJson<HttpRecentLocation>(line); }
                            catch { entry = null; }
                        }
                        if (entry == null)
                            entry = new HttpRecentLocation { Address = line };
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
                            if (!IsHttp(address)) continue;
                            if (!seen.Add(address)) continue;
                            lines.Add(UnityEngine.JsonUtility.ToJson(new HttpRecentLocation
                            {
                                Address = address,
                                User = item.User ?? "",
                                Password = WebDavFs.Obfuscate(item.Password ?? "")
                            }));
                            if (lines.Count >= RecentMax) break;
                        }
                    }
                    UnityEngine.PlayerPrefs.SetString(RecentKey, string.Join("\n", lines.ToArray()));
                    UnityEngine.PlayerPrefs.Save();
                }
                catch { }
            }
        }

        public static void RememberRecent(string fullUrl, string user, string password)
        {
            if (!IsHttp(fullUrl)) return;
            if (!TryParseAuth(fullUrl, out var cleanUrl, out _, out _, out _)) return;
            var address = ScrubCredentials(cleanUrl);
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
                Password = password ?? ""
            });
            while (list.Count > RecentMax)
                list.RemoveAt(list.Count - 1);
            SaveRecent(list);
        }

        private static string CleanError(Exception ex)
        {
            if (ex == null) return "Unknown error";
            var root = ex is AggregateException agg && agg.InnerException != null ? agg.InnerException : ex;
            var message = root.GetBaseException() != null ? root.GetBaseException().Message : root.Message;
            if (string.IsNullOrEmpty(message)) message = root.Message ?? "Unknown error";
            message = ScrubCredentials(message).Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (message.Length > 240) message = message.Substring(0, 240) + "...";
            return message;
        }

        private static void SkipBytes(Stream stream, long count)
        {
            var buffer = new byte[CopyBuffer];
            while (count > 0)
            {
                var want = (int)Math.Min(buffer.Length, count);
                var read = stream.Read(buffer, 0, want);
                if (read <= 0) break;
                count -= read;
            }
        }

        /// <summary>Keeps an HttpResponseMessage alive for the lifetime of its content stream.</summary>
        private sealed class ResponseStream : Stream
        {
            private readonly HttpResponseMessage _response;
            private readonly Stream _inner;

            public ResponseStream(HttpResponseMessage response, Stream inner)
            {
                _response = response;
                _inner = inner;
            }

            public override bool CanRead => _inner.CanRead;
            public override bool CanSeek => _inner.CanSeek;
            public override bool CanWrite => false;
            public override long Length => _inner.Length;
            public override long Position
            {
                get => _inner.Position;
                set => _inner.Position = value;
            }

            public override void Flush() => _inner.Flush();
            public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
            public override System.Threading.Tasks.Task<int> ReadAsync(byte[] buffer, int offset, int count,
                CancellationToken cancellationToken) => _inner.ReadAsync(buffer, offset, count, cancellationToken);
            public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    try { _inner.Dispose(); } catch { }
                    try { _response.Dispose(); } catch { }
                }
                base.Dispose(disposing);
            }
        }
    }

    /// <summary>One recent URL-video location, stored one JSON object per line.</summary>
    [Serializable]
    public sealed class HttpRecentLocation
    {
        public string Address = "";
        public string User = "";
        public string Password = "";
    }

    /// <summary>Legacy wrapper {"items":[...]} kept only for loading old recents.</summary>
    [Serializable]
    public sealed class HttpRecentFile
    {
        public List<HttpRecentLocation> items = new List<HttpRecentLocation>();
    }
}
