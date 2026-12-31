using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace KuruPlayer
{
    /// <summary>
    /// Loopback HTTP proxy that exposes registered remote media sources on
    /// 127.0.0.1 with Range / HEAD support, so ExoPlayer and UnityWebRequest
    /// can probe and seek any WebDAV / authenticated HTTP stream. Only a
    /// random token appears in the URL; server addresses and credentials
    /// stay in process memory. Bound to 127.0.0.1 only.
    /// </summary>
    public sealed class LoopbackStreamProxy
    {
        public sealed class Source
        {
            public string Token = "";
            public long ContentLength = -1;
            public string ContentType = "application/octet-stream";
            public Func<long, long?, Stream> Open;
            public Action Release;
            public volatile bool Released;
        }

        private const string RoutePrefix = "/stream/";
        private const int MaxHeaderBytes = 16 * 1024;
        private const int CopyBuffer = 64 * 1024;

        private static readonly object InitLock = new object();
        private static LoopbackStreamProxy _instance;

        private readonly object _lock = new object();
        private readonly Dictionary<string, Source> _sources = new Dictionary<string, Source>(StringComparer.Ordinal);
        private TcpListener _listener;
        private Thread _acceptThread;
        private int _port;
        private volatile bool _running;

        // Optional LAN-facing listener (same token registry) used when a local
        // file is cast to a remote UPnP/DLNA renderer on the same network.
        private TcpListener _lanListener;
        private Thread _lanAcceptThread;
        private int _lanPort;
        private volatile bool _lanRunning;
        private readonly object _lanLock = new object();

        public static LoopbackStreamProxy Instance
        {
            get
            {
                lock (InitLock)
                {
                    if (_instance == null)
                        _instance = new LoopbackStreamProxy();
                    return _instance;
                }
            }
        }

        /// <summary>Stops the listener and releases every registered source.</summary>
        public static void Shutdown()
        {
            LoopbackStreamProxy proxy;
            lock (InitLock)
            {
                proxy = _instance;
                _instance = null;
            }
            if (proxy != null)
                proxy.Stop();
        }

        public bool IsRunning => _running;
        public int Port => _port;
        public string BaseUrl => _running ? "http://127.0.0.1:" + _port.ToString(CultureInfo.InvariantCulture) + RoutePrefix : "";

        /// <summary>
        /// Adds the original file name as a ?fn= hint to a loopback stream URL.
        /// The HTTP handlers ignore unknown query parameters; the Android MVC /
        /// ISO probe uses the hint to recognise a remote .iso/.mkv behind a
        /// token-only proxy URL.
        /// </summary>
        public static string WithNameHint(string url, string pathOrUrl)
        {
            if (string.IsNullOrEmpty(url))
                return url;
            var name = pathOrUrl ?? "";
            var cut = name.IndexOfAny(new[] { '?', '#' });
            if (cut >= 0) name = name.Substring(0, cut);
            name = name.Replace('\\', '/');
            var slash = name.LastIndexOf('/');
            if (slash >= 0) name = name.Substring(slash + 1);
            if (name.Length == 0)
                return url;
            try { name = Uri.EscapeDataString(name); } catch { }
            return url + (url.IndexOf('?') >= 0 ? "&" : "?") + "fn=" + name;
        }

        private LoopbackStreamProxy()
        {
            Start();
        }

        private void Start()
        {
            try
            {
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start(64);
                _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _running = true;
                var listener = _listener;
                _acceptThread = new Thread(() => AcceptLoop(listener, "KuruLoopbackStreamConn"))
                {
                    IsBackground = true,
                    Name = "KuruLoopbackStreamProxy"
                };
                _acceptThread.Start();
            }
            catch (Exception ex)
            {
                _running = false;
                UnityEngine.Debug.LogWarning("[KuruPlayer] Loopback stream proxy failed: " + ex.Message);
            }
        }

        private void Stop()
        {
            _running = false;
            _lanRunning = false;
            try { _listener?.Stop(); } catch { }
            _listener = null;
            try { _lanListener?.Stop(); } catch { }
            _lanListener = null;
            List<Source> copy;
            lock (_lock)
            {
                copy = new List<Source>(_sources.Values);
                _sources.Clear();
            }
            foreach (var source in copy)
                DisposeSource(source);
        }

        /// <summary>
        /// Registers a remote source. <paramref name="open"/> receives the
        /// first byte offset and an optional inclusive last byte offset
        /// (null = to end) and returns a stream already positioned at the
        /// first byte. Returns a loopback URL, or an empty string on failure.
        /// </summary>
        public string Register(Func<long, long?, Stream> open, long contentLength, string contentType, Action release)
        {
            if (!_running || open == null)
                return "";

            var token = NewToken();
            var source = new Source
            {
                Token = token,
                ContentLength = contentLength,
                ContentType = string.IsNullOrEmpty(contentType) ? "application/octet-stream" : contentType,
                Open = open,
                Release = release
            };
            lock (_lock)
                _sources[token] = source;
            return BaseUrl + token;
        }

        /// <summary>
        /// Registers a source reachable from the LAN over a separate listener
        /// bound to all interfaces. Only the random token is exposed; used to
        /// let a remote UPnP renderer pull a local file from this headset.
        /// </summary>
        public string RegisterForLan(Func<long, long?, Stream> open, long contentLength,
            string contentType, Action release, string lanIp)
        {
            if (!_running || open == null || string.IsNullOrEmpty(lanIp))
                return "";
            if (!EnsureLanListener())
                return "";

            var token = NewToken();
            var source = new Source
            {
                Token = token,
                ContentLength = contentLength,
                ContentType = string.IsNullOrEmpty(contentType) ? "application/octet-stream" : contentType,
                Open = open,
                Release = release
            };
            lock (_lock)
                _sources[token] = source;
            return "http://" + lanIp + ":" + _lanPort.ToString(CultureInfo.InvariantCulture) +
                   RoutePrefix + token;
        }

        /// <summary>Registers a local media file for pulling by a LAN renderer.</summary>
        public string RegisterLocalFileForLan(string path, long contentLength, string contentType, string lanIp)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(lanIp) || !File.Exists(path))
                return "";

            var filePath = path;
            return RegisterForLan((start, end) =>
            {
                var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
                if (start > 0)
                    fs.Seek(start, SeekOrigin.Begin);
                return fs;
            }, contentLength, string.IsNullOrEmpty(contentType) ? GuessContentType(path) : contentType,
                null, lanIp);
        }

        /// <summary>Starts the all-interfaces listener lazily; false when it cannot bind.</summary>
        private bool EnsureLanListener()
        {
            if (_lanRunning)
                return true;

            lock (_lanLock)
            {
                if (_lanRunning)
                    return true;
                if (!_running)
                    return false;
                try
                {
                    var listener = new TcpListener(IPAddress.Any, 0);
                    listener.Start(64);
                    _lanListener = listener;
                    _lanPort = ((IPEndPoint)listener.LocalEndpoint).Port;
                    _lanRunning = true;
                    _lanAcceptThread = new Thread(() => AcceptLoop(listener, "KuruLanStreamConn"))
                    {
                        IsBackground = true,
                        Name = "KuruLanStreamProxy"
                    };
                    _lanAcceptThread.Start();
                    return true;
                }
                catch (Exception ex)
                {
                    _lanRunning = false;
                    UnityEngine.Debug.LogWarning("[KuruPlayer] LAN stream proxy failed: " + ex.Message);
                    return false;
                }
            }
        }

        /// <summary>
        /// Best non-loopback IPv4 address of an active LAN interface (Wi-Fi
        /// preferred). Used for cast URLs when discovery has not reported one.
        /// </summary>
        public static string ResolveLanAddress()
        {
            try
            {
                var fallback = "";
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni == null || ni.OperationalStatus != OperationalStatus.Up)
                        continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                        continue;

                    var props = ni.GetIPProperties();
                    if (props == null || props.UnicastAddresses == null)
                        continue;

                    foreach (var unicast in props.UnicastAddresses)
                    {
                        var address = unicast != null ? unicast.Address : null;
                        if (address == null ||
                            address.AddressFamily != AddressFamily.InterNetwork)
                            continue;

                        var ip = address.ToString();
                        if (ip.StartsWith("127.", StringComparison.Ordinal) ||
                            ip.StartsWith("169.254.", StringComparison.Ordinal))
                            continue;

                        if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                            return ip;
                        if (fallback.Length == 0)
                            fallback = ip;
                    }
                }
                return fallback;
            }
            catch
            {
                return "";
            }
        }

        /// <summary>Releases the source behind a loopback URL (other URLs are ignored).</summary>
        public void ReleaseUrl(string url)
        {
            var token = TokenFromUrl(url);
            if (!string.IsNullOrEmpty(token))
                Release(token);
        }

        public void Release(string token)
        {
            Source source = null;
            lock (_lock)
            {
                if (!string.IsNullOrEmpty(token) && _sources.TryGetValue(token, out source))
                    _sources.Remove(token);
            }
            if (source != null)
                DisposeSource(source);
        }

        private static void DisposeSource(Source source)
        {
            if (source == null || source.Released)
                return;
            source.Released = true;
            try { source.Release?.Invoke(); } catch { }
            source.Release = null;
            source.Open = null;
        }

        public static bool IsProxyUrl(string url)
        {
            return !string.IsNullOrEmpty(url) &&
                   url.StartsWith("http://127.0.0.1:", StringComparison.OrdinalIgnoreCase) &&
                   url.IndexOf(RoutePrefix, StringComparison.Ordinal) > 0;
        }

        private static string TokenFromUrl(string url)
        {
            if (string.IsNullOrEmpty(url))
                return null;
            var idx = url.IndexOf(RoutePrefix, StringComparison.Ordinal);
            if (idx < 0)
                return null;
            var start = idx + RoutePrefix.Length;
            var end = url.IndexOfAny(new[] { '/', '?', '#' }, start);
            if (end < 0) end = url.Length;
            return end > start ? url.Substring(start, end - start) : null;
        }

        private static string NewToken()
        {
            var bytes = new byte[18];
            using (var rng = RandomNumberGenerator.Create())
                rng.GetBytes(bytes);
            var sb = new StringBuilder(bytes.Length * 2);
            for (var i = 0; i < bytes.Length; i++)
                sb.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        private void AcceptLoop(TcpListener listener, string connectionThreadName)
        {
            while (_running)
            {
                TcpClient client;
                try
                {
                    client = listener.AcceptTcpClient();
                }
                catch (SocketException)
                {
                    if (!_running) break;
                    continue;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception)
                {
                    if (!_running) break;
                    continue;
                }

                if (client == null) continue;
                var captured = client;
                var thread = new Thread(() => HandleClient(captured))
                {
                    IsBackground = true,
                    Name = connectionThreadName
                };
                thread.Start();
            }
        }

        private sealed class Request
        {
            public string Method = "";
            public string Token = "";
            public string Range = "";
        }

        private void HandleClient(TcpClient client)
        {
            using (client)
            {
                Stream opened = null;
                try
                {
                    client.NoDelay = true;
                    client.ReceiveTimeout = 15000;
                    client.SendTimeout = 30000;
                    var stream = client.GetStream();
                    stream.ReadTimeout = 15000;
                    stream.WriteTimeout = 30000;

                    var request = ReadRequest(stream);
                    if (request == null)
                        return;

                    if (!string.Equals(request.Method, "GET", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(request.Method, "HEAD", StringComparison.OrdinalIgnoreCase))
                    {
                        WriteSimple(stream, "405 Method Not Allowed", "Method Not Allowed");
                        return;
                    }

                    Source source;
                    lock (_lock)
                        _sources.TryGetValue(request.Token ?? "", out source);
                    if (source == null || source.Released)
                    {
                        WriteSimple(stream, "404 Not Found", "Not Found");
                        return;
                    }

                    var total = source.ContentLength;
                    long start = 0;
                    long? end = null;      // inclusive
                    var hasRange = false;
                    var partial = false;

                    if (!string.IsNullOrEmpty(request.Range))
                    {
                        if (TryParseRange(request.Range, total, out var rs, out var re, out var suffixUnknown))
                        {
                            if (suffixUnknown)
                            {
                                // Suffix range without a known length: fall back to full body.
                            }
                            else
                            {
                                hasRange = true;
                                start = rs;
                                end = re;
                                partial = total > 0;
                            }
                        }
                        else if (total > 0)
                        {
                            // Unsatisfiable range.
                            var hdr = "HTTP/1.1 416 Range Not Satisfiable\r\n" +
                                      "Content-Range: bytes */" + total.ToString(CultureInfo.InvariantCulture) + "\r\n" +
                                      "Content-Length: 0\r\n" +
                                      "Connection: close\r\n\r\n";
                            var hb = Encoding.ASCII.GetBytes(hdr);
                            stream.Write(hb, 0, hb.Length);
                            stream.Flush();
                            return;
                        }
                    }

                    if (total == 0)
                    {
                        WriteSimple(stream, "200 OK", "", source.ContentType, 0, null);
                        return;
                    }

                    // When length is unknown the proxy cannot synthesize a
                    // Content-Range; only full responses are served.
                    if (total <= 0)
                    {
                        hasRange = false;
                        partial = false;
                        start = 0;
                        end = null;
                    }
                    else if (!hasRange)
                    {
                        start = 0;
                        end = total - 1;
                    }

                    var isHead = string.Equals(request.Method, "HEAD", StringComparison.OrdinalIgnoreCase);
                    // A HEAD with a known total needs no upstream request: the
                    // length is already known, and opening a full-range GET just
                    // to throw it away made every remote ISO probe start (and
                    // immediately abort) a whole-file transfer on the server.
                    if (!isHead || total <= 0)
                    {
                        opened = source.Open(start, end);
                        if (opened == null)
                        {
                            WriteSimple(stream, "404 Not Found", "Not Found");
                            return;
                        }
                    }

                    long length = -1;
                    if (total > 0)
                    {
                        var e = end ?? (total - 1);
                        length = Math.Max(0, e - start + 1);
                    }
                    else if (opened != null && opened.CanSeek)
                    {
                        try
                        {
                            length = Math.Max(0, opened.Length - opened.Position);
                        }
                        catch { length = -1; }
                    }

                    var head = new StringBuilder(256);
                    head.Append(partial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
                    head.Append("Content-Type: ").Append(source.ContentType).Append("\r\n");
                    head.Append("Accept-Ranges: bytes\r\n");
                    head.Append("Cache-Control: no-store\r\n");
                    // DLNA hints: LG webOS and other TV renderers treat a
                    // response without them as a plain file download; with
                    // Streaming + byte-seek support they keep the media player
                    // session alive and seek in place instead of leaving.
                    head.Append("transferMode.dlna.org: Streaming\r\n");
                    head.Append("contentFeatures.dlna.org: DLNA.ORG_OP=01;DLNA.ORG_CI=0;" +
                                "DLNA.ORG_FLAGS=01700000000000000000000000000000\r\n");
                    if (partial && total > 0)
                    {
                        head.Append("Content-Range: bytes ")
                            .Append(start.ToString(CultureInfo.InvariantCulture)).Append('-')
                            .Append((end ?? (total - 1)).ToString(CultureInfo.InvariantCulture))
                            .Append('/').Append(total.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                    }
                    if (length >= 0)
                        head.Append("Content-Length: ").Append(length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                    head.Append("Connection: close\r\n\r\n");

                    var headerBytes = Encoding.ASCII.GetBytes(head.ToString());
                    stream.Write(headerBytes, 0, headerBytes.Length);

                    if (isHead)
                    {
                        stream.Flush();
                        return;
                    }

                    var buffer = new byte[CopyBuffer];
                    long remaining = length;
                    long sent = 0;
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    while (!source.Released && _running)
                    {
                        var want = buffer.Length;
                        if (remaining >= 0)
                        {
                            if (remaining <= 0) break;
                            if (want > remaining) want = (int)remaining;
                        }

                        int read;
                        try { read = opened.Read(buffer, 0, want); }
                        catch (Exception) { break; }
                        if (read <= 0) break;

                        try
                        {
                            stream.Write(buffer, 0, read);
                        }
                        catch (Exception)
                        {
                            break;   // client closed (seek / stop)
                        }
                        sent += read;
                        if (remaining >= 0) remaining -= read;
                    }

                    sw.Stop();
                    if (sent > 0)
                    {
                        var ms = Math.Max(1, sw.ElapsedMilliseconds);
                        UnityEngine.Debug.Log($"[KuruPlayer] loopback {request.Token} {start}+{length} sent={sent} in {ms}ms = " +
                                  $"{sent / 1000.0 / ms:0.0} MB/s");
                    }
                    try { stream.Flush(); } catch { }
                }
                catch (Exception)
                {
                    // Connection reset / cancelled request: normal during seeking.
                }
                finally
                {
                    try { opened?.Dispose(); } catch { }
                }
            }
        }

        private static Request ReadRequest(Stream stream)
        {
            var buffer = new byte[MaxHeaderBytes];
            var count = 0;
            while (count < buffer.Length)
            {
                int read;
                try { read = stream.Read(buffer, count, 1); }
                catch { return null; }
                if (read <= 0) return null;
                count += read;
                if (count >= 4 &&
                    buffer[count - 4] == (byte)'\r' && buffer[count - 3] == (byte)'\n' &&
                    buffer[count - 2] == (byte)'\r' && buffer[count - 1] == (byte)'\n')
                    break;
            }
            if (count < 4) return null;

            var text = Encoding.ASCII.GetString(buffer, 0, count);
            var lines = text.Split(new[] { "\r\n" }, StringSplitOptions.None);
            var first = lines.Length > 0 ? lines[0].Split(' ') : new string[0];
            if (first.Length < 2) return null;

            var request = new Request
            {
                Method = first[0].Trim(),
                Token = TokenFromUrl(first[1])
            };
            for (var i = 1; i < lines.Length; i++)
            {
                var line = lines[i];
                var colon = line.IndexOf(':');
                if (colon <= 0) continue;
                var name = line.Substring(0, colon).Trim();
                if (string.Equals(name, "Range", StringComparison.OrdinalIgnoreCase))
                    request.Range = line.Substring(colon + 1).Trim();
            }
            return request;
        }

        /// <summary>
        /// Parses "bytes=a-b" / "bytes=a-" / "bytes=-n". Returns false when the
        /// header is malformed or unsatisfiable for a known total. For a suffix
        /// range with unknown total, sets suffixUnknown and returns true so the
        /// caller serves the full body.
        /// </summary>
        private static bool TryParseRange(string header, long total, out long start, out long? end, out bool suffixUnknown)
        {
            start = 0;
            end = null;
            suffixUnknown = false;
            if (string.IsNullOrEmpty(header)) return false;

            var value = header.Trim();
            if (!value.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return false;
            value = value.Substring(6).Trim();
            // Only a single range is supported; take the first part.
            var comma = value.IndexOf(',');
            if (comma >= 0) value = value.Substring(0, comma).Trim();
            var dash = value.IndexOf('-');
            if (dash < 0) return false;

            var left = value.Substring(0, dash).Trim();
            var right = value.Substring(dash + 1).Trim();

            if (left.Length == 0)
            {
                // Suffix range: last N bytes.
                if (!long.TryParse(right, NumberStyles.Integer, CultureInfo.InvariantCulture, out var suffix) || suffix <= 0)
                    return false;
                if (total <= 0)
                {
                    suffixUnknown = true;
                    return true;
                }
                if (suffix > total) suffix = total;
                start = total - suffix;
                end = total - 1;
                return true;
            }

            if (!long.TryParse(left, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) || s < 0)
                return false;

            if (right.Length == 0)
            {
                if (total > 0 && s >= total) return false;
                start = s;
                end = total > 0 ? total - 1 : (long?)null;
                return true;
            }

            if (!long.TryParse(right, NumberStyles.Integer, CultureInfo.InvariantCulture, out var e) || e < s)
                return false;
            if (total > 0)
            {
                if (s >= total) return false;
                if (e >= total) e = total - 1;
            }
            start = s;
            end = e;
            return true;
        }

        private static void WriteSimple(Stream stream, string status, string body, string contentType = "text/plain",
            long? contentLength = null, string extraHeaders = null)
        {
            try
            {
                var bodyBytes = string.IsNullOrEmpty(body) ? new byte[0] : Encoding.UTF8.GetBytes(body);
                var length = contentLength ?? bodyBytes.Length;
                var head = new StringBuilder();
                head.Append("HTTP/1.1 ").Append(status).Append("\r\n");
                head.Append("Content-Type: ").Append(contentType).Append("\r\n");
                head.Append("Content-Length: ").Append(length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                head.Append("Connection: close\r\n");
                if (!string.IsNullOrEmpty(extraHeaders))
                    head.Append(extraHeaders);
                head.Append("\r\n");
                var headerBytes = Encoding.ASCII.GetBytes(head.ToString());
                stream.Write(headerBytes, 0, headerBytes.Length);
                if (bodyBytes.Length > 0)
                    stream.Write(bodyBytes, 0, bodyBytes.Length);
                stream.Flush();
            }
            catch { }
        }

        /// <summary>Best-effort Content-Type for a media file name.</summary>
        public static string GuessContentType(string nameOrPath)
        {
            var ext = "";
            try { ext = Path.GetExtension(nameOrPath ?? "").ToLowerInvariant(); } catch { }
            switch (ext)
            {
                case ".mp4":
                case ".m4v": return "video/mp4";
                case ".mkv": return "video/x-matroska";
                case ".webm": return "video/webm";
                case ".mov": return "video/quicktime";
                case ".avi": return "video/x-msvideo";
                case ".ts": return "video/mp2t";
                case ".m2ts":
                case ".mts": return "video/mp2t";
                case ".iso": return "video/iso";
                case ".mpg":
                case ".mpeg": return "video/mpeg";
                case ".flv": return "video/x-flv";
                case ".3gp": return "video/3gpp";
                case ".ogv": return "video/ogg";
                case ".vob": return "video/dvd";
                case ".m4s": return "video/iso.segment";
                case ".m4a": return "audio/mp4";
                case ".mp3": return "audio/mpeg";
                case ".flac": return "audio/flac";
                case ".wav": return "audio/wav";
                case ".ogg":
                case ".oga": return "audio/ogg";
                case ".opus": return "audio/ogg";
                case ".aac": return "audio/aac";
                case ".jpg":
                case ".jpeg": return "image/jpeg";
                case ".png": return "image/png";
                case ".webp": return "image/webp";
                case ".bmp": return "image/bmp";
                case ".gif": return "image/gif";
                default: return "application/octet-stream";
            }
        }
    }

    /// <summary>
    /// Background copy progress shared by WebDAV and HTTP downloads/uploads
    /// (image buffering, paste operations).
    /// </summary>
    public sealed class RemoteTransferJob
    {
        public string LocalPath = "";
        public string SourcePath = "";
        public volatile string Phase = "Connecting...";
        public long Bytes;
        public long Total;
        public long StartedTicks = DateTime.UtcNow.Ticks;
        public volatile bool Done;
        public volatile string Error = "";

        public RemoteTransferJob() { }

        public RemoteTransferJob(string sourcePath, string localPath, long totalHint)
        {
            SourcePath = sourcePath ?? "";
            LocalPath = localPath ?? "";
            Total = totalHint > 0 ? totalHint : 0;
        }

        public double ElapsedMs =>
            Math.Max(1.0, (DateTime.UtcNow.Ticks - StartedTicks) / (double)TimeSpan.TicksPerMillisecond);

        public float Fraction
        {
            get
            {
                var total = Interlocked.Read(ref Total);
                if (total <= 0) return 0f;
                var bytes = Interlocked.Read(ref Bytes);
                return Math.Max(0f, Math.Min(1f, bytes / (float)total));
            }
        }

        public string ProgressText
        {
            get
            {
                var bytes = Interlocked.Read(ref Bytes);
                var total = Interlocked.Read(ref Total);
                var text = Format(bytes, total, ElapsedMs);
                var phase = Phase ?? "";
                if (phase.Length > 0 && bytes <= 0)
                    return phase;
                return text;
            }
        }

        public static string Format(long bytes, long total, double elapsedMs)
        {
            var safeBytes = Math.Max(0L, bytes);
            var elapsedSec = Math.Max(0.001, elapsedMs / 1000.0);
            var bytesPerSec = safeBytes / elapsedSec;
            const double mib = 1024.0 * 1024.0;
            var speedMib = bytesPerSec / mib;
            var eta = "";
            var inv = CultureInfo.InvariantCulture;

            if (total > safeBytes && bytesPerSec > 1024.0)
            {
                var remainingSec = (total - safeBytes) / bytesPerSec;
                eta = "  ETA " + TimeSpan.FromSeconds(remainingSec).ToString(@"mm\:ss");
            }

            if (total > 0)
            {
                var pct = Math.Min(100.0, safeBytes * 100.0 / total);
                return "Processing...  " + pct.ToString("0", inv) + "%   " +
                       (safeBytes / mib).ToString("0.0", inv) + " / " +
                       (total / mib).ToString("0.0", inv) + " MB   " +
                       speedMib.ToString("0.0", inv) + " MB/s" + eta;
            }

            return "Processing...  " + (safeBytes / mib).ToString("0.0", inv) + " MB   " +
                   speedMib.ToString("0.0", inv) + " MB/s";
        }
    }

    /// <summary>Latest transfer progress for FileOps paste/copy operations.</summary>
    public static class RemoteTransferActivity
    {
        private static volatile string _text = "";
        private static volatile float _fraction;

        public static string Text => _text ?? "";
        public static float Fraction => _fraction;

        public static void Report(string text, float fraction)
        {
            _text = text ?? "";
            _fraction = Math.Max(0f, Math.Min(1f, fraction));
        }

        public static void Clear()
        {
            _text = "";
            _fraction = 0f;
        }
    }
}
