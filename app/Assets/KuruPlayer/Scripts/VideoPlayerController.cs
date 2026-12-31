using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Video;

namespace KuruPlayer
{
    public sealed class VideoPlayerController : MonoBehaviour
    {
        public event Action<Texture> TextureChanged;
        public event Action<string> StatusChanged;

        /// <summary>Non-blocking toast request (e.g. a remote layered HEVC hint).</summary>
        public event Action<string> ToastRequested;

        /// <summary>Raised after a file's audio/subtitle tracks are enumerated.</summary>
        public event Action TracksChanged;

        public RenderTexture VideoTexture { get; private set; }
        public string CurrentPath { get; private set; }
        public string CurrentName => string.IsNullOrEmpty(CurrentPath) ? "none" : Path.GetFileName(CurrentPath);
        public bool IsPrepared
        {
            get
            {
                if (_audioOnly)
                    return _audioOnlyPrepared && !_prepareFailed;

                if (MediaVideoBridge.IsActive)
                    return MediaVideoBridge.Prepared;

                return _video != null && _video.isPrepared;
            }
        }
        /// <summary>True once the current file's open/prepare failed and will not become ready.</summary>
        public bool HasFailed => _prepareFailed;

        public bool IsPlaying
        {
            get
            {
                if (_audioOnly)
                    return MediaBridge.AudioPlaying;

                if (MediaVideoBridge.IsActive)
                    return MediaVideoBridge.Playing;

                return _video != null && _video.isPlaying;
            }
        }

        /// <summary>True once the current file's playback reached its end
        /// without the user pausing it.</summary>
        public bool IsFinished
        {
            get { return _finished; }
        }
        public double Duration
        {
            get
            {
                if (_audioOnly)
                    return MediaBridge.AudioDuration;

                if (MediaVideoBridge.IsActive)
                    return MediaVideoBridge.Duration;

                return _video != null && _video.isPrepared ? _video.length : 0;
            }
        }
        public double CurrentTime
        {
            get
            {
                if (_audioOnly)
                    return MediaBridge.AudioPosition;

                if (MediaVideoBridge.IsActive)
                    return MediaVideoBridge.Position;

                return _video != null && _video.isPrepared ? _video.time : 0;
            }
        }
        /// <summary>
        /// Monotonic id of the picture currently on VideoTexture. -1 means the
        /// backend cannot report one (no clip prepared / audio-only), in which
        /// case depth capture keeps its legacy always-run behaviour.
        /// </summary>
        public long FrameToken
        {
            get
            {
                if (_audioOnly)
                    return -1;

                if (MediaVideoBridge.IsActive)
                    return MediaVideoBridge.FrameCount;

                return _video != null && _video.isPrepared ? _video.frame : -1;
            }
        }

        public int VideoWidth => VideoTexture != null ? VideoTexture.width : 0;
        public int VideoHeight => VideoTexture != null ? VideoTexture.height : 0;
        public string StatusMessage { get; private set; } = "No video";

        /// <summary>
        /// File to play instead of the bundled sample, set by an external
        /// "open with" intent. Handled before the default library scan so the
        /// picked clip wins the startup race.
        /// </summary>
        public string StartupPath { get; set; }
        /// <summary>Debug intent hook: select a subtitle (or audio) track after open.</summary>
        public int StartupSubtitle { get; set; } = -1;
        public int StartupAudio { get; set; } = -1;

        /// <summary>adb debug: start at this second, for inspecting a clip.</summary>
        public double StartupSeek { get; set; }

        /// <summary>
        /// Returns the file to play after the current one ends, or null when
        /// the current file is the last one in its folder. The browser owns
        /// the list, so it supplies the order.
        /// </summary>
        public Func<string, string> NextPathProvider { get; set; }

        /// <summary>VR hint from media-server metadata, consumed on file open.</summary>
        public string VrHint { get; set; }

        /// <summary>Original file name for auto-detect when opening a loopback URL.</summary>
        public string AutoDetectPathHint { get; set; }

        /// <summary>
        /// Source-independent resume key (file name + size) supplied by the
        /// browser, consumed on file open. Empty falls back to the opened path.
        /// </summary>
        public string ProgressKey { get; set; }

        /// <summary>
        /// Optional source of external subtitle tracks for the opened path
        /// (media servers download and parse their external subtitles here).
        /// </summary>
        public Func<string, List<SubtitleTrack>> ExternalSubtitleProvider { get; set; }

        private VideoPlayer _video;
        private AudioSource _audio;
        private SpatialAudioFilter _audioFilter;
        private Coroutine _loadRoutine;
        private bool _autoPlay = true;
        private bool _prepareFailed;
        private bool _finished;
        private bool _external;
        private bool _noFallback;
        private bool _layerHintShown;
        private string _lastGoodPath;

        private readonly List<MediaTrackInfo> _audioTracks = new List<MediaTrackInfo>();
        private readonly List<MediaTrackInfo> _subtitleTracks = new List<MediaTrackInfo>();
        private readonly List<SubtitleTrack> _subtitleData = new List<SubtitleTrack>();
        // Subtitle files attached by hand for the clip that is open now. Kept
        // across RefreshTracks so a file picked while the player is still
        // probing is re-appended once the container scan finishes.
        private readonly List<SubtitleTrack> _manualSubtitles = new List<SubtitleTrack>();
        private SubtitleTrack _activeSubtitle;
        private VideoScreenController _screen;
        private int _selectedAudioOrdinal = -1;
        private int _selectedSubtitle = -1;
        private bool _externalAudio;
        private bool _externalForAheadDelay;
        private float _pushedAudioDelay = float.NaN;
        private int _pushedAmbisonic = -1;
        private bool _preparedWithUnityAudio;
        private bool _audioOnly;
        private bool _audioOnlyPrepared;
        private float _externalSyncTimer;
        private float _externalDspTimer;
        private string _trackError = string.Empty;
        private List<MediaTrackInfo> _pendingTracks;
        private Coroutine _subtitleRoutine;
        private int _subtitleRequest;

        private float _resumeTimer;
        private string _progressKey;
        private float _externalAudioAge;
        private bool _audioFallbackTried;
        private bool _videoSeeking;
        private bool _restartOnSeek;
        private bool _hasPendingSeek;
        private double _pendingSeekTarget;
        private float _videoSeekStartedAt;
        private string _videoFailure = string.Empty;

        public IReadOnlyList<MediaTrackInfo> AudioTracks => _audioTracks;
        public IReadOnlyList<MediaTrackInfo> SubtitleTracks => _subtitleTracks;
        public int SelectedAudioOrdinal => _selectedAudioOrdinal;
        public int SelectedSubtitleIndex => _selectedSubtitle;
        public bool UsesExternalAudio => _externalAudio;
        /// <summary>Original extension knowledge for encrypted vault streams.</summary>
        public bool AudioOnlyHint { get; set; }
        /// <summary>True while a sound-only file (mp3/flac/…) is the current item.</summary>
        public bool IsAudioOnly => _audioOnly;
        /// <summary>True when the current audio path is Media3 (tap in AmbientAudioProcessor).</summary>
        public bool UsesMedia3Audio => _audioOnly || MediaVideoBridge.IsActive;
        public string TrackError => _trackError;
        public string VideoFailure => _videoFailure;
        public bool HasSubtitles => _activeSubtitle != null && _activeSubtitle.Cues.Count > 0;

        private void Awake()
        {
            // A dedicated object for audio: it carries the EQ/positional
            // filter and can be moved to the video frame without moving the
            // player/rig hierarchy it currently lives under.
            var audioGo = new GameObject("Video Audio");
            audioGo.transform.SetParent(transform, false);
            _audio = audioGo.AddComponent<AudioSource>();
            _audio.playOnAwake = false;
            _audio.spatialBlend = 0f;
            _audio.volume = 1f;
            _audioFilter = audioGo.AddComponent<SpatialAudioFilter>();

            CreateVideoPlayer();
        }

        /// <summary>
        /// The Unity Android player keeps native state per component. Opening
        /// the same vault stream again after another clip used to fail with
        /// "cannot open url" until the app restarted, so vault loads (and any
        /// load following one) get a fresh player object.
        /// </summary>
        private void CreateVideoPlayer()
        {
            var playerGo = new GameObject("Video Player");
            playerGo.transform.SetParent(transform, false);

            _video = playerGo.AddComponent<VideoPlayer>();
            _video.playOnAwake = false;
            _video.isLooping = false;
            _video.waitForFirstFrame = true;
            _video.skipOnDrop = true;
            _video.renderMode = VideoRenderMode.RenderTexture;
            _video.audioOutputMode = VideoAudioOutputMode.AudioSource;
            _video.EnableAudioTrack(0, true);
            _video.SetTargetAudioSource(0, _audio);
            _video.errorReceived += OnVideoError;
            _video.loopPointReached += OnLoopPointReached;
            _video.prepareCompleted += source =>
            {
                Debug.Log($"[KuruPlayer] prepareCompleted {source.width}x{source.height} " +
                          $"duration={source.length:0.000}s audioTracks={source.audioTrackCount}");
                AppState.SetVideoSourceResolution((int)source.width, (int)source.height);
            };
            _video.seekCompleted += OnSeekCompleted;
        }

        private void RecreateVideoPlayer()
        {
            if (_video != null)
            {
                _video.errorReceived -= OnVideoError;
                _video.loopPointReached -= OnLoopPointReached;

                try
                {
                    _video.Stop();
                }
                catch
                {
                    // The native player may already be gone.
                }

                _video.targetTexture = null;
                Destroy(_video.gameObject);
                _video = null;
            }

            CreateVideoPlayer();
        }

        private Transform _spatialAnchor;
        private float _spatialPanSmoothed;
        private float _spatialGainSmoothed = 1f;

        /// <summary>Makes the spatial audio source follow the picture.</summary>
        public void SetAudioAnchor(Transform anchor)
        {
            _spatialAnchor = anchor;

            if (_audioFilter != null)
                _audioFilter.Attach(anchor);
        }

        /**
         * "Sound from picture" vs plain stereo. Unity's AudioSource spatial
         * blend handles the fallback renderer; the Media3 pipeline gets a
         * lightweight stereo approximation: pan + distance follow where the
         * picture is relative to where you are looking.
         */
        private void PushSpatial()
        {
            var on = AppState.SpatialAudio;
            float pan = 0f;
            float gain = 1f;

            if (on)
            {
                var listener = Camera.main != null ? Camera.main.transform : null;
                Vector3 sourcePosition = _spatialAnchor != null
                    ? _spatialAnchor.position
                    : listener != null ? listener.position + listener.forward * 4f
                    : Vector3.forward * 4f;

                if (listener != null)
                {
                    var toSource = sourcePosition - listener.position;
                    var distance = toSource.magnitude;
                    var direction = distance > 1e-4f ? toSource / distance : listener.forward;

                    var right = Mathf.Clamp(Vector3.Dot(direction, listener.right), -1f, 1f);
                    var frontDot = Vector3.Dot(direction, listener.forward);
                    var front = Mathf.Clamp01((frontDot + 0.3f) / 1.3f);
                    var distanceGain = Mathf.Clamp01(1f - Mathf.Max(0f, distance - 2f) / 58f);

                    pan = right;
                    gain = Mathf.Max(0.25f, distanceGain) * (0.5f + 0.5f * front);
                }
            }

            if (!on)
            {
                _spatialPanSmoothed = 0f;
                _spatialGainSmoothed = 1f;
                MediaBridge.SetSpatial(false, 0f, 1f);
                return;
            }

            // Slew pan / gain instead of snapping on every frame; raw
            // head-motion tracking otherwise switches ears too sharply.
            var smoothing = 1f - Mathf.Exp(-4f * Time.unscaledDeltaTime);
            _spatialPanSmoothed += (pan - _spatialPanSmoothed) * smoothing;
            _spatialGainSmoothed += (gain - _spatialGainSmoothed) * smoothing;

            MediaBridge.SetSpatial(true, _spatialPanSmoothed, _spatialGainSmoothed);
        }

        /// <summary>
        /// Sends the video screen's orientation relative to the head to the
        /// binaural audio renderer. With this quaternion the virtual 5.1/7.1
        /// speaker layout (and stereo "from picture" mode) stays anchored to
        /// the screen when the head turns.
        /// </summary>
        private void PushHeadOrientation()
        {
            if (_screen == null)
                return;
            var camera = _screen.Camera != null ? _screen.Camera : Camera.main;
            if (camera == null)
                return;
            var rel = Quaternion.Inverse(camera.transform.rotation) * _screen.transform.rotation;
            MediaBridge.SetHeadOrientation(rel.x, rel.y, rel.z, rel.w);
        }

        public void SetScreen(VideoScreenController screen)
        {
            _screen = screen;

            if (_screen != null)
                _screen.FrameTokenProvider = () => FrameToken;
        }

        private void OnVideoError(VideoPlayer source, string message)
        {
            _prepareFailed = true;
            _videoFailure = message ?? "decoder error";
            SetStatus($"Video error: {message}");
        }

        /// <summary>
        /// End of clip. With loop off the picture must stop, not silently
        /// restart: pause, blank the frame to black and wait for the user.
        /// </summary>
        private void OnLoopPointReached(VideoPlayer source)
        {
            if (AppState.LoopEnabled)
                return;

            // Auto-next: continue down the folder list while the user has the
            // option on. The provider returns null at the end of the list, in
            // which case the clip finishes normally.
            if (AppState.AutoNextEnabled)
            {
                var next = NextPathProvider != null ? NextPathProvider(CurrentPath) : null;

                if (!string.IsNullOrEmpty(next) &&
                    !string.Equals(next, CurrentPath, StringComparison.OrdinalIgnoreCase))
                {
                    Debug.Log($"[KuruPlayer] auto-next {CurrentName} -> {Path.GetFileName(next)}");

                    // No fallback to the clip that just ended; a broken next
                    // file should stop with an error, not replay the old one.
                    PlayFileExternal(next);
                    return;
                }
            }

            _finished = true;
            _autoPlay = false;
            _video.Pause();
            MediaBridge.PauseAudio();
            ClearFrame();
            SetStatus($"Finished: {CurrentName}");
        }

        private void ClearFrame()
        {
            if (VideoTexture == null)
                return;

            // Recreating the target clears it to black on Vulkan; GL.Clear on
            // a video RenderTexture is not reliable inside URP.
            VideoTexture.Release();
            VideoTexture.Create();
        }

        private void Start()
        {
            StartCoroutine(LoadDefaultRoutine());
        }

        private void Update()
        {
            // Creates the shared SurfaceTexture on the first frame and blits
            // new Media3 frames into the active RenderTexture. Safe to call
            // when no clip is loaded.
            MediaVideoBridge.Tick();
            PushAudioDelay();
            PushAmbisonic();

            if (_video == null)
                return;

            if (MediaVideoBridge.IsActive)
            {
                UpdateMediaVideo();
                return;
            }

            if (_videoSeeking && !_restartOnSeek && Time.realtimeSinceStartup - _videoSeekStartedAt > 8f)
            {
                Debug.LogWarning($"[KuruPlayer] seek timeout current={_video.time:0.000}; " +
                                 $"clockTime={_video.clockTime:0.000} frame={_video.frame} " +
                                 $"restart={_restartOnSeek}; dropping pending seeks; native seek did not complete");
                _videoSeeking = false;
                _restartOnSeek = false;
                _hasPendingSeek = false;
                _externalSyncTimer = 0f;
            }

            if (_audioOnly)
            {
                UpdateAudioOnly();
                return;
            }

            // Loop is a user setting, applied live so the toggle works while
            // the clip is playing.
            _video.isLooping = AppState.LoopEnabled;

            // Some Android builds drop the prepared flag after a focus change.
            if (_video.isPrepared && _autoPlay && !_finished && !_video.isPlaying)
                _video.Play();

            PushHeadOrientation();
            UpdateUnityAudioDelayMode();
            UpdateExternalAudio();
            UpdateSubtitles();
            SaveProgress(false);
        }

        /// <summary>
        /// Sends the audio-sync offset to the Media3 PCM processor whenever it
        /// changes. Static on the Java side, so it covers the merged
        /// video+audio player, the sidecar and audio-only playback alike.
        /// </summary>
        private void PushAudioDelay()
        {
            var delay = AppState.AudioDelay;

            if (!float.IsNaN(_pushedAudioDelay) && Mathf.Approximately(delay, _pushedAudioDelay))
                return;

            _pushedAudioDelay = delay;
            MediaBridge.SetAudioDelay(delay);
        }

        /// <summary>
        /// VR video (180/360) soundtracks with 4, 9 or 16 channels are
        /// ACN/SN3D ambisonics (e.g. YouTube VR WebM/Opus or MKV spatial
        /// audio). Enable the binaural ambisonics decoder for those and keep
        /// regular 5.1/7.1 surround on the speaker layout for everything else.
        /// </summary>
        private void PushAmbisonic()
        {
            var on = AppState.IsVrVideo && !_audioOnly;

            if (on && _selectedAudioOrdinal >= 0 && _selectedAudioOrdinal < _audioTracks.Count)
            {
                var channels = _audioTracks[_selectedAudioOrdinal].Channels;
                if (channels > 0 && channels != 4 && channels != 9 && channels != 16)
                    on = false;
            }

            var flag = on ? 1 : 0;
            if (_pushedAmbisonic == flag)
                return;

            _pushedAmbisonic = flag;
            MediaBridge.SetAmbisonic(on);
        }

        /// <summary>
        /// The Unity AudioSource can delay sound by buffering it, but cannot
        /// read ahead of its own clock. When the app offset is positive (audio
        /// ahead of the picture) on a Unity-decodable track, the Media3 sidecar
        /// (which skips PCM frames) takes over; at zero or negative offset
        /// (in sync or audio delayed) the AudioSource and its spatial filter
        /// are used again.
        /// </summary>
        private void UpdateUnityAudioDelayMode()
        {
            if (!MediaBridge.IsAvailable || _audioOnly || _externalAudio && !_externalForAheadDelay)
                return;

            if (_selectedAudioOrdinal < 0 || _selectedAudioOrdinal >= _audioTracks.Count)
                return;

            if (_videoSeeking || _loadRoutine != null || _video == null || !_video.isPrepared)
                return;

            var track = _audioTracks[_selectedAudioOrdinal];

            if (track.NeedsExternalAudio ||
                _selectedAudioOrdinal >= _video.audioTrackCount ||
                !_preparedWithUnityAudio)
            {
                _externalForAheadDelay = false;
                return;
            }

            // Positive app value = audio ahead of the picture.
            var wantSidecar = AppState.AudioDelay > 0.01f;

            if (wantSidecar && !_externalAudio)
            {
                // The sidecar already failed for this file (Unity fallback is
                // active): do not re-trigger it every time the offset goes
                // positive, keep the picture's own decoder instead.
                if (_audioFallbackTried)
                    return;

                StartExternalAudio(_selectedAudioOrdinal, true);
                MediaBridge.SeekAudio(_video.time);
            }
            else if (!wantSidecar && _externalAudio && _externalForAheadDelay)
            {
                UseUnityAudio(_selectedAudioOrdinal);
            }
        }

        /// <summary>
        /// Per-frame state for the Media3 path: errors, DSP and end of clip.
        /// Audio and picture share one ExoPlayer clock, so there is no drift
        /// correction here.
        /// </summary>
        private static bool IsLocalMediaPath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;
            return path.StartsWith("/", StringComparison.Ordinal) ||
                   path.StartsWith("file://", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// HEVC alpha-layer / MV-HEVC streams decode with full features only
        /// through the local layer engine. For content:// and network streams
        /// (TorrServe, DLNA, WebDAV...) playback still works through Media3's
        /// hardware path, but gently point out that saving the file locally
        /// enables real transparency / MV-HEVC stereo.
        /// </summary>
        private void CheckRemoteLayerHint()
        {
            if (_layerHintShown || !MediaVideoBridge.IsActive)
                return;

            int kind = MediaVideoBridge.HevcStreamKind;

            if (kind == 0)
                return;

            _layerHintShown = true;

            if (MediaVideoBridge.IsLayerActive || IsLocalMediaPath(CurrentPath))
                return;

            string hint = kind == 2
                ? "Save this MV-HEVC file to the device for full stereo playback."
                : "Save this HEVC alpha-layer file to the device for full transparency.";
            Debug.Log($"[KuruPlayer] remote layered HEVC kind={kind} stream={CurrentName}; showing local-save hint");
            ToastRequested?.Invoke(hint);
        }

        private void UpdateMediaVideo()
        {
            CheckRemoteLayerHint();
            PushExternalDsp(false);
            PushSpatial();      // pan/gain follow head + picture per frame
            PushHeadOrientation();
            UpdateSubtitles();
            SaveProgress(false);

            var error = MediaVideoBridge.PlaybackError;

            if (!string.IsNullOrEmpty(error))
            {
                if (!_prepareFailed || _videoFailure != error)
                    SetStatus($"Cannot play {CurrentName}: {error}");

                _prepareFailed = true;
                _autoPlay = false;
                _videoFailure = error;
                MediaVideoBridge.Pause();
                return;
            }

            if (!MediaVideoBridge.Ended || _finished)
                return;

            if (AppState.LoopEnabled)
            {
                MediaVideoBridge.Seek(0);
                MediaVideoBridge.Play();
                return;
            }

            if (AppState.AutoNextEnabled)
            {
                var next = NextPathProvider != null ? NextPathProvider(CurrentPath) : null;

                if (!string.IsNullOrEmpty(next) &&
                    !string.Equals(next, CurrentPath, StringComparison.OrdinalIgnoreCase))
                {
                    Debug.Log($"[KuruPlayer] auto-next {CurrentName} -> {Path.GetFileName(next)}");
                    PlayFileExternal(next);
                    return;
                }
            }

            _finished = true;
            _autoPlay = false;
            MediaVideoBridge.Pause();
            SetStatus($"Finished: {CurrentName}");
        }

        private void OnApplicationPause(bool pauseStatus)
        {
            if (_video == null)
                return;

            if (pauseStatus)
            {
                SaveProgress(true);

                if (MediaVideoBridge.IsActive)
                    MediaVideoBridge.Pause();
                else if (!_audioOnly && _video != null)
                    _video.Pause();

                MediaBridge.PauseAudio();
            }
            else if (MediaVideoBridge.IsActive)
            {
                if (_autoPlay && !_finished)
                    MediaVideoBridge.Play();
            }
            else if (_audioOnly)
            {
                if (_autoPlay && !_finished)
                    MediaBridge.PlayAudio();
            }
            else if (_video != null && _video.isPrepared && _autoPlay && !_finished)
            {
                _video.Play();

                if (_externalAudio)
                    MediaBridge.PlayAudio();
            }
        }

        private IEnumerator LoadDefaultRoutine()
        {
            // A clip handed to us by the file manager must win: the sample
            // video used to start loading first and the external file either
            // arrived too late or fell back to the sample on failure.
            // This path is preserved for "Open with" / adb intents, which are
            // an explicit request to play that file.
            if (!string.IsNullOrEmpty(StartupPath))
            {
                Debug.Log($"[KuruPlayer] startup file from intent: {StartupPath}");

                if (_external)
                    PlayFileExternal(StartupPath);
                else
                    PlayFile(StartupPath);

                yield break;
            }

            // A plain launch must stay idle. The bundled sample used to be
            // copied (~12 MB) and started here, which both played a video the
            // user never chose and stalled the first frames on Quest storage.
            // The library is scanned by PlayerBootstrap/AppUI; picking a file
            // there calls PlayFile() and is the user's explicit "play".
            _autoPlay = false;
            _finished = false;
            SetStatus("Choose a video and press Play.");
            Debug.Log("[KuruPlayer] Startup idle: waiting for a file selection.");
            yield break;
        }

        /// <summary>The startup file came from the file manager, not our list.</summary>
        public void MarkExternalStartup()
        {
            _external = true;
        }

        /// <summary>
        /// Do not fall back to the previous clip if this one cannot be opened:
        /// the user explicitly picked it, so silence + an error is honest.
        /// </summary>
        public void PlayFileExternal(string path)
        {
            _noFallback = true;
            PlayFile(path);
        }

        /// <summary>
        /// Starts a file and seeks to a stored/requested position once it is
        /// prepared. Used by the "Continue watching" prompt.
        /// </summary>
        public void PlayFileAt(string path, double seconds)
        {
            StartupSeek = Math.Max(0.0, seconds);
            PlayFile(path);
        }

        public void PlayFile(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                SetStatus("Empty path");
                return;
            }

            if (!File.Exists(path) && !path.StartsWith("content://", StringComparison.OrdinalIgnoreCase) &&
                !path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                SetStatus($"File not found: {Path.GetFileName(path)}");
                return;
            }

            if (_loadRoutine != null)
                StopCoroutine(_loadRoutine);

            _loadRoutine = StartCoroutine(LoadFileRoutine(path));
        }

        private static bool IsRecreatedStreamPath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;

            return path.StartsWith("content://", StringComparison.OrdinalIgnoreCase) ||
                   path.StartsWith("http://127.0.0.1:", StringComparison.OrdinalIgnoreCase) ||
                   path.StartsWith("http://localhost:", StringComparison.OrdinalIgnoreCase);
        }

        private IEnumerator LoadFileRoutine(string path)
        {
            _videoSeeking = false;
            _restartOnSeek = false;
            _hasPendingSeek = false;
            _layerHintShown = false;

            // A previous Media3 clip owns an ExoPlayer and a destination
            // texture; release both before the next file is opened.
            if (MediaVideoBridge.IsActive)
                MediaVideoBridge.Close();

            var noFallback = _noFallback;
            _noFallback = false;

            SaveProgress(true);

            // Snapshot the resume key after the previous clip has been saved.
            // Internal reopens of the same path keep the previous key; a new
            // path without a hint falls back to its own name + size.
            var previousPath = CurrentPath;
            var previousKey = _progressKey;
            var progressHint = ProgressKey;
            ProgressKey = null;
            if (!string.IsNullOrEmpty(progressHint))
                _progressKey = progressHint;
            else if (!string.IsNullOrEmpty(previousKey) &&
                     string.Equals(path, previousPath, StringComparison.Ordinal))
                _progressKey = previousKey;
            else
                _progressKey = AppState.ProgressKeyFor(path, 0);

            _autoPlay = false;
            _prepareFailed = false;
            AppState.PlaybackSpeed = 1f;
            _video.playbackSpeed = 1f;
            _audioOnly = false;
            _audioOnlyPrepared = false;
            _finished = false;
            _videoFailure = string.Empty;
            _resumeTimer = 0f;
            _audioFallbackTried = false;
            _externalAudioAge = 0f;

            StopExternalAudio();
            _audioTracks.Clear();
            _subtitleTracks.Clear();
            _subtitleData.Clear();
            _manualSubtitles.Clear();
            _activeSubtitle = null;
            _selectedAudioOrdinal = -1;
            _selectedSubtitle = -1;
            _trackError = string.Empty;
            _pendingTracks = null;

            if (_subtitleRoutine != null)
            {
                StopCoroutine(_subtitleRoutine);
                _subtitleRoutine = null;
            }

            _subtitleRequest++;

            // Android keeps the previous prepared state for a frame after
            // Stop(), which used to make a new selection replay the old file.
            // Clearing the url forces the player into an unprepared state.
            _video.Stop();
            _video.targetTexture = null;
            _video.url = string.Empty;
            _audioFilter?.RequestDelayReset();

            yield return null;

            ReleaseTexture();

            // Keep one native player. Build120's reopen issue came from
            // ContentProvider pipes, which are no longer used; recreating
            // Unity VideoPlayer can leave Vulkan resources still in flight.
            // Stop + clear + one frame + ReleaseTexture is sufficient.
            CurrentPath = path;

            // VR layouts are almost always announced in the file name; the
            // container metadata is not exposed by Unity's extractor. This
            // only changes the projection, never the file itself.
            AppState.AutoDetectVr(path);

            // Remote / media-server loopback URLs carry no file name, so the
            // browser may supply the original name plus a metadata VR hint.
            var autoPath = AutoDetectPathHint;
            var vrHint = VrHint;
            AutoDetectPathHint = null;
            VrHint = null;
            if (!string.IsNullOrEmpty(autoPath))
                AppState.AutoDetectVr(autoPath);
            if (!string.IsNullOrEmpty(vrHint))
                AppState.ApplyVrHint(vrHint);

            // Unity's VideoPlayer cannot prepare audio-only containers on
            // Android. Hand sound-only files (mp3/flac/opus/wav/...) directly
            // to the Media3 + FFmpeg sidecar, which shares pause/seek/speed,
            // volume and DSP handling with ordinary films.
            if (MediaLibrary.IsAudioPath(path) || AudioOnlyHint)
            {
                _audioOnly = true;
                _audioOnlyPrepared = true;
                AppState.ClearVideoSourceResolution();
                _preparedWithUnityAudio = false;
                _video.audioOutputMode = VideoAudioOutputMode.None;
                _audio.volume = 0f;

                _pendingTracks = MediaBridge.Probe(path);

                try
                {
                    RefreshTracks(path);
                }
                catch (Exception ex)
                {
                    // A container with no probed track list can still be tried
                    // directly by ExoPlayer; track inspection is not a decoder.
                    _trackError = ex.Message;
                }

                _pendingTracks = null;

                if (!_externalAudio)
                    StartExternalAudio(0);

                _autoPlay = true;
                _lastGoodPath = path;
                MediaBridge.PlayAudio();

                if (StartupSeek > 0)
                {
                    MediaBridge.SeekAudio(StartupSeek);
                    Debug.Log($"[KuruPlayer] debug seek to {StartupSeek:0} s");
                }

                StartupSeek = 0;
                _loadRoutine = null;
                SetStatus($"Playing: {CurrentName}");
                yield break;
            }

            // Media3 / ExoPlayer owns both audio and video for ordinary clips.
            // It is what makes RandomAccess (and therefore seeking in the
            // encrypted vault stream) work: ExoPlayer reads the Matroska cues
            // with ordinary Range requests instead of restarting the decoder.
            if (MediaVideoBridge.Initialize())
            {
                _audioOnly = false;
                _audioOnlyPrepared = false;
                _preparedWithUnityAudio = false;
                _externalAudio = false;
                _finished = false;
                _prepareFailed = false;
                _videoFailure = string.Empty;
                _autoPlay = true;
                _audio.volume = 0f;

                CurrentPath = path;
                AppState.PlaybackSpeed = 1f;

                if (!MediaVideoBridge.Open(ToUrl(path), AppState.MasterVolume))
                {
                    _prepareFailed = true;
                    _autoPlay = false;
                    _videoFailure = string.IsNullOrEmpty(MediaVideoBridge.LastError)
                        ? "Media3 could not open the file"
                        : MediaVideoBridge.LastError;
                    SetStatus($"Cannot play {Path.GetFileName(path)}: {_videoFailure}");
                    _loadRoutine = null;
                    yield break;
                }

                SetStatus($"Preparing {Path.GetFileName(path)}...");

                var mediaTimeout = 25f;

                while (!MediaVideoBridge.Prepared && mediaTimeout > 0f &&
                       string.IsNullOrEmpty(MediaVideoBridge.PlaybackError))
                {
                    mediaTimeout -= Time.unscaledDeltaTime;
                    yield return null;
                }

                if (!MediaVideoBridge.Prepared)
                {
                    _prepareFailed = true;
                    _autoPlay = false;
                    var openError = !string.IsNullOrEmpty(MediaVideoBridge.PlaybackError)
                        ? MediaVideoBridge.PlaybackError
                        : MediaVideoBridge.LastError;
                    _videoFailure = string.IsNullOrEmpty(openError)
                        ? "Media3 did not start"
                        : openError;
                    SetStatus($"Cannot prepare {Path.GetFileName(path)}: {_videoFailure}");
                    MediaVideoBridge.Close();
                    _loadRoutine = null;
                    yield break;
                }

                MediaVideoBridge.ForcePoll();
                if (MediaVideoBridge.IsMvcActive)
                {
                    // Real H.264 MVC stereo pair (Blu-ray 3D): altc264 returns
                    // a packed full-width SBS frame, so reuse the existing
                    // flat-screen SBS shader split and disable depth conversion.
                    AppState.SetVrMode(VrVideoMode.FlatSbs);
                    Debug.Log($"[KuruPlayer] MVC 3D active for {Path.GetFileName(path)} " +
                              $"packed={MediaVideoBridge.RenderWidth}x{MediaVideoBridge.RenderHeight} " +
                              $"perEye={MediaVideoBridge.VideoWidth}x{MediaVideoBridge.VideoHeight}");
                }
                if (MediaVideoBridge.IsLayerActive)
                {
                    if (MediaVideoBridge.LayerMode == 2)
                    {
                        // MV-HEVC: FFmpeg decoded both views and the native
                        // blit packed them side-by-side into the RenderTexture.
                        // Keep an explicit spherical SBS mode picked from the
                        // filename; everything else becomes flat SBS stereo.
                        var currentMode = AppState.VrMode;
                        if (currentMode != VrVideoMode.Sbs180 &&
                            currentMode != VrVideoMode.Sbs360 &&
                            currentMode != VrVideoMode.FlatSbs)
                        {
                            AppState.SetVrMode(VrVideoMode.FlatSbs);
                        }
                        Debug.Log($"[KuruPlayer] MV-HEVC stereo active for {Path.GetFileName(path)} " +
                                  $"packed={MediaVideoBridge.RenderWidth}x{MediaVideoBridge.RenderHeight} " +
                                  $"perEye={MediaVideoBridge.VideoWidth}x{MediaVideoBridge.VideoHeight}");
                    }
                    else if (MediaVideoBridge.LayerMode == 1 && MediaVideoBridge.LayerHasAlpha)
                    {
                        // HEVC alpha layer: the RenderTexture now has a real
                        // alpha channel; show it through source-alpha mode.
                        AppState.SetTransparencyKeyMode(AppState.TransparencyKeySourceAlpha);
                        AppState.SetVideoTransparency(true);
                        AppState.SetPassthrough(true);
                        Debug.Log($"[KuruPlayer] HEVC alpha layer active for {Path.GetFileName(path)} " +
                                  "-> source alpha transparency");
                    }
                }

                var sizeTimeout = 8f;

                while ((MediaVideoBridge.RenderWidth <= 0 || MediaVideoBridge.RenderHeight <= 0) &&
                       sizeTimeout > 0f)
                {
                    sizeTimeout -= Time.unscaledDeltaTime;
                    MediaVideoBridge.ForcePoll();
                    yield return null;
                }

                var mediaWidth = Mathf.Max(16, MediaVideoBridge.RenderWidth);
                var mediaHeight = Mathf.Max(16, MediaVideoBridge.RenderHeight);

                if (MediaVideoBridge.RenderWidth <= 0 || MediaVideoBridge.RenderHeight <= 0)
                {
                    mediaWidth = Mathf.Max(16, MediaVideoBridge.VideoWidth);
                    mediaHeight = Mathf.Max(16, MediaVideoBridge.VideoHeight);
                    if (MediaVideoBridge.VideoWidth <= 0 || MediaVideoBridge.VideoHeight <= 0)
                    {
                        mediaWidth = 1920;
                        mediaHeight = 1080;
                    }
                    Debug.LogWarning("[KuruPlayer] Media3 video size unavailable; using " +
                                     mediaWidth + "x" + mediaHeight);
                }

                // Untagged 3D remuxes (for example "Blade Runner 2049...")
                // still reveal their layout through the packed frame aspect:
                // full OU is tall, full SBS is ultra-wide.
                AppState.AutoDetectStereoLayout(mediaWidth, mediaHeight);

                // sRGB target: 8-bit linear storage crushed shadow detail and
                // produced visible banding on dark gradients. Gamma-encoded
                // sRGB is what the decoders output, so the native blit copies
                // it verbatim and hardware sRGB sampling gives the shaders
                // linear values, exactly like the old Unity VideoPlayer path.
                var mediaTarget = new RenderTexture(mediaWidth, mediaHeight, 0,
                    RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                {
                    name = $"Media3_{mediaWidth}x{mediaHeight}",
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    useMipMap = false,
                    autoGenerateMips = false,
                    antiAliasing = 1
                };

                mediaTarget.Create();

                VideoTexture = mediaTarget;
                MediaVideoBridge.SetDestination(mediaTarget);
                TextureChanged?.Invoke(mediaTarget);
                // Auto render scale looks at the per-eye source resolution
                // (packed SBS/OU frames report the per-eye size separately).
                var sourceW = MediaVideoBridge.VideoWidth > 0 ? MediaVideoBridge.VideoWidth : mediaWidth;
                var sourceH = MediaVideoBridge.VideoHeight > 0 ? MediaVideoBridge.VideoHeight : mediaHeight;
                AppState.SetVideoSourceResolution(sourceW, sourceH);

                try
                {
                    RefreshTracks(path);
                }
                catch (Exception ex)
                {
                    // Track inspection is not a decoder: ExoPlayer can still
                    // play the file when MediaExtractor rejects the stream.
                    _trackError = ex.Message;
                    Debug.LogWarning($"[KuruPlayer] media3 track probe failed: {ex.Message}");
                }

                _pendingTracks = null;

                ApplyDebugTrackSelection();

                MediaVideoBridge.SetSpeed(AppState.PlaybackSpeed);
                MediaVideoBridge.SetVolume(AppState.MasterVolume);

                Debug.Log($"[KuruPlayer] media3 open {Path.GetFileName(path)} " +
                          $"size={mediaWidth}x{mediaHeight} duration={MediaVideoBridge.Duration:0.000}s " +
                          $"tracks={_audioTracks.Count}a/{_subtitleTracks.Count}s");

                if (StartupSeek > 0)
                {
                    MediaVideoBridge.Seek(StartupSeek);
                    Debug.Log($"[KuruPlayer] debug seek to {StartupSeek:0} s");
                }

                StartupSeek = 0;
                _lastGoodPath = path;
                _loadRoutine = null;
                SetStatus("Ready");
                yield break;
            }

            // Probe before Prepare so the new file is prepared with the right
            // audio output mode. Unity only opens audio while it prepares; if
            // the previous file used the ExoPlayer sidecar (audioOutputMode
            // None), enabling a normal Unity audio track after Prepare left
            // the first clip silent until it was opened a second time.
            _pendingTracks = MediaBridge.Probe(path);

            var firstAudio = _pendingTracks.Find(t => t.IsAudio);
            var defaultExternal = firstAudio != null && firstAudio.NeedsExternalAudio;
            _preparedWithUnityAudio = !defaultExternal;

            try
            {
                if (defaultExternal)
                {
                    _video.audioOutputMode = VideoAudioOutputMode.None;
                }
                else
                {
                    _video.audioOutputMode = VideoAudioOutputMode.AudioSource;
                    _video.EnableAudioTrack(0, true);
                    _video.SetTargetAudioSource(0, _audio);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[KuruPlayer] audio prepare mode failed: {ex.Message}");
            }

            // Do not let the sidecar from the previous file play over the
            // confirmation / preparation phase, and restore Unity volume for
            // the normal-audio path.
            _audio.volume = defaultExternal ? 0f : AppState.MasterVolume;

            _video.source = VideoSource.Url;
            _video.url = ToUrl(path);

            // A streaming provider for a previously stopped file can have
            // delivered a late error during the stop/settle frame. Do not let
            // that old error poison this fresh prepare; current errors received
            // after Prepare() still mark this load failed.
            _prepareFailed = false;
            _videoFailure = string.Empty;
            _video.Prepare();

            Debug.Log($"[KuruPlayer] prepare {path} | prepared={_video.isPrepared} " +
                      $"size={_video.width}x{_video.height}");
            SetStatus($"Preparing {Path.GetFileName(path)}...");

            var timeout = 20f;
            while (!_video.isPrepared && !_prepareFailed && timeout > 0f)
            {
                timeout -= Time.unscaledDeltaTime;
                yield return null;
            }

            if (!_video.isPrepared)
            {
                var failedName = Path.GetFileName(path);
                var detail = string.IsNullOrEmpty(_videoFailure) ? _trackError : _videoFailure;
                var hint = string.IsNullOrEmpty(detail)
                    ? "unsupported codec or damaged file"
                    : detail;

                if (!noFallback && !string.IsNullOrEmpty(_lastGoodPath) && _lastGoodPath != path)
                {
                    SetStatus($"Cannot play {failedName} ({hint}); keeping the previous video.");
                    Debug.LogWarning($"[KuruPlayer] prepare failed for {path}: {hint}");
                    StartupSeek = 0;
                    _loadRoutine = null;
                    PlayFile(_lastGoodPath);
                    yield break;
                }

                // Unity's Android player has no software video decoder to
                // switch to, so the honest fallback is a clear reason instead
                // of a black screen. H.264/AAC or a lower resolution are the
                // paths that work without a different pipeline.
                SetStatus($"Cannot prepare {failedName}: {hint}. " +
                          "Try H.264/AAC or a lower resolution.");
                Debug.LogWarning($"[KuruPlayer] prepare failed for {path}: {hint}");
                StartupSeek = 0;
                _autoPlay = false;
                _loadRoutine = null;
                yield break;
            }

            var width = Mathf.Max(16, (int)_video.width);
            var height = Mathf.Max(16, (int)_video.height);

            var target = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32)
            {
                name = $"Video_{width}x{height}",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false,
                autoGenerateMips = false,
                antiAliasing = 1
            };

            target.Create();

            _video.targetTexture = target;
            VideoTexture = target;
            TextureChanged?.Invoke(target);
            AppState.SetVideoSourceResolution(width, height);

            RefreshTracks(path);

            _pendingTracks = null;
            ApplyDebugTrackSelection();

            _autoPlay = true;
            _lastGoodPath = path;
            _video.Play();

            if (StartupSeek > 0 && StartupSeek < _video.length)
            {
                _video.time = StartupSeek;
                Debug.Log($"[KuruPlayer] debug seek to {StartupSeek:0} s");
            }

            StartupSeek = 0;

            SetStatus("Ready");
            _loadRoutine = null;
        }

        /// <summary>
        /// Enumerates audio and subtitle tracks for the newly opened file and
        /// attaches sidecar subtitle files that sit next to it. Called once
        /// after prepare; probing is a container scan, not a decode.
        /// </summary>
        private void RefreshTracks(string path)
        {
            // A manually attached subtitle may already be showing while the
            // player is still preparing (long remote opens); remember it so
            // the rebuilt list keeps it and keeps it selected.
            var keepManual = _selectedSubtitle >= 0 && _selectedSubtitle < _subtitleData.Count &&
                             _subtitleData[_selectedSubtitle] != null &&
                             _subtitleData[_selectedSubtitle].External &&
                             _manualSubtitles.Contains(_subtitleData[_selectedSubtitle])
                ? _subtitleData[_selectedSubtitle]
                : null;

            _audioTracks.Clear();
            _subtitleTracks.Clear();
            _subtitleData.Clear();
            _activeSubtitle = null;

            var probed = _pendingTracks ?? MediaBridge.Probe(path);

            foreach (var track in probed)
            {
                if (track.IsAudio)
                    _audioTracks.Add(track);
                else
                    _subtitleTracks.Add(track);
            }

            _audioTracks.Sort((a, b) => a.Ordinal.CompareTo(b.Ordinal));
            _subtitleTracks.Sort((a, b) => a.Ordinal.CompareTo(b.Ordinal));

            for (var i = 0; i < _audioTracks.Count; i++)
            {
                var track = _audioTracks[i];
                Debug.Log($"[KuruPlayer] audio track {i}: mime={track.Mime} codec={track.CodecName} " +
                          $"extractor={track.ExtractorIndex} ordinal={track.Ordinal} " +
                          $"channels={track.Channels} rate={track.SampleRate} " +
                          $"external={track.NeedsExternalAudio} language={track.Language}"); 
            }

            foreach (var track in _subtitleTracks)
            {
                // Embedded cues are extracted lazily: a film can have several
                // subtitle tracks and the user usually picks one.
                _subtitleData.Add(new SubtitleTrack
                {
                    Name = track.Label,
                    Source = "embedded",
                    External = false,
                    IsPgs = track.IsPgs
                });
            }

            foreach (var sidecar in SubtitleParser.LoadSidecars(path))
            {
                var info = new MediaTrackInfo
                {
                    IsAudio = false,
                    Ordinal = _subtitleTracks.Count,
                    External = true,
                    ExternalPath = sidecar.ExternalPath,
                    Title = sidecar.Name
                };

                _subtitleTracks.Add(info);
                _subtitleData.Add(sidecar);
            }

            // External subtitle tracks supplied by the browser (media servers).
            // They are attached after embedded/sidecar tracks and stay off until
            // the user picks one; direct-play video is never burned in.
            try
            {
                var extra = ExternalSubtitleProvider != null ? ExternalSubtitleProvider(path) : null;
                if (extra != null)
                {
                    foreach (var sub in extra)
                    {
                        if (sub == null) continue;
                        var info = new MediaTrackInfo
                        {
                            IsAudio = false,
                            Ordinal = _subtitleTracks.Count,
                            External = true,
                            ExternalPath = sub.ExternalPath ?? "",
                            Title = string.IsNullOrEmpty(sub.Name) ? "External" : sub.Name
                        };
                        _subtitleTracks.Add(info);
                        _subtitleData.Add(sub);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[KuruPlayer] external subtitle provider failed: {ex.Message}");
            }

            foreach (var manual in _manualSubtitles)
            {
                if (manual == null)
                    continue;

                var info = new MediaTrackInfo
                {
                    IsAudio = false,
                    Ordinal = _subtitleTracks.Count,
                    External = true,
                    ExternalPath = manual.ExternalPath ?? "",
                    Title = string.IsNullOrEmpty(manual.Name) ? "External" : manual.Name
                };
                _subtitleTracks.Add(info);
                _subtitleData.Add(manual);
            }

            _selectedSubtitle = -1;
            if (keepManual != null)
            {
                var keptIndex = _subtitleData.IndexOf(keepManual);
                if (keptIndex >= 0)
                {
                    _selectedSubtitle = keptIndex;
                    _activeSubtitle = keepManual;
                }
            }
            // Prefer a 7.1 / Atmos-capable track over a legacy AC-3 core when
            // the container offers both (e.g. Blu-ray TrueHD+AC-3 + E-AC-3 JOC).
            var preferredAudio = 0;
            for (var i = 0; i < _audioTracks.Count; i++)
            {
                var t = _audioTracks[i];
                if (t.Channels >= 8 ||
                    t.Mime.IndexOf("eac3-joc", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    t.Mime.IndexOf("true-hd", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    t.Mime.IndexOf("truehd", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    t.Mime.IndexOf("dts-hd", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    preferredAudio = i;
                    break;
                }
            }
            _selectedAudioOrdinal = _audioTracks.Count > 0 ? preferredAudio : -1;

            if (_selectedAudioOrdinal >= 0)
                ApplyAudioSelection(_selectedAudioOrdinal);

            if (_audioTracks.Count > 0 || _subtitleTracks.Count > 0)
            {
                Debug.Log($"[KuruPlayer] tracks: {_audioTracks.Count} audio, {_subtitleTracks.Count} subtitle");
            }
            else if (!string.IsNullOrEmpty(MediaBridge.LastError))
            {
                Debug.LogWarning($"[KuruPlayer] track probe: {MediaBridge.LastError}");
            }

            TracksChanged?.Invoke();
        }

        /// <summary>
        /// Switches the audio track. Unity's player can only control a small
        /// number of tracks and cannot decode AC-3/E-AC-3 at all, so anything
        /// beyond a single supported track goes through the ExoPlayer sidecar
        /// and its FFmpeg decoders.
        /// </summary>
        public void SelectAudioTrack(int ordinal)
        {
            if (ordinal < 0 || ordinal >= _audioTracks.Count)
                return;

            _selectedAudioOrdinal = ordinal;
            ApplyAudioSelection(ordinal);

            var track = _audioTracks[ordinal];
            SetStatus(_externalAudio
                ? $"Audio: {track.Label}  (direct DSP)"
                : $"Audio: {track.Label}");

            TracksChanged?.Invoke();
        }

        public void CycleAudioTrack()
        {
            if (_audioTracks.Count == 0)
                return;

            var next = (_selectedAudioOrdinal + 1) % _audioTracks.Count;
            SelectAudioTrack(next);
        }

        private void ApplyAudioSelection(int ordinal)
        {
            // One ExoPlayer renders picture and the selected audio track; the
            // ordinal comes from the same MediaExtractor probe as before.
            if (MediaVideoBridge.IsActive)
            {
                MediaVideoBridge.SelectAudio(ordinal);
                return;
            }

            var track = _audioTracks[ordinal];

            // Unity reports no decodable audio track for AC-3/E-AC-3. Use the
            // sidecar only for codecs Unity cannot decode (or an index it
            // cannot see), so AAC/MP3/Opus keep the spatial AudioSource, EQ
            // and reverb instead of being flattened to stereo by ExoPlayer.
            var useExternal = track.NeedsExternalAudio ||
                              ordinal >= _video.audioTrackCount ||
                              !_preparedWithUnityAudio;

            if (useExternal)
                StartExternalAudio(ordinal);
            else
                UseUnityAudio(ordinal);
        }

        private void UseUnityAudio(int ordinal)
        {
            StopExternalAudio();

            _externalAudio = false;
            _externalForAheadDelay = false;
            _audioFilter?.RequestDelayReset();

            try
            {
                _video.audioOutputMode = VideoAudioOutputMode.AudioSource;

                var wasPlaying = _video.isPlaying;

                if (wasPlaying)
                    _video.Pause();

                // EnableAudioTrack is only applied while stopped, and only a
                // controlled number of tracks can be on at once.
                for (ushort i = 0; i < _video.audioTrackCount; i++)
                    _video.EnableAudioTrack(i, i == ordinal);

                _video.SetTargetAudioSource(0, _audio);

                if (wasPlaying)
                    _video.Play();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[KuruPlayer] Unity audio track switch failed: {ex.Message}");
                StartExternalAudio(ordinal);
                return;
            }

            _audio.volume = AppState.MasterVolume;
            _trackError = string.Empty;
        }

        private void StartExternalAudio(int ordinal, bool forAheadDelay = false)
        {
            var selected = ordinal >= 0 && ordinal < _audioTracks.Count
                ? _audioTracks[ordinal]
                : null;

            Debug.Log($"[KuruPlayer] Media3 OpenAudio ordinal={ordinal} " +
                      $"mime={(selected == null ? string.Empty : selected.Mime)} " +
                      $"codec={(selected == null ? string.Empty : selected.CodecName)}" +
                      (forAheadDelay ? " (audio ahead offset)" : string.Empty));

            _externalAudio = true;
            _externalForAheadDelay = forAheadDelay;
            _externalAudioAge = 0f;
            _externalSyncTimer = 0f;

            // Unity must not try to decode the unsupported track at all, and
            // must not double-play a supported one. Track switches only apply
            // while the player is stopped, so pause around them.
            var wasPlaying = _video.isPlaying;

            if (wasPlaying)
                _video.Pause();

            _video.audioOutputMode = VideoAudioOutputMode.None;

            for (ushort i = 0; i < _video.audioTrackCount; i++)
                _video.EnableAudioTrack(i, false);

            if (wasPlaying)
                _video.Play();

            _audio.volume = 0f;
            _audioFilter?.RequestDelayReset();

            PushAudioDelay();
            MediaBridge.OpenAudio(CurrentPath, ordinal, AppState.MasterVolume);
            MediaBridge.SetAudioVolume(AppState.MasterVolume);

            // The sidecar bypasses Unity's AudioSource, so its EQ, reverb and
            // limiter must be applied by the Media3 audio processor instead.
            PushExternalDsp(true);

            if (_video.isPlaying)
                MediaBridge.PlayAudio();
        }

        /// <summary>
        /// Sends the audio-panel values to the Media3 PCM processor. Throttled:
        /// faders can change every frame, but the Java side only needs the
        /// latest values and JNI calls are not free.
        /// </summary>
        private void PushExternalDsp(bool force)
        {
            _externalDspTimer += Time.unscaledDeltaTime;

            if (!force && _externalDspTimer < 0.15f)
                return;

            _externalDspTimer = 0f;

            MediaBridge.SetAudioDsp(
                AppState.EqLow,
                AppState.EqMid,
                AppState.EqHigh,
                AppState.ReverbMode,
                AppState.ReverbMix,
                AppState.ReverbSub,
                AppState.ReverbBass,
                AppState.ReverbHigh,
                AppState.GainBoost);
        }

        private void StopExternalAudio()
        {
            MediaBridge.CloseAudio();
            _externalAudio = false;
            _externalForAheadDelay = false;
            _externalSyncTimer = 0f;

            if (_audio != null)
                _audio.volume = AppState.MasterVolume;
        }

        /// <summary>Keeps the sidecar audio clock locked to the picture.</summary>
        private void UpdateExternalAudio()
        {
            if (!_externalAudio || !_video.isPrepared)
                return;

            _externalAudioAge += Time.unscaledDeltaTime;

            // Decoder fallback: the Media3/FFmpeg sidecar is only mandatory for
            // codecs Unity cannot decode. If it errors, or never becomes ready,
            // and the selected track is one Unity can handle, switch back to
            // its own decoder instead of leaving the film silent with only a
            // log line.
            if (!_audioFallbackTried && _selectedAudioOrdinal >= 0 &&
                _selectedAudioOrdinal < _audioTracks.Count)
            {
                var sidecarError = MediaBridge.AudioError;
                var stalled = _externalAudioAge > 8f && !MediaBridge.AudioReady &&
                              !MediaBridge.AudioPlaying;

                if ((!string.IsNullOrEmpty(sidecarError) || stalled) && !MediaBridge.AudioPlaying)
                    TryAudioFallback(string.IsNullOrEmpty(sidecarError) ? "sidecar did not start" : sidecarError);
            }

            PushExternalDsp(false);

            if (!_video.isPlaying)
            {
                if (MediaBridge.AudioPlaying)
                    MediaBridge.PauseAudio();
            }
            else if (!_videoSeeking)
            {
                // Hold audio sync until Unity has actually produced clock
                // progress. Otherwise periodic drift correction repeatedly
                // seeks Media3 back to 0/current while Unity is still starting,
                // which sounds like repeated audio at the beginning.
                if (_video.time > 0.05f)
                    _externalSyncTimer += Time.unscaledDeltaTime;

                if (_externalSyncTimer >= 0.5f && _video.time > 0.05f)
                {
                    _externalSyncTimer = 0f;

                    var drift = MediaBridge.AudioPosition - _video.time;

                    // A looping clip wraps the picture to 0 while the sidecar
                    // is still at the old end; the big drift catches that and
                    // seeks the audio back in step. The same check recovers a
                    // sidecar that was paused at the end of a non-looping clip
                    // and is started again by the user.
                    if (Math.Abs(drift) > 0.40)
                        MediaBridge.SeekAudio(_video.time);
                }

                if (!MediaBridge.AudioPlaying)
                    MediaBridge.PlayAudio();
            }
            // While Unity seeks, Media3 remains in the state chosen by
            // StartVideoSeek; do not pause it and do not issue drift seeks.

            var error = MediaBridge.AudioError;

            if (!string.IsNullOrEmpty(error) && error != _trackError && !MediaBridge.AudioPlaying && !_audioFallbackTried)
            {
                _trackError = error;
                SetStatus($"Audio decoder: {error}");
            }
        }

        /// <summary>
        /// One attempt per file to recover sound when the external decoder
        /// fails. AC-3/E-AC-3/TrueHD/DTS can only be described, because Unity
        /// has no decoder for them; AAC/Opus/Vorbis move back to AudioSource.
        /// </summary>
        private void TryAudioFallback(string reason)
        {
            _audioFallbackTried = true;

            // Never second-guess working playback; only rescue silence.
            if (MediaBridge.AudioPlaying)
                return;

            if (_selectedAudioOrdinal < 0 || _selectedAudioOrdinal >= _audioTracks.Count)
                return;

            var track = _audioTracks[_selectedAudioOrdinal];

            if (track.NeedsExternalAudio)
            {
                // Unity cannot decode AC-3/E-AC-3/TrueHD/DTS; there is no
                // software fallback to offer. Leave the sidecar in place and
                // keep it quiet rather than flashing an error over a working
                // film; the message only matters if it is actually silent.
                var sidecarError = MediaBridge.AudioError;
                var bridgeState =
                    $"AudioReady={MediaBridge.AudioReady} AudioPlaying={MediaBridge.AudioPlaying} " +
                    $"AudioPosition={MediaBridge.AudioPosition:0.000} AudioDuration={MediaBridge.AudioDuration:0.000} " +
                    $"AudioError='{sidecarError}' LastError='{MediaBridge.LastError}' " +
                    $"Mime={track.Mime} Codec={track.CodecName} ExtractorIndex={track.ExtractorIndex} " +
                    $"Ordinal={track.Ordinal} NeedsExternal={track.NeedsExternalAudio}";

                Debug.LogWarning($"[KuruPlayer] sidecar issue ({reason}); " +
                                 $"{track.CodecName} has no Unity decoder; {bridgeState}");
                return;
            }

            _trackError = string.Empty;
            SetStatus($"Audio sidecar failed; using the player's decoder ({track.CodecName}).");
            Debug.LogWarning($"[KuruPlayer] external audio fallback: {reason}");

            UseUnityAudio(_selectedAudioOrdinal);
        }

        private void ApplyDebugTrackSelection()
        {
            if (StartupAudio >= 0 && StartupAudio < _audioTracks.Count)
                SelectAudioTrack(StartupAudio);
            if (StartupSubtitle >= 0 && StartupSubtitle < _subtitleTracks.Count)
                SelectSubtitle(StartupSubtitle);

            StartupAudio = -1;
            StartupSubtitle = -1;
        }

        /// <summary>-1 turns subtitles off, otherwise selects a track index.</summary>
        public void SelectSubtitle(int index)
        {
            if (index < 0 || index >= _subtitleTracks.Count)
            {
                _subtitleRequest++;

                if (_subtitleRoutine != null)
                {
                    StopCoroutine(_subtitleRoutine);
                    _subtitleRoutine = null;
                }

                _selectedSubtitle = -1;
                _activeSubtitle = null;
                _screen?.Subtitles?.Clear();
                _screen?.Pgs?.Clear();
                SetStatus("Subtitles: off");
                TracksChanged?.Invoke();
                return;
            }

            _selectedSubtitle = index;

            if (index >= _subtitleData.Count)
            {
                _activeSubtitle = null;
                _screen?.Pgs?.Clear();
                TracksChanged?.Invoke();
                return;
            }

            var data = _subtitleData[index];

            if (data.IsPgs)
            {
                if (_subtitleRoutine != null)
                    StopCoroutine(_subtitleRoutine);
                _activeSubtitle = null;
                _screen?.Subtitles?.Clear();
                _screen?.Pgs?.Clear();
                if (data.Pgs == null || data.Pgs.Count == 0)
                {
                    SetStatus("Reading subtitles...");
                    _subtitleRoutine = StartCoroutine(LoadPgsRoutine(index, data, _subtitleTracks[index]));
                }
                else
                {
                    _activeSubtitle = data;
                    SetStatus($"Subtitles: {data.Name}  (PGS bitmap)");
                }
                TracksChanged?.Invoke();
                return;
            }

            if (!data.External && (data.Cues == null || data.Cues.Count == 0))
            {
                // Extracting an embedded track from a multi-gigabyte MKV is a
                // full container scan. Doing it here froze the UI for seconds;
                // run it on a worker and apply the cues on the main thread.
                if (_subtitleRoutine != null)
                    StopCoroutine(_subtitleRoutine);

                _activeSubtitle = null;
                _screen?.Subtitles?.Clear();
                SetStatus("Reading subtitles...");
                _subtitleRoutine = StartCoroutine(LoadSubtitlesRoutine(index, data, _subtitleTracks[index]));
                TracksChanged?.Invoke();
                return;
            }

            _activeSubtitle = data;

            if (data.Cues == null || data.Cues.Count == 0)
            {
                SetStatus("Subtitles: no text cues in this track");
                _activeSubtitle = null;
                _screen?.Subtitles?.Clear();
            }
            else
            {
                SetStatus($"Subtitles: {data.Name}  ({data.Cues.Count} cues)");
            }

            TracksChanged?.Invoke();
        }

        private IEnumerator LoadSubtitlesRoutine(int index, SubtitleTrack data, MediaTrackInfo info)
        {
            var request = ++_subtitleRequest;
            var path = CurrentPath;
            var extractorIndex = info.ExtractorIndex;

            // Embedded text extraction walks the whole container through
            // MediaExtractor. On an HTTP / TorrServe / SMB / NFS / WebDAV
            // stream that reads the film in the background and competes with
            // the video stream, just like the old full-file PGS scan. Keep
            // network playback smooth; sidecar / media-server subtitles
            // (already parsed external cue lists) are untouched.
            if (!data.External && IsRemoteStreamPath(path))
            {
                Debug.LogWarning($"[KuruPlayer] embedded subtitle extraction skipped for network stream track={extractorIndex}");
                data.Cues = new List<SubtitleCue>();
                _activeSubtitle = null;
                _subtitleRoutine = null;
                SetStatus("Subtitles: use external SRT for network files");
                TracksChanged?.Invoke();
                yield break;
            }

            var task = System.Threading.Tasks.Task.Run(
                () => MediaBridge.ExtractEmbeddedSubtitles(path, extractorIndex));

            while (!task.IsCompleted)
                yield return null;

            _subtitleRoutine = null;

            // The user changed track or opened another file while we scanned.
            if (request != _subtitleRequest || _selectedSubtitle != index)
                yield break;

            List<SubtitleCue> cues = null;

            if (task.IsFaulted)
            {
                var error = task.Exception?.GetBaseException().Message ?? "unknown";
                Debug.LogWarning($"[KuruPlayer] subtitle extraction failed: {error}");
            }
            else
            {
                cues = task.Result;
            }

            data.Cues = cues ?? new List<SubtitleCue>();

            if (data.Cues.Count == 0)
            {
                SetStatus("Subtitles: no text cues in this track");
                _activeSubtitle = null;
                _screen?.Subtitles?.Clear();
            }
            else
            {
                _activeSubtitle = data;
                SetStatus($"Subtitles: {data.Name}  ({data.Cues.Count} cues)");
            }

            TracksChanged?.Invoke();
        }

        private IEnumerator LoadPgsRoutine(int index, SubtitleTrack data, MediaTrackInfo info)
        {
            var request = ++_subtitleRequest;
            var path = CurrentPath;
            var pid = info.SourcePid;
            var extractorIndex = info.ExtractorIndex;
            var tmp = Path.Combine(Application.persistentDataPath,
                "pgs_" + pid + "_" + DateTime.UtcNow.Ticks + ".bin");

            // MVC 3D ISO: the SSIF demuxer already reads every TS packet and
            // captures PGS records in the same pass. Stream those records
            // into the overlay instead of scanning another full copy of the
            // ISO (which stopped playback on TorrServe/multi-GB streams).
            if (MediaVideoBridge.IsMvcActive && pid > 0)
            {
                yield return LoadLiveMvcPgsRoutine(index, data, pid, request, tmp);
                yield break;
            }

            // A PGS extraction scans the whole transport stream. For a remote
            // 2D stream that means downloading the whole film again before
            // any cue appears, which made playback look frozen.
            if (pid > 0 && IsRemoteStreamPath(path))
            {
                Debug.LogWarning($"[KuruPlayer] PGS extract skipped for network stream pid={pid}");
                data.Pgs = new List<PgsDisplaySet>();
                _activeSubtitle = null;
                _subtitleRoutine = null;
                SetStatus("Subtitles: PGS on network needs 3D playback");
                TracksChanged?.Invoke();
                yield break;
            }

            List<PgsDisplaySet> sets = null;
            string error = null;
            bool ok = false;
            long bytes = 0L;
            var thread = new System.Threading.Thread(() =>
            {
                var attached = false;
                try
                {
                    // JNI calls from a fresh worker need an explicit attach.
                    attached = AndroidJNI.AttachCurrentThread() == 0;
                    if (pid > 0)
                    {
                        ok = MediaBridge.ExtractPgs(path, pid, tmp);
                    }
                    else if (File.Exists(path) && MatroskaMedia.LooksLikeMatroska(path))
                    {
                        // Matroska PGS track: read blocks directly in managed code.
                        ok = MatroskaMedia.ExtractPgsRecords(path, extractorIndex, tmp);
                    }
                    bytes = File.Exists(tmp) ? new FileInfo(tmp).Length : 0L;
                    if (ok)
                        sets = PgsSubtitleParser.ParseFile(tmp);
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                    if (attached)
                    {
                        try { AndroidJNI.DetachCurrentThread(); } catch { }
                    }
                }
            })
            { IsBackground = true, Name = "KuruPgsSubtitle" };
            thread.Start();

            while (thread.IsAlive)
                yield return null;

            _subtitleRoutine = null;

            if (request != _subtitleRequest || _selectedSubtitle != index)
                yield break;

            Debug.Log($"[KuruPlayer] PGS extract pid={pid} ok={ok} bytes={bytes} sets={(sets == null ? 0 : sets.Count)}" +
                      (string.IsNullOrEmpty(error) ? string.Empty : " error=" + error));
            data.Pgs = sets ?? new List<PgsDisplaySet>();
            Debug.Log($"[KuruPlayer] PGS track={index} pid={pid} sets={data.Pgs.Count}" +
                      (data.Pgs.Count > 0
                          ? $" first={data.Pgs[0].Width}x{data.Pgs[0].Height} objects={data.Pgs[0].Objects.Count} t={data.Pgs[0].Start:F2}"
                          : string.Empty));

            if (data.Pgs.Count == 0)
            {
                SetStatus("Subtitles: no PGS cues in this track");
                _activeSubtitle = null;
                _screen?.Pgs?.Clear();
            }
            else
            {
                _activeSubtitle = data;
                SetStatus($"Subtitles: {data.Name}  ({data.Pgs.Count} PGS cues)");
            }

            TracksChanged?.Invoke();
        }

        private static bool IsRemoteStreamPath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;
            return path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                   path.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                   path.StartsWith("smb://", StringComparison.OrdinalIgnoreCase) ||
                   path.StartsWith("nfs://", StringComparison.OrdinalIgnoreCase) ||
                   path.StartsWith("webdav://", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Live PGS overlay for MVC ISO playback: the demuxer captures PGS
        /// packets while decoding video, this coroutine appends them to a
        /// scratch record file and refreshes the display-set list as new
        /// subtitles arrive. No second full-file scan and no stall.
        /// </summary>
        private IEnumerator LoadLiveMvcPgsRoutine(int index, SubtitleTrack data, int pid,
                                                  int request, string tmp)
        {
            data.Pgs = new List<PgsDisplaySet>();
            _activeSubtitle = data;
            SetStatus($"Subtitles: {data.Name}  (PGS 3D)");
            TracksChanged?.Invoke();

            FileStream writer = null;
            long lastSize = -1L;
            var parseTimer = 0f;

            try
            {
                writer = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.Read);
                while (request == _subtitleRequest && _selectedSubtitle == index &&
                       MediaVideoBridge.IsMvcActive)
                {
                    var chunk = MediaVideoBridge.TakeMvcPgsRecords();
                    if (chunk != null && chunk.Length > 0)
                    {
                        writer.Write(chunk, 0, chunk.Length);
                        writer.Flush();
                    }

                    parseTimer -= Time.unscaledDeltaTime;
                    if (parseTimer <= 0f)
                    {
                        parseTimer = 0.2f;
                        if (writer.Length != lastSize)
                        {
                            lastSize = writer.Length;
                            var sets = PgsSubtitleParser.ParseFile(tmp, true);
                            if (sets != null && sets.Count > 0)
                                data.Pgs = sets;
                        }
                    }

                    yield return null;
                }
            }
            finally
            {
                if (writer != null)
                {
                    try { writer.Dispose(); } catch { }
                }

                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }

                // Interrupted by a track change/off: the live list is only
                // partial, so selecting this track again must restart the
                // live capture instead of reusing the stale fragment.
                if (_selectedSubtitle != index)
                    data.Pgs = new List<PgsDisplaySet>();

                if (request == _subtitleRequest)
                {
                    _subtitleRoutine = null;
                    if (_selectedSubtitle == index)
                        Debug.Log($"[KuruPlayer] PGS live pid={pid} sets={(data.Pgs == null ? 0 : data.Pgs.Count)}");
                }
            }
        }

        public void CycleSubtitle()
        {
            if (_subtitleTracks.Count == 0)
                return;

            var next = _selectedSubtitle + 1;

            if (next >= _subtitleTracks.Count)
                next = -1;

            SelectSubtitle(next);
        }

        /// <summary>
        /// Manually attaches a local .srt/.vtt/.ass/.ssa file to the current
        /// video. The new track is appended, selected immediately and shown in
        /// the Tracks wing like any embedded or sidecar subtitle.
        /// </summary>
        public bool LoadExternalSubtitle(string path, out string error)
        {
            error = string.Empty;

            if (string.IsNullOrEmpty(CurrentPath))
            {
                error = "Open a video first.";
                return false;
            }

            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                error = "Subtitle file not found.";
                return false;
            }

            if (!SubtitleParser.IsSupportedPath(path))
            {
                error = "Unsupported subtitle format. Use .srt, .vtt, .ass, .ssa or VobSub .idx/.sub.";
                return false;
            }

            string fullPath;

            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch
            {
                error = "Invalid subtitle path.";
                return false;
            }

            for (var i = 0; i < _subtitleData.Count && i < _subtitleTracks.Count; i++)
            {
                var existing = _subtitleData[i];
                if (existing == null || !existing.External)
                    continue;

                if (!string.Equals(existing.ExternalPath, path, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(existing.ExternalPath, fullPath, StringComparison.OrdinalIgnoreCase))
                    continue;

                SelectSubtitle(i);
                return true;
            }

            // VobSub (.idx + .sub): bitmap subtitles decoded into the shared
            // PGS display-set list. Add every language section; select the
            // default (first) one below.
            var vobPath = fullPath;
            if (string.Equals(Path.GetExtension(vobPath), ".sub", StringComparison.OrdinalIgnoreCase))
            {
                var idxCandidate = Path.ChangeExtension(vobPath, ".idx");
                if (File.Exists(idxCandidate))
                    vobPath = idxCandidate;
            }

            if (VobSubParser.IsIndexPath(vobPath))
            {
                List<VobSubTrack> vobTracks;
                try
                {
                    vobTracks = VobSubParser.ParseFile(vobPath);
                }
                catch (Exception ex)
                {
                    error = "Could not read VobSub file: " + ex.Message;
                    return false;
                }

                if (vobTracks == null || vobTracks.Count == 0)
                {
                    error = "No subtitle bitmaps found in this VobSub .idx/.sub pair.";
                    return false;
                }

                var firstIndex = -1;
                foreach (var vob in vobTracks)
                {
                    if (vob == null || vob.Sets == null || vob.Sets.Count == 0)
                        continue;

                    var vobName = string.IsNullOrEmpty(vob.Name) ? Path.GetFileName(vobPath) : vob.Name;
                    var vobInfo = new MediaTrackInfo
                    {
                        IsAudio = false,
                        Ordinal = _subtitleTracks.Count,
                        External = true,
                        ExternalPath = vobPath,
                        Title = vobName,
                        Mime = "subtitle/vobsub"
                    };
                    var vobTrack = new SubtitleTrack
                    {
                        Name = vobName,
                        Source = "file",
                        External = true,
                        ExternalPath = vobPath,
                        IsPgs = true,
                        Pgs = vob.Sets
                    };
                    _subtitleTracks.Add(vobInfo);
                    _subtitleData.Add(vobTrack);
                    _manualSubtitles.Add(vobTrack);
                    if (firstIndex < 0)
                        firstIndex = _subtitleTracks.Count - 1;
                }

                if (firstIndex < 0)
                {
                    error = "No subtitle bitmaps found in this VobSub .idx/.sub pair.";
                    return false;
                }

                Debug.Log($"[KuruPlayer] external VobSub loaded: {Path.GetFileName(vobPath)} " +
                          $"tracks={vobTracks.Count} first={firstIndex}");
                SelectSubtitle(firstIndex);
                return true;
            }

            List<SubtitleCue> cues;

            try
            {
                cues = SubtitleParser.ParseFile(fullPath);
            }
            catch (Exception ex)
            {
                error = "Could not read subtitle file: " + ex.Message;
                return false;
            }

            if (cues == null || cues.Count == 0)
            {
                error = "No text cues found in this subtitle file.";
                return false;
            }

            var name = Path.GetFileName(fullPath);
            var info = new MediaTrackInfo
            {
                IsAudio = false,
                Ordinal = _subtitleTracks.Count,
                External = true,
                ExternalPath = fullPath,
                Title = name
            };
            var track = new SubtitleTrack
            {
                Name = name,
                Source = "file",
                External = true,
                ExternalPath = fullPath,
                Cues = cues
            };

            _subtitleTracks.Add(info);
            _subtitleData.Add(track);
            _manualSubtitles.Add(track);

            var index = _subtitleTracks.Count - 1;
            Debug.Log($"[KuruPlayer] external subtitle loaded: {name} ({cues.Count} cues) track={index}");
            SelectSubtitle(index);
            return true;
        }

        /// <summary>
        /// Returns the cues of the currently selected text subtitle track
        /// (embedded, sidecar or external). False for PGS/VobSub or when no
        /// text track is loaded yet. Used to translate existing subtitles.
        /// </summary>
        public bool TryGetActiveSubtitleText(out List<SubtitleCue> cues, out string name,
            out string language, out bool generated)
        {
            cues = null;
            name = string.Empty;
            language = string.Empty;
            generated = false;
            if (_activeSubtitle == null || _activeSubtitle.IsPgs)
                return false;
            if (_activeSubtitle.Cues == null || _activeSubtitle.Cues.Count == 0)
                return false;
            generated = _activeSubtitle.Source == "auto";
            if (_selectedSubtitle >= 0 && _selectedSubtitle < _subtitleTracks.Count)
            {
                var info = _subtitleTracks[_selectedSubtitle];
                if (info != null)
                {
                    name = string.IsNullOrEmpty(info.Title) ? _activeSubtitle.Name : info.Title;
                    language = info.Language ?? string.Empty;
                }
            }
            if (string.IsNullOrEmpty(name))
                name = _activeSubtitle.Name ?? string.Empty;
            if (string.IsNullOrEmpty(name))
                name = "Subtitle";
            cues = _activeSubtitle.Cues;
            return true;
        }

        public bool HasActiveTextSubtitle
        {
            get
            {
                return _activeSubtitle != null && !_activeSubtitle.IsPgs &&
                       _activeSubtitle.Cues != null && _activeSubtitle.Cues.Count > 0;
            }
        }

        /// <summary>
        /// Registers a generated (auto / auto-translated) subtitle track and
        /// makes it the active subtitle. Previous generated tracks are replaced;
        /// real embedded/external tracks are untouched.
        /// </summary>
        public bool ShowGeneratedSubtitleTrack(string name, List<SubtitleCue> cues, bool select = true)
        {
            if (cues == null || cues.Count == 0)
                return false;

            var hadAutoTrack = false;
            var autoWasSelected = false;
            for (var i = _subtitleTracks.Count - 1; i >= 0; i--)
            {
                if (i >= _subtitleData.Count)
                    continue;
                var data = _subtitleData[i];
                var isAuto = data != null && (data.Source == "auto" ||
                    (!string.IsNullOrEmpty(data.ExternalPath) &&
                     data.ExternalPath.StartsWith("auto://", StringComparison.Ordinal)));
                if (!isAuto)
                    continue;
                hadAutoTrack = true;
                if (_selectedSubtitle == i || ReferenceEquals(_activeSubtitle, data))
                    autoWasSelected = true;
                _subtitleTracks.RemoveAt(i);
                _subtitleData.RemoveAt(i);
                if (_selectedSubtitle == i)
                    _selectedSubtitle = -1;
                else if (_selectedSubtitle > i)
                    _selectedSubtitle--;
            }
            if (autoWasSelected)
            {
                _activeSubtitle = null;
                _screen?.Subtitles?.Clear();
            }

            var title = string.IsNullOrEmpty(name) ? "Auto subtitles" : name;
            var info = new MediaTrackInfo
            {
                IsAudio = false,
                Ordinal = _subtitleTracks.Count,
                External = true,
                ExternalPath = "auto://" + title,
                Title = title,
                Mime = "subtitle/auto"
            };
            var track = new SubtitleTrack
            {
                Name = title,
                Source = "auto",
                External = true,
                ExternalPath = "auto://" + title,
                Cues = cues
            };
            _subtitleTracks.Add(info);
            _subtitleData.Add(track);
            var shouldSelect = select || (hadAutoTrack && autoWasSelected);
            if (shouldSelect)
                SelectSubtitle(_subtitleTracks.Count - 1);
            Debug.Log($"[KuruPlayer] generated subtitle track '{title}' ({cues.Count} cues)");
            return true;
        }

        private void UpdateSubtitles()
        {
            if (_screen == null)
                return;

            // Positive delay shifts the lookup forward in time, so each cue
            // appears earlier by the requested number of seconds (subtitles
            // run ahead of the picture); negative values make them lag behind.
            // Both text and PGS tracks follow the same clock.
            var subtitleTime = CurrentTime + AppState.SubtitleDelay;

            if (_activeSubtitle != null && _activeSubtitle.IsPgs)
            {
                _screen.Subtitles?.Clear();
                if (_screen.Pgs != null)
                {
                    var set = PgsSubtitleParser.ActiveAt(_activeSubtitle.Pgs, subtitleTime);
                    if (set != null && set.Objects.Count > 0)
                        _screen.Pgs.Show(set);
                    else
                        _screen.Pgs.Clear();
                }
                return;
            }

            _screen.Pgs?.Clear();

            if (_screen.Subtitles == null)
                return;

            if (_activeSubtitle == null || _activeSubtitle.Cues == null)
            {
                _screen.Subtitles.Clear();
                return;
            }

            var text = SubtitleParser.TextAt(_activeSubtitle.Cues, subtitleTime);
            _screen.Subtitles.Show(text);
        }

        /// <summary>Replay the current file from the beginning.</summary>
        public void Restart()
        {
            if (!string.IsNullOrEmpty(CurrentPath))
                PlayFile(CurrentPath);
        }

        public void TogglePlay()
        {
            if (!IsPrepared)
                return;

            if (MediaVideoBridge.IsActive)
            {
                if (_finished)
                {
                    _finished = false;
                    _autoPlay = true;
                    MediaVideoBridge.Seek(0);
                    MediaVideoBridge.Play();
                    SetStatus($"Playing: {CurrentName}");
                    return;
                }

                if (MediaVideoBridge.Playing)
                {
                    _autoPlay = false;
                    MediaVideoBridge.Pause();
                    SaveProgress(true);
                    SetStatus($"Paused: {CurrentName}");
                }
                else
                {
                    _autoPlay = true;
                    MediaVideoBridge.Play();
                    SetStatus($"Playing: {CurrentName}");
                }

                return;
            }

            var currentTime = CurrentTime;

            // After a finished clip the play button starts it over instead of
            // sitting at the last frame.
            if (_finished)
            {
                _finished = false;
                _autoPlay = true;

                if (_audioOnly)
                {
                    MediaBridge.SeekAudio(0);
                    MediaBridge.PlayAudio();
                }
                else if (_video != null)
                {
                    _video.time = 0;
                    _video.Play();

                    if (_externalAudio)
                    {
                        MediaBridge.SeekAudio(0);
                        MediaBridge.PlayAudio();
                    }
                }

                SetStatus($"Playing: {CurrentName}");
                return;
            }

            if (IsPlaying)
            {
                _autoPlay = false;

                if (!_audioOnly && _video != null)
                    _video.Pause();

                MediaBridge.PauseAudio();
                SaveProgress(true);
                SetStatus($"Paused: {CurrentName}");
            }
            else
            {
                _autoPlay = true;

                if (_audioOnly)
                    MediaBridge.PlayAudio();
                else if (_video != null)
                {
                    _video.Play();

                    if (_externalAudio)
                    {
                        MediaBridge.SeekAudio(currentTime);
                        MediaBridge.PlayAudio();
                    }
                }

                SetStatus($"Playing: {CurrentName}");
            }
        }

        /// <summary>
        /// Stops the video and releases its texture. Used when a still image
        /// takes over the screen, so the paused frame cannot reappear and the
        /// transport buttons have nothing to resume.
        /// </summary>
        public void StopPlayback()
        {
            if (_loadRoutine != null)
            {
                StopCoroutine(_loadRoutine);
                _loadRoutine = null;
            }

            _autoPlay = false;
            _finished = false;
            _audioOnly = false;
            _audioOnlyPrepared = false;
            _videoSeeking = false;
            _restartOnSeek = false;
            _hasPendingSeek = false;

            MediaVideoBridge.Close();

            if (_video != null)
            {
                try { _video.Stop(); }
                catch { /* already released */ }
            }

            MediaBridge.CloseAudio();
            ReleaseTexture();

            CurrentPath = null;
            _progressKey = null;
            _pendingTracks = null;
            AppState.ClearVideoSourceResolution();
            SetStatus("Ready");
        }

        /// <summary>Update path for sound-only files playing on Media3.</summary>
        private void UpdateAudioOnly()
        {
            PushExternalDsp(false);
            PushSpatial();      // sound-from-picture also for audio-only clips
            PushHeadOrientation();
            SaveProgress(false);

            var audioError = MediaBridge.AudioError;

            if (!string.IsNullOrEmpty(audioError))
            {
                if (!_prepareFailed || _videoFailure != audioError)
                    SetStatus($"Cannot play {CurrentName}: {audioError}");

                _prepareFailed = true;
                _audioOnlyPrepared = false;
                _autoPlay = false;
                _videoFailure = audioError;
                return;
            }

            if (!MediaBridge.AudioEnded || _finished)
                return;

            if (AppState.LoopEnabled)
            {
                MediaBridge.SeekAudio(0);
                MediaBridge.PlayAudio();
                return;
            }

            // Auto-next uses the same folder order as ordinary films and
            // images; it is never triggered for a user-paused track.
            if (AppState.AutoNextEnabled)
            {
                var next = NextPathProvider != null ? NextPathProvider(CurrentPath) : null;

                if (!string.IsNullOrEmpty(next) &&
                    !string.Equals(next, CurrentPath, StringComparison.OrdinalIgnoreCase))
                {
                    Debug.Log($"[KuruPlayer] auto-next {CurrentName} -> {Path.GetFileName(next)}");
                    PlayFileExternal(next);
                    return;
                }
            }

            _finished = true;
            _autoPlay = false;
            MediaBridge.PauseAudio();
            SetStatus($"Finished: {CurrentName}");
        }

        /// <summary>Pause from outside the transport row, e.g. the thermal fuse.</summary>
        public void Pause()
        {
            if (!IsPrepared || !IsPlaying)
                return;

            if (MediaVideoBridge.IsActive)
            {
                _autoPlay = false;
                MediaVideoBridge.Pause();
                SaveProgress(true);
                SetStatus($"Paused: {CurrentName}");
                return;
            }

            _autoPlay = false;

            if (!_audioOnly && _video != null)
                _video.Pause();

            MediaBridge.PauseAudio();
            SaveProgress(true);
            SetStatus($"Paused: {CurrentName}");
        }

        public void SeekRelative(double seconds)
        {
            if (!IsPrepared)
                return;

            var duration = Duration;
            var current = CurrentTime;
            var upper = duration > 0.1 ? Math.Max(0.0, duration - 0.1) : double.MaxValue;
            var next = Math.Max(0.0, Math.Min(upper, current + seconds));

            SeekToRaw(next);
        }

        /// <summary>Jump to an absolute position, used by the seek bar.</summary>
        public void SeekTo(double seconds)
        {
            if (!IsPrepared)
                return;

            var duration = Duration;
            var upper = duration > 0.1 ? Math.Max(0.0, duration - 0.1) : double.MaxValue;
            var next = Math.Max(0.0, Math.Min(upper, seconds));

            SeekToRaw(next);
        }

        private void SeekToRaw(double next)
        {
            if (MediaVideoBridge.IsActive)
            {
                // ExoPlayer seeks by range on the vault HTTP stream; no decoder
                // restart and no black frame.
                MediaVideoBridge.Seek(next);
                _finished = false;
                _videoSeeking = false;
                _restartOnSeek = false;
                _hasPendingSeek = false;
                _externalSyncTimer = 0f;
                return;
            }

            var current = _video != null ? _video.time : 0.0;
            var isPrepared = _video != null && _video.isPrepared;
            var canSetTime = _video != null && _video.canSetTime;

            Debug.Log($"[KuruPlayer] seek request target={next:0.000} current={current:0.000} " +
                      $"externalAudio={_externalAudio} prepared={isPrepared} canSetTime={canSetTime} " +
                      $"playing={(_video != null && _video.isPlaying)} seeking={_videoSeeking}");

            if (_audioOnly)
            {
                MediaBridge.SeekAudio(next);
                _externalSyncTimer = 0f;
                return;
            }

            if (_video == null || !isPrepared || !canSetTime)
                return;

            if (_videoSeeking)
            {
                // Android HEVC can hang/crash when another _video.time seek is
                // issued before seekCompleted. Keep only the newest request;
                // coalescing avoids seek storms from a slider.
                _pendingSeekTarget = next;
                _hasPendingSeek = true;
                return;
            }

            if (IsStreamingUrl(_video.url))
            {
                StartVideoSeek(next);
                return;
            }

            // Local file: Unity can seek in place. Reopening it (the vault
            // workaround) added a black frame and a visible stall, which is
            // what made local seeking feel slower than it used to be.
            var wasPlayingLocal = _video.isPlaying;
            _videoSeeking = true;
            _restartOnSeek = false;
            _videoSeekStartedAt = Time.realtimeSinceStartup;
            _hasPendingSeek = false;

            Debug.Log($"[KuruPlayer] local seek time={next:0.000} playing={wasPlayingLocal}");
            _video.time = next;

            if (_externalAudio)
            {
                MediaBridge.SeekAudio(next);

                if (wasPlayingLocal)
                    MediaBridge.PlayAudio();
            }

            _externalSyncTimer = 0f;
        }

        private static bool IsStreamingUrl(string url)
        {
            return !string.IsNullOrEmpty(url) &&
                   (url.StartsWith("http://", System.StringComparison.OrdinalIgnoreCase) ||
                    url.StartsWith("https://", System.StringComparison.OrdinalIgnoreCase));
        }

        private void StartVideoSeek(double next)
        {
            _videoSeeking = true;
            _restartOnSeek = true;
            _videoSeekStartedAt = Time.realtimeSinceStartup;
            _hasPendingSeek = false;
            StartCoroutine(RestartOnSeekRoutine(next));
        }

        /// <summary>
        /// Re-prepare a clean stream, then seek on a freshly opened player.
        /// Unity Android's in-place HEVC seek can emit seekCompleted at old
        /// time; reopening only after an already failed seek leaves no state
        /// to corrupt. RenderTexture is preserved.
        /// </summary>
        private IEnumerator RestartOnSeekRoutine(double next)
        {
            var wasPlaying = _video.isPlaying;
            var sourceUrl = _video.url ?? string.Empty;

            _video.Pause();

            if (_externalAudio)
                MediaBridge.PauseAudio();

            if (string.IsNullOrEmpty(sourceUrl))
            {
                _videoSeeking = false;
                _restartOnSeek = false;
                _hasPendingSeek = false;
                _externalSyncTimer = 0f;
                yield break;
            }

            _video.Stop();
            // Keep _video.targetTexture alive; only the native source restarts.
            _video.url = string.Empty;

            yield return null;

            if (!_videoSeeking)
                yield break;

            _video.source = VideoSource.Url;
            _video.url = AddRestartQuery(sourceUrl);
            _prepareFailed = false;
            _videoFailure = string.Empty;

            _video.Prepare();

            var timeout = 20f;

            while (!_video.isPrepared && !_prepareFailed && timeout > 0f)
            {
                timeout -= Time.unscaledDeltaTime;
                yield return null;
            }

            if (!_videoSeeking)
                yield break;

            if (_video.isPrepared)
            {
                // Re-prepare phase is over. Re-arm the independent seek
                // timeout while waiting for _video.seekCompleted.
                _videoSeekStartedAt = Time.realtimeSinceStartup;
                _restartOnSeek = false;

                var requested = Math.Max(0.0, next);

                // Let the freshly prepared player publish its first frame
                // before touching the time; seeking in the same frame as
                // prepareCompleted was unreliable on this device.
                yield return null;

                if (!_videoSeeking)
                    yield break;

                // Back to time-based seeking. Unity's frame seek is a stepping
                // API and can reject arbitrary indices; it did not help on the
                // HEVC restarted stream either.
                Debug.Log($"[KuruPlayer] restart-on-seek _video.time requested={requested:0.000}s " +
                          $"frameRate={_video.frameRate:0.000} frameCount={_video.frameCount}");
                _video.time = requested;

                if (wasPlaying)
                    _video.Play();

                if (_externalAudio)
                {
                    MediaBridge.SeekAudio(Math.Max(0.0, next));

                    if (wasPlaying)
                        MediaBridge.PlayAudio();
                }

                _externalSyncTimer = 0f;
            }
            else
            {
                _restartOnSeek = false;
                _videoSeeking = false;
                _hasPendingSeek = false;
                _externalSyncTimer = 0f;
                Debug.LogWarning($"[KuruPlayer] restart-on-seek re-prepare failed: {_videoFailure}");
            }
        }

        private static string AddRestartQuery(string url)
        {
            if (string.IsNullOrEmpty(url))
                return url;

            // The query only exists to defeat the vault stream's caching. A
            // local file is passed as a plain path ("/sdcard/..."), so appending
            // "?restart=" turns it into a nonexistent filename and makes every
            // local seek fail with "Video error".
            var isHttp = url.StartsWith("http://", System.StringComparison.OrdinalIgnoreCase) ||
                         url.StartsWith("https://", System.StringComparison.OrdinalIgnoreCase);

            if (!isHttp)
                return url;

            var separator = url.Contains("?") ? "&" : "?";
            return url + separator + "restart=" + Guid.NewGuid().ToString("N");
        }

        private void OnSeekCompleted(UnityEngine.Video.VideoPlayer source)
        {
            _videoSeeking = false;
            _restartOnSeek = false;
            _externalSyncTimer = 0f;
            _audioFilter?.RequestDelayReset();
            Debug.Log($"[KuruPlayer] seekCompleted time={source.time:0.000} " +
                      $"clockTime={source.clockTime:0.000} frame={source.frame} frameCount={source.frameCount}");

            if (!_hasPendingSeek)
                return;

            var pending = _pendingSeekTarget;
            _hasPendingSeek = false;
            SeekToRaw(pending);
        }

        public void SetVolume(float volume)
        {
            var clamped = Mathf.Clamp01(volume);

            if (_audio != null)
                _audio.volume = clamped;

            MediaBridge.SetAudioVolume(clamped);
            MediaVideoBridge.SetVolume(clamped);
        }

        /// <summary>
        /// Playback rate. Media3 keeps the pitch (Sonic time-stretch), which is
        /// the behaviour expected from YouTube-style speed control. The Unity
        /// fallback can only change the video rate.
        /// </summary>
        public void ApplySpeed(float speed)
        {
            var clamped = Mathf.Clamp(speed, 0.25f, 4f);

            if (_audioOnly)
            {
                MediaBridge.SetSpeed(clamped);   // ExoPlayer audio-only sidecar
                return;
            }

            if (MediaVideoBridge.IsActive)
            {
                MediaVideoBridge.SetSpeed(clamped);
                return;
            }

            if (_video != null)
                _video.playbackSpeed = clamped;
        }

        private void ReleaseTexture()
        {
            // Stop the native blit before the RenderTexture name is recycled:
            // a stale destination would keep drawing into a texture Unity may
            // hand out again.
            MediaVideoBridge.ClearDestination();

            if (VideoTexture != null)
            {
                if (RenderTexture.active == VideoTexture)
                    RenderTexture.active = null;

                VideoTexture.Release();
                Destroy(VideoTexture);
                VideoTexture = null;
                TextureChanged?.Invoke(null);
            }

            if (_video != null)
                _video.targetTexture = null;
        }

        /// <summary>
        /// Remembers the position of long films only. Every five seconds the
        /// value is kept in memory; pausing or leaving flushes it to disk.
        /// </summary>
        private void SaveProgress(bool flush)
        {
            if (string.IsNullOrEmpty(CurrentPath) || !IsPrepared)
                return;

            var duration = Duration;

            if (duration < 600.0)
                return;

            _resumeTimer += Time.unscaledDeltaTime;

            if (!flush && _resumeTimer < 5f)
                return;

            _resumeTimer = 0f;
            var key = !string.IsNullOrEmpty(_progressKey) ? _progressKey : CurrentPath;

            // Local files keep their full path for "Continue"; old builds
            // stored progress under that full path, so it is removed once the
            // name + size entry replaces it.
            var isLocalFile = false;
            try { isLocalFile = File.Exists(CurrentPath); } catch { }
            var lastWatched = isLocalFile ? CurrentPath : key;
            var legacyPath = isLocalFile ? CurrentPath : null;
            AppState.SetProgress(key, CurrentTime, duration, flush, lastWatched, legacyPath);
        }

        private void OnDestroy()
        {
            SaveProgress(true);

            if (_video != null)
            {
                try
                {
                    _video.Pause();
                    _video.Stop();
                    _video.targetTexture = null;
                    _video.url = string.Empty;
                }
                catch
                {
                    // Native player may already be torn down.
                }
            }

            if (_audio != null)
            {
                _audio.Stop();
                _audio.volume = 0f;
            }

            MediaVideoBridge.Close();
            StopExternalAudio();
            ReleaseTexture();
        }

        private void SetStatus(string value)
        {
            StatusMessage = value;
            StatusChanged?.Invoke(value);
            Debug.Log($"[KuruPlayer] {value}");
        }

        private static string ToUrl(string path)
        {
            if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("jar:", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            {
                return path;
            }

            // Unity's Android extractor cannot translate a percent-encoded
            // file:// URI back to a path, so "Grimes - Kill V. Maim.mp4" fails
            // with "VideoPlayer cannot play url" when it is escaped to
            // "%20". A plain absolute path is passed through untouched.
            return path;
        }
    }
}
