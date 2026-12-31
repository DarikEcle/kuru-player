using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace KuruPlayer
{
    /// <summary>
    /// C# side of the Media3 / ExoPlayer video pipeline.
    ///
    /// ExoPlayer decodes into a SurfaceTexture created by libambient_oes.so on
    /// Unity's GL render thread; the plugin then blits that external texture
    /// into a Unity RenderTexture when Tick() issues the plugin event. Only
    /// the OpenGL ES backend can share a SurfaceTexture with Unity, so the
    /// bridge reports unavailable on Vulkan and VideoPlayerController keeps
    /// its original Unity VideoPlayer path as a fallback.
    /// </summary>
    public static class MediaVideoBridge
    {
        public static bool IsAvailable { get; private set; }
        public static string LastError { get; private set; } = string.Empty;

        public static bool IsActive { get; private set; }
        public static bool IsMvcActive { get; private set; }
        /// <summary>Software multi-layer HEVC engine owns the picture.</summary>
        public static bool IsLayerActive { get; private set; }
        /// <summary>0 none, 1 HEVC alpha layer, 2 MV-HEVC software stereo (packed SBS).</summary>
        public static int LayerMode { get; private set; }
        /// <summary>True when the layer engine decoded a real alpha plane.</summary>
        public static bool LayerHasAlpha { get; private set; }
        /// <summary>0 none, 1 HEVC alpha-layer stream, 2 MV-HEVC stream (works for remote sources too).</summary>
        public static int HevcStreamKind { get; private set; }

        public static int VideoWidth { get; private set; }
        public static int VideoHeight { get; private set; }
        public static int RenderWidth { get; private set; }
        public static int RenderHeight { get; private set; }
        public static double Duration { get; private set; }
        public static double Position { get; private set; }
        public static bool Prepared { get; private set; }
        public static bool Playing { get; private set; }
        public static bool Ended { get; private set; }
        public static bool HasVideo { get; private set; }
        /// <summary>Monotonic decoded-frame counter from AmbientMediaVideo.
        /// -1 when the Java bridge has not been opened yet.</summary>
        public static long FrameCount { get; private set; } = -1;
        public static string PlaybackError => _javaError;

        private static AndroidJavaClass _cls;
        private static IntPtr _blitPointer;
        private static IntPtr _mvcBlitPointer;
        private static IntPtr _layerBlitPointer;
        private static bool _initialized;
        private static bool _initTried;
        private static bool _surfaceReady;
        private static int _destination;
        private static int _colorMode;
        private static RenderTexture _target;
        private static float _pollTimer;
        private static float _blitTimer;
        private static string _javaError = string.Empty;
        private static string _isoTitlePath = "";
        private static int _isoTitleIndex = -1;

        [DllImport("ambient_oes")]
        private static extern void AmbientOes_Init(long javaVm, long mediaClass);

        [DllImport("ambient_oes")]
        private static extern void AmbientOes_SetDestination(int texture, int width, int height);

        [DllImport("ambient_oes")]
        private static extern void AmbientOes_SetFlip([MarshalAs(UnmanagedType.I1)] bool flip);

        [DllImport("ambient_oes")]
        private static extern void AmbientOes_SetColor(int mode);

        [DllImport("ambient_oes")]
        private static extern void AmbientOes_RequestSurfaceReset();

        [DllImport("ambient_oes")]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool AmbientOes_HasSurface();

        [DllImport("ambient_oes")]
        private static extern IntPtr AmbientOes_BlitPointer();

        [DllImport("ambient_mvc")]
        private static extern void AmbientMvc_SetDestination(int texture, int width, int height);

        [DllImport("ambient_mvc")]
        private static extern IntPtr AmbientMvc_BlitPointer();

        [DllImport("ambient_hevc")]
        private static extern void AmbientHevc_SetDestination(int texture, int width, int height);

        [DllImport("ambient_hevc")]
        private static extern IntPtr AmbientHevc_BlitPointer();

        public static bool Initialize()
        {
            if (_initialized)
                return true;

            if (_initTried)
                return false;

            _initTried = true;

            if (Application.platform != RuntimePlatform.Android || Application.isEditor)
                return false;

            // SurfaceTexture is GL_TEXTURE_EXTERNAL_OES. Unity exposes the GL
            // texture name only under the GLES backend.
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.OpenGLES3)
            {
                LastError = "Media3 video needs OpenGL ES 3";
                Debug.LogWarning($"[KuruPlayer] {LastError} (running {SystemInfo.graphicsDeviceType})");
                return false;
            }

            try
            {
                _cls = new AndroidJavaClass("AmbientMediaVideo");
                var vm = AndroidJNI.GetJavaVM();
                var clazz = _cls.GetRawClass();

                if (vm == IntPtr.Zero || clazz == IntPtr.Zero)
                {
                    LastError = "JNI VM/class unavailable";
                    return false;
                }

                AmbientOes_Init(vm.ToInt64(), clazz.ToInt64());

                _blitPointer = AmbientOes_BlitPointer();
                _mvcBlitPointer = AmbientMvc_BlitPointer();
                try
                {
                    _layerBlitPointer = AmbientHevc_BlitPointer();
                }
                catch (Exception ex)
                {
                    _layerBlitPointer = IntPtr.Zero;
                    Debug.LogWarning($"[KuruPlayer] HEVC layer blit unavailable: {ex.Message}");
                }

                if (_blitPointer == IntPtr.Zero)
                {
                    LastError = "native blit entry missing";
                    return false;
                }

                if (_mvcBlitPointer == IntPtr.Zero)
                {
                    LastError = "native MVC blit entry missing";
                    return false;
                }

                _initialized = true;
                IsAvailable = true;
                Debug.Log("[KuruPlayer] Media3 video bridge ready (GLES, native OES blit)");
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Debug.LogWarning($"[KuruPlayer] Media3 video bridge unavailable: {ex.Message}");
                return false;
            }
        }

        /// <summary>Called once per frame; creates the surface early and blits.</summary>
        public static void Tick()
        {
            if (!Initialize())
                return;

            // One event is enough to create the SurfaceTexture on the render
            // thread. After that, events are only needed while a clip owns a
            // destination texture. MVC video bypasses the OES SurfaceTexture
            // and blits its decoded SBS frame straight into the destination.
            if (IsMvcActive)
            {
                try
                {
                    _cls.CallStatic("mvcTick");
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                }

                if (_destination != 0)
                    GL.IssuePluginEvent(_mvcBlitPointer, 0);
            }
            else if (IsLayerActive)
            {
                try
                {
                    _cls.CallStatic("layerTick");
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                }

                if (_destination != 0 && _layerBlitPointer != IntPtr.Zero)
                    GL.IssuePluginEvent(_layerBlitPointer, 0);
            }
            else if (!_surfaceReady || _destination != 0)
            {
                GL.IssuePluginEvent(_blitPointer, 0);
            }

            if (!_surfaceReady && AmbientOes_HasSurface())
            {
                _surfaceReady = true;
                Debug.Log("[KuruPlayer] Media3 surface ready");
            }

            _pollTimer += Time.unscaledDeltaTime;

            // Frame counter is polled every frame (one JNI long getter) so
            // depth capture sees a new frame even if the 100 ms state poll has
            // not run yet. All other player getters stay throttled below.
            if (IsActive)
            {
                try
                {
                    FrameCount = _cls.CallStatic<long>("frameCount");
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                }
            }

            if (_pollTimer < 0.1f)
                return;

            _pollTimer = 0f;

            if (!IsActive)
                return;

            // HDR10 / HLG streams decode to PQ / HLG BT.2020, which looks
            // extremely dark and oversaturated if treated as sRGB. Media3
            // reports the transfer through ColorInfo; the native blit tone
            // maps those streams to SDR.
            ApplyColorInfo();

            // If Android recreated the EGL context, Unity's RenderTexture got a
            // new GL name. Re-pushing the destination is a pointer compare in
            // the common case and repairs that case for the cost of one call.
            if (_target != null)
                SetDestination(_target);

            PollState();
        }

        /// <summary>
        /// Drains PGS record bytes captured by the MVC SSIF demuxer since the
        /// previous call. Returns null/empty when MVC is not active.
        /// </summary>
        public static byte[] TakeMvcPgsRecords()
        {
            if (_cls == null || !IsMvcActive)
                return null;
            try
            {
                return _cls.CallStatic<byte[]>("takeMvcPgsRecords");
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Fetches Java player state immediately (used after prepare).</summary>
        public static void ForcePoll()
        {
            if (Initialize())
                PollState();
        }

        private static void PollState()
        {
            if (_cls == null || !IsActive)
                return;

            try
            {
                Prepared = _cls.CallStatic<bool>("isPrepared");
                Playing = _cls.CallStatic<bool>("isPlaying");
                Ended = _cls.CallStatic<bool>("isEnded");
                HasVideo = _cls.CallStatic<bool>("hasVideo");
                Position = Math.Max(0.0, _cls.CallStatic<long>("positionMs") / 1000.0);
                Duration = Math.Max(0.0, _cls.CallStatic<long>("durationMs") / 1000.0);

                var width = _cls.CallStatic<int>("videoWidth");
                var height = _cls.CallStatic<int>("videoHeight");
                var renderWidth = _cls.CallStatic<int>("renderWidth");
                var renderHeight = _cls.CallStatic<int>("renderHeight");

                if (width > 0 && height > 0)
                {
                    VideoWidth = width;
                    VideoHeight = height;
                }

                if (renderWidth > 0 && renderHeight > 0)
                {
                    RenderWidth = renderWidth;
                    RenderHeight = renderHeight;
                }

                IsMvcActive = _cls.CallStatic<bool>("isMvc");
                IsLayerActive = _cls.CallStatic<bool>("isLayer");
                LayerMode = _cls.CallStatic<int>("layerMode");
                LayerHasAlpha = _cls.CallStatic<bool>("layerHasAlpha");
                HevcStreamKind = _cls.CallStatic<int>("hevcStreamKind");

                var error = _cls.CallStatic<string>("lastError");

                if (!string.IsNullOrEmpty(error) && error != _javaError)
                {
                    _javaError = error;
                    Debug.LogWarning($"[KuruPlayer] Media3 video: {error}");
                }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }

        /// <summary>
        /// Media3 exposes the stream's ColorInfo: transfer 6 is PQ (HDR10),
        /// 7 is HLG; both use BT.2020 primaries. Everything else is SDR and
        /// the native blit copies it untouched.
        /// </summary>
        private static void ApplyColorInfo()
        {
            if (!IsActive || _cls == null)
                return;

            try
            {
                var transfer = _cls.CallStatic<int>("videoColorTransfer");
                var mode = transfer == 6 ? 1 : (transfer == 7 ? 2 : 0);

                if (mode == _colorMode)
                    return;

                _colorMode = mode;
                AmbientOes_SetColor(mode);

                var space = _cls.CallStatic<int>("videoColorSpace");
                var range = _cls.CallStatic<int>("videoColorRange");
                Debug.Log($"[KuruPlayer] Media3 color: transfer {transfer}, space {space}, range {range}, mode {mode}");
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }

        public static bool Open(string path, float volume)
        {
            if (!Initialize())
                return false;

            try
            {
                var titleForOpen = !string.IsNullOrEmpty(_isoTitlePath) &&
                                   string.Equals(_isoTitlePath, path, StringComparison.OrdinalIgnoreCase)
                    ? _isoTitleIndex
                    : -1;
                _cls.CallStatic("setIsoTitle", titleForOpen);
                if (!_cls.CallStatic<bool>("open", path, volume))
                {
                    LastError = _cls.CallStatic<string>("lastError");
                    return false;
                }

                IsActive = true;
                _javaError = string.Empty;
                _colorMode = -1;
                Prepared = false;
                Playing = false;
                Ended = false;
                Position = 0;
                Duration = 0;
                VideoWidth = 0;
                VideoHeight = 0;
                RenderWidth = 0;
                RenderHeight = 0;
                HasVideo = false;
                FrameCount = -1;
                IsMvcActive = false;
                IsLayerActive = false;
                LayerMode = 0;
                LayerHasAlpha = false;
                HevcStreamKind = 0;
                try
                {
                    IsMvcActive = _cls.CallStatic<bool>("isMvc");
                    IsLayerActive = _cls.CallStatic<bool>("isLayer");
                    LayerMode = _cls.CallStatic<int>("layerMode");
                    LayerHasAlpha = _cls.CallStatic<bool>("layerHasAlpha");
                    HevcStreamKind = _cls.CallStatic<int>("hevcStreamKind");
                }
                catch (Exception)
                {
                }
                PollState();
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
        }

        /// <summary>Remembers the chosen Blu-ray ISO title for that played path.</summary>
        public static void SelectIsoTitle(string path, int index)
        {
            _isoTitlePath = path ?? "";
            _isoTitleIndex = index;
        }

        /// <summary>True for a local .iso path or a proxy/TorrServe URL with an .iso name.</summary>
        public static bool LooksLikeIsoPath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;

            var clean = path;
            var cut = clean.IndexOfAny(new[] { '?', '#' });
            if (cut >= 0)
                clean = clean.Substring(0, cut);
            try { clean = Uri.UnescapeDataString(clean); } catch { }
            if (clean.EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
                return true;

            var fn = path.IndexOf("fn=", StringComparison.OrdinalIgnoreCase);
            if (fn >= 0)
            {
                var name = path.Substring(fn + 3);
                cut = name.IndexOfAny(new[] { '&', '#' });
                if (cut >= 0)
                    name = name.Substring(0, cut);
                try { name = Uri.UnescapeDataString(name); } catch { }
                if (name.EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Lists Blu-ray titles/episodes of an .iso as JSON. Blocking (may hit
        /// the network for a TorrServe URL), so callers use a worker thread.
        /// </summary>
        public static string FetchIsoTitles(string path)
        {
            if (Application.platform != RuntimePlatform.Android || Application.isEditor)
                return "";
            try
            {
                using (var cls = new AndroidJavaClass("AmbientMediaVideo"))
                    return cls.CallStatic<string>("listTitles", path ?? "") ?? "";
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Debug.LogWarning("[KuruPlayer] ISO title list failed: " + ex.Message);
                return "";
            }
        }

        public static void SetDestination(RenderTexture target)
        {
            _target = target;

            if (!Initialize() || target == null)
                return;

            var native = target.GetNativeTexturePtr().ToInt32();

            if (native == _destination)
                return;

            _destination = native;
            AmbientOes_SetDestination(native, target.width, target.height);
            AmbientMvc_SetDestination(native, target.width, target.height);
            try
            {
                AmbientHevc_SetDestination(native, target.width, target.height);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
            ApplyColorInfo();
            if (!IsMvcActive)
                GL.IssuePluginEvent(_blitPointer, 0);
        }

        public static void ClearDestination()
        {
            _destination = 0;
            _target = null;

            if (_initialized)
            {
                AmbientOes_SetDestination(0, 0, 0);
                AmbientMvc_SetDestination(0, 0, 0);
                try
                {
                    AmbientHevc_SetDestination(0, 0, 0);
                }
                catch (Exception)
                {
                }
            }
        }

        public static void Play()
        {
            if (IsActive) _cls.CallStatic("play");
        }

        public static void Pause()
        {
            if (IsActive) _cls.CallStatic("pause");
        }

        public static void Seek(double seconds)
        {
            if (IsActive) _cls.CallStatic("seekTo", (long)Math.Max(0, seconds * 1000.0));
        }

        public static void SetSpeed(float speed)
        {
            if (IsActive) _cls.CallStatic("setSpeed", speed);
        }

        public static void SetVolume(float volume)
        {
            if (IsActive) _cls.CallStatic("setVolume", Mathf.Clamp01(volume));
        }

        public static void SelectAudio(int ordinal)
        {
            if (IsActive) _cls.CallStatic("selectAudio", ordinal);
        }

        public static void Close()
        {
            if (!_initialized || !IsActive)
                return;

            IsActive = false;
            ClearDestination();

            if (_initialized)
            {
                AmbientOes_SetColor(0);
                _colorMode = 0;
            }

            try
            {
                _cls.CallStatic("release");
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }

            // The software VC-1/WMV renderer (NextLib FFmpeg) locks the shared
            // Surface through the CPU window API; MediaCodec hardware renderers
            // can no longer connect that Surface afterwards (Cannot play). Let
            // the native plugin recreate the SurfaceTexture/Surface before the
            // next clip is opened.
            try
            {
                AmbientOes_RequestSurfaceReset();
                // Flush the reset on the GL thread in this frame, before the
                // next ExoPlayer prepares its MediaCodec renderer.
                if (_blitPointer != IntPtr.Zero)
                    GL.IssuePluginEvent(_blitPointer, 0);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }

            Prepared = false;
            Playing = false;
            Ended = false;
            Position = 0;
            Duration = 0;
            VideoWidth = 0;
            VideoHeight = 0;
            RenderWidth = 0;
            RenderHeight = 0;
            HasVideo = false;
            FrameCount = -1;
            IsMvcActive = false;
            IsLayerActive = false;
            LayerMode = 0;
            LayerHasAlpha = false;
            HevcStreamKind = 0;
        }
    }
}
