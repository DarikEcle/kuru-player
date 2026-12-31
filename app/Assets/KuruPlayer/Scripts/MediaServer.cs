using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;
using UnityEngine.Networking;

namespace KuruPlayer
{
    /// <summary>One row returned by a media server browse or search request.</summary>
    public sealed class ServerMediaItem
    {
        public string VirtualPath = "";
        public string ServerId = "";
        public string ItemId = "";
        public string MediaSourceId = "";
        public string Title = "";
        public string Subtitle = "";
        public string Kind = "";
        public string OriginalName = "";
        public string Container = "";
        public string VrHint = "";
        public string PosterPath = "";
        public bool IsFolder;
        public bool IsPlayable = true;
        public bool IsAudio;
        public bool HasExternalSubtitles;
        public long SizeBytes;
        public double DurationSeconds;
        public double ResumeSeconds;
        public bool Watched;
        public ServerMediaItem Clone()
        {
            return (ServerMediaItem)MemberwiseClone();
        }
    }

    /// <summary>Everything needed to open one direct-play stream through the loopback proxy.</summary>
    public sealed class PreparedServerStream
    {
        public bool Ok;
        public string Error = "";
        public string StreamUrl = "";
        public string VirtualPath = "";
        public string ServerId = "";
        public string ItemId = "";
        public string MediaSourceId = "";
        public string OriginalName = "";
        public string VrHint = "";
        public string PlaySessionId = "";
        public long ContentLength = -1;
        public string ContentType = "";
        public string Container = "";
        public double DurationSeconds;
        public ServerMediaItem Item;
        public List<SubtitleTrack> SubtitleTracks = new List<SubtitleTrack>();
    }

    /// <summary>A LAN-discovered or Plex-account-provided server.</summary>
    public sealed class DiscoveredServer
    {
        public string Kind = "";
        public string Name = "";
        public string Url = "";
        public string MachineId = "";
        public string Version = "";
    }

    [Serializable]
    public sealed class MediaServerConfig
    {
        public string Id = "";
        public string Kind = "";
        public string Name = "";
        public string Url = "";
        public string Token = "";
        public string UserId = "";
        public string Username = "";
        public string ServerId = "";
        public string MachineId = "";
        public bool TrustSelfSigned;
    }

    /// <summary>
    /// Dependency-free Plex / Jellyfin / Emby client. Blocking methods are
    /// meant for worker threads; persistence helpers run on the main thread.
    /// </summary>
    public static partial class MediaServer
    {
        public const string Scheme = "mediaserver://";
        public const string KindPlex = "plex";
        public const string KindJellyfin = "jellyfin";
        public const string KindEmby = "emby";

        private const string ServersKey = "kuruplayer.mediaserver.servers.v1";
        private const string ClientIdKey = "kuruplayer.mediaserver.clientid";
        private const int MaxServers = 16;
        private const int DefaultTimeoutMs = 12000;
        private const string PlexCloud = "https://plex.tv";

        public static bool IsVirtual(string path)
        {
            return !string.IsNullOrEmpty(path) &&
                   path.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);
        }

        public static string BuildVirtual(string serverId, string tail)
        {
            return Scheme + (serverId ?? "") + "/" + (tail ?? "");
        }

        public static bool TryParseVirtual(string path, out string serverId, out string tail)
        {
            serverId = "";
            tail = "";
            if (!IsVirtual(path)) return false;
            var rest = path.Substring(Scheme.Length);
            var slash = rest.IndexOf('/');
            if (slash <= 0) return false;
            serverId = rest.Substring(0, slash);
            tail = rest.Substring(slash + 1);
            return serverId.Length > 0;
        }

        public static string KindLabel(string kind)
        {
            if (string.Equals(kind, KindPlex, StringComparison.OrdinalIgnoreCase)) return "Plex";
            if (string.Equals(kind, KindEmby, StringComparison.OrdinalIgnoreCase)) return "Emby";
            return "Jellyfin";
        }

        public static string CleanError(Exception ex)
        {
            return Scrub(ex != null ? ex.Message : "");
        }

        public static string CleanError(string text)
        {
            return Scrub(text ?? "");
        }

        public static string Scrub(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var value = text;
            var keys = new[] { "X-Plex-Token", "api_key", "token", "access_token" };
            foreach (var key in keys)
            {
                var idx = 0;
                while ((idx = value.IndexOf(key, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    var eq = value.IndexOf('=', idx + key.Length);
                    if (eq < 0 || eq - idx > key.Length + 2) break;
                    var end = eq + 1;
                    while (end < value.Length && value[end] != '&' && value[end] != ' ' &&
                           value[end] != '"' && value[end] != '\r' && value[end] != '\n')
                        end++;
                    value = value.Substring(0, eq + 1) + "***" + value.Substring(end);
                    idx = eq + 4;
                }
            }
            return value;
        }

        // ------------------------------------------------------ client id

        private static string _clientId;
        private static readonly object ClientIdLock = new object();

        /// <summary>
        /// Stable device identifier. Worker threads never touch PlayerPrefs:
        /// the persisted value is loaded once on the main thread by
        /// <see cref="InitClientId"/>; a worker that runs first gets an
        /// in-memory id which InitClientId then persists.
        /// </summary>
        public static string ClientId
        {
            get
            {
                var id = _clientId;
                if (!string.IsNullOrEmpty(id)) return id;
                lock (ClientIdLock)
                {
                    if (string.IsNullOrEmpty(_clientId))
                        _clientId = Guid.NewGuid().ToString("N");
                    return _clientId;
                }
            }
        }

        /// <summary>Main-thread only: loads or persists the device identifier.</summary>
        public static void InitClientId()
        {
            try
            {
                var stored = PlayerPrefs.GetString(ClientIdKey, "");
                if (!string.IsNullOrEmpty(stored))
                {
                    lock (ClientIdLock) { _clientId = stored; }
                    return;
                }
                var id = ClientId;
                PlayerPrefs.SetString(ClientIdKey, id);
                PlayerPrefs.Save();
            }
            catch { }
        }

        // ------------------------------------------------------ persistence

        public static string NewId()
        {
            return Guid.NewGuid().ToString("N").Substring(0, 12);
        }

        public static MediaServerConfig Clone(MediaServerConfig config)
        {
            if (config == null) return new MediaServerConfig();
            return new MediaServerConfig
            {
                Id = config.Id ?? "",
                Kind = config.Kind ?? KindJellyfin,
                Name = config.Name ?? "",
                Url = NormalizeBaseUrl(config.Url),
                Token = config.Token ?? "",
                UserId = config.UserId ?? "",
                Username = config.Username ?? "",
                ServerId = config.ServerId ?? "",
                MachineId = config.MachineId ?? "",
                TrustSelfSigned = config.TrustSelfSigned
            };
        }

        public static string NormalizeBaseUrl(string raw)
        {
            var url = (raw ?? "").Trim();
            if (url.Length == 0) return "";
            if (!url.Contains("://")) url = "http://" + url;
            url = url.TrimEnd('/');
            return url;
        }

        public static List<MediaServerConfig> LoadServers()
        {
            var result = new List<MediaServerConfig>();
            try
            {
                var raw = PlayerPrefs.GetString(ServersKey, "");
                if (string.IsNullOrEmpty(raw)) return result;

                var lines = raw.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var line in lines)
                {
                    var text = line.Trim();
                    if (text.Length == 0) continue;
                    MediaServerConfig entry = null;
                    try { entry = JsonUtility.FromJson<MediaServerConfig>(text); } catch { }
                    if (entry == null || string.IsNullOrEmpty(entry.Id) || string.IsNullOrEmpty(entry.Url))
                        continue;
                    entry.Kind = string.IsNullOrEmpty(entry.Kind) ? KindJellyfin : entry.Kind;
                    entry.Url = NormalizeBaseUrl(entry.Url);
                    entry.Token = Deobfuscate(entry.Token ?? "");
                    result.Add(entry);
                    if (result.Count >= MaxServers) break;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] media server list load failed: " + ex.Message);
            }
            return result;
        }

        public static void SaveServers(List<MediaServerConfig> servers)
        {
            try
            {
                var sb = new StringBuilder();
                var count = 0;
                if (servers != null)
                {
                    foreach (var server in servers)
                    {
                        if (server == null || string.IsNullOrEmpty(server.Url)) continue;
                        var copy = Clone(server);
                        if (string.IsNullOrEmpty(copy.Id)) copy.Id = NewId();
                        copy.Token = Obfuscate(copy.Token ?? "");
                        sb.Append(JsonUtility.ToJson(copy)).Append('\n');
                        if (++count >= MaxServers) break;
                    }
                }
                PlayerPrefs.SetString(ServersKey, sb.ToString());
                PlayerPrefs.Save();
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] media server list save failed: " + ex.Message);
            }
        }

        public static MediaServerConfig UpsertServer(List<MediaServerConfig> servers, MediaServerConfig config)
        {
            if (servers == null || config == null) return config;
            if (string.IsNullOrEmpty(config.Id)) config.Id = NewId();
            for (var i = 0; i < servers.Count; i++)
            {
                var existing = servers[i];
                if (existing == null) continue;
                if (string.Equals(existing.Id, config.Id, StringComparison.OrdinalIgnoreCase) ||
                    (existing.Url == NormalizeBaseUrl(config.Url) &&
                     string.Equals(existing.Kind, config.Kind, StringComparison.OrdinalIgnoreCase) &&
                     ((!string.IsNullOrEmpty(existing.MachineId) &&
                       string.Equals(existing.MachineId, config.MachineId, StringComparison.OrdinalIgnoreCase)) ||
                      string.Equals(existing.Name, config.Name, StringComparison.OrdinalIgnoreCase))))
                {
                    config.Id = existing.Id;
                    servers[i] = config;
                    return config;
                }
            }
            servers.Add(config);
            while (servers.Count > MaxServers)
                servers.RemoveAt(0);
            return config;
        }

        private static string Obfuscate(string plain)
        {
            try { return string.IsNullOrEmpty(plain) ? "" : WebDavFs.Obfuscate(plain); } catch { return plain ?? ""; }
        }

        private static string Deobfuscate(string stored)
        {
            try { return string.IsNullOrEmpty(stored) ? "" : WebDavFs.Deobfuscate(stored); } catch { return stored ?? ""; }
        }

        // ------------------------------------------------------ minimal JSON

        private sealed class JsonValue
        {
            public enum Kinds { Null, Object, Array, String, Number, Bool }
            public Kinds Kind;
            public Dictionary<string, JsonValue> Obj;
            public List<JsonValue> Arr;
            public string Str = "";
            public double Num;
            public bool Flag;

            public bool IsObject => Kind == Kinds.Object;
            public bool IsArray => Kind == Kinds.Array;
            public bool IsNull => Kind == Kinds.Null;

            public JsonValue Get(string key)
            {
                if (Kind != Kinds.Object || Obj == null || string.IsNullOrEmpty(key)) return null;
                JsonValue value;
                if (Obj.TryGetValue(key, out value)) return value;
                foreach (var pair in Obj)
                {
                    if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
                        return pair.Value;
                }
                return null;
            }

            public List<JsonValue> Items()
            {
                if (Kind == Kinds.Array) return Arr ?? new List<JsonValue>();
                if (Kind == Kinds.Object) return new List<JsonValue> { this };
                return new List<JsonValue>();
            }

            public string AsString(string fallback = "")
            {
                if (Kind == Kinds.String) return Str ?? fallback;
                if (Kind == Kinds.Number) return Num.ToString(CultureInfo.InvariantCulture);
                if (Kind == Kinds.Bool) return Flag ? "true" : "false";
                return fallback;
            }

            public double AsDouble(double fallback = 0)
            {
                if (Kind == Kinds.Number) return Num;
                if (Kind == Kinds.String)
                {
                    double parsed;
                    if (double.TryParse(Str, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
                        return parsed;
                }
                if (Kind == Kinds.Bool) return Flag ? 1 : 0;
                return fallback;
            }

            public long AsLong(long fallback = 0)
            {
                if (Kind == Kinds.Number) return (long)Math.Round(Num);
                if (Kind == Kinds.String)
                {
                    long parsed;
                    if (long.TryParse(Str, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                        return parsed;
                }
                return fallback;
            }

            public bool AsBool(bool fallback = false)
            {
                if (Kind == Kinds.Bool) return Flag;
                if (Kind == Kinds.Number) return Math.Abs(Num) > 0.0001;
                if (Kind == Kinds.String)
                {
                    var s = (Str ?? "").Trim().ToLowerInvariant();
                    if (s == "true" || s == "1" || s == "yes") return true;
                    if (s == "false" || s == "0" || s == "no") return false;
                }
                return fallback;
            }
        }

        private static JsonValue ParseJson(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            var parser = new JsonParser(text);
            try { return parser.ParseValue(); } catch { return null; }
        }

        private sealed class JsonParser
        {
            private readonly string _s;
            private int _i;
            public JsonParser(string s) { _s = s ?? ""; _i = 0; }

            public JsonValue ParseValue()
            {
                Skip();
                if (_i >= _s.Length) return new JsonValue { Kind = JsonValue.Kinds.Null };
                var c = _s[_i];
                if (c == '{') return ParseObject();
                if (c == '[') return ParseArray();
                if (c == '"') return new JsonValue { Kind = JsonValue.Kinds.String, Str = ParseString() };
                if (c == 't' || c == 'f') return ParseBool();
                if (c == 'n') { _i += 4; return new JsonValue { Kind = JsonValue.Kinds.Null }; }
                return ParseNumber();
            }

            private void Skip()
            {
                while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++;
            }

            private JsonValue ParseObject()
            {
                var obj = new Dictionary<string, JsonValue>(StringComparer.OrdinalIgnoreCase);
                _i++;
                while (_i < _s.Length)
                {
                    Skip();
                    if (_i >= _s.Length) break;
                    if (_s[_i] == '}') { _i++; break; }
                    if (_s[_i] == ',') { _i++; continue; }
                    if (_s[_i] != '"') { _i++; continue; }
                    var key = ParseString();
                    Skip();
                    if (_i < _s.Length && _s[_i] == ':') _i++;
                    var val = ParseValue();
                    if (key != null) obj[key] = val ?? new JsonValue { Kind = JsonValue.Kinds.Null };
                }
                return new JsonValue { Kind = JsonValue.Kinds.Object, Obj = obj };
            }

            private JsonValue ParseArray()
            {
                var arr = new List<JsonValue>();
                _i++;
                while (_i < _s.Length)
                {
                    Skip();
                    if (_i >= _s.Length) break;
                    if (_s[_i] == ']') { _i++; break; }
                    if (_s[_i] == ',') { _i++; continue; }
                    arr.Add(ParseValue());
                }
                return new JsonValue { Kind = JsonValue.Kinds.Array, Arr = arr };
            }

            private string ParseString()
            {
                var sb = new StringBuilder();
                _i++;
                while (_i < _s.Length)
                {
                    var c = _s[_i++];
                    if (c == '"') break;
                    if (c != '\\') { sb.Append(c); continue; }
                    if (_i >= _s.Length) break;
                    var esc = _s[_i++];
                    switch (esc)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'u':
                            if (_i + 4 <= _s.Length)
                            {
                                int code;
                                if (int.TryParse(_s.Substring(_i, 4), NumberStyles.HexNumber,
                                        CultureInfo.InvariantCulture, out code))
                                {
                                    sb.Append((char)code);
                                    _i += 4;
                                }
                            }
                            break;
                        default: sb.Append(esc); break;
                    }
                }
                return sb.ToString();
            }

            private JsonValue ParseBool()
            {
                if (_s[_i] == 't') { _i += 4; return new JsonValue { Kind = JsonValue.Kinds.Bool, Flag = true }; }
                _i += 5;
                return new JsonValue { Kind = JsonValue.Kinds.Bool, Flag = false };
            }

            private JsonValue ParseNumber()
            {
                var start = _i;
                while (_i < _s.Length)
                {
                    var c = _s[_i];
                    if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E')
                        _i++;
                    else
                        break;
                }
                if (_i == start) { _i++; return new JsonValue { Kind = JsonValue.Kinds.Null }; }
                double num;
                double.TryParse(_s.Substring(start, _i - start), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out num);
                return new JsonValue { Kind = JsonValue.Kinds.Number, Num = num };
            }
        }

        // ------------------------------------------------------ HTTP helpers

        private static Dictionary<string, string> EmbyHeaders(string token)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            headers["Accept"] = "application/json";
            var auth = "MediaBrowser Client=\"KuruPlayer\", Device=\"VR Headset\", DeviceId=\"" +
                ClientId + "\", Version=\"1.0\"" +
                (string.IsNullOrEmpty(token) ? "" : ", Token=\"" + token + "\"");
            // Jellyfin 10.9+/12 requires the standard Authorization header to
            // populate the request app/device id (Quick Connect and login fail
            // with "request.App"/"DeviceId" null otherwise); Emby historically
            // reads X-Emby-Authorization, so send both plus the token header.
            headers["Authorization"] = auth;
            headers["X-Emby-Authorization"] = auth;
            if (!string.IsNullOrEmpty(token))
                headers["X-Emby-Token"] = token;
            return headers;
        }

        private static Dictionary<string, string> PlexHeaders(string token)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            headers["Accept"] = "application/json";
            headers["X-Plex-Product"] = "KuruPlayer";
            headers["X-Plex-Version"] = "1.0";
            headers["X-Plex-Client-Identifier"] = ClientId;
            headers["X-Plex-Platform"] = "Android";
            headers["X-Plex-Platform-Version"] = "1.0";
            headers["X-Plex-Device"] = "VR Headset";
            headers["X-Plex-Device-Name"] = "KuruPlayer";
            headers["X-Plex-Device-Screen-Resolution"] = "1920x1080";
            headers["X-Plex-Language"] = "en";
            if (!string.IsNullOrEmpty(token))
                headers["X-Plex-Token"] = token;
            return headers;
        }

        private static Dictionary<string, string> AuthHeaders(MediaServerConfig config)
        {
            config = config ?? new MediaServerConfig();
            if (string.Equals(config.Kind, KindPlex, StringComparison.OrdinalIgnoreCase))
                return PlexHeaders(config.Token);
            return EmbyHeaders(config.Token);
        }

        private static string CleanHttpSnippet(string text)
        {
            var value = (text ?? "").Trim();
            if (value.Length == 0) return "";
            var lower = value.ToLowerInvariant();
            if (lower.StartsWith("<!doctype") || lower.StartsWith("<html") || lower.IndexOf("<body") >= 0 ||
                lower.IndexOf("<head") >= 0)
            {
                // Server error pages (IIS/Kestrel/Jellyfin/Emby) are HTML.
                // Keep only a short readable title/message, never the markup.
                var titleStart = lower.IndexOf("<title>", StringComparison.Ordinal);
                if (titleStart >= 0)
                {
                    var titleEnd = lower.IndexOf("</title>", titleStart + 7, StringComparison.Ordinal);
                    if (titleEnd > titleStart + 7)
                    {
                        var title = value.Substring(titleStart + 7, titleEnd - titleStart - 7).Trim();
                        if (title.Length > 0) return title;
                    }
                }
                var sb = new StringBuilder();
                var inside = false;
                foreach (var c in value)
                {
                    if (c == '<') { inside = true; continue; }
                    if (c == '>') { inside = false; if (sb.Length > 0 && sb[sb.Length - 1] != ' ') sb.Append(' '); continue; }
                    if (!inside) sb.Append(c);
                }
                value = sb.ToString();
            }
            else if (value.StartsWith("{", StringComparison.Ordinal))
            {
                // Plex/Emby/Jellyfin error bodies are small JSON objects.
                var json = ParseJson(value);
                if (json != null && json.IsObject)
                {
                    var node = json.Get("error") ?? json.Get("message") ?? json.Get("Message");
                    if (node != null && node.Kind == JsonValue.Kinds.String)
                    {
                        var message = node.AsString();
                        if (!string.IsNullOrEmpty(message)) value = message;
                    }
                    else
                    {
                        var errors = json.Get("errors") ?? json.Get("Errors");
                        if (errors != null)
                        {
                            var items = errors.Items();
                            var first = items.Count > 0 ? items[0] : null;
                            var message = first != null && first.Get("message") != null
                                ? first.Get("message").AsString() : "";
                            if (!string.IsNullOrEmpty(message)) value = message;
                        }
                    }
                }
            }
            value = value.Replace("\r", " ").Replace("\n", " ").Replace("\t", " ");
            while (value.IndexOf("  ", StringComparison.Ordinal) >= 0)
                value = value.Replace("  ", " ");
            value = value.Trim();
            return value.Length > 160 ? value.Substring(0, 160) + "..." : value;
        }

        private static string SendHttp(string method, string url, Dictionary<string, string> headers,
            string body, bool trustSelfSigned, int timeoutMs, out int code,
            string bodyContentType = "application/json")
        {
            code = 0;
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                UseProxy = false
            };
            if (trustSelfSigned)
                handler.ServerCertificateCustomValidationCallback = (a, b, c, d) => true;

            using (var http = new HttpClient(handler, true)
                   {
                       Timeout = TimeSpan.FromMilliseconds(Math.Max(1000, timeoutMs))
                   })
            {
                using (var req = new HttpRequestMessage(new HttpMethod(method ?? "GET"), url))
                {
                    try { http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "KuruPlayer/1.0"); } catch { }
                    if (headers != null)
                    {
                        foreach (var pair in headers)
                        {
                            if (string.Equals(pair.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
                                continue;
                            req.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
                        }
                    }
                    if (body != null)
                    {
                        var contentType = string.IsNullOrEmpty(bodyContentType)
                            ? "application/json" : bodyContentType;
                        req.Content = new StringContent(body, Encoding.UTF8, contentType);
                    }

                    using (var resp = http.SendAsync(req, HttpCompletionOption.ResponseContentRead)
                               .GetAwaiter().GetResult())
                    {
                        code = (int)resp.StatusCode;
                        var bytes = resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                        var text = Encoding.UTF8.GetString(bytes ?? new byte[0]).TrimStart('\uFEFF');
                        if (!resp.IsSuccessStatusCode)
                        {
                            var snippet = CleanHttpSnippet(text);
                            var reason = string.IsNullOrEmpty(resp.ReasonPhrase) ? "" : " " + resp.ReasonPhrase;
                            var message = "HTTP " + code.ToString(CultureInfo.InvariantCulture) + reason;
                            if (snippet.Length > 0 &&
                                snippet.IndexOf(code.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) < 0)
                                message += ": " + snippet;
                            throw new IOException(Scrub(message));
                        }
                        return text;
                    }
                }
            }
        }

        private static string ApiGet(MediaServerConfig config, string path, int timeoutMs = DefaultTimeoutMs)
        {
            int code;
            return SendHttp("GET", NormalizeBaseUrl(config.Url) + path, AuthHeaders(config), null,
                config.TrustSelfSigned, timeoutMs, out code);
        }

        private static string ApiPost(MediaServerConfig config, string path, string body, int timeoutMs = DefaultTimeoutMs)
        {
            int code;
            return SendHttp("POST", NormalizeBaseUrl(config.Url) + path, AuthHeaders(config), body ?? "",
                config.TrustSelfSigned, timeoutMs, out code);
        }

        private static string UrlEncode(string value)
        {
            return Uri.EscapeDataString(value ?? "");
        }

        // ------------------------------------------------------ discovery

        public static List<DiscoveredServer> Discover(int timeoutMs = 1400)
        {
            var found = new List<DiscoveredServer>();
            var broadcasts = GetBroadcastAddresses();

            DiscoverPlex(broadcasts, Math.Max(500, timeoutMs), found);
            DiscoverEmbyLike(broadcasts, "who is JellyfinServer?", KindJellyfin, Math.Max(400, timeoutMs / 2), found);
            DiscoverEmbyLike(broadcasts, "who is EmbyServer?", KindEmby, Math.Max(400, timeoutMs / 2), found);

            // UDP discovery carries no reliable product name (Emby 4.x answers
            // the same query Jellyfin does, and older Jellyfin builds answer
            // Emby's). Ask /System/Info/Public so the label and later auth flow
            // match what is actually running at that address.
            for (var i = 0; i < found.Count; i++)
            {
                var server = found[i];
                if (server == null || string.IsNullOrEmpty(server.Url)) continue;
                var trust = server.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
                try
                {
                    int status;
                    var text = SendHttp("GET", NormalizeBaseUrl(server.Url) + "/System/Info/Public",
                        EmbyHeaders(null), null, trust, 3000, out status);
                    var pub = ParseJson(text);
                    if (pub == null || !pub.IsObject) continue;
                    var kind = KindFromPublicInfo(pub, "");
                    if (!string.IsNullOrEmpty(kind)) server.Kind = kind;
                    var name = pub.Get("ServerName") != null ? pub.Get("ServerName").AsString() : "";
                    if (!string.IsNullOrEmpty(name)) server.Name = name;
                    var id = pub.Get("Id") != null ? pub.Get("Id").AsString() : "";
                    if (!string.IsNullOrEmpty(id) && string.IsNullOrEmpty(server.MachineId))
                        server.MachineId = id;
                }
                catch { }
            }
            return found;
        }

        private static List<IPAddress> GetBroadcastAddresses()
        {
            var list = new List<IPAddress> { IPAddress.Broadcast };
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var uni in nic.GetIPProperties().UnicastAddresses)
                    {
                        if (uni.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        var mask = uni.IPv4Mask;
                        if (mask == null) continue;
                        var ip = uni.Address.GetAddressBytes();
                        var m = mask.GetAddressBytes();
                        if (ip.Length != 4 || m.Length != 4) continue;
                        var b = new byte[4];
                        for (var i = 0; i < 4; i++) b[i] = (byte)(ip[i] | (~m[i] & 0xFF));
                        var addr = new IPAddress(b);
                        if (!list.Contains(addr)) list.Add(addr);
                    }
                }
            }
            catch { }
            return list;
        }

        private static UdpClient OpenUdp()
        {
            var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.EnableBroadcast = true;
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
            return udp;
        }

        private static void DiscoverPlex(List<IPAddress> broadcasts, int timeoutMs, List<DiscoveredServer> found)
        {
            UdpClient udp = null;
            try
            {
                udp = OpenUdp();
                var msg = Encoding.ASCII.GetBytes(
                    "M-SEARCH * HTTP/1.1\r\n" +
                    "Host: 239.0.0.250:32414\r\n" +
                    "Man: \"ssdp:discover\"\r\n" +
                    "MX: 1\r\n" +
                    "ST: urn:schemas-plex-com:device:server:1\r\n\r\n");
                var targets = new List<IPEndPoint>();
                foreach (var addr in broadcasts)
                {
                    targets.Add(new IPEndPoint(addr, 32414));
                    targets.Add(new IPEndPoint(addr, 32412));
                }
                targets.Add(new IPEndPoint(IPAddress.Parse("239.0.0.250"), 32414));
                targets.Add(new IPEndPoint(IPAddress.Parse("239.0.0.250"), 32412));
                foreach (var target in targets)
                {
                    try { udp.Send(msg, msg.Length, target); } catch { }
                }

                udp.Client.ReceiveTimeout = 150;
                var deadline = Environment.TickCount + timeoutMs;
                while (Environment.TickCount < deadline)
                {
                    IPEndPoint remote = null;
                    byte[] data;
                    try { data = udp.Receive(ref remote); }
                    catch (SocketException) { continue; }
                    var text = Encoding.UTF8.GetString(data);
                    if (text.IndexOf("HTTP/1.", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    var name = HeaderValue(text, "Name");
                    var portText = HeaderValue(text, "Port");
                    var machine = HeaderValue(text, "Resource-Identifier");
                    int port;
                    if (!int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture, out port) ||
                        port <= 0 || port > 65535)
                        port = 32400;
                    var url = "http://" + remote.Address + ":" + port.ToString(CultureInfo.InvariantCulture);
                    AddDiscovered(found, new DiscoveredServer
                    {
                        Kind = KindPlex,
                        Name = string.IsNullOrEmpty(name) ? "Plex Media Server" : name,
                        Url = url,
                        MachineId = machine ?? ""
                    });
                }
            }
            catch { }
            finally { try { if (udp != null) udp.Close(); } catch { } }
        }

        private static string HeaderValue(string text, string key)
        {
            var lines = (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in lines)
            {
                var idx = line.IndexOf(':');
                if (idx <= 0) continue;
                if (!string.Equals(line.Substring(0, idx).Trim(), key, StringComparison.OrdinalIgnoreCase))
                    continue;
                return line.Substring(idx + 1).Trim();
            }
            return "";
        }

        private static void DiscoverEmbyLike(List<IPAddress> broadcasts, string query, string kind,
            int timeoutMs, List<DiscoveredServer> found)
        {
            UdpClient udp = null;
            try
            {
                udp = OpenUdp();
                var msg = Encoding.UTF8.GetBytes(query);
                foreach (var addr in broadcasts)
                {
                    try { udp.Send(msg, msg.Length, new IPEndPoint(addr, 7359)); } catch { }
                }

                udp.Client.ReceiveTimeout = 150;
                var deadline = Environment.TickCount + timeoutMs;
                while (Environment.TickCount < deadline)
                {
                    IPEndPoint remote = null;
                    byte[] data;
                    try { data = udp.Receive(ref remote); }
                    catch (SocketException) { continue; }
                    var text = Encoding.UTF8.GetString(data).Trim('\0', ' ', '\r', '\n');
                    var json = ParseJson(text);
                    if (json == null || !json.IsObject) continue;
                    var name = json.Get("Name") != null ? json.Get("Name").AsString() : "";
                    var id = json.Get("Id") != null ? json.Get("Id").AsString() : "";
                    var address = json.Get("Address") != null ? json.Get("Address").AsString() : "";
                    var url = BuildDiscoveredUrl(address, remote.Address);
                    if (string.IsNullOrEmpty(url)) continue;
                    AddDiscovered(found, new DiscoveredServer
                    {
                        Kind = kind,
                        Name = string.IsNullOrEmpty(name) ? KindLabel(kind) + " server" : name,
                        Url = url,
                        MachineId = id
                    });
                }
            }
            catch { }
            finally { try { if (udp != null) udp.Close(); } catch { } }
        }

        private static string BuildDiscoveredUrl(string address, IPAddress remote)
        {
            var text = (address ?? "").Trim();
            if (text.IndexOf("://", StringComparison.Ordinal) < 0)
            {
                var host = text;
                var port = remote != null ? remote.ToString() : "";
                if (host.StartsWith(":", StringComparison.Ordinal))
                {
                    host = port + host;
                    port = "";
                }
                if (host.Length == 0) host = port;
                if (host.Length == 0) return "";
                var hasPort = false;
                var colon = host.LastIndexOf(':');
                if (colon > 0 && host.IndexOf('.') < colon && host.IndexOf(':') == colon)
                {
                    int parsed;
                    hasPort = int.TryParse(host.Substring(colon + 1), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out parsed);
                }
                return "http://" + host + (hasPort ? "" : ":8096");
            }
            return NormalizeBaseUrl(text);
        }

        private static void AddDiscovered(List<DiscoveredServer> found, DiscoveredServer server)
        {
            if (found == null || server == null || string.IsNullOrEmpty(server.Url)) return;
            foreach (var existing in found)
            {
                // Same address found by both the Jellyfin and Emby UDP queries:
                // keep one entry; Discover() corrects its kind from Public info.
                if (string.Equals(NormalizeBaseUrl(existing.Url), NormalizeBaseUrl(server.Url),
                        StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrEmpty(existing.Name) || existing.Name == KindLabel(existing.Kind) + " server")
                        existing.Name = server.Name;
                    if (string.IsNullOrEmpty(existing.MachineId)) existing.MachineId = server.MachineId;
                    return;
                }
            }
            found.Add(server);
        }

        // ------------------------------------------------------ Plex PIN auth

        public static bool PlexPinStart(out int pinId, out string code, out string error)
        {
            pinId = 0;
            code = "";
            error = "";
            try
            {
                int status;
                // The plain endpoint returns the classic 4-character PIN shown at
                // https://plex.tv/link. The ?strong=true variant returns a long
                // random code instead, which the link page does not accept.
                var text = SendHttp("POST", PlexCloud + "/api/v2/pins", PlexHeaders(null),
                    null, false, DefaultTimeoutMs, out status);
                var json = ParseJson(text);
                if (json == null)
                {
                    error = "Plex returned an unexpected PIN response.";
                    return false;
                }
                var idNode = json.Get("id");
                var codeNode = json.Get("code") ?? json.Get("pin");
                if (idNode == null || codeNode == null)
                {
                    error = "Plex PIN response did not include id/code.";
                    return false;
                }
                pinId = (int)idNode.AsLong();
                code = codeNode.AsString();
                if (pinId <= 0 || string.IsNullOrEmpty(code))
                {
                    error = "Plex PIN response was empty.";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = CleanError(ex);
                return false;
            }
        }

        public static bool PlexPinPoll(int pinId, out string authToken, out string error)
        {
            authToken = "";
            error = "";
            try
            {
                int status;
                var text = SendHttp("GET", PlexCloud + "/api/v2/pins/" + pinId.ToString(CultureInfo.InvariantCulture),
                    PlexHeaders(null), null, false, DefaultTimeoutMs, out status);
                var json = ParseJson(text);
                var token = json != null && json.Get("authToken") != null ? json.Get("authToken").AsString() : "";
                if (string.IsNullOrEmpty(token))
                    return false;
                authToken = token;
                return true;
            }
            catch (Exception ex)
            {
                error = CleanError(ex);
                return false;
            }
        }

        private static string PlexAuthTokenFromJson(JsonValue json)
        {
            if (json == null) return "";
            var user = json.Get("user") ?? json;
            var token = user.Get("authToken") != null ? user.Get("authToken").AsString() : "";
            if (string.IsNullOrEmpty(token) && user.Get("authenticationToken") != null)
                token = user.Get("authenticationToken").AsString();
            if (string.IsNullOrEmpty(token) && json.Get("authToken") != null)
                token = json.Get("authToken").AsString();
            return token ?? "";
        }

        /// <summary>
        /// Legacy Plex account sign-in with username/password (plex.tv
        /// /users/sign_in.json). Accounts with 2FA enabled will be rejected
        /// by Plex; the caller should then use the 4-digit Plex PIN flow.
        /// </summary>
        public static bool PlexPasswordLogin(string username, string password, out string authToken, out string error)
        {
            authToken = "";
            error = "";
            var user = (username ?? "").Trim();
            var pass = password ?? "";
            if (user.Length == 0 || pass.Length == 0)
            {
                error = "Enter your Plex account login and password (or use Plex PIN).";
                return false;
            }
            var form = "login=" + UrlEncode(user) + "&password=" + UrlEncode(pass);
            string lastError = null;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var headers = PlexHeaders(null);
                    if (attempt == 1)
                    {
                        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + pass));
                        headers["Authorization"] = "Basic " + basic;
                    }
                    int status;
                    var text = SendHttp("POST", PlexCloud + "/users/sign_in.json", headers, form,
                        false, DefaultTimeoutMs, out status, "application/x-www-form-urlencoded");
                    var json = ParseJson(text);
                    var token = PlexAuthTokenFromJson(json);
                    if (!string.IsNullOrEmpty(token))
                    {
                        authToken = token;
                        return true;
                    }
                    lastError = "Plex did not return an auth token. Use Plex PIN (https://plex.tv/link) instead.";
                    break;
                }
                catch (Exception ex)
                {
                    lastError = CleanError(ex);
                    if (attempt == 0 &&
                        lastError.IndexOf("HTTP 401", StringComparison.OrdinalIgnoreCase) >= 0)
                        continue;
                    break;
                }
            }
            error = lastError ?? "Plex account sign-in failed.";
            return false;
        }

        /// <summary>Turns a Plex account token into server configs (manual address first, else plex.tv resources).</summary>
        public static List<MediaServerConfig> PlexTokenSignIn(string url, bool trustSelfSigned, string token,
            out string error)
        {
            error = "";
            var list = new List<MediaServerConfig>();
            if (string.IsNullOrEmpty(token))
            {
                error = "Plex token is missing.";
                return list;
            }
            var baseUrl = NormalizeBaseUrl(url);
            if (baseUrl.Length > 0)
            {
                MediaServerConfig config;
                string manualError;
                if (PlexManualConnect(baseUrl, token, out config, out manualError))
                {
                    if (trustSelfSigned) config.TrustSelfSigned = true;
                    list.Add(config);
                    return list;
                }
                error = manualError;
            }
            var resources = PlexResources(token, out var resError);
            if (resources.Count > 0)
            {
                error = "";
                list.AddRange(resources);
                return list;
            }
            if (string.IsNullOrEmpty(error)) error = resError;
            return list;
        }

        public static List<MediaServerConfig> PlexPasswordSignIn(string url, bool trustSelfSigned,
            string username, string password, out string error)
        {
            error = "";
            string token;
            if (!PlexPasswordLogin(username, password, out token, out error))
                return new List<MediaServerConfig>();
            return PlexTokenSignIn(url, trustSelfSigned, token, out error);
        }

        public static List<MediaServerConfig> PlexResources(string authToken, out string error)
        {
            error = "";
            var result = new List<MediaServerConfig>();
            try
            {
                int status;
                var text = SendHttp("GET", PlexCloud + "/api/v2/resources?includeHttps=1&includeRelay=1",
                    PlexHeaders(authToken), null, false, DefaultTimeoutMs, out status);
                var json = ParseJson(text);
                if (json == null || !json.IsArray)
                {
                    error = "Plex resources response was not a list.";
                    return result;
                }
                foreach (var res in json.Items())
                {
                    if (res == null || !res.IsObject) continue;
                    var providesNode = res.Get("provides");
                    var provides = providesNode != null ? providesNode.AsString() : "";
                    if (provides.Length > 0 && provides.IndexOf("server", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    var connections = res.Get("connections");
                    var uris = new List<Tuple<int, string>>();
                    if (connections != null)
                    {
                        foreach (var conn in connections.Items())
                        {
                            if (conn == null) continue;
                            var uri = conn.Get("uri") != null ? conn.Get("uri").AsString() : "";
                            if (string.IsNullOrEmpty(uri)) continue;
                            var local = conn.Get("local") != null && conn.Get("local").AsBool();
                            var relay = conn.Get("relay") != null && conn.Get("relay").AsBool();
                            var score = 0;
                            if (local) score += 10;
                            if (!relay) score += 5;
                            if (uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) score += 2;
                            uris.Add(Tuple.Create(score, uri));
                        }
                    }
                    if (uris.Count == 0) continue;
                    uris.Sort((a, b) => b.Item1.CompareTo(a.Item1));
                    var best = NormalizeBaseUrl(uris[0].Item2);
                    if (best.Length == 0) continue;
                    var token = res.Get("accessToken") != null ? res.Get("accessToken").AsString() : "";
                    if (string.IsNullOrEmpty(token)) token = authToken;
                    result.Add(new MediaServerConfig
                    {
                        Id = NewId(),
                        Kind = KindPlex,
                        Name = res.Get("name") != null ? res.Get("name").AsString() : "Plex Media Server",
                        Url = best,
                        Token = token,
                        MachineId = res.Get("clientIdentifier") != null
                            ? res.Get("clientIdentifier").AsString() : "",
                        ServerId = res.Get("clientIdentifier") != null
                            ? res.Get("clientIdentifier").AsString() : "",
                        TrustSelfSigned = best.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    });
                }
                if (result.Count == 0)
                    error = "No Plex Media Servers found on this Plex account.";
                return result;
            }
            catch (Exception ex)
            {
                error = CleanError(ex);
                return result;
            }
        }

        private static string XmlAttribute(string xml, string name)
        {
            if (string.IsNullOrEmpty(xml) || string.IsNullOrEmpty(name)) return "";
            var key = name + "=\"";
            var idx = xml.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return "";
            var start = idx + key.Length;
            var end = xml.IndexOf('"', start);
            return end > start ? xml.Substring(start, end - start) : "";
        }

        public static bool PlexManualConnect(string url, string token, out MediaServerConfig config, out string error)
        {
            config = null;
            error = "";
            var baseUrl = NormalizeBaseUrl(url);
            if (baseUrl.Length == 0 || string.IsNullOrEmpty(token))
            {
                error = "Plex server address and token are required.";
                return false;
            }
            var draft = new MediaServerConfig
            {
                Kind = KindPlex,
                Url = baseUrl,
                Token = token.Trim(),
                TrustSelfSigned = baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            };
            try
            {
                var text = ApiGet(draft, "/identity");
                var json = ParseJson(text);
                var container = json != null ? json.Get("MediaContainer") : null;
                var machine = container != null && container.Get("machineIdentifier") != null
                    ? container.Get("machineIdentifier").AsString() : "";
                var name = container != null && container.Get("friendlyName") != null
                    ? container.Get("friendlyName").AsString() : "";
                if (string.IsNullOrEmpty(machine))
                {
                    // Some Plex builds answer /identity as XML even with Accept: json.
                    machine = XmlAttribute(text, "machineIdentifier");
                    if (string.IsNullOrEmpty(name)) name = XmlAttribute(text, "friendlyName");
                }
                if (string.IsNullOrEmpty(machine))
                    throw new IOException("That address did not answer as a Plex Media Server.");
                if (string.IsNullOrEmpty(name)) name = "Plex Media Server";
                draft.Id = NewId();
                draft.Name = string.IsNullOrEmpty(name) ? "Plex Media Server" : name;
                draft.MachineId = machine;
                draft.ServerId = machine;
                config = draft;
                return true;
            }
            catch (Exception ex)
            {
                error = CleanError(ex);
                return false;
            }
        }

        // ------------------------------------------------------ Jellyfin / Emby auth

        private static string KindFromPublicInfo(JsonValue pub, string fallback)
        {
            if (pub == null) return fallback;
            var product = pub.Get("ProductName") != null ? pub.Get("ProductName").AsString() : "";
            if (product.IndexOf("Emby", StringComparison.OrdinalIgnoreCase) >= 0) return KindEmby;
            if (product.IndexOf("Jellyfin", StringComparison.OrdinalIgnoreCase) >= 0) return KindJellyfin;
            // Emby 4.x /System/Info/Public has no ProductName field at all
            // (only ServerName/Version/Id); Jellyfin always reports it.
            if (pub.Get("ServerName") != null || pub.Get("Version") != null || pub.Get("Id") != null)
                return KindEmby;
            return fallback;
        }

        /// <summary>
        /// Identifies what runs at a URL: Jellyfin, Emby or Plex. Blocking;
        /// call from a worker thread.
        /// </summary>
        public static string DetectServerKind(string url, bool trustSelfSigned, out string error)
        {
            error = "";
            var baseUrl = NormalizeBaseUrl(url);
            if (baseUrl.Length == 0)
            {
                error = "Server address is required.";
                return "";
            }
            var trust = trustSelfSigned || baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            try
            {
                int status;
                var text = SendHttp("GET", baseUrl + "/System/Info/Public", EmbyHeaders(null), null,
                    trust, 5000, out status);
                var pub = ParseJson(text);
                if (pub != null && pub.IsObject)
                {
                    var kind = KindFromPublicInfo(pub, "");
                    if (!string.IsNullOrEmpty(kind)) return kind;
                }
            }
            catch { }
            try
            {
                int status;
                var text = SendHttp("GET", baseUrl + "/identity", PlexHeaders(null), null,
                    trust, 5000, out status);
                if (!string.IsNullOrEmpty(text) &&
                    (text.IndexOf("machineIdentifier", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     text.IndexOf("MediaContainer", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     text.IndexOf("Plex", StringComparison.OrdinalIgnoreCase) >= 0))
                    return KindPlex;
            }
            catch { }
            return "";
        }

        public static bool QuickConnectStart(string url, bool trustSelfSigned, out string secret, out string code,
            out string error)
        {
            secret = "";
            code = "";
            error = "";
            var baseUrl = NormalizeBaseUrl(url);
            if (baseUrl.Length == 0)
            {
                error = "Server address is required.";
                return false;
            }
            var kind = DetectServerKind(baseUrl, trustSelfSigned, out _);
            if (string.Equals(kind, KindEmby, StringComparison.OrdinalIgnoreCase))
            {
                error = "Quick Connect is a Jellyfin feature; Emby uses User + Password + Sign in.";
                return false;
            }
            if (string.Equals(kind, KindPlex, StringComparison.OrdinalIgnoreCase))
            {
                error = "Plex does not use Quick Connect; use Plex PIN or Plex account Sign in.";
                return false;
            }
            try
            {
                int status;
                var text = SendHttp("POST", baseUrl + "/QuickConnect/Initiate", EmbyHeaders(null), "",
                    trustSelfSigned, DefaultTimeoutMs, out status);
                var json = ParseJson(text);
                secret = json != null && json.Get("Secret") != null ? json.Get("Secret").AsString() : "";
                code = json != null && json.Get("Code") != null ? json.Get("Code").AsString() : "";
                if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(code))
                {
                    error = "Quick Connect is not available on this server. Use User + Password + Sign in.";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                var message = CleanError(ex);
                if (message.IndexOf("HTTP 404", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    message.IndexOf("HTTP 405", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    message.IndexOf("HTTP 400", StringComparison.OrdinalIgnoreCase) >= 0)
                    error = "Quick Connect is not supported by this server (Jellyfin only). Use User + Password + Sign in.";
                else
                    error = message;
                return false;
            }
        }

        public static bool QuickConnectPoll(MediaServerConfig draft, string secret, out bool authenticated,
            out string error)
        {
            authenticated = false;
            error = "";
            try
            {
                var connectText = ApiGet(draft, "/QuickConnect/Connect?secret=" + UrlEncode(secret));
                var connectJson = ParseJson(connectText);
                var ok = connectJson != null && connectJson.Get("Authenticated") != null &&
                         connectJson.Get("Authenticated").AsBool();
                if (!ok) return true; // still waiting for the user to approve the code

                var body = "{\"Secret\":\"" + JsonEscape(secret) + "\"}";
                var authText = ApiPost(draft, "/Users/AuthenticateWithQuickConnect", body);
                var authJson = ParseJson(authText);
                var token = authJson != null && authJson.Get("AccessToken") != null
                    ? authJson.Get("AccessToken").AsString() : "";
                var user = authJson != null ? authJson.Get("User") : null;
                var userId = user != null && user.Get("Id") != null ? user.Get("Id").AsString() : "";
                var userName = user != null && user.Get("Name") != null ? user.Get("Name").AsString() : "";
                if (string.IsNullOrEmpty(token))
                {
                    error = "Quick Connect did not return an access token.";
                    return false;
                }
                draft.Token = token;
                draft.UserId = userId;
                draft.Username = userName;
                authenticated = true;
                return true;
            }
            catch (Exception ex)
            {
                error = CleanError(ex);
                return false;
            }
        }

        public static bool LoginByName(string kind, string url, bool trustSelfSigned, string username,
            string password, out MediaServerConfig config, out string error)
        {
            config = null;
            error = "";
            var baseUrl = NormalizeBaseUrl(url);
            if (baseUrl.Length == 0)
            {
                error = "Server address is required.";
                return false;
            }
            var draft = new MediaServerConfig
            {
                Id = NewId(),
                Kind = string.IsNullOrEmpty(kind) ? KindJellyfin : kind,
                Url = baseUrl,
                TrustSelfSigned = trustSelfSigned || baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            };
            try
            {
                var pubText = SendHttp("GET", baseUrl + "/System/Info/Public", EmbyHeaders(null), null,
                    draft.TrustSelfSigned, DefaultTimeoutMs, out _);
                var pub = ParseJson(pubText);
                draft.ServerId = pub != null && pub.Get("Id") != null ? pub.Get("Id").AsString() : "";
                draft.Name = pub != null && pub.Get("ServerName") != null ? pub.Get("ServerName").AsString() : "";
                draft.Kind = KindFromPublicInfo(pub, draft.Kind);
                if (string.IsNullOrEmpty(draft.Name)) draft.Name = KindLabel(draft.Kind) + " server";

                var body = "{\"Username\":\"" + JsonEscape(username ?? "") + "\",\"Pw\":\"" +
                           JsonEscape(password ?? "") + "\"}";
                var authText = SendHttp("POST", baseUrl + "/Users/AuthenticateByName", EmbyHeaders(null), body,
                    draft.TrustSelfSigned, DefaultTimeoutMs, out _);
                var auth = ParseJson(authText);
                var token = auth != null && auth.Get("AccessToken") != null ? auth.Get("AccessToken").AsString() : "";
                var user = auth != null ? auth.Get("User") : null;
                if (string.IsNullOrEmpty(token))
                {
                    error = "Login did not return an access token.";
                    return false;
                }
                draft.Token = token;
                draft.UserId = user != null && user.Get("Id") != null ? user.Get("Id").AsString() : "";
                draft.Username = user != null && user.Get("Name") != null
                    ? user.Get("Name").AsString() : (username ?? "");
                config = draft;
                return true;
            }
            catch (Exception ex)
            {
                error = CleanError(ex);
                return false;
            }
        }

        private static string JsonEscape(string value)
        {
            var s = value ?? "";
            var sb = new StringBuilder(s.Length + 8);
            foreach (var c in s)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        // ------------------------------------------------------ shared item hints

        private static string VrHintFromMetadata(JsonValue node)
        {
            if (node == null || !node.IsObject) return "";
            var raw = node.Get("Video3DFormat") != null ? node.Get("Video3DFormat").AsString() : "";
            if (raw.Length == 0 && node.Get("video3DFormat") != null)
                raw = node.Get("video3DFormat").AsString();
            return VrHintFromText(raw);
        }

        private static string VrHintFromText(string raw)
        {
            var value = (raw ?? "").Trim().ToLowerInvariant();
            if (value.Length == 0) return "";
            if (value.Contains("mvc")) return "mvc";
            if (value.Contains("sbs") || value.Contains("side")) return "sbs";
            if (value.Contains("tab") || value.Contains("top") || value.Contains("ou") ||
                value.Contains("overunder") || value.Contains("over-under"))
                return "ou";
            return "";
        }

        private static string VrHintFromName(string name)
        {
            var lower = (name ?? "").ToLowerInvariant();
            if (lower.Length == 0) return "";
            if (TokenIn(lower, "mvc")) return "mvc";
            if (TokenIn(lower, "sbs") || TokenIn(lower, "hsbs") || lower.Contains("side-by-side") ||
                lower.Contains("side_by_side"))
                return "sbs";
            if (TokenIn(lower, "ou") || TokenIn(lower, "tb") || TokenIn(lower, "htab") ||
                TokenIn(lower, "hou") || lower.Contains("top-bottom") || lower.Contains("top_bottom") ||
                lower.Contains("over-under") || lower.Contains("over_under"))
                return "ou";
            return "";
        }

        private static bool TokenIn(string lower, string token)
        {
            if (string.IsNullOrEmpty(lower) || string.IsNullOrEmpty(token)) return false;
            var idx = 0;
            while ((idx = lower.IndexOf(token, idx, StringComparison.Ordinal)) >= 0)
            {
                var before = idx == 0 || !char.IsLetterOrDigit(lower[idx - 1]);
                var afterIndex = idx + token.Length;
                var after = afterIndex >= lower.Length || !char.IsLetterOrDigit(lower[afterIndex]);
                if (before && after) return true;
                idx += token.Length;
            }
            return false;
        }

        private static string FileNameOf(string path)
        {
            var value = (path ?? "").Trim();
            if (value.Length == 0) return "";
            var cut = value.IndexOfAny(new[] { '?', '#' });
            if (cut >= 0) value = value.Substring(0, cut);
            value = value.Replace('\\', '/');
            var slash = value.LastIndexOf('/');
            return slash >= 0 ? value.Substring(slash + 1) : value;
        }

        private static string TitleWithoutExtension(string name)
        {
            var file = FileNameOf(name);
            if (file.Length == 0) return "";
            var ext = Path.GetExtension(file);
            return ext.Length > 0 && ext.Length <= 6 ? file.Substring(0, file.Length - ext.Length) : file;
        }

        public static string FormatSeconds(double seconds)
        {
            if (seconds <= 0) return "";
            var t = TimeSpan.FromSeconds(seconds);
            return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        }

        // ------------------------------------------------------ loopback + subtitles

        private static string RegisterLoopback(MediaServerConfig config, string remoteUrl, long contentLength,
            string contentType, string nameHint)
        {
            if (string.IsNullOrEmpty(remoteUrl)) return "";
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                UseProxy = false
            };
            if (config.TrustSelfSigned)
                handler.ServerCertificateCustomValidationCallback = (a, b, c, d) => true;
            var http = new HttpClient(handler, true) { Timeout = Timeout.InfiniteTimeSpan };
            try { http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "KuruPlayer/1.0"); } catch { }
            var headers = AuthHeaders(config);
            var finalUrl = remoteUrl;

            var url = LoopbackStreamProxy.Instance.Register((start, end) =>
            {
                var req = new HttpRequestMessage(HttpMethod.Get, finalUrl);
                foreach (var pair in headers)
                {
                    if (string.Equals(pair.Key, "Accept", StringComparison.OrdinalIgnoreCase)) continue;
                    req.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
                }
                // Do not add X-Plex-Token a second time here: PlexHeaders(config)
                // already added it, and .NET merges duplicate request headers
                // into "token, token", which Plex rejects with 401.
                req.Headers.TryAddWithoutValidation("Accept", "*/*");
                req.Headers.TryAddWithoutValidation("Range", "bytes=" + start.ToString(CultureInfo.InvariantCulture) +
                    "-" + (end.HasValue ? end.Value.ToString(CultureInfo.InvariantCulture) : ""));
                var resp = http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
                var code = (int)resp.StatusCode;
                if (resp.StatusCode != HttpStatusCode.OK && resp.StatusCode != HttpStatusCode.PartialContent)
                {
                    resp.Dispose();
                    throw new IOException("HTTP " + code.ToString(CultureInfo.InvariantCulture));
                }
                var stream = resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult();
                if (start > 0 && code == 200)
                    SkipBytes(stream, start);
                return new ResponseStream(resp, stream);
            }, contentLength, string.IsNullOrEmpty(contentType) ? "application/octet-stream" : contentType,
                () => { try { http.Dispose(); } catch { } });

            if (string.IsNullOrEmpty(url))
            {
                try { http.Dispose(); } catch { }
                throw new IOException("Loopback proxy is unavailable");
            }
            return LoopbackStreamProxy.WithNameHint(url, string.IsNullOrEmpty(nameHint) ? finalUrl : nameHint);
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

        private sealed class ResponseStream : Stream
        {
            private readonly HttpResponseMessage _response;
            private readonly Stream _inner;
            public ResponseStream(HttpResponseMessage response, Stream inner) { _response = response; _inner = inner; }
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

        private static void AddDownloadedSubtitle(List<SubtitleTrack> tracks, HashSet<string> seen, string name,
            string format, string url, MediaServerConfig config)
        {
            if (tracks == null || string.IsNullOrEmpty(url)) return;
            if (tracks.Count >= 5) return;
            var ext = (format ?? "").Trim().TrimStart('.').ToLowerInvariant();
            if (ext == "sub" || ext == "idx" || ext == "sup" || ext == "pgs" || ext == "vobsub") return;
            if (ext != "srt" && ext != "vtt" && ext != "ass" && ext != "ssa") ext = "srt";
            var key = (url ?? "") + "|" + ext;
            if (seen != null && !seen.Add(key)) return;
            try
            {
                int status;
                var text = SendHttp("GET", url, AuthHeaders(config), null, config.TrustSelfSigned, 9000, out status);
                if (string.IsNullOrEmpty(text)) return;
                text = text.TrimStart('\uFEFF');
                List<SubtitleCue> cues;
                if (ext == "vtt") cues = SubtitleParser.ParseVtt(text);
                else if (ext == "ass" || ext == "ssa") cues = SubtitleParser.ParseAss(text);
                else cues = SubtitleParser.ParseSrt(text);
                if (cues == null || cues.Count == 0) return;
                tracks.Add(new SubtitleTrack
                {
                    Name = string.IsNullOrEmpty(name) ? "External " + ext.ToUpperInvariant() : name,
                    Source = "server-external",
                    External = true,
                    ExternalPath = url,
                    Cues = cues
                });
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] external subtitle download failed: " + CleanError(ex));
            }
        }

        // ------------------------------------------------------ Plex library

        private static JsonValue PlexContainer(JsonValue json)
        {
            return json != null ? json.Get("MediaContainer") : null;
        }

        private static string PlexDisplayTitle(JsonValue meta)
        {
            if (meta == null) return "";
            var title = meta.Get("title") != null ? meta.Get("title").AsString() : "";
            var grand = meta.Get("grandparentTitle") != null ? meta.Get("grandparentTitle").AsString() : "";
            var parent = meta.Get("parentTitle") != null ? meta.Get("parentTitle").AsString() : "";
            var prefix = !string.IsNullOrEmpty(grand) ? grand : parent;
            if (string.IsNullOrEmpty(title)) title = prefix;
            return string.IsNullOrEmpty(prefix) || string.Equals(prefix, title, StringComparison.OrdinalIgnoreCase)
                ? title
                : prefix + " - " + title;
        }

        private static ServerMediaItem PlexItemFromMeta(MediaServerConfig config, JsonValue meta)
        {
            if (config == null || meta == null) return null;
            var ratingKey = meta.Get("ratingKey") != null ? meta.Get("ratingKey").AsString() : "";
            if (ratingKey.Length == 0 && meta.Get("key") != null)
            {
                var k = meta.Get("key").AsString();
                var idx = k.LastIndexOf('/');
                ratingKey = idx >= 0 ? k.Substring(idx + 1) : k;
            }
            if (ratingKey.Length == 0) return null;
            var type = meta.Get("type") != null ? meta.Get("type").AsString().ToLowerInvariant() : "";
            var title = PlexDisplayTitle(meta);
            if (string.IsNullOrEmpty(title)) title = "Untitled";
            var isFolder = type == "show" || type == "season" || type == "artist" || type == "album" ||
                           type == "directory" || type == "collection";
            var item = new ServerMediaItem
            {
                ServerId = config.Id,
                ItemId = ratingKey,
                Title = title,
                Kind = type,
                IsFolder = isFolder,
                IsPlayable = !isFolder,
                IsAudio = type == "track" || type == "music",
                PosterPath = meta.Get("thumb") != null ? meta.Get("thumb").AsString() : "",
                Watched = meta.Get("viewCount") != null && meta.Get("viewCount").AsLong() > 0
            };
            if (meta.Get("duration") != null)
                item.DurationSeconds = meta.Get("duration").AsDouble() / 1000.0;
            if (meta.Get("viewOffset") != null)
                item.ResumeSeconds = meta.Get("viewOffset").AsDouble() / 1000.0;
            var year = meta.Get("year") != null ? meta.Get("year").AsLong() : 0;
            var bits = new List<string>();
            if (year > 0) bits.Add(year.ToString(CultureInfo.InvariantCulture));
            if (item.DurationSeconds > 0) bits.Add(FormatSeconds(item.DurationSeconds));
            if (type == "season" && meta.Get("index") != null) bits.Insert(0, "Season " + meta.Get("index").AsString());
            if (type == "show" && meta.Get("leafCount") != null)
                bits.Insert(0, meta.Get("leafCount").AsString() + " episodes");
            if (item.Watched) bits.Add("watched");
            item.Subtitle = string.Join("  \u00b7  ", bits);
            item.VrHint = VrHintFromMetadata(meta);
            if (string.IsNullOrEmpty(item.VrHint)) item.VrHint = VrHintFromName(title);
            if (isFolder)
                item.VirtualPath = BuildVirtual(config.Id, "plex/children/" + ratingKey + "?title=" + UrlEncode(title));
            else
                item.VirtualPath = BuildVirtual(config.Id, "plex/item/" + ratingKey);
            return item;
        }

        public static List<ServerMediaItem> BrowsePlex(MediaServerConfig config, string tail, out string title,
            out string error)
        {
            title = config.Name ?? "Plex";
            error = "";
            var list = new List<ServerMediaItem>();
            try
            {
                if (string.IsNullOrEmpty(tail) || tail == "home" || tail == "plex/sections")
                {
                    var json = ParseJson(ApiGet(config, "/library/sections"));
                    var container = PlexContainer(json);
                    var dirs = container != null ? container.Get("Directory") : null;
                    if (dirs != null)
                    {
                        foreach (var dir in dirs.Items())
                        {
                            var key = dir.Get("key") != null ? dir.Get("key").AsString() : "";
                            if (key.Length == 0) continue;
                            var name = dir.Get("title") != null ? dir.Get("title").AsString() : "Library";
                            var secType = dir.Get("type") != null ? dir.Get("type").AsString() : "";
                            list.Add(new ServerMediaItem
                            {
                                ServerId = config.Id,
                                ItemId = key,
                                Title = name,
                                Kind = secType,
                                Subtitle = "Library",
                                IsFolder = true,
                                IsPlayable = false,
                                VirtualPath = BuildVirtual(config.Id,
                                    "plex/section/" + key + "?title=" + UrlEncode(name))
                            });
                        }
                    }
                    var deck = PlexOnDeck(config);
                    list.InsertRange(0, deck);
                    if (list.Count == 0 && dirs == null)
                        error = "Plex returned no libraries.";
                    return list;
                }

                if (tail.StartsWith("plex/section/", StringComparison.OrdinalIgnoreCase))
                {
                    var key = tail.Substring("plex/section/".Length);
                    var q = key.IndexOf('?');
                    if (q >= 0) key = key.Substring(0, q);
                    var encoded = UrlEncode(key);
                    var json = ParseJson(ApiGet(config,
                        "/library/sections/" + encoded + "/all?includeUserState=1&X-Plex-Container-Start=0&X-Plex-Container-Size=300"));
                    var container = PlexContainer(json);
                    var metas = container != null ? container.Get("Metadata") : null;
                    if (metas != null)
                    {
                        foreach (var meta in metas.Items())
                        {
                            var item = PlexItemFromMeta(config, meta);
                            if (item != null) list.Add(item);
                        }
                    }
                    return list;
                }

                if (tail.StartsWith("plex/children/", StringComparison.OrdinalIgnoreCase))
                {
                    var key = tail.Substring("plex/children/".Length);
                    var q = key.IndexOf('?');
                    if (q >= 0) key = key.Substring(0, q);
                    var json = ParseJson(ApiGet(config,
                        "/library/metadata/" + UrlEncode(key) + "/children?includeUserState=1&X-Plex-Container-Start=0&X-Plex-Container-Size=300"));
                    var container = PlexContainer(json);
                    var metas = container != null ? container.Get("Metadata") : null;
                    if (metas != null)
                    {
                        foreach (var meta in metas.Items())
                        {
                            var item = PlexItemFromMeta(config, meta);
                            if (item != null) list.Add(item);
                        }
                    }
                    return list;
                }

                if (tail == "plex/ondeck")
                {
                    list.AddRange(PlexOnDeck(config));
                    return list;
                }

                error = "Unknown Plex folder.";
            }
            catch (Exception ex)
            {
                error = CleanError(ex);
            }
            return list;
        }

        private static List<ServerMediaItem> PlexOnDeck(MediaServerConfig config)
        {
            var list = new List<ServerMediaItem>();
            try
            {
                var json = ParseJson(ApiGet(config,
                    "/library/onDeck?includeUserState=1&X-Plex-Container-Start=0&X-Plex-Container-Size=24"));
                var container = PlexContainer(json);
                var metas = container != null ? container.Get("Metadata") : null;
                if (metas == null) return list;
                foreach (var meta in metas.Items())
                {
                    var item = PlexItemFromMeta(config, meta);
                    if (item == null || item.IsFolder) continue;
                    if (item.ResumeSeconds <= 0) item.ResumeSeconds = 1;
                    list.Add(item);
                }
            }
            catch { }
            return list;
        }

        public static List<ServerMediaItem> SearchPlex(MediaServerConfig config, string query, out string error)
        {
            error = "";
            var list = new List<ServerMediaItem>();
            var q = (query ?? "").Trim();
            if (q.Length == 0) return list;
            try
            {
                var json = ParseJson(ApiGet(config, "/search?query=" + UrlEncode(q) + "&limit=80"));
                var container = PlexContainer(json);
                if (container == null) return list;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var metas = container.Get("Metadata");
                if (metas != null)
                {
                    foreach (var meta in metas.Items())
                    {
                        var item = PlexItemFromMeta(config, meta);
                        if (item != null && seen.Add(item.VirtualPath)) list.Add(item);
                    }
                }
                var hubs = container.Get("Hub");
                if (hubs != null)
                {
                    foreach (var hub in hubs.Items())
                    {
                        var hubMetas = hub.Get("Metadata");
                        if (hubMetas == null) continue;
                        foreach (var meta in hubMetas.Items())
                        {
                            var item = PlexItemFromMeta(config, meta);
                            if (item != null && seen.Add(item.VirtualPath)) list.Add(item);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                error = CleanError(ex);
            }
            return list;
        }

        private static List<PlexSubtitleRef> PlexSubtitleRefs(JsonValue meta)
        {
            var refs = new List<PlexSubtitleRef>();
            if (meta == null) return refs;
            var sources = new List<JsonValue>();
            var direct = meta.Get("Stream") ?? meta.Get("MediaStream") ?? meta.Get("MediaStreams");
            if (direct != null) sources.Add(direct);
            var media = meta.Get("Media");
            if (media != null)
            {
                foreach (var m in media.Items())
                {
                    var parts = m.Get("Part");
                    if (parts != null)
                    {
                        foreach (var part in parts.Items())
                        {
                            var streams = part.Get("Stream") ?? part.Get("MediaStream") ?? part.Get("MediaStreams");
                            if (streams != null) sources.Add(streams);
                        }
                    }
                    var ms = m.Get("Stream") ?? m.Get("MediaStream") ?? m.Get("MediaStreams");
                    if (ms != null) sources.Add(ms);
                }
            }
            foreach (var source in sources)
            {
                foreach (var stream in source.Items())
                {
                    var st = stream.Get("streamType") != null ? stream.Get("streamType").AsString() : "";
                    if (st != "3") continue;
                    var key = stream.Get("key") != null ? stream.Get("key").AsString() : "";
                    if (key.Length == 0) continue;
                    var codec = stream.Get("codec") != null ? stream.Get("codec").AsString()
                        : (stream.Get("format") != null ? stream.Get("format").AsString() : "");
                    var fmt = codec.Trim().TrimStart('.').ToLowerInvariant();
                    if (fmt != "srt" && fmt != "ass" && fmt != "ssa" && fmt != "vtt" && fmt != "sub") continue;
                    var name = stream.Get("displayTitle") != null ? stream.Get("displayTitle").AsString()
                        : (stream.Get("extendedDisplayTitle") != null ? stream.Get("extendedDisplayTitle").AsString() : "");
                    if (name.Length == 0)
                    {
                        var lang = stream.Get("language") != null ? stream.Get("language").AsString() : "";
                        name = (lang.Length > 0 ? lang : "External") + " " + fmt.ToUpperInvariant();
                    }
                    refs.Add(new PlexSubtitleRef { Name = name, Format = fmt, Key = key });
                }
            }
            return refs;
        }

        private sealed class PlexSubtitleRef
        {
            public string Name = "";
            public string Format = "";
            public string Key = "";
        }

        public static PreparedServerStream PreparePlex(MediaServerConfig config, ServerMediaItem item)
        {
            var result = new PreparedServerStream { Item = item, VirtualPath = item != null ? item.VirtualPath : "" };
            try
            {
                if (item == null || string.IsNullOrEmpty(item.ItemId))
                    throw new IOException("Plex item is missing its rating key.");
                var json = ParseJson(ApiGet(config, "/library/metadata/" + UrlEncode(item.ItemId)));
                var container = PlexContainer(json);
                var metas = container != null ? container.Get("Metadata") : null;
                var meta = metas != null && metas.Items().Count > 0 ? metas.Items()[0] : null;
                if (meta == null) throw new IOException("Plex item metadata was not found.");

                JsonValue media = null;
                var mediaArr = meta.Get("Media");
                if (mediaArr != null)
                {
                    var mediaItems = mediaArr.Items();
                    if (mediaItems.Count > 0) media = mediaItems[0];
                }
                JsonValue part = null;
                if (media != null)
                {
                    var parts = media.Get("Part");
                    if (parts != null)
                    {
                        var partItems = parts.Items();
                        if (partItems.Count > 0) part = partItems[0];
                    }
                }
                if (part == null) throw new IOException("Plex item has no playable media part.");
                var partKey = part.Get("key") != null ? part.Get("key").AsString() : "";
                if (partKey.Length == 0) throw new IOException("Plex part has no direct-play URL.");

                var originalFile = part.Get("file") != null ? part.Get("file").AsString() : "";
                var containerName = part.Get("container") != null ? part.Get("container").AsString()
                    : (media != null && media.Get("container") != null ? media.Get("container").AsString() : "");
                var originalName = FileNameOf(originalFile);
                if (originalName.Length == 0)
                {
                    var title = meta.Get("title") != null ? meta.Get("title").AsString() : item.Title;
                    title = TitleWithoutExtension(title);
                    originalName = title + (containerName.Length > 0 ? "." + containerName : ".mkv");
                }
                var contentLength = part.Get("size") != null ? part.Get("size").AsLong() : item.SizeBytes;
                var contentType = LoopbackStreamProxy.GuessContentType(originalName);
                var directUrl = NormalizeBaseUrl(config.Url) + partKey;
                if (contentLength <= 0)
                {
                    contentLength = ProbeContentLength(config, directUrl);
                    if (contentLength > 0) item.SizeBytes = contentLength;
                }
                var streamUrl = RegisterLoopback(config, directUrl, contentLength, contentType, originalName);

                item.MediaSourceId = partKey;
                item.OriginalName = originalName;
                item.Container = containerName;
                if (item.DurationSeconds <= 0 && meta.Get("duration") != null)
                    item.DurationSeconds = meta.Get("duration").AsDouble() / 1000.0;
                if (item.ResumeSeconds <= 0 && meta.Get("viewOffset") != null)
                    item.ResumeSeconds = meta.Get("viewOffset").AsDouble() / 1000.0;
                var vr = VrHintFromMetadata(meta) ?? "";
                if (vr.Length == 0 && media != null) vr = VrHintFromMetadata(media);
                if (vr.Length == 0) vr = VrHintFromName(originalName + " " + item.Title);
                item.VrHint = vr;

                var subs = new List<SubtitleTrack>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var sub in PlexSubtitleRefs(meta))
                {
                    var url = sub.Key.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                        ? sub.Key
                        : NormalizeBaseUrl(config.Url) + (sub.Key.StartsWith("/", StringComparison.Ordinal) ? "" : "/") + sub.Key;
                    // Plex converts /library/streams subtitle requests unless
                    // download=1 asks for the original sidecar file, which is
                    // what the client-side subtitle parser expects.
                    if (url.IndexOf("/library/streams/", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        url.IndexOf("download=", StringComparison.OrdinalIgnoreCase) < 0)
                        url += (url.IndexOf('?') >= 0 ? "&" : "?") + "download=1";
                    AddDownloadedSubtitle(subs, seen, sub.Name, sub.Format, url, config);
                }

                result.Ok = !string.IsNullOrEmpty(streamUrl);
                result.Error = result.Ok ? "" : "Loopback proxy is unavailable";
                result.StreamUrl = streamUrl;
                result.ServerId = config.Id;
                result.ItemId = item.ItemId;
                result.MediaSourceId = partKey;
                result.OriginalName = originalName;
                result.VrHint = item.VrHint;
                result.ContentLength = contentLength;
                result.ContentType = contentType;
                result.Container = containerName;
                result.DurationSeconds = item.DurationSeconds;
                result.SubtitleTracks = subs;
            }
            catch (Exception ex)
            {
                result.Ok = false;
                result.Error = CleanError(ex);
                if (!string.IsNullOrEmpty(result.StreamUrl) && LoopbackStreamProxy.IsProxyUrl(result.StreamUrl))
                {
                    try { LoopbackStreamProxy.Instance.ReleaseUrl(result.StreamUrl); } catch { }
                }
                result.StreamUrl = "";
            }
            return result;
        }

        // ------------------------------------------------------ Jellyfin / Emby library

        private const string JellyFields =
            "Fields=MediaSources%2CMediaStreams%2CVideo3DFormat%2COverview%2CProviderIds%2CPath";

        private static string JellyDeviceProfileJson()
        {
            return "{\"DeviceProfile\":{" +
                "\"MaxStreamingBitrate\":140000000," +
                "\"MaxStaticBitrate\":140000000," +
                "\"MusicStreamingTranscodingBitrate\":384000," +
                "\"DirectPlayProfiles\":[" +
                    "{\"Container\":\"mkv,mp4,m4v,mov,avi,ts,m2ts,mts,webm,iso,mpg,mpeg,ogv,flv,3gp\",\"Type\":\"Video\"," +
                    "\"VideoCodec\":\"h264,hevc,hev1,hvc1,av1,vp9,vp8,mpeg2video,mpeg4,vc1,mvc\"," +
                    "\"AudioCodec\":\"aac,ac3,eac3,dts,truehd,flac,opus,vorbis,mp3,mp2,pcm_s16le,pcm_s24le,pcm_s32le,pcm_f32le,alac,wma,wmapro,wmav2\"}," +
                    "{\"Container\":\"mp3,m4a,m4b,aac,flac,wav,ogg,oga,opus,wma,aif,aiff,ape,alac,mka\",\"Type\":\"Audio\"," +
                    "\"AudioCodec\":\"aac,mp3,flac,opus,vorbis,wav,pcm,alac,wma,wmapro,wmav2\"}]," +
                "\"TranscodingProfiles\":[],\"ContainerProfiles\":[],\"CodecProfiles\":[]," +
                "\"SubtitleProfiles\":[" +
                    "{\"Format\":\"srt\",\"Method\":\"External\"},{\"Format\":\"vtt\",\"Method\":\"External\"}," +
                    "{\"Format\":\"ass\",\"Method\":\"External\"},{\"Format\":\"ssa\",\"Method\":\"External\"}]}}";
        }

        private static bool JellyIsFolderType(string type)
        {
            switch ((type ?? "").ToLowerInvariant())
            {
                case "series":
                case "season":
                case "folder":
                case "collectionfolder":
                case "boxset":
                case "musicalbum":
                case "musicartist":
                case "photoalbum":
                case "photoset":
                case "playlist":
                case "userview":
                case "channel":
                    return true;
                default:
                    return false;
            }
        }

        private static string JellyImageTag(JsonValue node)
        {
            var tags = node != null ? node.Get("ImageTags") : null;
            if (tags == null) return "";
            var primary = tags.Get("Primary");
            return primary != null ? primary.AsString() : "";
        }

        private static ServerMediaItem JellyItemFromJson(JsonValue node, string configId)
        {
            if (node == null) return null;
            var id = node.Get("Id") != null ? node.Get("Id").AsString() : "";
            if (id.Length == 0) return null;
            var type = node.Get("Type") != null ? node.Get("Type").AsString() : "";
            var name = node.Get("Name") != null ? node.Get("Name").AsString() : "Untitled";
            var isFolder = JellyIsFolderType(type);
            var item = new ServerMediaItem
            {
                ServerId = configId,
                ItemId = id,
                Title = name,
                Kind = type,
                IsFolder = isFolder,
                IsPlayable = !isFolder,
                IsAudio = string.Equals(type, "Audio", StringComparison.OrdinalIgnoreCase),
                Watched = false
            };

            JsonValue userData = node.Get("UserData");
            if (userData != null)
            {
                if (userData.Get("Played") != null) item.Watched = userData.Get("Played").AsBool();
                if (userData.Get("PlaybackPositionTicks") != null)
                    item.ResumeSeconds = userData.Get("PlaybackPositionTicks").AsDouble() / 10000000.0;
            }

            var mediaSources = node.Get("MediaSources");
            JsonValue source = mediaSources != null && mediaSources.Items().Count > 0
                ? mediaSources.Items()[0] : null;
            var ticks = node.Get("RunTimeTicks") != null ? node.Get("RunTimeTicks").AsDouble() : 0;
            if (ticks <= 0 && source != null && source.Get("RunTimeTicks") != null)
                ticks = source.Get("RunTimeTicks").AsDouble();
            item.DurationSeconds = ticks / 10000000.0;

            var vr = VrHintFromMetadata(node);
            if (vr.Length == 0 && source != null) vr = VrHintFromMetadata(source);
            item.VrHint = vr;

            JsonValue streams = null;
            if (source != null)
            {
                item.MediaSourceId = source.Get("Id") != null ? source.Get("Id").AsString() : "";
                item.Container = source.Get("Container") != null ? source.Get("Container").AsString() : "";
                item.SizeBytes = source.Get("Size") != null ? source.Get("Size").AsLong() : 0;
                var path = source.Get("Path") != null ? source.Get("Path").AsString() : "";
                item.OriginalName = FileNameOf(path);
                var size = source.Get("Size") != null ? source.Get("Size").AsLong() : 0;
                if (item.SizeBytes <= 0) item.SizeBytes = size;
                streams = source.Get("MediaStreams");
            }
            if (streams == null) streams = node.Get("MediaStreams");
            if (streams != null)
            {
                foreach (var stream in streams.Items())
                {
                    var streamType = stream.Get("Type") != null ? stream.Get("Type").AsString() : "";
                    if (!string.Equals(streamType, "Subtitle", StringComparison.OrdinalIgnoreCase)) continue;
                    var external = stream.Get("IsExternal") != null && stream.Get("IsExternal").AsBool();
                    if (!external) continue;
                    var codec = stream.Get("Codec") != null ? stream.Get("Codec").AsString().ToLowerInvariant() : "";
                    if (codec == "srt" || codec == "ass" || codec == "ssa" || codec == "vtt" || codec == "sub")
                    {
                        item.HasExternalSubtitles = true;
                        break;
                    }
                }
            }
            if (string.IsNullOrEmpty(item.VrHint))
                item.VrHint = VrHintFromName(item.OriginalName + " " + name);
            if (!string.IsNullOrEmpty(JellyImageTag(node)))
                item.PosterPath = "/Items/" + UrlEncode(id) + "/Images/Primary?maxWidth=400&quality=80";

            var bits = new List<string>();
            if (type == "Episode")
            {
                var series = node.Get("SeriesName") != null ? node.Get("SeriesName").AsString() : "";
                var season = node.Get("ParentIndexNumber") != null ? node.Get("ParentIndexNumber").AsLong() : -1;
                var ep = node.Get("IndexNumber") != null ? node.Get("IndexNumber").AsLong() : -1;
                if (!string.IsNullOrEmpty(series)) bits.Add(series);
                if (season >= 0 && ep >= 0)
                    bits.Add("S" + season.ToString("00", CultureInfo.InvariantCulture) + "E" +
                             ep.ToString("00", CultureInfo.InvariantCulture));
            }
            var year = node.Get("ProductionYear") != null ? node.Get("ProductionYear").AsLong() : 0;
            if (year > 0) bits.Add(year.ToString(CultureInfo.InvariantCulture));
            if (item.DurationSeconds > 0) bits.Add(FormatSeconds(item.DurationSeconds));
            if (item.Watched) bits.Add("watched");
            item.Subtitle = string.Join("  \u00b7  ", bits);

            if (isFolder)
                item.VirtualPath = BuildVirtual(configId, "jf/items/" + UrlEncode(id) + "?title=" + UrlEncode(name));
            else
                item.VirtualPath = BuildVirtual(configId, "jf/item/" + UrlEncode(id));
            return item;
        }

        private static string RequireJellyUser(MediaServerConfig config)
        {
            if (config == null || string.IsNullOrEmpty(config.UserId))
                throw new IOException("User id is missing. Sign in to this server again.");
            return UrlEncode(config.UserId);
        }

        private static List<ServerMediaItem> JellyViews(MediaServerConfig config)
        {
            var list = new List<ServerMediaItem>();
            var uid = RequireJellyUser(config);
            var json = ParseJson(ApiGet(config, "/Users/" + uid + "/Views"));
            if (json == null) return list;
            foreach (var node in json.Get("Items") != null ? json.Get("Items").Items() : json.Items())
            {
                var item = JellyItemFromJson(node, config.Id);
                if (item == null) continue;
                item.IsFolder = true;
                item.IsPlayable = false;
                item.IsAudio = false;
                item.Subtitle = "Library";
                item.VirtualPath = BuildVirtual(config.Id,
                    "jf/items/" + UrlEncode(item.ItemId) + "?title=" + UrlEncode(item.Title));
                list.Add(item);
            }
            return list;
        }

        private static List<ServerMediaItem> JellyResume(MediaServerConfig config)
        {
            var list = new List<ServerMediaItem>();
            var uid = RequireJellyUser(config);
            var json = ParseJson(ApiGet(config, "/Users/" + uid +
                "/Items/Resume?Limit=24&Recursive=true&MediaTypes=Video&ImageTypeLimit=1&EnableImageTypes=Primary&" +
                JellyFields));
            if (json == null) return list;
            foreach (var node in json.Get("Items") != null ? json.Get("Items").Items() : json.Items())
            {
                var item = JellyItemFromJson(node, config.Id);
                if (item == null || item.IsFolder) continue;
                if (item.ResumeSeconds <= 0) item.ResumeSeconds = 1;
                list.Add(item);
            }
            return list;
        }

        private static List<ServerMediaItem> JellyParseItems(MediaServerConfig config, string text)
        {
            var list = new List<ServerMediaItem>();
            var json = ParseJson(text);
            if (json == null) return list;
            var items = json.Get("Items");
            foreach (var node in items != null ? items.Items() : json.Items())
            {
                var item = JellyItemFromJson(node, config.Id);
                if (item != null) list.Add(item);
            }
            return list;
        }

        public static List<ServerMediaItem> BrowseJelly(MediaServerConfig config, string tail, out string title,
            out string error)
        {
            title = config.Name ?? KindLabel(config.Kind);
            error = "";
            var list = new List<ServerMediaItem>();
            try
            {
                var uid = RequireJellyUser(config);
                if (string.IsNullOrEmpty(tail) || tail == "home" || tail == "jf/views")
                {
                    list.AddRange(JellyViews(config));
                    if (tail != "jf/views")
                    {
                        try { list.InsertRange(0, JellyResume(config)); } catch { }
                    }
                    return list;
                }
                if (tail == "jf/resume")
                {
                    list.AddRange(JellyResume(config));
                    return list;
                }
                if (tail.StartsWith("jf/items/", StringComparison.OrdinalIgnoreCase))
                {
                    var parent = tail.Substring("jf/items/".Length);
                    var q = parent.IndexOf('?');
                    if (q >= 0) parent = parent.Substring(0, q);
                    var text = ApiGet(config, "/Users/" + uid + "/Items?ParentId=" + UrlEncode(parent) +
                        "&Recursive=false&Limit=300&SortBy=SortName&SortOrder=Ascending&ImageTypeLimit=1&EnableImageTypes=Primary&" +
                        JellyFields);
                    list.AddRange(JellyParseItems(config, text));
                    return list;
                }
                error = "Unknown library folder.";
            }
            catch (Exception ex)
            {
                error = CleanError(ex);
            }
            return list;
        }

        public static List<ServerMediaItem> SearchJelly(MediaServerConfig config, string query, out string error)
        {
            error = "";
            var list = new List<ServerMediaItem>();
            var q = (query ?? "").Trim();
            if (q.Length == 0) return list;
            try
            {
                var uid = RequireJellyUser(config);
                var text = ApiGet(config, "/Users/" + uid + "/Items?searchTerm=" + UrlEncode(q) +
                    "&Recursive=true&IncludeItemTypes=Movie,Episode,Video,MusicVideo,Series&Limit=80&ImageTypeLimit=1&EnableImageTypes=Primary&" +
                    JellyFields);
                list.AddRange(JellyParseItems(config, text));
            }
            catch (Exception ex)
            {
                error = CleanError(ex);
            }
            return list;
        }

        /// <summary>
        /// Checks whether a direct media URL is usable (HEAD, then a 1-byte
        /// Range GET) and returns its total length. Used to pick Emby/Jellyfin
        /// /Items/{id}/Download (unthrottled) over the ~8 MB/s /Videos stream
        /// endpoint, with a safe fallback when downloads are disabled.
        /// </summary>
        private static bool ProbeMediaUrl(MediaServerConfig config, string url, out long length)
        {
            length = -1;
            if (config == null || string.IsNullOrEmpty(url)) return false;
            var handler = new HttpClientHandler { AllowAutoRedirect = true, UseProxy = false };
            if (config.TrustSelfSigned)
                handler.ServerCertificateCustomValidationCallback = (a, b, c, d) => true;
            using (var http = new HttpClient(handler, true) { Timeout = TimeSpan.FromMilliseconds(12000) })
            {
                var headers = AuthHeaders(config);
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Head, url))
                    {
                        foreach (var pair in headers)
                        {
                            if (string.Equals(pair.Key, "Accept", StringComparison.OrdinalIgnoreCase)) continue;
                            req.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
                        }
                        using (var resp = http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead)
                                   .GetAwaiter().GetResult())
                        {
                            var code = (int)resp.StatusCode;
                            if (code >= 200 && code < 400)
                            {
                                var len = resp.Content.Headers.ContentLength ?? -1;
                                if (len > 0)
                                {
                                    length = len;
                                    return true;
                                }
                            }
                            // Emby answers HEAD /Items/{id}/Download with 404
                            // even though GET + Range serves the file. Only an
                            // explicit auth refusal is final; everything else
                            // falls through to the single-byte Range GET.
                            if (code == 401 || code == 403)
                                return false;
                        }
                    }
                }
                catch { }

                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        foreach (var pair in headers)
                        {
                            if (string.Equals(pair.Key, "Accept", StringComparison.OrdinalIgnoreCase)) continue;
                            req.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
                        }
                        req.Headers.TryAddWithoutValidation("Range", "bytes=0-0");
                        using (var resp = http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead)
                                   .GetAwaiter().GetResult())
                        {
                            var code = (int)resp.StatusCode;
                            if (code == 206)
                            {
                                var range = resp.Content.Headers.ContentRange;
                                if (range != null && range.Length.HasValue && range.Length.Value > 0)
                                    length = range.Length.Value;
                                return true;
                            }
                            if (code == 200)
                            {
                                length = resp.Content.Headers.ContentLength ?? -1;
                                return true;
                            }
                        }
                    }
                }
                catch { }
            }
            return false;
        }

        private static long ProbeContentLength(MediaServerConfig config, string url)
        {
            long length;
            return ProbeMediaUrl(config, url, out length) && length > 0 ? length : -1;
        }

        public static PreparedServerStream PrepareJelly(MediaServerConfig config, ServerMediaItem item)
        {
            var result = new PreparedServerStream { Item = item, VirtualPath = item != null ? item.VirtualPath : "" };
            try
            {
                if (item == null || string.IsNullOrEmpty(item.ItemId))
                    throw new IOException("Media item is missing its id.");
                var uid = RequireJellyUser(config);
                var id = UrlEncode(item.ItemId);

                // Refresh item details so external audio/subtitle streams and the
                // current media source are known before PlaybackInfo is requested.
                JsonValue detail = null;
                try
                {
                    var detailText = ApiGet(config, "/Users/" + uid + "/Items?Ids=" + id + "&Limit=1&ImageTypeLimit=1&" +
                        JellyFields);
                    var parsed = ParseJson(detailText);
                    var items = parsed != null ? parsed.Get("Items") : null;
                    if (items != null && items.Items().Count > 0) detail = items.Items()[0];
                }
                catch { }
                if (detail != null)
                {
                    var refreshed = JellyItemFromJson(detail, config.Id);
                    if (refreshed != null)
                    {
                        var keepPath = item.VirtualPath;
                        var keepPoster = item.PosterPath;
                        var keepResume = item.ResumeSeconds;
                        var keepTitle = item.Title;
                        item.MediaSourceId = refreshed.MediaSourceId;
                        item.Container = refreshed.Container;
                        item.OriginalName = refreshed.OriginalName;
                        item.SizeBytes = refreshed.SizeBytes;
                        if (refreshed.DurationSeconds > 0) item.DurationSeconds = refreshed.DurationSeconds;
                        item.HasExternalSubtitles = refreshed.HasExternalSubtitles;
                        if (!string.IsNullOrEmpty(refreshed.VrHint)) item.VrHint = refreshed.VrHint;
                        item.VirtualPath = keepPath;
                        item.PosterPath = string.IsNullOrEmpty(keepPoster) ? refreshed.PosterPath : keepPoster;
                        if (item.ResumeSeconds <= 0) item.ResumeSeconds = keepResume;
                        item.Title = string.IsNullOrEmpty(keepTitle) ? refreshed.Title : keepTitle;
                    }
                }

                JsonValue source = null;
                var streams = new List<JsonValue>();
                var mediaSourceCandidate = FirstMediaSource(detail);

                // Direct Play declaration: PlaybackInfo returns the media source
                // and play session; it is advisory because the direct URL
                // already bypasses transcoding. Emby runs ffprobe on an .iso
                // during PlaybackInfo (~5 s) even though the detail response
                // already carries the media source and path, so do not let an
                // ISO block opening for the full request timeout.
                var isoLike = (item.OriginalName ?? "").EndsWith(".iso", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals((item.Container ?? "").Trim(), "iso", StringComparison.OrdinalIgnoreCase);
                string playSessionId = "";
                try
                {
                    var body = "{\"UserId\":\"" + JsonEscape(config.UserId ?? "") + "\"," +
                               "\"MaxStreamingBitrate\":140000000,\"AutoOpenLiveStream\":false," +
                               "\"DeviceProfile\":" + ExtractDeviceProfile(JellyDeviceProfileJson()) + "}";
                    var infoText = ApiPost(config, "/Items/" + id + "/PlaybackInfo?UserId=" + uid, body,
                        isoLike ? 1500 : DefaultTimeoutMs);
                    var info = ParseJson(infoText);
                    if (info != null)
                    {
                        if (info.Get("PlaySessionId") != null)
                            playSessionId = info.Get("PlaySessionId").AsString();
                        var sources = info.Get("MediaSources");
                        if (sources != null && sources.Items().Count > 0)
                            source = sources.Items()[0];
                    }
                }
                catch { }
                if (source == null) source = mediaSourceCandidate;

                if (source != null)
                {
                    if (source.Get("Id") != null && !string.IsNullOrEmpty(source.Get("Id").AsString()))
                        item.MediaSourceId = source.Get("Id").AsString();
                    if (source.Get("Container") != null && !string.IsNullOrEmpty(source.Get("Container").AsString()))
                        item.Container = source.Get("Container").AsString();
                    if (source.Get("Size") != null && source.Get("Size").AsLong() > 0)
                        item.SizeBytes = source.Get("Size").AsLong();
                    if (source.Get("RunTimeTicks") != null)
                    {
                        var d = source.Get("RunTimeTicks").AsDouble() / 10000000.0;
                        if (d > 0) item.DurationSeconds = d;
                    }
                    var path = source.Get("Path") != null ? source.Get("Path").AsString() : "";
                    if (!string.IsNullOrEmpty(path)) item.OriginalName = FileNameOf(path);
                    var vr = VrHintFromMetadata(source);
                    if (vr.Length > 0) item.VrHint = vr;
                    var ms = source.Get("MediaStreams");
                    if (ms != null) streams.AddRange(ms.Items());
                }

                var originalName = item.OriginalName ?? "";
                if (originalName.Length == 0)
                {
                    var container = string.IsNullOrEmpty(item.Container)
                        ? (item.IsAudio ? "mp3" : "mkv") : item.Container.TrimStart('.');
                    originalName = (TitleWithoutExtension(item.Title) + "." + container).Replace('/', '_');
                }
                if (string.IsNullOrEmpty(item.VrHint))
                    item.VrHint = VrHintFromName(originalName + " " + item.Title);

                var msid = item.MediaSourceId ?? "";
                var streamKind = item.IsAudio ? "Audio" : "Videos";
                var baseUrl = NormalizeBaseUrl(config.Url);
                var streamEndpoint = baseUrl + "/" + streamKind + "/" + id +
                    "/stream?static=true&mediaSourceId=" + UrlEncode(msid) +
                    "&deviceId=" + UrlEncode(ClientId);
                // Emby throttles /Videos/{id}/stream?static=true to ~8 MB/s with
                // a ~0.5 s per-request delay, which starves a Blu-ray ISO. The
                // /Items/{id}/Download endpoint serves the same bytes with Range
                // at full LAN speed. Prefer it when the server allows it (it can
                // be disabled per user or for odd items) and fall back otherwise.
                var downloadEndpoint = baseUrl + "/Items/" + id + "/Download";
                long downloadLength;
                var useDownload = ProbeMediaUrl(config, downloadEndpoint, out downloadLength);
                var directUrl = useDownload ? downloadEndpoint : streamEndpoint;
                var contentType = LoopbackStreamProxy.GuessContentType(originalName);
                var contentLength = downloadLength > 0 ? downloadLength : item.SizeBytes;
                if (contentLength <= 0)
                {
                    contentLength = ProbeContentLength(config, directUrl);
                }
                if (contentLength > 0) item.SizeBytes = contentLength;
                var streamUrl = RegisterLoopback(config, directUrl, contentLength > 0 ? contentLength : -1,
                    contentType, originalName);

                var subs = new List<SubtitleTrack>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var stream in streams)
                {
                    var streamType = stream.Get("Type") != null ? stream.Get("Type").AsString() : "";
                    if (!string.Equals(streamType, "Subtitle", StringComparison.OrdinalIgnoreCase)) continue;
                    var external = stream.Get("IsExternal") != null && stream.Get("IsExternal").AsBool();
                    if (!external) continue;
                    var codec = stream.Get("Codec") != null
                        ? stream.Get("Codec").AsString().Trim().TrimStart('.').ToLowerInvariant() : "";
                    if (codec != "srt" && codec != "ass" && codec != "ssa" && codec != "vtt" && codec != "sub")
                        continue;
                    if (codec == "sub") continue;
                    var name = stream.Get("DisplayTitle") != null ? stream.Get("DisplayTitle").AsString() : "";
                    if (string.IsNullOrEmpty(name) && stream.Get("Title") != null)
                        name = stream.Get("Title").AsString();
                    if (string.IsNullOrEmpty(name))
                    {
                        var lang = stream.Get("Language") != null ? stream.Get("Language").AsString() : "External";
                        name = lang + " " + codec.ToUpperInvariant();
                    }
                    var delivery = stream.Get("DeliveryUrl") != null ? stream.Get("DeliveryUrl").AsString() : "";
                    string url;
                    if (!string.IsNullOrEmpty(delivery))
                    {
                        if (delivery.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                            delivery.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                            url = StripApiKey(delivery);
                        else
                            url = NormalizeBaseUrl(config.Url) + StripApiKey(delivery.StartsWith("/") ? delivery : "/" + delivery);
                    }
                    else
                    {
                        var index = stream.Get("Index") != null ? stream.Get("Index").AsLong() : 0;
                        url = NormalizeBaseUrl(config.Url) + "/Videos/" + id + "/" + UrlEncode(msid) +
                              "/Subtitles/" + index.ToString(CultureInfo.InvariantCulture) + "/Stream." + codec;
                    }
                    AddDownloadedSubtitle(subs, seen, name, codec, url, config);
                    item.HasExternalSubtitles = true;
                }

                result.Ok = !string.IsNullOrEmpty(streamUrl);
                result.Error = result.Ok ? "" : "Loopback proxy is unavailable";
                result.StreamUrl = streamUrl;
                result.ServerId = config.Id;
                result.ItemId = item.ItemId;
                result.MediaSourceId = msid;
                result.OriginalName = originalName;
                result.VrHint = item.VrHint ?? "";
                result.ContentLength = contentLength > 0 ? contentLength : -1;
                result.ContentType = contentType;
                result.Container = item.Container ?? "";
                result.PlaySessionId = playSessionId;
                result.DurationSeconds = item.DurationSeconds;
                result.SubtitleTracks = subs;
            }
            catch (Exception ex)
            {
                result.Ok = false;
                result.Error = CleanError(ex);
                if (!string.IsNullOrEmpty(result.StreamUrl) && LoopbackStreamProxy.IsProxyUrl(result.StreamUrl))
                {
                    try { LoopbackStreamProxy.Instance.ReleaseUrl(result.StreamUrl); } catch { }
                }
                result.StreamUrl = "";
            }
            return result;
        }

        private static JsonValue FirstMediaSource(JsonValue node)
        {
            if (node == null) return null;
            var sources = node.Get("MediaSources");
            if (sources == null) return null;
            var items = sources.Items();
            return items.Count > 0 ? items[0] : null;
        }

        private static string ExtractDeviceProfile(string profileJson)
        {
            // profileJson is the inner object including the outer DeviceProfile key.
            const string open = "{\"DeviceProfile\":";
            if (profileJson != null && profileJson.StartsWith(open, StringComparison.Ordinal))
            {
                var inner = profileJson.Substring(open.Length);
                if (inner.EndsWith("}", StringComparison.Ordinal)) inner = inner.Substring(0, inner.Length - 1);
                return inner;
            }
            return "{}";
        }

        private static string StripApiKey(string url)
        {
            var value = url ?? "";
            var q = value.IndexOf('?');
            if (q < 0) return value;
            var basePart = value.Substring(0, q);
            var query = value.Substring(q + 1);
            var kept = new List<string>();
            foreach (var part in query.Split('&'))
            {
                if (part.Length == 0) continue;
                if (part.StartsWith("api_key=", StringComparison.OrdinalIgnoreCase) ||
                    part.StartsWith("X-Emby-Token=", StringComparison.OrdinalIgnoreCase))
                    continue;
                kept.Add(part);
            }
            return kept.Count > 0 ? basePart + "?" + string.Join("&", kept) : basePart;
        }

        // ------------------------------------------------------ shared dispatch

        public static List<ServerMediaItem> Browse(MediaServerConfig config, string tail, out string title,
            out string error)
        {
            title = config != null ? config.Name ?? "" : "";
            error = "";
            if (config == null)
            {
                error = "No server selected.";
                return new List<ServerMediaItem>();
            }
            if (!string.IsNullOrEmpty(tail) &&
                tail.StartsWith("search?q=", StringComparison.OrdinalIgnoreCase))
            {
                var query = "";
                try { query = Uri.UnescapeDataString(tail.Substring("search?q=".Length)); }
                catch { query = tail.Substring("search?q=".Length); }
                title = "Search: " + query;
                return Search(config, query, out error);
            }
            if (string.Equals(config.Kind, KindPlex, StringComparison.OrdinalIgnoreCase))
                return BrowsePlex(config, tail, out title, out error);
            return BrowseJelly(config, tail, out title, out error);
        }

        /// <summary>
        /// Fills name / server id / product kind from /System/Info/Public.
        /// Used after Quick Connect, where the auth response has no server info.
        /// </summary>
        public static void RefreshServerInfo(MediaServerConfig config)
        {
            if (config == null || string.IsNullOrEmpty(config.Url)) return;
            try
            {
                int status;
                var text = SendHttp("GET", NormalizeBaseUrl(config.Url) + "/System/Info/Public",
                    EmbyHeaders(null), null, config.TrustSelfSigned, DefaultTimeoutMs, out status);
                var pub = ParseJson(text);
                if (pub == null) return;
                if (pub.Get("Id") != null) config.ServerId = pub.Get("Id").AsString();
                if (pub.Get("ServerName") != null) config.Name = pub.Get("ServerName").AsString();
                config.Kind = KindFromPublicInfo(pub, config.Kind);
            }
            catch { }
            if (string.IsNullOrEmpty(config.Name)) config.Name = KindLabel(config.Kind) + " server";
        }

        public static List<ServerMediaItem> Search(MediaServerConfig config, string query, out string error)
        {
            error = "";
            if (config == null)
            {
                error = "No server selected.";
                return new List<ServerMediaItem>();
            }
            if (string.Equals(config.Kind, KindPlex, StringComparison.OrdinalIgnoreCase))
                return SearchPlex(config, query, out error);
            return SearchJelly(config, query, out error);
        }

        public static PreparedServerStream PrepareStream(MediaServerConfig config, ServerMediaItem item)
        {
            if (config == null || item == null)
                return new PreparedServerStream { Ok = false, Error = "No media item selected." };
            if (string.Equals(config.Kind, KindPlex, StringComparison.OrdinalIgnoreCase))
                return PreparePlex(config, item);
            return PrepareJelly(config, item);
        }

        public static string GetPosterSourceUrl(MediaServerConfig config, ServerMediaItem item, int width,
            int height)
        {
            if (config == null || item == null || string.IsNullOrEmpty(item.PosterPath)) return "";
            if (string.Equals(config.Kind, KindPlex, StringComparison.OrdinalIgnoreCase))
            {
                var thumb = item.PosterPath;
                if (thumb.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    thumb.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    return thumb;
                var url = NormalizeBaseUrl(config.Url) + "/photo/:/transcode?width=" +
                          Math.Max(120, width).ToString(CultureInfo.InvariantCulture) + "&height=" +
                          Math.Max(120, height).ToString(CultureInfo.InvariantCulture) +
                          "&minSize=1&upscale=0&url=" + UrlEncode(thumb);
                return url;
            }
            var path = item.PosterPath;
            if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return path;
            if (path.IndexOf("maxWidth=", StringComparison.OrdinalIgnoreCase) < 0)
                path += (path.IndexOf('?') >= 0 ? "&" : "?") + "maxWidth=" +
                        Math.Max(120, width).ToString(CultureInfo.InvariantCulture) + "&quality=80";
            return NormalizeBaseUrl(config.Url) + (path.StartsWith("/") ? "" : "/") + path;
        }

        public static string PrepareImageUrl(MediaServerConfig config, ServerMediaItem item, int width, int height,
            out string error)
        {
            error = "";
            try
            {
                var source = GetPosterSourceUrl(config, item, width, height);
                if (string.IsNullOrEmpty(source))
                {
                    error = "No poster for this item.";
                    return "";
                }
                var url = RegisterLoopback(config, source, -1, "image/jpeg", "poster.jpg");
                if (string.IsNullOrEmpty(url)) error = "Loopback proxy is unavailable";
                return url;
            }
            catch (Exception ex)
            {
                error = CleanError(ex);
                return "";
            }
        }

        // ------------------------------------------------------ playback reporting

        private static string JellyTicks(double seconds)
        {
            return ((long)Math.Round(Math.Max(0.0, seconds) * 10000000.0)).ToString(CultureInfo.InvariantCulture);
        }

        private static string PlexMillis(double seconds)
        {
            return ((long)Math.Round(Math.Max(0.0, seconds) * 1000.0)).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Reports playback to Plex or Jellyfin/Emby. state is "start",
        /// "progress" or "stop"; watched is applied on stop (scrobble / played).
        /// Never log tokens: callers must only pass scrubbed errors around.
        /// </summary>
        public static bool ReportPlayback(MediaServerConfig config, ServerMediaItem item, string playSessionId,
            double positionSeconds, double durationSeconds, string state, bool paused, bool watched,
            out string error)
        {
            error = "";
            if (config == null || item == null) return false;
            try
            {
                if (string.Equals(config.Kind, KindPlex, StringComparison.OrdinalIgnoreCase))
                {
                    var key = UrlEncode(item.ItemId ?? "");
                    var time = PlexMillis(positionSeconds);
                    var duration = PlexMillis(durationSeconds);
                    var playbackState = state == "stop" ? "stopped" : (paused ? "paused" : "playing");
                    try
                    {
                        ApiGet(config, "/:/progress?key=" + key +
                            "&identifier=com.plexapp.plugins.library&time=" + time +
                            "&duration=" + duration + "&state=" + playbackState);
                    }
                    catch { }
                    if (state == "stop")
                    {
                        if (watched)
                        {
                            try
                            {
                                ApiGet(config, "/:/scrobble?identifier=com.plexapp.plugins.library&key=" + key);
                            }
                            catch { }
                        }
                    }
                    return true;
                }

                var uid = RequireJellyUser(config);
                var msid = item.MediaSourceId ?? "";
                var ticks = JellyTicks(positionSeconds);
                if (state == "stop")
                {
                    var stopBody = "{\"ItemId\":\"" + JsonEscape(item.ItemId ?? "") + "\"," +
                                   "\"MediaSourceId\":\"" + JsonEscape(msid) + "\"," +
                                   "\"PlaySessionId\":\"" + JsonEscape(playSessionId ?? "") + "\"," +
                                   "\"PositionTicks\":" + ticks + "}";
                    try { ApiPost(config, "/Sessions/Playing/Stopped", stopBody, 8000); } catch { }
                    if (watched)
                    {
                        try
                        {
                            ApiPost(config, "/Users/" + uid + "/PlayedItems/" + UrlEncode(item.ItemId ?? ""), "", 8000);
                        }
                        catch { }
                    }
                    return true;
                }

                var body = "{\"ItemId\":\"" + JsonEscape(item.ItemId ?? "") + "\"," +
                           "\"MediaSourceId\":\"" + JsonEscape(msid) + "\"," +
                           "\"PlaySessionId\":\"" + JsonEscape(playSessionId ?? "") + "\"," +
                           "\"PositionTicks\":" + ticks + "," +
                           "\"IsPaused\":" + (paused ? "true" : "false") + "," +
                           "\"IsMuted\":false,\"CanSeek\":true,\"PlayMethod\":\"DirectPlay\"," +
                           "\"PlaybackStartTimeTicks\":" + JellyTicks(Math.Max(0, positionSeconds)) + "}";
                if (state == "start")
                {
                    try { ApiPost(config, "/Sessions/Playing", body, 8000); }
                    catch
                    {
                        try { ApiPost(config, "/Sessions/Playing/Progress", body, 8000); } catch { }
                    }
                }
                else
                {
                    ApiPost(config, "/Sessions/Playing/Progress", body, 8000);
                }
                return true;
            }
            catch (Exception ex)
            {
                error = CleanError(ex);
                return false;
            }
        }
    }
}
