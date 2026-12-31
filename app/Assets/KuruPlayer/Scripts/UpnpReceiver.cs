using System;
using System.Collections;
using System.Text;
using UnityEngine;

namespace KuruPlayer
{
    /// <summary>
    /// UPnP receiver endpoint. CyberLink's Android MediaRenderer receives
    /// UPnP AVTransport actions; UnitySendMessage delivers them here on the
    /// main thread. No ContentDirectory/source-server browsing is implied.
    /// </summary>
    public sealed class UPnPReceiver : MonoBehaviour
    {
        public static UPnPReceiver Instance { get; private set; }

        public VideoPlayerController Video;

        /// <summary>PlayerPrefs key remembering whether the renderer starts with the app.</summary>
        public const string ReceiverEnabledKey = "kuruplayer.upnp.receiver";

        /// <summary>
        /// Receiver auto-start, on unless the user switched it off. Other LAN
        /// devices can only find the headset when this is on.
        /// </summary>
        public static bool ReceiverEnabled
        {
            get { return PlayerPrefs.GetInt(ReceiverEnabledKey, 1) != 0; }
            set
            {
                PlayerPrefs.SetInt(ReceiverEnabledKey, value ? 1 : 0);
                PlayerPrefs.Save();
            }
        }

        private string _currentUri = "";
        private string _loadedUri = "";

        // Play is asynchronous (the player needs a moment to prepare), so the
        // periodic state push must not report STOPPED right after a renderer
        // asked for Play.
        private float _statePushSuppressedUntil;

        [Serializable]
        private sealed class UPnPUriRequest
        {
            public string uri = "";
            public string metadata = "";
        }

        [Serializable]
        private sealed class UPnPSeekRequest
        {
            public string unit = "";
            public string target = "";
        }

        private void Awake()
        {
            Instance = this;
            StartStatePush();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        // Push the local player's playback state to the UPnP renderer so
        // controllers querying GetTransportInfo / GetPositionInfo see it.
        private void StartStatePush()
        {
            StartCoroutine(PushStateRoutine());
        }

        private IEnumerator PushStateRoutine()
        {
            while (true)
            {
                if (Instance != null && Instance.IsRendererRunning() &&
                    Time.unscaledTime >= _statePushSuppressedUntil)
                {
                    var video = Instance.Video;
                    if (video != null)
                    {
                        // A paused local player must look paused to a control
                        // point, not stopped, or resume would restart the
                        // track and the renderer's own Pause would be
                        // overwritten a second later.
                        var state = video.IsPlaying
                            ? "PLAYING"
                            : video.IsFinished ? "STOPPED"
                            : video.IsPrepared ? "PAUSED_PLAYBACK" : "STOPPED";
                        Instance.PushPlaybackState(video.CurrentTime, video.Duration, state);
                    }
                }

                yield return new WaitForSeconds(1f);
            }
        }

        /// <summary>Sends playback position/duration/transport state to the Java renderer.</summary>
        public void PushPlaybackState(double position, double duration, string state)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var renderer = new AndroidJavaClass("AmbientUpnpRenderer"))
                {
                    renderer.CallStatic("setPlayback", position, duration, state);
                    // Keep GetVolume in sync with the headset's own slider,
                    // not just with what a controller last sent.
                    renderer.CallStatic("setVolume",
                        Mathf.RoundToInt(AppState.MasterVolume * 100f), false);
                }
            }
            catch { }
#endif
        }

        // ---------------------------------------------------- renderer control
        public void StartRenderer(string name = "KuruPlayer")
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                RequestDiscoveryPermission();
                using (var renderer = new AndroidJavaClass("AmbientUpnpRenderer"))
                {
                    // CyberLink's MediaRenderer takes ~1.3 s to build and bind
                    // its HTTP/SSDP server; startAsync runs that on its own
                    // worker so the Unity frame is never blocked.
                    renderer.CallStatic("startAsync", name, RendererUdn());
                    Debug.Log("[AmbientUpnp] start requested");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AmbientUpnp] start failed: " + ex);
            }
#else
            Debug.Log("[AmbientUpnp] CyberLink renderer is only built on Android.");
#endif
        }

        private const string RendererUdnKey = "kuruplayer.upnp.rendererudn";

        /// <summary>
        /// Stable device identity for the renderer. A new UUID every launch
        /// leaves a duplicate "KuruPlayer" in every control point's device
        /// list, so it is created once and reused.
        /// </summary>
        private static string RendererUdn()
        {
            var udn = PlayerPrefs.GetString(RendererUdnKey, "");
            if (string.IsNullOrEmpty(udn))
            {
                udn = "uuid:" + Guid.NewGuid().ToString();
                PlayerPrefs.SetString(RendererUdnKey, udn);
                PlayerPrefs.Save();
            }

            return udn;
        }

        private static void RequestDiscoveryPermission()
        {
            if (Application.platform != RuntimePlatform.Android) return;
            const string nearby = "android.permission.NEARBY_WIFI_DEVICES";
            var sdk = 0;
            try
            {
                using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
                    sdk = version.GetStatic<int>("SDK_INT");
            }
            catch { }

            if (sdk >= 33 && !UnityEngine.Android.Permission.HasUserAuthorizedPermission(nearby))
                UnityEngine.Android.Permission.RequestUserPermission(nearby);
        }

        public void StopRenderer()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var renderer = new AndroidJavaClass("AmbientUpnpRenderer"))
                    renderer.CallStatic("stop");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AmbientUpnp] stop failed: " + ex);
            }
#endif
        }

        public bool IsRendererRunning()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var renderer = new AndroidJavaClass("AmbientUpnpRenderer"))
                    return renderer.CallStatic<bool>("isRunning") ||
                           renderer.CallStatic<bool>("isStarting");
            }
            catch { return false; }
#else
            return false;
#endif
        }

        // -------------------------------------------------- UnitySendMessage
        public void OnUPnPSetUri(string payload)
        {
            var request = ParseJson<UPnPUriRequest>(payload);
            _currentUri = request == null || string.IsNullOrEmpty(request.uri) ? "" : request.uri.Trim();

            // SetAVTransportURI replaces current. Play normally follows; stop
            // any old stream so a control point cannot accidentally keep old audio.
            if (Video != null && Video.IsPlaying)
                Video.StopPlayback();
            _loadedUri = "";
        }

        public void OnUPnPPlay(string _)
        {
            if (Video == null || string.IsNullOrEmpty(_currentUri)) return;

            // Give the player a moment to prepare before the state push is
            // allowed to report the transport again; otherwise a controller
            // sees PLAYING flip back to STOPPED within a second.
            _statePushSuppressedUntil = Time.unscaledTime + 3f;

            if (_currentUri != _loadedUri || !Video.IsPrepared)
            {
                Video.PlayFileAt(_currentUri, 0.0);
                _loadedUri = _currentUri;
                return;
            }

            if (!Video.IsPlaying)
                Video.TogglePlay();   // resume; not restart
        }

        public void OnUPnPPause(string _)
        {
            if (Video != null) Video.Pause();
        }

        public void OnUPnPVolume(string payload)
        {
            // The renderer answers SetVolume with the new percentage. Keep
            // the live app level in sync without persisting on every step of
            // a controller's volume slider.
            int percent;
            if (!int.TryParse(payload, out percent)) return;

            var level = Mathf.Clamp01(percent / 100.0f);
            AppState.SetMasterVolume(level, false);
            if (Video != null) Video.SetVolume(level);
        }

        public void OnUPnPMute(string payload)
        {
            // Volume mute is not applied to the local player yet; the
            // message is consumed so the renderer does not block on it.
            Debug.Log("[KuruPlayer] mute from UPnP renderer: " + payload);
        }

        public void OnUPnPStop(string _)
        {
            if (Video != null) Video.StopPlayback();
            _loadedUri = "";
        }

        public void OnUPnPSeek(string payload)
        {
            if (Video == null) return;
            var request = ParseJson<UPnPSeekRequest>(payload);
            if (request == null || string.IsNullOrEmpty(request.target)) return;

            // UPnP REL_TIME / ABS_TIME targets are HH:MM:SS(.fraction); target
            // value denotes a position in the track, not a relative +/- seek.
            var unit = (request.unit ?? "").Trim();
            if (!string.Equals(unit, "REL_TIME", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(unit, "ABS_TIME", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrEmpty(unit))
                return;

            if (TryParseUPnPTime(request.target, out var seconds))
                Video.SeekTo(seconds);
        }

        // ---------------------------------------------------------- helpers
        private static T ParseJson<T>(string json) where T : class
        {
            if (string.IsNullOrEmpty(json)) return null;
            try { return JsonUtility.FromJson<T>(json); }
            catch { return null; }
        }

        private static bool TryParseUPnPTime(string text, out double seconds)
        {
            seconds = 0.0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            text = text.Trim();

            if (double.TryParse(text, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out seconds))
                return true;

            var parts = text.Split(':');
            if (parts.Length < 2 || parts.Length > 3) return false;

            var hours = 0.0;
            var minutes = 0.0;
            double secs;
            if (parts.Length == 3)
            {
                if (!double.TryParse(parts[0], System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out hours)) return false;
                if (!double.TryParse(parts[1], System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out minutes)) return false;
                if (!double.TryParse(parts[2], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out secs)) return false;
            }
            else
            {
                if (!double.TryParse(parts[0], System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out minutes)) return false;
                if (!double.TryParse(parts[1], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out secs)) return false;
            }

            seconds = hours * 3600.0 + minutes * 60.0 + secs;
            return true;
        }
    }

    // Serialisable mirrors of the JSON produced by AmbientUpnpController.java.
    // Field names are lowercase to match the wire format exactly.
    [Serializable]
    public sealed class UPnPDeviceEntry
    {
        public string udn;
        public string name;
    }

    [Serializable]
    public sealed class UPnPDeviceList
    {
        public UPnPDeviceEntry[] servers;
        public UPnPDeviceEntry[] renderers;
        public bool running;
        public int responses;
        public string localIp;
        public string note;
        public string error;
    }

    [Serializable]
    public sealed class UPnPBrowseEntry
    {
        public string id;
        public string parentId;
        public string title;
        public string uri;
        public string mime;
        public string protocol;
        public string meta;
        public bool container;
        public long size;
        public int childCount;
    }

    [Serializable]
    public sealed class UPnPBrowseResult
    {
        public int token;
        public bool ok;
        public string objectId;
        public string error;
        public UPnPBrowseEntry[] items;
    }

    /// <summary>Snapshot of a target renderer's AVTransport / RenderingControl state.</summary>
    [Serializable]
    public sealed class UPnPTransportSnapshot
    {
        public string udn;
        public string transportState;
        public string position;
        public string duration;
        public string volume;
    }

    /// <summary>Result of the last remote-control command (for error feedback).</summary>
    [Serializable]
    public sealed class UPnPControlResult
    {
        public string action;
        public string udn;
        public bool ok;
        public string error;
    }

    /// <summary>
    /// Digital Media Controller bridge: discovers MediaServers and
    /// MediaRenderers, browses ContentDirectory folders and casts to a
    /// remote renderer. Receiver mode in <see cref="UPnPReceiver"/> stays
    /// available at the same time.
    /// </summary>
    public static class UPnPControlPoint
    {
        private static int _nextToken = 1;

        public static bool Start()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var controller = new AndroidJavaClass("AmbientUpnpController"))
                    return controller.CallStatic<bool>("start");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AmbientDmc] start failed: " + ex);
                return false;
            }
#else
            return false;
#endif
        }

        public static void Stop()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var controller = new AndroidJavaClass("AmbientUpnpController"))
                    controller.CallStatic("stop");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AmbientDmc] stop failed: " + ex);
            }
#endif
        }

        public static bool IsRunning()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var controller = new AndroidJavaClass("AmbientUpnpController"))
                    return controller.CallStatic<bool>("isRunning");
            }
            catch { return false; }
#else
            return false;
#endif
        }

        public static void Search()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var controller = new AndroidJavaClass("AmbientUpnpController"))
                    controller.CallStatic("search");
            }
            catch { }
#endif
        }

        public static UPnPDeviceList ListDevices()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var controller = new AndroidJavaClass("AmbientUpnpController"))
                {
                    var json = controller.CallStatic<string>("listDevices");
                    if (string.IsNullOrEmpty(json))
                        return null;
                    return JsonUtility.FromJson<UPnPDeviceList>(json);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AmbientDmc] listDevices failed: " + ex);
                return null;
            }
#else
            return null;
#endif
        }

        /// <summary>Starts an async browse; returns the token to poll.</summary>
        public static int Browse(string udn, string objectId)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                var token = _nextToken++;
                if (_nextToken <= 0) _nextToken = 1;

                using (var controller = new AndroidJavaClass("AmbientUpnpController"))
                    controller.CallStatic("browseAsync", udn ?? "", objectId ?? "0", token);

                return token;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AmbientDmc] browse failed: " + ex);
                return 0;
            }
#else
            return 0;
#endif
        }

        /// <summary>Null while pending, otherwise the parsed result.</summary>
        public static UPnPBrowseResult TakeBrowse(int token)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (token == 0) return null;

            try
            {
                using (var controller = new AndroidJavaClass("AmbientUpnpController"))
                {
                    var json = controller.CallStatic<string>("takeBrowse", token);
                    if (string.IsNullOrEmpty(json))
                        return null;
                    return JsonUtility.FromJson<UPnPBrowseResult>(json);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AmbientDmc] takeBrowse failed: " + ex);
                return null;
            }
#else
            return null;
#endif
        }

        /// <summary>
        /// Minimal DIDL-Lite metadata for casting a file served by this device
        /// to a renderer (SetAVTransportURI CurrentURIMetaData).
        /// </summary>
        public static string BuildDidlMetadata(string id, string title, string url, string mime, bool audio, long size = 0)
        {
            var safeMime = string.IsNullOrEmpty(mime) ? "application/octet-stream" : mime;
            var klass = audio ? "object.item.audioItem.musicTrack" : "object.item.videoItem";

            var sb = new StringBuilder(360);
            sb.Append("<DIDL-Lite xmlns=\"urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/\"")
                .Append(" xmlns:dc=\"http://purl.org/dc/elements/1.1/\"")
                .Append(" xmlns:upnp=\"urn:schemas-upnp-org:metadata-1-0/upnp/\">")
                .Append("<item id=\"").Append(XmlEscape(id ?? "")).Append("\" parentID=\"0\" restricted=\"1\">")
                .Append("<dc:title>").Append(XmlEscape(title ?? "")).Append("</dc:title>")
                .Append("<upnp:class>").Append(klass).Append("</upnp:class>")
                .Append("<res protocolInfo=\"http-get:*:").Append(XmlEscape(safeMime)).Append(":*\"");
            if (size > 0)
                sb.Append(" size=\"").Append(size.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("\"");
            sb.Append('>').Append(XmlEscape(url ?? "")).Append("</res></item></DIDL-Lite>");
            return sb.ToString();
        }

        private static string XmlEscape(string value)
        {
            if (string.IsNullOrEmpty(value))
                return "";

            var sb = new StringBuilder(value.Length + 16);
            for (var i = 0; i < value.Length; i++)
            {
                var c = value[i];
                switch (c)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '"': sb.Append("&quot;"); break;
                    case '\'': sb.Append("&apos;"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        public static void PlayOn(string udn, string uri, string metadata)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var controller = new AndroidJavaClass("AmbientUpnpController"))
                    controller.CallStatic("playOn", udn ?? "", uri ?? "", metadata ?? "");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AmbientDmc] cast failed: " + ex);
            }
#endif
        }

        public static void StopOn(string udn)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var controller = new AndroidJavaClass("AmbientUpnpController"))
                    controller.CallStatic("stopOn", udn ?? "");
            }
            catch { }
#endif
        }

        /// <summary>Posts an AVTransport action (Play/Pause/Stop/...) to a target renderer.</summary>
        public static void TransportAction(string udn, string action)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var controller = new AndroidJavaClass("AmbientUpnpController"))
                    controller.CallStatic("transportAction", udn ?? "", action ?? "");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AmbientDmc] transportAction failed: " + ex);
            }
#endif
        }

        /// <summary>Sends SetVolume (percent 0..100) to a target renderer's RenderingControl.</summary>
        public static void VolumeSet(string udn, int percent)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var controller = new AndroidJavaClass("AmbientUpnpController"))
                    controller.CallStatic("volumeSet", udn ?? "", percent);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AmbientDmc] volumeSet failed: " + ex);
            }
#endif
        }

        /// <summary>Seeks a target renderer to an absolute time (HH:MM:SS).</summary>
        public static void SeekTo(string udn, double seconds)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var controller = new AndroidJavaClass("AmbientUpnpController"))
                    controller.CallStatic("seekTo", udn ?? "", seconds);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AmbientDmc] seekTo failed: " + ex);
            }
#endif
        }

        /// <summary>Snapshot of a target renderer's transport state as JSON.</summary>
        public static string QueryTransportState(string udn)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var controller = new AndroidJavaClass("AmbientUpnpController"))
                    return controller.CallStatic<string>("queryTransportState", udn ?? "");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AmbientDmc] queryTransportState failed: " + ex);
                return null;
            }
#else
            return null;
#endif
        }

        /// <summary>Queues a background read of the target's transport state (non-blocking).</summary>
        public static void RequestTransportState(string udn)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var controller = new AndroidJavaClass("AmbientUpnpController"))
                    controller.CallStatic("requestTransportState", udn ?? "");
            }
            catch { }
#endif
        }

        /// <summary>Last snapshot queued by <see cref="RequestTransportState"/>.</summary>
        public static string TakeTransportState()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var controller = new AndroidJavaClass("AmbientUpnpController"))
                    return controller.CallStatic<string>("takeTransportState");
            }
            catch { return null; }
#else
            return null;
#endif
        }

        /// <summary>
        /// Latest remote-control result (null when nothing new happened).
        /// Used to surface a failed Play/Pause/Stop/volume/seek/cast instead of
        /// silently ignoring it.
        /// </summary>
        public static UPnPControlResult TakeControlResult()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var controller = new AndroidJavaClass("AmbientUpnpController"))
                {
                    var json = controller.CallStatic<string>("takeControlResult");
                    if (string.IsNullOrEmpty(json))
                        return null;
                    return JsonUtility.FromJson<UPnPControlResult>(json);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AmbientDmc] takeControlResult failed: " + ex);
                return null;
            }
#else
            return null;
#endif
        }
    }
}
