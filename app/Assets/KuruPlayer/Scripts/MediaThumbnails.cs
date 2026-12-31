using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

namespace KuruPlayer
{
    /// <summary>
    /// Browser thumbnails and clip durations.
    ///
    /// Java creates the JPEG / duration sidecar on low-priority worker threads
    /// (atomic temp-file + rename). Unity uses ONE shared poll coroutine and a
    /// small bounded texture-loader queue instead of one polling coroutine per
    /// row, so flipping through a clip folder does not spawn dozens of
    /// file-stat coroutines or decode twelve textures in the same frame.
    /// Multiple rows asking for the same file all receive the result.
    /// </summary>
    public static class MediaThumbnails
    {
        private const int Width = 160;
        private const int Height = 90;
        private const float PollInterval = 0.05f;
        private const float PendingTimeoutSeconds = 10f;
        private const int MaxConcurrentLoads = 2;

        private sealed class ThumbRequest
        {
            public string Key;
            public string Path;
            public string Output;
            public float StartedAt;
            public bool Queued;
            public readonly List<Action<string, Texture2D>> Callbacks = new List<Action<string, Texture2D>>();
        }

        private sealed class DurationRequest
        {
            public string Key;
            public string Path;
            public string Output;
            public float StartedAt;
            public readonly List<Action<string, double>> Callbacks = new List<Action<string, double>>();
        }

        private static readonly Dictionary<string, Texture2D> _cache = new Dictionary<string, Texture2D>();
        private static readonly Dictionary<string, double> _durations = new Dictionary<string, double>();
        private static readonly Dictionary<string, ThumbRequest> _thumbs = new Dictionary<string, ThumbRequest>();
        private static readonly Dictionary<string, DurationRequest> _durationRequests =
            new Dictionary<string, DurationRequest>();
        private static readonly Queue<ThumbRequest> _readyToLoad = new Queue<ThumbRequest>();
        private static readonly List<ThumbRequest> _thumbScratch = new List<ThumbRequest>();
        private static readonly List<DurationRequest> _durationScratch = new List<DurationRequest>();
        private static readonly HashSet<string> _failed = new HashSet<string>();
        private static readonly HashSet<string> _durationFailed = new HashSet<string>();

        private static MonoBehaviour _host;
        private static bool _pumpRunning;
        private static int _activeLoads;

        public static string CacheFolder =>
            Path.Combine(Application.persistentDataPath, "thumbs");

        public static bool TryGet(string path, out Texture2D texture)
        {
            return _cache.TryGetValue(Key(path), out texture) && texture != null;
        }

        public static void Request(MonoBehaviour host, string path,
            Action<string, Texture2D> callback)
        {
            if (host == null || string.IsNullOrEmpty(path) || callback == null)
                return;

            var key = Key(path);

            if (_cache.TryGetValue(key, out var cached) && cached != null)
            {
                callback(path, cached);
                return;
            }

            if (_failed.Contains(key))
                return;

            if (_thumbs.TryGetValue(key, out var pending))
            {
                pending.Callbacks.Add(callback);
                return;
            }

            if (path.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            {
                _failed.Add(key);
                return;
            }

            string output;
            try
            {
                output = Path.Combine(CacheFolder, key + ".jpg");
                if (!Directory.Exists(CacheFolder))
                    Directory.CreateDirectory(CacheFolder);
            }
            catch
            {
                _failed.Add(key);
                return;
            }

            var request = new ThumbRequest
            {
                Key = key,
                Path = path,
                Output = output,
                StartedAt = Time.realtimeSinceStartup
            };
            request.Callbacks.Add(callback);
            _thumbs[key] = request;

            if (File.Exists(output))
            {
                request.Queued = true;
                _readyToLoad.Enqueue(request);
            }
            else
            {
                MediaBridge.MakeThumbnail(path, output, Width, Height);
            }

            StartPump(host);
        }

        public static void RequestDuration(MonoBehaviour host, string path,
            Action<string, double> callback)
        {
            if (host == null || string.IsNullOrEmpty(path) || callback == null)
                return;

            var key = Key(path);

            if (_durations.TryGetValue(key, out var known))
            {
                callback(path, known);
                return;
            }

            if (_durationFailed.Contains(key))
                return;

            if (_durationRequests.TryGetValue(key, out var pending))
            {
                pending.Callbacks.Add(callback);
                return;
            }

            if (!MediaBridge.IsAvailable)
            {
                _durationFailed.Add(key);
                return;
            }

            if (path.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            {
                _durationFailed.Add(key);
                return;
            }

            string output;
            try
            {
                output = Path.Combine(CacheFolder, key + "v2.dur");
                if (!Directory.Exists(CacheFolder))
                    Directory.CreateDirectory(CacheFolder);
            }
            catch
            {
                _durationFailed.Add(key);
                return;
            }

            var request = new DurationRequest
            {
                Key = key,
                Path = path,
                Output = output,
                StartedAt = Time.realtimeSinceStartup
            };
            request.Callbacks.Add(callback);
            _durationRequests[key] = request;
            MediaBridge.WriteDurationMs(path, output);
            StartPump(host);
        }

        private static void StartPump(MonoBehaviour host)
        {
            if (_pumpRunning || host == null)
                return;
            _host = host;
            _pumpRunning = true;
            host.StartCoroutine(PumpRoutine());
        }

        private static IEnumerator PumpRoutine()
        {
            var wait = new WaitForSecondsRealtime(PollInterval);

            while (_thumbs.Count > 0 || _durationRequests.Count > 0 || _activeLoads > 0)
            {
                var now = Time.realtimeSinceStartup;

                if (_thumbs.Count > 0)
                {
                    _thumbScratch.Clear();
                    foreach (var entry in _thumbs)
                        _thumbScratch.Add(entry.Value);

                    for (var i = 0; i < _thumbScratch.Count; i++)
                    {
                        var request = _thumbScratch[i];
                        if (request == null || request.Queued)
                            continue;
                        if (File.Exists(request.Output))
                        {
                            request.Queued = true;
                            _readyToLoad.Enqueue(request);
                        }
                        else if (now - request.StartedAt > PendingTimeoutSeconds)
                        {
                            CompleteThumb(request, null);
                        }
                    }
                }

                if (_durationRequests.Count > 0)
                {
                    _durationScratch.Clear();
                    foreach (var entry in _durationRequests)
                        _durationScratch.Add(entry.Value);

                    for (var i = 0; i < _durationScratch.Count; i++)
                    {
                        var request = _durationScratch[i];
                        if (request == null || !_durationRequests.ContainsKey(request.Key))
                            continue;

                        if (File.Exists(request.Output))
                        {
                            var seconds = 0.0;
                            try
                            {
                                var text = File.ReadAllText(request.Output).Trim();
                                if (long.TryParse(text, out var ms) && ms > 0)
                                    seconds = ms / 1000.0;
                            }
                            catch
                            {
                                // Written atomically by Java; a read error is rare.
                            }
                            if (seconds > 0.0)
                            {
                                CompleteDuration(request, seconds);
                                continue;
                            }
                        }

                        if (now - request.StartedAt > PendingTimeoutSeconds)
                            CompleteDuration(request, 0.0);
                    }
                }

                while (_activeLoads < MaxConcurrentLoads && _readyToLoad.Count > 0)
                {
                    var next = _readyToLoad.Dequeue();
                    if (next == null || !_thumbs.ContainsKey(next.Key))
                        continue;
                    _activeLoads++;
                    if (_host != null)
                        _host.StartCoroutine(LoadTextureRoutine(next));
                    else
                        _activeLoads--;
                }

                yield return wait;
            }

            _pumpRunning = false;
        }

        private static IEnumerator LoadTextureRoutine(ThumbRequest thumb)
        {
            Texture2D texture = null;
            using (var request = UnityWebRequestTexture.GetTexture("file://" + thumb.Output))
            {
                yield return request.SendWebRequest();

                if (request.result == UnityWebRequest.Result.Success &&
                    request.downloadHandler != null)
                {
                    try
                    {
                        texture = DownloadHandlerTexture.GetContent(request);
                    }
                    catch
                    {
                        texture = null;
                    }

                    if (texture != null)
                        texture.name = thumb.Key;
                }
            }

            _activeLoads = Mathf.Max(0, _activeLoads - 1);
            CompleteThumb(thumb, texture);
        }

        private static void CompleteThumb(ThumbRequest request, Texture2D texture)
        {
            if (request == null)
                return;

            _thumbs.Remove(request.Key);
            if (texture != null)
                _cache[request.Key] = texture;
            else
                _failed.Add(request.Key);

            var callbacks = request.Callbacks;
            request.Callbacks.Clear();
            for (var i = 0; i < callbacks.Count; i++)
            {
                try { callbacks[i]?.Invoke(request.Path, texture); }
                catch (Exception ex) { Debug.LogWarning("[KuruPlayer] thumbnail callback: " + ex.Message); }
            }
        }

        private static void CompleteDuration(DurationRequest request, double seconds)
        {
            if (request == null)
                return;

            _durationRequests.Remove(request.Key);
            if (seconds > 0.0)
                _durations[request.Key] = seconds;
            else
                _durationFailed.Add(request.Key);

            var callbacks = request.Callbacks;
            request.Callbacks.Clear();
            for (var i = 0; i < callbacks.Count; i++)
            {
                try { callbacks[i]?.Invoke(request.Path, seconds); }
                catch (Exception ex) { Debug.LogWarning("[KuruPlayer] duration callback: " + ex.Message); }
            }
        }

        private static string Key(string path)
        {
            if (string.IsNullOrEmpty(path))
                return "empty";

            // FNV-1a, stable across sessions; invalid file-name characters
            // in a video path cannot reach the cache file name.
            ulong hash = 1469598103934665603UL;

            foreach (var c in path)
            {
                hash ^= c;
                hash *= 1099511628211UL;
            }

            return hash.ToString("x16");
        }
    }
}
