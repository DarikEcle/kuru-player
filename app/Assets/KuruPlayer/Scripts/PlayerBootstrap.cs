using System.Collections;
using System.IO;
using UnityEngine;

namespace KuruPlayer
{
    /// <summary>
    /// Single entry point. Builds the rig, video source, ambient shell, screen
    /// and UI entirely at runtime so the scene stays trivial and diffable.
    /// </summary>
    public sealed class PlayerBootstrap : MonoBehaviour
    {
        private VideoPlayerController _video;
        private AmbientDomeController _dome;
        private VideoScreenController _screen;
        private AudioVisualizerController _visualizer;
        private AppUI _ui;
        private HandVisuals _hands;
        private DiagnosticsOverlay _diagnostics;
        private XrRig _rig;
        private Camera _camera;
        private OVRPassthroughLayer _passthrough;
        private FrameStats _stats;
        private string _debugVideoPath;
        private string _autoSubsTestPath;
        private string _autoSubsTestTarget;
        private string _transDownloadTest;
        private int _startupSubtitle = -1;
        private int _startupAudio = -1;
        private bool _startUiHidden;
        private bool _debugUiDock;
        private int _debugSelect = -1;
        private string _intentVideo;
        private string _intentRaw;
        private string _fileManagerFolder;
        private bool _externalStartup;
        private int _debugSeek = -1;
        private float _intentPoll;
        private string _vaultTestSource;
        private string _vaultTestOther;
        private string _vaultTestCode;
        private string _debugSmbPath;
        private string _debugSmbUser;
        private string _debugSmbPass;
        private string _debugSmbDomain;
        private string _debugNfsPath;
        private string _debugNfsUid;
        private string _debugNfsGid;
        private string _debugWebDavPath;
        private string _debugSshHost;
        private int _debugSshPort = 22;
        private string _debugSshUser;
        private string _debugSshPass;
        private string _debugSshOs;
        private string _debugSshShell;
        private string _debugSshOpen;
        private string _debugSshCmd;
        private string _debugSshFile;

        private sealed class DebugRemoteOp
        {
            public string Url;
            public System.Exception Error;
            public volatile bool Done;
        }

        private void Awake()
        {
            AppState.EnsureLoaded();
            AppState.ApplyRuntimeQuality();

            // The intent extras have to be read before the world is built so
            // the depth source and presets are chosen correctly.
            ApplyDebugIntent();

            AppState.ApplyRefreshRate();
            QualitySettings.vSyncCount = 0;

            BuildRig();
            BuildVideo();
            BuildWorld();
            BuildUi();

            if (_debugUiDock && _ui != null)
                _ui.RequestUiDock();

            _stats = gameObject.AddComponent<FrameStats>();
            _stats.Screen = _screen;

            AppState.Changed += ApplySettings;
            ApplySettings();
        }

        [System.Serializable]
        private sealed class AutoSubsTestReply
        {
            public bool ok;
            public string error = "";
            public string jobId = "";
            public string state = "";
            public int progress;
            public string message = "";
            public string missingModels = "";
            public string sourceLang = "";
            public string targetLang = "";
            public string originalSrt = "";
            public string translatedSrt = "";
            public string cuesJson = "";
            public int cueCount;
        }

        private System.Collections.IEnumerator AutoSubsTestRoutine(string path, string target)
        {
            yield return new WaitForSecondsRealtime(3f);
            var targetCode = string.IsNullOrEmpty(target) || target == "off" ? "" : target;
            var startJson = AutoSubsBridge.StartGenerate(path, targetCode);
            Debug.Log("[KuruPlayer] AutoSubsTest start: " + startJson);
            AutoSubsTestReply start = null;
            try { start = JsonUtility.FromJson<AutoSubsTestReply>(startJson); } catch { }
            if (start == null || !start.ok || string.IsNullOrEmpty(start.jobId))
                yield break;
            var jobId = start.jobId;
            for (var i = 0; i < 1200; i++)
            {
                yield return new WaitForSecondsRealtime(0.5f);
                var json = AutoSubsBridge.Poll(jobId);
                if (string.IsNullOrEmpty(json)) continue;
                AutoSubsTestReply r = null;
                try { r = JsonUtility.FromJson<AutoSubsTestReply>(json); } catch { }
                if (r == null) continue;
                if (i % 10 == 0 || r.state != "running")
                    Debug.Log("[KuruPlayer] AutoSubsTest poll: state=" + r.state + " progress=" + r.progress +
                              " msg=" + r.message + " err=" + r.error + " src=" + r.sourceLang +
                              " cues=" + r.cueCount + " missing=" + r.missingModels);
                if (r.state == "running" || string.IsNullOrEmpty(r.state)) continue;
                Debug.Log("[KuruPlayer] AutoSubsTest result: " + json);
                yield break;
            }
        }

        private System.Collections.IEnumerator TransDownloadTestRoutine(string spec)
        {
            yield return new WaitForSecondsRealtime(2f);
            var parts = (spec ?? "").Split(':');
            if (parts.Length < 2) yield break;
            var startJson = AutoSubsBridge.StartTranslateDownload(parts[0], parts[1]);
            Debug.Log("[KuruPlayer] TransDownloadTest start: " + startJson);
            AutoSubsTestReply start = null;
            try { start = JsonUtility.FromJson<AutoSubsTestReply>(startJson); } catch { }
            if (start == null || !start.ok || string.IsNullOrEmpty(start.jobId))
                yield break;
            var jobId = start.jobId;
            for (var i = 0; i < 1200; i++)
            {
                yield return new WaitForSecondsRealtime(0.5f);
                var json = AutoSubsBridge.PollTranslateDownload(jobId);
                if (string.IsNullOrEmpty(json)) continue;
                AutoSubsTestReply r = null;
                try { r = JsonUtility.FromJson<AutoSubsTestReply>(json); } catch { }
                if (r == null) continue;
                if (i % 10 == 0 || r.state != "running")
                    Debug.Log("[KuruPlayer] TransDownloadTest poll: state=" + r.state + " progress=" + r.progress +
                              " msg=" + r.message + " err=" + r.error);
                if (r.state == "running" || string.IsNullOrEmpty(r.state)) continue;
                Debug.Log("[KuruPlayer] TransDownloadTest result: " + json);
                yield break;
            }
        }

        private void Start()
        {
            MediaLibrary.RequestPermissions();
            StartCoroutine(RescanAfterPermissions());
            if (!string.IsNullOrEmpty(_autoSubsTestPath))
                StartCoroutine(AutoSubsTestRoutine(_autoSubsTestPath, _autoSubsTestTarget));
            if (!string.IsNullOrEmpty(_transDownloadTest))
                StartCoroutine(TransDownloadTestRoutine(_transDownloadTest));

            // Loading the depth model touches ~12 MB of storage and Unity's
            // shader variants. Do it a little after startup, when the UI is
            // already interactive and no video is playing, so the first
            // frames of the app stay smooth.
            StartCoroutine(PrewarmDepthRoutine());
            StartCoroutine(ApplyXrRuntimeRoutine());
            StartCoroutine(ThermalWatchRoutine());
            StartCoroutine(WatchdogRoutine());

            // Bring the UPnP controller up early. Discovery is one UDP socket
            // plus a periodic search, and it means the media-server list is
            // already there when the browser is opened instead of starting
            // cold (Windows Media Player Sharing needs a few seconds).
            StartCoroutine(StartUpnpControllerRoutine());

            if (_debugSelect >= 0 && _ui != null)
                _ui.SetDebugSelect(_debugSelect);

            if (_externalStartup && !string.IsNullOrEmpty(_fileManagerFolder) && _ui != null)
            {
                Debug.Log($"[KuruPlayer] browsing to {_fileManagerFolder}");
                _ui.SetDirectory(_fileManagerFolder);
            }

            if (_startUiHidden)
                StartCoroutine(HideUiRoutine());

            if (!string.IsNullOrEmpty(_vaultTestSource) && !string.IsNullOrEmpty(_vaultTestOther))
                StartCoroutine(VaultRetrySmokeTest(_vaultTestSource, _vaultTestOther, _vaultTestCode));

            if (!string.IsNullOrEmpty(_debugSmbPath) || !string.IsNullOrEmpty(_debugNfsPath) ||
                !string.IsNullOrEmpty(_debugWebDavPath))
                StartCoroutine(DebugRemotePlayRoutine());

            if (!string.IsNullOrEmpty(_debugSshHost) && _ui != null)
                _ui.DebugSshOpen(_debugSshHost, _debugSshPort, _debugSshUser, _debugSshPass,
                    _debugSshOs, _debugSshShell, _debugSshOpen, _debugSshCmd, _debugSshFile);
        }

        /// <summary>
        /// Adb hook for remote playback checks without UI navigation:
        ///   --es kuruplayer.smb smb://HOST:PORT/SHARE/path --es kuruplayer.smbuser u --es kuruplayer.smbpass p
        ///   --es kuruplayer.nfs nfs://HOST/export/path --es kuruplayer.nfsuid 0 --es kuruplayer.nfsgid 0
        ///   --es kuruplayer.webdav webdav://HOST:PORT/path
        /// Resolves the loopback stream URL on a worker thread and plays it
        /// through the same player entry point as the browser.
        /// </summary>
        private IEnumerator DebugRemotePlayRoutine()
        {
            yield return new WaitForSecondsRealtime(1.5f);

            var smb = !string.IsNullOrEmpty(_debugSmbPath);
            var nfs = !smb && !string.IsNullOrEmpty(_debugNfsPath);
            var sourcePath = smb ? _debugSmbPath : (nfs ? _debugNfsPath : _debugWebDavPath);
            var op = new DebugRemoteOp();

            if (smb)
            {
                // Registering the loopback token is local-only and touches the
                // Android Java bridge, which must stay on Unity's main thread.
                try
                {
                    SmbFs.User = _debugSmbUser ?? "";
                    SmbFs.Password = _debugSmbPass ?? "";
                    SmbFs.Domain = _debugSmbDomain ?? "";
                    SmbFs.Prepare();
                    op.Url = SmbFs.GetStreamUrl(sourcePath);
                }
                catch (System.Exception ex)
                {
                    op.Error = ex;
                }
                op.Done = true;
            }
            else if (nfs)
            {
                try
                {
                    NfsFs.Uid = string.IsNullOrEmpty(_debugNfsUid) ? "0" : _debugNfsUid;
                    NfsFs.Gid = string.IsNullOrEmpty(_debugNfsGid) ? "0" : _debugNfsGid;
                    NfsFs.Prepare();
                    op.Url = NfsFs.GetStreamUrl(sourcePath);
                }
                catch (System.Exception ex)
                {
                    op.Error = ex;
                }
                op.Done = true;
            }
            else
            {
                // WebDAV resolution performs network metadata/stat requests.
                var thread = new System.Threading.Thread(() =>
                {
                    try
                    {
                        op.Url = WebDavFs.GetStreamUrl(sourcePath);
                    }
                    catch (System.Exception ex)
                    {
                        op.Error = ex;
                    }
                    op.Done = true;
                })
                { IsBackground = true, Name = "KuruDebugWebDav" };
                thread.Start();
            }

            while (!op.Done)
                yield return null;

            if (op.Error != null || string.IsNullOrEmpty(op.Url))
            {
                Debug.LogWarning($"[KuruPlayer] debug remote open failed ({sourcePath}): " +
                                 (op.Error != null ? op.Error.ToString() : "empty stream URL"));
                yield break;
            }

            Debug.Log($"[KuruPlayer] debug remote stream url={op.Url} source={sourcePath}");
            _video.AudioOnlyHint = false;
            AppState.AutoDetectVr(sourcePath);
            _video.PlayFileExternal(op.Url);
        }

        private IEnumerator HideUiRoutine()
        {
            yield return new WaitForSeconds(1f);

            if (_ui != null)
                _ui.SetHidden(true);
        }

        private IEnumerator PrewarmDepthRoutine()
        {
            // Let the launch card reach full opacity first (0.22 s fade-in),
            // then warm the depth model while the splash is still up. The
            // splash holds its fade-out until the warm-up settles (see
            // AppUI.PlaySplash), so the TFLite/GPU init burst is covered by
            // the card instead of hitching the UI restore and intro at ~2 s.
            yield return new WaitForSecondsRealtime(0.4f);
            _screen?.PrewarmDepth();
        }

        /// <summary>
        /// The XR session and display subsystem finish initialising after
        /// Awake. Re-apply the 120 Hz display request and the CPU/GPU/foveation
        /// hints a few times once they are live; MetaXRFoveationFeature needs
        /// an existing session to forward a foveation level to the runtime.
        /// </summary>
        private IEnumerator ApplyXrRuntimeRoutine()
        {
            yield return new WaitForSecondsRealtime(0.5f);
            AppState.ApplyRefreshRate();

            yield return new WaitForSecondsRealtime(2f);
            AppState.ApplyRefreshRate();

            yield return new WaitForSecondsRealtime(3f);
            AppState.ApplyRefreshRate();
        }

        /// <summary>
        /// Starts the UPnP Digital Media Controller a few seconds after launch,
        /// when the first frames are already on screen. Failure is harmless:
        /// the browser's Rescan button starts it again.
        /// </summary>
        private IEnumerator StartUpnpControllerRoutine()
        {
            yield return new WaitForSecondsRealtime(4f);

            if (UPnPControlPoint.Start())
                UPnPControlPoint.Search();

            // Publish the headset as a UPnP renderer so a phone or PC on the
            // LAN can start and control playback on it. The UPnP window's
            // Receiver button switches this off and the choice is remembered.
            if (UPnPReceiver.ReceiverEnabled && UPnPReceiver.Instance != null)
                UPnPReceiver.Instance.StartRenderer("KuruPlayer");
        }

        /// <summary>
        /// Starts the native hang watchdog once startup has settled. It runs
        /// on its own Java daemon thread and closes the process when Unity's
        /// main loop stops answering, which is the only thing that can rescue
        /// a wedged render thread (the Meta navigator otherwise has to kill
        /// the app by hand).
        /// </summary>
        private IEnumerator WatchdogRoutine()
        {
            yield return new WaitForSecondsRealtime(6f);
            MediaBridge.StartWatchdog(30);
        }

        private float _watchdogTick;

        private void OnApplicationQuit()
        {
            _video?.StopPlayback();
            UPnPReceiver.Instance?.StopRenderer();
            UPnPControlPoint.Stop();
        }

        private void OnApplicationPause(bool paused)
        {
            // uptimeMillis stops during deep sleep, but a backgrounded app
            // legitimately stops rendering too: pause the guard explicitly.
            if (paused)
                MediaBridge.StopWatchdog();
            else
                MediaBridge.StartWatchdog(30);
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused)
                MediaBridge.StopWatchdog();
            else
                MediaBridge.StartWatchdog(30);
        }

        private AndroidJavaObject _powerManager;
        private int _thermalHandled = -1;

        /// <summary>Latest Android thermal status, shared with the diagnostics overlay.</summary>
        public static int ThermalStatus { get; private set; }

        /// <summary>
        /// Thermal fuse. Android already aggregates the thermals for us, so
        /// one cheap poll every 30 s is enough and cannot stutter playback.
        /// SEVERE sheds the expensive effects, CRITICAL pauses the clip.
        /// </summary>
        private IEnumerator ThermalWatchRoutine()
        {
            yield return new WaitForSecondsRealtime(20f);

            while (true)
            {
                var status = ReadThermalStatus();
                ThermalStatus = status;

                if (status >= 3)
                {
                    // Only act once per level so the warning does not repeat
                    // every poll while the headset stays warm.
                    if (status != _thermalHandled)
                    {
                        _thermalHandled = status;
                        ApplyThermalStatus(status);
                    }
                }
                else
                {
                    _thermalHandled = -1;
                }

                yield return new WaitForSecondsRealtime(30f);
            }
        }

        private int ReadThermalStatus()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                if (_powerManager == null)
                {
                    using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                    using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                    {
                        _powerManager = activity.Call<AndroidJavaObject>("getSystemService", "power");
                    }
                }

                return _powerManager != null ? _powerManager.Call<int>("getCurrentThermalStatus") : 0;
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[KuruPlayer] thermal status unavailable: {e.Message}");
                return 0;
            }
#else
            return 0;
#endif
        }

        private void ApplyThermalStatus(int status)
        {
            if (status >= 4)
            {
                _video?.Pause();
                _ui?.ShowToast(status >= 5
                    ? "Headset too hot - playback paused"
                    : "Headset hot - paused to cool down", 4f);
                Debug.Log($"[KuruPlayer] thermal {status}: paused playback");
                return;
            }

            // SEVERE: drop depth/3D first, then fall back to the lightest
            // quality preset. Nothing is restored automatically.
            if (AppState.ThreeDEnabled)
            {
                AppState.SetThreeD(false);
                _ui?.ShowToast("Headset warm - 3D turned off", 3f);
            }
            else if (AppState.Quality != QualityPreset.Performance)
            {
                AppState.SetQuality(QualityPreset.Performance);
                _ui?.ShowToast("Headset warm - performance preset", 3f);
            }
            else
            {
                _ui?.ShowToast("Headset warm - lower the load", 3f);
            }

            Debug.Log($"[KuruPlayer] thermal {status}: reduced load");
        }

        private void ApplyPassthrough()
        {
            var on = AppState.Passthrough;

            if (_camera != null)
            {
                _camera.clearFlags = CameraClearFlags.SolidColor;
                _camera.backgroundColor = on ? new Color(0f, 0f, 0f, 0f) : Color.black;
            }

            if (_passthrough != null)
                _passthrough.hidden = !on;

            if (OVRManager.instance != null)
                OVRManager.instance.isInsightPassthroughEnabled = on;
        }

        private void Update()
        {
            ApplyPassthrough();

            if (_dome != null && _screen != null)
            {
                _dome.SetScreenParams(_screen.EffectiveWidthDegrees, _screen.Aspect);
                _dome.SetCrop(_screen.CropRect);

                // Follow the frame's actual world direction rather than its
                // stored yaw/elevation: when "Follow head" is on those angles
                // are head-relative. The shell itself is centred on the eyes,
                // because the ambient projection is defined in view
                // directions; centring it on the frame (4+ m ahead) shrank the
                // visible blur to a thin band around the picture. Works
                // world-docked, head-locked and after a controller drag.
                _dome.SetViewerPose(
                    _camera != null ? _camera.transform.position : _screen.transform.position,
                    _screen.transform.position,
                    _screen.transform.up);
            }

            PollIncomingIntent();

            // Keep the native watchdog fed. Half a second is far below its
            // 25 s deadline, so a single slow frame never closes the app;
            // only a genuine hang does.
            _watchdogTick += Time.unscaledDeltaTime;

            if (_watchdogTick >= 0.5f)
            {
                _watchdogTick = 0f;
                MediaBridge.WatchdogBeat();
            }

#if UNITY_EDITOR
            HandleShortcuts();
#endif
        }

        /// <summary>Ad-hoc renderer retry test: encrypted в†’ other в†’ encrypted.</summary>
        private IEnumerator VaultRetrySmokeTest(string source, string other, string code)
        {
            UnityEngine.Debug.Log("[VaultRetryTest] open encrypted source");
            _ui.PlayVaultContentPath(source, code);
            yield return new WaitForSecondsRealtime(6f);

            UnityEngine.Debug.Log("[VaultRetryTest] switch other");
            _video.AudioOnlyHint = false;
            _video.PlayFileExternal(other);
            yield return new WaitForSecondsRealtime(6f);

            UnityEngine.Debug.Log("[VaultRetryTest] reopen encrypted source");
            _ui.PlayVaultContentPath(source, code);
            yield return new WaitForSecondsRealtime(6f);

            UnityEngine.Debug.Log("[VaultRetryTest] done");
        }

        /// <summary>
        /// "Open with" from the system file manager delivers the clip as the
        /// intent data (or as an ACTION_SEND stream). With launchMode
        /// singleTask a second file arrives through onNewIntent, which Unity
        /// forwards to getIntent, so a light poll is enough.
        /// </summary>
        private void PollIncomingIntent()
        {
            _intentPoll += Time.unscaledDeltaTime;

            if (_intentPoll < 0.5f)
                return;

            _intentPoll = 0f;

#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var intent = activity.Call<AndroidJavaObject>("getIntent"))
                {
                    var raw = IntentVideoUri(intent);

                    // Compare the raw URI, not the resolved local path: a
                    // content URI resolves to a cached copy each time, and
                    // comparing paths restarted the clip every poll.
                    if (string.IsNullOrEmpty(raw) || raw == _intentRaw)
                        return;

                    _intentRaw = raw;

                    var resolved = ResolveExternalFile(activity, intent);
                    _intentVideo = string.IsNullOrEmpty(resolved) ? raw : resolved;
                    Debug.Log($"[KuruPlayer] external video: {_intentVideo}");

                    if (_video != null)
                        _video.PlayFileExternal(_intentVideo);

                    if (!_intentVideo.StartsWith(Application.persistentDataPath, System.StringComparison.Ordinal) &&
                        _intentVideo.IndexOf("://", System.StringComparison.Ordinal) < 0)
                        _fileManagerFolder = Path.GetDirectoryName(_intentVideo);

                    if (_ui != null && !string.IsNullOrEmpty(_fileManagerFolder))
                        _ui.SetDirectory(_fileManagerFolder);
                }
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[KuruPlayer] intent poll failed: {ex.Message}");
            }
#endif
        }

        /// <summary>
        /// Incoming media URI: ACTION_VIEW data, ACTION_SEND EXTRA_STREAM or
        /// the first ClipData item (some share sheets only fill ClipData).
        /// </summary>
        private static AndroidJavaObject IntentUri(AndroidJavaObject intent)
        {
            if (intent == null)
                return null;

            try
            {
                var uri = intent.Call<AndroidJavaObject>("getData");

                if (uri == null)
                    uri = intent.Call<AndroidJavaObject>("getParcelableExtra", "android.intent.extra.STREAM");

                if (uri == null)
                {
                    var clip = intent.Call<AndroidJavaObject>("getClipData");
                    if (clip != null && clip.Call<int>("getItemCount") > 0)
                    {
                        var item = clip.Call<AndroidJavaObject>("getItemAt", 0);
                        if (item != null)
                            uri = item.Call<AndroidJavaObject>("getUri");
                    }
                }

                return uri;
            }
            catch
            {
                return null;
            }
        }

        private static string IntentVideoUri(AndroidJavaObject intent)
        {
            if (intent == null)
                return null;

            try
            {
                var uri = IntentUri(intent);

                if (uri == null)
                    return null;

                var text = uri.Call<string>("toString");

                if (string.IsNullOrEmpty(text))
                    return null;

                if (text.StartsWith("content://"))
                    return text;

                if (text.StartsWith("file://"))
                    return new System.Uri(text).LocalPath;

                // Keep network / provider URLs intact (host + path + query):
                // torrent stream servers reuse the same path with different
                // query tokens, so getPath() alone would hide a new stream.
                if (text.IndexOf("://", System.StringComparison.Ordinal) >= 0)
                    return text;

                var path = uri.Call<string>("getPath");
                return string.IsNullOrEmpty(path) ? text : path;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Turn an incoming URI into a real file path. MediaStore and the
        /// third-party file managers hand out content:// URIs that Unity's
        /// VideoPlayer cannot always open, so resolve them here instead of
        /// letting the player fall back to the bundled sample.
        /// </summary>
        private static string ResolveExternalFile(AndroidJavaObject activity, AndroidJavaObject intent)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (activity == null || intent == null)
                return null;

            try
            {
                var uri = IntentUri(intent);

                if (uri == null)
                    return null;

                var text = uri.Call<string>("toString");
                Debug.Log($"[KuruPlayer] incoming URI: {text}");

                if (text.StartsWith("file://"))
                    return new System.Uri(text).LocalPath;

                if (text.StartsWith("/"))
                    return text;

                if (!text.StartsWith("content://"))
                    return text;

                var direct = QueryColumn(activity, uri, "_data");
                if (!string.IsNullOrEmpty(direct) && File.Exists(direct))
                {
                    Debug.Log($"[KuruPlayer] resolved via MediaStore: {direct}");
                    return direct;
                }

                var name = QueryColumn(activity, uri, "_display_name");
                if (!string.IsNullOrEmpty(name))
                {
                    var found = FindByName(name);

                    if (found != null)
                    {
                        Debug.Log($"[KuruPlayer] found by name: {found}");
                        return found;
                    }

                    var copy = CopyFromContent(activity, uri, name);
                    if (copy != null)
                    {
                        Debug.Log($"[KuruPlayer] cached incoming file: {copy}");
                        return copy;
                    }
                }

                // Last resort: let VideoPlayer try the content URI itself.
                return text;
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[KuruPlayer] external file resolve failed: {ex.Message}");
                return null;
            }
#else
            return null;
#endif
        }

        private static string QueryColumn(AndroidJavaObject activity, AndroidJavaObject uri, string column)
        {
            try
            {
                using (var resolver = activity.Call<AndroidJavaObject>("getContentResolver"))
                using (var cursor = resolver.Call<AndroidJavaObject>("query", uri, new[] { column }, null, null, null))
                {
                    if (cursor == null || !cursor.Call<bool>("moveToFirst"))
                        return null;

                    var index = cursor.Call<int>("getColumnIndex", column);
                    return index < 0 ? null : cursor.Call<string>("getString", index);
                }
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[KuruPlayer] query {column}: {ex.Message}");
                return null;
            }
        }

        private static string FindByName(string name)
        {
            var roots = new[]
            {
                Path.Combine(MediaLibrary.RootPath, "Movies"),
                Path.Combine(MediaLibrary.RootPath, "Download"),
                Path.Combine(MediaLibrary.RootPath, "DCIM"),
                MediaLibrary.RootPath,
                "/sdcard"
            };

            foreach (var root in roots)
            {
                if (!Directory.Exists(root))
                    continue;

                var found = Search(root, name, 0);
                if (found != null)
                    return found;
            }

            return null;
        }

        private static string Search(string folder, string name, int depth)
        {
            if (depth > 4)
                return null;

            try
            {
                foreach (var file in Directory.GetFiles(folder, name))
                    return file;

                foreach (var dir in Directory.GetDirectories(folder))
                {
                    var leaf = Path.GetFileName(dir);

                    if (string.IsNullOrEmpty(leaf) || leaf.StartsWith(".") ||
                        string.Equals(leaf, "Android", System.StringComparison.OrdinalIgnoreCase))
                        continue;

                    var found = Search(dir, name, depth + 1);
                    if (found != null)
                        return found;
                }
            }
            catch
            {
                // Unreadable branches are skipped, not fatal.
            }

            return null;
        }

        private static string CopyFromContent(AndroidJavaObject activity, AndroidJavaObject uri, string name)
        {
            try
            {
                using (var resolver = activity.Call<AndroidJavaObject>("getContentResolver"))
                using (var input = resolver.Call<AndroidJavaObject>("openInputStream", uri))
                {
                    if (input == null)
                        return null;

                    var folder = Path.Combine(Application.persistentDataPath, "Opened");
                    Directory.CreateDirectory(folder);
                    var target = Path.Combine(folder, Path.GetFileName(name));

                    using (var output = new FileStream(target, FileMode.Create, FileAccess.Write))
                    {
                        var buffer = new byte[64 * 1024];

                        while (true)
                        {
                            var read = input.Call<int>("read", buffer);
                            if (read <= 0)
                                break;
                            output.Write(buffer, 0, read);
                        }
                    }

                    return target;
                }
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[KuruPlayer] copy incoming file: {ex.Message}");
                return null;
            }
        }

        private void BuildRig()
        {
            var rigGo = new GameObject("XR Rig");
            rigGo.transform.SetParent(transform, false);

            var cameraGo = new GameObject("Main Camera");
            cameraGo.tag = "MainCamera";
            cameraGo.transform.SetParent(rigGo.transform, false);
            cameraGo.transform.localPosition = new Vector3(0f, 1.6f, 0f);

            _camera = cameraGo.AddComponent<Camera>();
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = Color.black;
            _camera.nearClipPlane = 0.05f;
            _camera.farClipPlane = 60f;
            // stereoTargetEye is ignored by URP, so it is intentionally unset.
            _camera.allowHDR = false;
            _camera.allowMSAA = true;

            // No MSAA / post AA: the URP asset runs msaaSampleCount=0.
            // renderScale follows AppState's UI supersampling rules; UI
            // edges also come from the analytic fwidth / SDF shaders.
            cameraGo.AddComponent<AudioListener>();

            _rig = rigGo.AddComponent<XrRig>();
            _rig.Initialize(cameraGo.transform);

            // Real-world passthrough. Camera is transparent only when the
            // Passthrough switch is on; ambient/dome must not cover real
            // world, and transparent source pixels can then show through.
            var ovr = rigGo.GetComponent<OVRManager>();
            if (ovr == null)
                ovr = rigGo.AddComponent<OVRManager>();

            ovr.isInsightPassthroughEnabled = AppState.Passthrough;
            _passthrough = cameraGo.GetComponent<OVRPassthroughLayer>();
            if (_passthrough == null)
                _passthrough = cameraGo.AddComponent<OVRPassthroughLayer>();

            _passthrough.hidden = !AppState.Passthrough;
        }

        private void BuildVideo()
        {
            _video = gameObject.AddComponent<VideoPlayerController>();
            _video.TextureChanged += OnVideoTexture;
            _video.StatusChanged += OnStatus;

            // UPnP receiver endpoint (CyberLink MediaRenderer on Android).
            var UPnPGo = new GameObject("AmbientUPnP");
            UPnPGo.transform.SetParent(transform, false);
            var UPnP = UPnPGo.AddComponent<UPnPReceiver>();
            UPnP.Video = _video;

            if (!string.IsNullOrEmpty(_debugVideoPath))
            {
                _video.StartupPath = _debugVideoPath;
                _video.StartupSeek = _debugSeek;
                _video.StartupSubtitle = _startupSubtitle;
                _video.StartupAudio = _startupAudio;

                if (_externalStartup)
                    _video.MarkExternalStartup();
            }
        }

        private void BuildWorld()
        {
            var domeGo = new GameObject("Ambient Dome");
            _dome = domeGo.AddComponent<AmbientDomeController>();
            _dome.Initialize(transform);

            var screenGo = new GameObject("Video Screen");
            screenGo.transform.SetParent(transform, false);
            _screen = screenGo.AddComponent<VideoScreenController>();
            _video.SetAudioAnchor(screenGo.transform);
            _video.SetScreen(_screen);
            _screen.Initialize(_camera, _rig.transform);

            // Procedural music-reactive visualizer: automatic for audio tracks
            // and, on request, instead of the video picture.
            var visualizerGo = new GameObject("Audio Visualizer");
            visualizerGo.transform.SetParent(transform, false);
            _visualizer = visualizerGo.AddComponent<AudioVisualizerController>();
            _visualizer.Initialize(_camera, _video, _screen, _dome);
        }

        private void BuildUi()
        {
            _ui = AppUI.Create(transform, _camera, _video, _screen, _rig.transform);

            // Opaque mitten / claw models drawn on the Touch controllers. They
            // orbit the rig root like the UI pointer and need no hand tracking.
            _hands = HandVisuals.Create(transform, _rig.transform, _camera.transform);

            var diagGo = new GameObject("Diagnostics");
            _diagnostics = diagGo.AddComponent<DiagnosticsOverlay>();
            _diagnostics.Build(_camera, _video, _screen);
        }

        private void OnVideoTexture(Texture texture)
        {
            if (_screen != null)
                _screen.SetVideo(texture);

            if (_dome != null)
                _dome.SetVideo(texture);
        }

        private static void OnStatus(string message)
        {
            Debug.Log($"[KuruPlayer] {message}");
        }

        private void ApplySettings()
        {
            AppState.ApplyRuntimeQuality();

            if (_dome != null && _screen != null)
                _dome.SetScreenParams(_screen.EffectiveWidthDegrees, _screen.Aspect);

            // Keep actual playback volume in step with the stick/fader.
            _video?.SetVolume(AppState.MasterVolume);
        }

        private IEnumerator RescanAfterPermissions()
        {
            yield return new WaitForSeconds(2.5f);

            if (_ui != null)
                _ui.RescanLibrary();
        }

        /// <summary>
        /// Debug hook for adb-driven checks:
        ///   am start ... --ez kuruplayer.3d true --ei kuruplayer.quality 2
        /// </summary>
        private void ApplyDebugIntent()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var intent = activity.Call<AndroidJavaObject>("getIntent"))
                {
                    if (intent == null)
                        return;

                    if (intent.Call<bool>("hasExtra", "kuruplayer.3d"))
                    {
                        var want3d = intent.Call<bool>("getBooleanExtra", "kuruplayer.3d", false);
                        if (want3d != AppState.ThreeDEnabled)
                            AppState.ToggleThreeD();
                    }

                    if (intent.Call<bool>("hasExtra", "kuruplayer.ambient"))
                    {
                        var wantAmbient = intent.Call<bool>("getBooleanExtra", "kuruplayer.ambient", true);
                        if (wantAmbient != AppState.AmbientEnabled)
                            AppState.ToggleAmbient();
                    }

                    if (intent.Call<bool>("hasExtra", "kuruplayer.diagnostics"))
                    {
                        var wantDiagnostics = intent.Call<bool>("getBooleanExtra", "kuruplayer.diagnostics", true);
                        if (wantDiagnostics != AppState.DiagnosticsVisible)
                            AppState.ToggleDiagnostics();
                    }

                    if (intent.Call<bool>("hasExtra", "kuruplayer.vaulttest"))
                    {
                        _vaultTestSource = intent.Call<string>("getStringExtra", "kuruplayer.vaultsource");
                        _vaultTestOther = intent.Call<string>("getStringExtra", "kuruplayer.other");
                        _vaultTestCode = intent.Call<string>("getStringExtra", "kuruplayer.vaultcode") ?? "1234";
                    }

                    var quality = intent.Call<int>("getIntExtra", "kuruplayer.quality", -1);
                    if (quality >= 0 && quality <= 2)
                        AppState.SetQuality((QualityPreset)quality);

                    // 0 = Off, 1 = Mittens, 2 = Claws: adb hook for hand-visual checks.
                    var handsMode = intent.Call<int>("getIntExtra", "kuruplayer.hands", -1);
                    if (handsMode >= 0 && handsMode <= 2)
                        AppState.SetHandVisual((HandVisualMode)handsMode);

                    // Audio visualizer hooks: mode 0..8, shape 0..2 (square /
                    // circle / 180 sphere), palette 0..2, reactivity 0..1, and
                    // replace-video on/off.
                    var avMode = intent.Call<int>("getIntExtra", "kuruplayer.avmode", -1);
                    if (avMode >= 0 && avMode <= 8)
                        AppState.SetAudioVisualMode((AudioVisualMode)avMode);
                    var avShape = intent.Call<int>("getIntExtra", "kuruplayer.avshape", -1);
                    if (avShape >= 0 && avShape <= 2)
                        AppState.SetAudioVisualShape((AudioVisualShape)avShape);
                    var avPalette = intent.Call<int>("getIntExtra", "kuruplayer.avpalette", -1);
                    if (avPalette >= 0 && avPalette <= 2)
                        AppState.SetAudioVisualPalette((AudioVisualPalette)avPalette);
                    if (intent.Call<bool>("hasExtra", "kuruplayer.avreplace"))
                        AppState.SetAudioVisualReplacesVideo(
                            intent.Call<bool>("getBooleanExtra", "kuruplayer.avreplace", true));
                    var avReact = intent.Call<string>("getStringExtra", "kuruplayer.avreact");
                    if (float.TryParse(avReact, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var avReactValue))
                        AppState.SetAudioVisualReactivity(avReactValue);
                    var avHue = intent.Call<string>("getStringExtra", "kuruplayer.avhue");
                    if (float.TryParse(avHue, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var avHueValue))
                        AppState.SetAudioVisualHue(avHueValue);
                    if (intent.Call<bool>("hasExtra", "kuruplayer.avhueauto"))
                        AppState.SetAudioVisualHueAuto(
                            intent.Call<bool>("getBooleanExtra", "kuruplayer.avhueauto", true));

                    var video = intent.Call<string>("getStringExtra", "kuruplayer.video");
                    if (!string.IsNullOrEmpty(video))
                        _debugVideoPath = video;

                    var debugSubtitle = intent.Call<int>("getIntExtra", "kuruplayer.subtitle", -1);
                    var debugAudio = intent.Call<int>("getIntExtra", "kuruplayer.audio", -1);
                    if (debugSubtitle >= 0 || debugAudio >= 0)
                    {
                        _startupSubtitle = debugSubtitle;
                        _startupAudio = debugAudio;
                    }

                    var smbDebug = intent.Call<string>("getStringExtra", "kuruplayer.smb");
                    if (!string.IsNullOrEmpty(smbDebug))
                    {
                        _debugSmbPath = smbDebug;
                        _debugSmbUser = intent.Call<string>("getStringExtra", "kuruplayer.smbuser");
                        _debugSmbPass = intent.Call<string>("getStringExtra", "kuruplayer.smbpass");
                        _debugSmbDomain = intent.Call<string>("getStringExtra", "kuruplayer.smbdomain");
                    }

                    var nfsDebug = intent.Call<string>("getStringExtra", "kuruplayer.nfs");
                    if (!string.IsNullOrEmpty(nfsDebug))
                    {
                        _debugNfsPath = nfsDebug;
                        _debugNfsUid = intent.Call<string>("getStringExtra", "kuruplayer.nfsuid");
                        _debugNfsGid = intent.Call<string>("getStringExtra", "kuruplayer.nfsgid");
                    }

                    var webDavDebug = intent.Call<string>("getStringExtra", "kuruplayer.webdav");
                    if (!string.IsNullOrEmpty(webDavDebug))
                        _debugWebDavPath = webDavDebug;

                    // SSH / SFTP checks: --es kuruplayer.sshhost HOST [--ei kuruplayer.sshport 22]
                    // --es kuruplayer.sshuser U --es kuruplayer.sshpass P --es kuruplayer.sshopen
                    // panel|edit|buttons|console|files|play [--es kuruplayer.sshcmd CMD] [--es kuruplayer.sshfile /abs/file]
                    var sshHost = intent.Call<string>("getStringExtra", "kuruplayer.sshhost");
                    if (!string.IsNullOrEmpty(sshHost))
                    {
                        _debugSshHost = sshHost;
                        _debugSshPort = intent.Call<int>("getIntExtra", "kuruplayer.sshport", 22);
                        _debugSshUser = intent.Call<string>("getStringExtra", "kuruplayer.sshuser");
                        _debugSshPass = intent.Call<string>("getStringExtra", "kuruplayer.sshpass");
                        _debugSshOs = intent.Call<string>("getStringExtra", "kuruplayer.sshos");
                        _debugSshShell = intent.Call<string>("getStringExtra", "kuruplayer.sshshell");
                        _debugSshOpen = intent.Call<string>("getStringExtra", "kuruplayer.sshopen");
                        _debugSshCmd = intent.Call<string>("getStringExtra", "kuruplayer.sshcmd");
                        _debugSshFile = intent.Call<string>("getStringExtra", "kuruplayer.sshfile");
                    }

                    _intentRaw = IntentVideoUri(intent);
                    Debug.Log($"[KuruPlayer] intent action={intent.Call<string>("getAction")}, data={_intentRaw}");

                    var resolved = ResolveExternalFile(activity, intent);

                    if (string.IsNullOrEmpty(resolved))
                    {
                        var raw = _intentRaw;

                        if (!string.IsNullOrEmpty(raw))
                        {
                            _intentVideo = raw;
                            Debug.LogWarning($"[KuruPlayer] could not resolve incoming file: {raw}");
                        }
                    }

                    if (!string.IsNullOrEmpty(resolved))
                    {
                        _intentVideo = resolved;

                        if (string.IsNullOrEmpty(_debugVideoPath))
                        {
                            _debugVideoPath = resolved;
                            _externalStartup = true;

                            if (!resolved.StartsWith(Application.persistentDataPath, System.StringComparison.Ordinal) &&
                                resolved.IndexOf("://", System.StringComparison.Ordinal) < 0)
                                _fileManagerFolder = Path.GetDirectoryName(resolved);

                            Debug.Log($"[KuruPlayer] opened from file manager: {resolved}, folder={_fileManagerFolder}");
                        }
                    }

                    if (intent.Call<bool>("hasExtra", "kuruplayer.ui"))
                        _startUiHidden = !intent.Call<bool>("getBooleanExtra", "kuruplayer.ui", true);

                    if (intent.Call<bool>("getBooleanExtra", "kuruplayer.uidock", false))
                        _debugUiDock = true;

                    // Anti-aliasing A/B without a rebuild: renderscale multiplies
                    // the eye texture (values above 1 supersample), msaa sets the
                    // sample count (0 = off).
                    var renderScale = intent.Call<float>("getFloatExtra", "kuruplayer.renderscale", 0f);
                    var msaa = intent.Call<int>("getIntExtra", "kuruplayer.msaa", -1);

                    if (renderScale > 0f)
                        AppState.RenderScaleOverride = renderScale;
                    if (msaa >= 0)
                        AppState.MsaaOverride = msaa;

                    if (renderScale > 0f || msaa >= 0)
                    {
                        AppState.ApplyRuntimeQuality();
                        Debug.Log($"[KuruPlayer] AA override renderScale={renderScale:0.00} msaa={msaa}");
                    }

                    // Render-scale debug hooks: manual preset, Auto on/off and
                    // an optional fake source resolution for exercising Auto
                    // without a real video of that size.
                    var rsPreset = intent.Call<float>("getFloatExtra", "kuruplayer.renderscalepreset", 0f);
                    if (rsPreset > 0f)
                        AppState.SetManualRenderScale(rsPreset);
                    var rsAuto = intent.Call<int>("getIntExtra", "kuruplayer.renderscaleauto", -1);
                    if (rsAuto >= 0)
                        AppState.SetRenderScaleAuto(rsAuto != 0);
                    var srcW = intent.Call<int>("getIntExtra", "kuruplayer.srcwidth", 0);
                    var srcH = intent.Call<int>("getIntExtra", "kuruplayer.srcheight", 0);
                    if (srcW > 0 && srcH > 0)
                        AppState.SetVideoSourceResolution(srcW, srcH);

                    var depth = intent.Call<string>("getStringExtra", "kuruplayer.depth");
                    if (!string.IsNullOrEmpty(depth))
                        AppState.SyntheticDepth = depth == "synthetic";

                    if (intent.Call<bool>("getBooleanExtra", "kuruplayer.depthview", false))
                        AppState.DepthPreview = true;

                    if (intent.Call<bool>("getBooleanExtra", "kuruplayer.depthlog", false))
                        AppState.DepthLog = true;

                    var depthMode = intent.Call<int>("getIntExtra", "kuruplayer.depthmode", -1);
                    if (depthMode >= 0 && depthMode <= 3)
                        AppState.SetDepthMode(depthMode);

                    // Debug: load the built-in TinyASR pack natively and, if a raw
                    // float32 16 kHz mono PCM file path is given, transcribe it.
                    var voiceTest = intent.Call<string>("getStringExtra", "kuruplayer.voicetest");
                    if (!string.IsNullOrEmpty(voiceTest))
                    {
                        var voiceTestResult = VoiceInputBridge.TinyAsrSelfTest(voiceTest);
                        Debug.Log("[KuruPlayer] TinyASR selftest: " + voiceTestResult);
                    }

                    // Debug: run auto-subtitles / translation on a local file.
                    var autoTest = intent.Call<string>("getStringExtra", "kuruplayer.autosubtest");
                    if (!string.IsNullOrEmpty(autoTest))
                    {
                        _autoSubsTestPath = autoTest;
                        _autoSubsTestTarget = intent.Call<string>("getStringExtra", "kuruplayer.autosubtarget") ?? "";
                    }
                    _transDownloadTest = intent.Call<string>("getStringExtra", "kuruplayer.transdownload");

                    _debugSelect = intent.Call<int>("getIntExtra", "kuruplayer.select", -1);
                    _debugSeek = intent.Call<int>("getIntExtra", "kuruplayer.seek", -1);

                    var projection = intent.Call<int>("getIntExtra", "kuruplayer.projection", -1);
                    if (projection >= 0 && projection <= 2)
                        AppState.SetProjection((ProjectionMode)projection);

                    // Tuning hooks: --es is used because a string parses
                    // reliably through JNI for every value, including "0.55".
                    var depthScale = intent.Call<string>("getStringExtra", "kuruplayer.depthscale");
                    if (float.TryParse(depthScale, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var scaleValue))
                    {
                        AppState.DepthScaleOverride = scaleValue;
                    }

                    var parallax = intent.Call<string>("getStringExtra", "kuruplayer.parallax");
                    if (float.TryParse(parallax, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var parallaxValue))
                    {
                        AppState.ParallaxOverride = parallaxValue;
                    }

                    var convergence = intent.Call<string>("getStringExtra", "kuruplayer.convergence");
                    if (float.TryParse(convergence, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var convergenceValue))
                    {
                        AppState.SetConvergence(convergenceValue);
                    }

                    var overscan = intent.Call<string>("getStringExtra", "kuruplayer.overscan");
                    if (float.TryParse(overscan, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var overscanValue))
                    {
                        AppState.SetOverscan(overscanValue);
                    }

                    var occlusion = intent.Call<string>("getStringExtra", "kuruplayer.occlusion");
                    if (!string.IsNullOrEmpty(occlusion))
                        AppState.SetOcclusionAware(occlusion == "true" || occlusion == "on" || occlusion == "1");

                    var backend = intent.Call<string>("getStringExtra", "kuruplayer.backend");
                    if (!string.IsNullOrEmpty(backend))
                        AppState.GpuDepth = backend != "cpu";

                    var invertDepth = intent.Call<string>("getStringExtra", "kuruplayer.invertdepth");
                    if (!string.IsNullOrEmpty(invertDepth))
                        AppState.InvertDepth = invertDepth == "true" || invertDepth == "on" || invertDepth == "1";

                    var edgeBlur = intent.Call<string>("getStringExtra", "kuruplayer.edgeblur");
                    if (!string.IsNullOrEmpty(edgeBlur))
                        AppState.SetEdgeFade(edgeBlur == "true" || edgeBlur == "on" || edgeBlur == "1");

                    var edgeBlurDepth = intent.Call<string>("getStringExtra", "kuruplayer.edgeblurdepth");
                    if (int.TryParse(edgeBlurDepth, System.Globalization.NumberStyles.Integer,
                            System.Globalization.CultureInfo.InvariantCulture, out var edgeBlurDepthValue))
                    {
                        AppState.SetEdgeFadeLevel(edgeBlurDepthValue);
                    }

                    var night = intent.Call<string>("getStringExtra", "kuruplayer.night");
                    if (!string.IsNullOrEmpty(night))
                    {
                        var wantNight = night == "true" || night == "on" || night == "1";
                        if (wantNight != AppState.NightFilterEnabled)
                            AppState.ToggleNightFilter();
                    }

                    var nightFlashSource = intent.Call<int>("getIntExtra", "kuruplayer.nightflashsrc", -1);
                    if (nightFlashSource >= 0)
                        AppState.SetNightFlashSource(nightFlashSource);

                    if (intent.Call<bool>("hasExtra", "kuruplayer.nightflash"))
                        AppState.SetNightFlashlight(
                            intent.Call<bool>("getBooleanExtra", "kuruplayer.nightflash", true));

                    if (intent.Call<bool>("hasExtra", "kuruplayer.nightflashdepth"))
                        AppState.SetNightFlashDepth(
                            intent.Call<bool>("getBooleanExtra", "kuruplayer.nightflashdepth", false));

                    Debug.Log($"[KuruPlayer] intent: 3D={AppState.ThreeDEnabled} ambient={AppState.AmbientEnabled} " +
                              $"quality={AppState.Profile.displayName} depth={(AppState.SyntheticDepth ? "synthetic" : "network")} " +
                              $"backend={(AppState.GpuDepth ? "gpu" : "cpu")} " +
                              $"ambientShell={AppState.Projection} depthScale={AppState.DepthScaleOverride:0.000} " +
                              $"parallax={AppState.ParallaxOverride:0.000} select={_debugSelect} " +
                              $"hands={AppState.HandVisual} sharp={AppState.Sharpness:0.00} " +
                              $"avReplace={AppState.AudioVisualReplacesVideo} night={AppState.NightFilterEnabled} " +
                              $"flash={AppState.NightFlashlightEnabled} flashDepth={AppState.NightFlashlightDepthEnabled} " +
                              $"ffr2x={AppState.FoveationBoost}");
                }
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[KuruPlayer] debug intent failed: {ex.Message}");
            }
#endif
        }

#if UNITY_EDITOR
        private void HandleShortcuts()
        {
            if (Input.GetKeyDown(KeyCode.P))
                _video.TogglePlay();

            if (Input.GetKeyDown(KeyCode.LeftArrow))
                _video.SeekRelative(-10);

            if (Input.GetKeyDown(KeyCode.RightArrow))
                _video.SeekRelative(10);

            if (Input.GetKeyDown(KeyCode.F1))
                AppState.CycleQuality();

            if (Input.GetKeyDown(KeyCode.F2))
                AppState.ToggleAmbient();

            if (Input.GetKeyDown(KeyCode.F3))
                AppState.ToggleThreeD();
        }
#endif

        private void OnDestroy()
        {
            AppState.Changed -= ApplySettings;

            if (_video != null)
            {
                _video.TextureChanged -= OnVideoTexture;
                _video.StatusChanged -= OnStatus;
            }
        }
    }
}

