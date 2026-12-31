using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR;

namespace KuruPlayer
{
    /// <summary>
    /// Draws the source video as a floating cinema screen on a sphere around
    /// the viewer.
    ///
    /// The frame is always a plain rectangle at the source aspect ratio - a
    /// 720p, 1080p, 4:3 or ultrawide file is never stretched or squeezed. The
    /// 3D comes only from the depth network: the mesh is dense enough to
    /// displace individual vertices, and the fragment shader shifts the video
    /// UVs per eye for real stereo parallax.
    ///
    /// What used to be "VR180 video modes" is now a property of the ambient
    /// shell (see AmbientDomeController): the 180 equirect / fisheye choice
    /// reshapes the surrounding background, not the video frame.
    /// </summary>
    public sealed class VideoScreenController : MonoBehaviour
    {
        private const float MinDistance = 1.6f;
        private const float MaxDistance = 9f;
        private const float MaxPitch = 70f;
        private const float MaxVerticalDegrees = 58f;

        // Fallback density if a profile is missing the mesh fields. The
        // profile normally supplies 120x68 / 160x90 / 192x108; the depth
        // texture itself is only 252x140, so a denser mesh cannot add detail,
        // it only repeats the same vertex texture fetch more often per eye.
        private const int Columns = 160;
        private const int Rows = 90;

        private Camera _camera;
        private Transform _anchor;
        private MeshFilter _filter;
        private MeshRenderer _renderer;
        private Material _material;
        private Mesh _planeMesh;
        private DepthPipeline _depth;
        private ScreenHud _hud;
        private SubtitleOverlay _subtitles;
        private PgsOverlay _pgs;
        private VrVideoSphere _vrSphere;

        private Texture _video;
        private float _aspect = 16f / 9f;
        private bool _chromaKeyLogged;
        private Rect _crop = new Rect(0f, 0f, 1f, 1f);
        private Rect _cropCandidate = new Rect(0f, 0f, 1f, 1f);
        private int _cropConfirmations;
        private int _cropScans;
        private float _cropTimer;
        private bool _cropRequestPending;
        private bool _lastCropEnabled;
        private bool _lastCropAuto;
        private RenderTexture _cropTarget;
        private Vector4 _builtCrop = new Vector4(-1f, -1f, -1f, -1f);
        private bool _builtVrVideo;
        private float _builtFov = -1f;
        private float _builtAspect = -1f;
        private float _builtCurvature = -1f;
        private float _builtDistance = -1f;
        private int _builtColumns;
        private int _builtRows;
        private bool _builtRotatedCanvas;
        private bool _rotatedCanvas;

        // Placement on the sphere around the viewer.
        private float _yaw;
        private float _elevation;
        private float _zoom;
        private float _eyeHeight = 1.6f;
        private bool _eyeHeightCaptured;
        private float _centerLogTimer;
        private int _builtDepthMode = -1;
        private bool _depthPrewarmStarted;
        private float _effectiveWidthDegrees = 75f;
        private bool _lastDepthEnabled;
        private bool _lastDepthRequested;
        private bool _wasHeadLocked;
        private bool _placed;
        private bool _visualizerActive;

        public float Aspect => DisplayAspect;
        public string DepthSourceName => _depth != null ? _depth.SourceName : "none";
        public float DepthMilliseconds => _depth != null ? _depth.AverageMilliseconds : 0f;
        public float DepthMotionScale => _depth != null ? _depth.MotionScale : 1f;
        public SubtitleOverlay Subtitles => _subtitles;
        public PgsOverlay Pgs => _pgs;
        public Camera Camera => _camera;
        public VrVideoSphere VrSphere => _vrSphere;
        public Rect CropRect => _crop;
        public string BackendName => _depth != null ? _depth.SourceName : "none";

        /// <summary>Returns the video frame id (see VideoPlayerController.FrameToken).</summary>
        public Func<long> FrameTokenProvider { get; set; }

        /// <summary>Meta-style pure per-eye backward-warp stereo (no 3D displacement).</summary>
        public bool StereoWarp { get; set; }
        public float Yaw => _yaw;
        public float Elevation => _elevation;

        /// <summary>Horizontal FOV actually used after the vertical clamp.</summary>
        public float EffectiveWidthDegrees => _effectiveWidthDegrees;

        /// <summary>
        /// Distance from the viewer to the frame plane. The fold mapping uses
        /// it so the curved picture keeps exactly the flat picture's
        /// projection, including while the frame is zoomed.
        /// </summary>
        /// <summary>
        /// Aspect of the frame actually shown per eye. Full-SBS and full-OU
        /// frames pack two eyes into one ultra-wide or tall texture; using
        /// the packed aspect for the screen squeezed the picture horizontally
        /// (a full-OU 1920x2160 film looked narrow/square). Half-SBS and
        /// half-OU already have the per-eye frame aspect. MVC and the
        /// MV-HEVC layer engine pack two eyes in their RenderTexture and
        /// SetVideo stores their per-eye aspect directly.
        /// </summary>
        private float DisplayAspect
        {
            get
            {
                var aspect = Mathf.Max(0.01f, _aspect);
                var packedPerEye = MediaVideoBridge.IsMvcActive ||
                    (MediaVideoBridge.IsLayerActive && MediaVideoBridge.LayerMode == 2);
                if (packedPerEye)
                    return aspect;

                switch (AppState.VrMode)
                {
                    case VrVideoMode.FlatOverUnder:
                        // Full top/bottom is tall (~0.89 for 16:9 per eye).
                        if (aspect < 0.97f)
                            return aspect * 2f;
                        break;
                    case VrVideoMode.FlatSbs:
                        // Full side-by-side is ultra-wide (>= 2.5 per eye).
                        if (aspect > 2.5f)
                            return aspect * 0.5f;
                        break;
                }
                return aspect;
            }
        }

        private float CurrentViewDistance =>
            Mathf.Clamp(AppState.Profile.screenDistance + _zoom, MinDistance, MaxDistance);

        /// <summary>
        /// Toggles the raycast pickers used by the transparency eyedropper.
        /// The VR sphere keeps its MeshCollider enabled only while armed; the
        /// flat frame creates its temporary collider on demand so other
        /// physics queries are never affected.
        /// </summary>
        public void SetPickCollider(bool active)
        {
            if (_vrSphere != null)
                _vrSphere.SetPickCollider(active);
        }

        /// <summary>
        /// Set by the audio visualizer while it replaces the picture (audio
        /// tracks or "In video: Visualizer"): hides both the flat video frame
        /// and the VR video sphere and skips depth/crop work. Placement still
        /// runs so a flat visualizer parented to this transform follows it.
        /// </summary>
        public void SetVisualizerActive(bool active)
        {
            _visualizerActive = active;
        }

        /// <summary>
        /// Eyedropper sample at a screen point. Casts the camera ray for the
        /// flat 2D screen; kept as the 2D entry point.
        /// </summary>
        public bool PickColorAtScreenPoint(Vector2 screenPoint, out Color color)
        {
            color = Color.white;
            if (_camera == null)
                return false;

            return PickColorAtRay(_camera.ScreenPointToRay(screenPoint), 0, out color);
        }

        /// <summary>
        /// Universal eyedropper pick: a world-space ray (controller aim in a
        /// headset, camera ray on a 2D display) is tested against the active
        /// picture collider. The hit UV is mapped through the same stereo /
        /// zoom / orientation / crop path as the active shader, then averaged
        /// over a 5x5 source-texture patch.
        /// </summary>
        public bool PickColorAtRay(Ray worldRay, int eyeIndex, out Color color)
        {
            color = Color.white;

            if (AppState.IsVrVideo)
            {
                if (_vrSphere == null)
                    return false;

                return _vrSphere.TryPickColorAtRay(worldRay, eyeIndex, out color);
            }

            return TryPickFlatColorAtRay(worldRay, out color);
        }

        private bool TryPickFlatColorAtRay(Ray ray, out Color color)
        {
            color = Color.white;

            if (_renderer == null || _filter == null || _filter.sharedMesh == null ||
                !_renderer.enabled || _video == null)
                return false;

            var collider = GetComponent<MeshCollider>();
            var createdCollider = collider == null;

            if (createdCollider)
            {
                collider = gameObject.AddComponent<MeshCollider>();
                collider.convex = false;
            }

            var wasEnabled = collider.enabled;
            RaycastHit picked = default;
            var found = false;

            try
            {
                if (collider.sharedMesh != _filter.sharedMesh)
                    collider.sharedMesh = _filter.sharedMesh;
                if (!wasEnabled)
                    collider.enabled = true;

                Physics.SyncTransforms();
                found = collider.Raycast(ray, out picked, 100f);
            }
            finally
            {
                if (createdCollider && collider != null)
                    Destroy(collider);
                else if (collider != null && !wasEnabled)
                    collider.enabled = false;
            }

            if (!found)
                return false;

            var sourceUv = MapFlatSourceUv(picked.textureCoord);
            var sampled = VideoColorSampler.TrySampleAverage(_video, sourceUv, out color);
            if (sampled)
            {
                Debug.Log($"[Eyedropper] Flat hitUV: ({picked.textureCoord.x:F3}, {picked.textureCoord.y:F3}) " +
                          $"UV: ({sourceUv.x:F3}, {sourceUv.y:F3}) -> " +
                          $"Picked RGB: ({color.r:F2}, {color.g:F2}, {color.b:F2})");
            }
            return sampled;
        }

        private Vector2 MapFlatSourceUv(Vector2 uv)
        {
            var material = _material;
            var flipH = material != null
                ? material.GetFloat("_FlipHorizontal") > 0.5f
                : AppState.FlipHorizontal;
            var flipV = material != null
                ? material.GetFloat("_FlipVertical") > 0.5f
                : AppState.FlipVertical;
            var rotate90 = material != null
                ? material.GetFloat("_Rotate90CW")
                : AppState.Rotate90Cw;
            var neonGlow = material != null
                ? material.GetFloat("_NeonGlow")
                : AppState.NightGlow;
            var crop = material != null
                ? material.GetVector("_CropRect")
                : new Vector4(_crop.x, _crop.y, _crop.width, _crop.height);

            // Same order as VideoScreen.shader: orientation, Kaleidoscope,
            // then crop into the source rectangle (Auto-Convergence is a
            // per-eye correction and stays zero on the flat screen).
            uv = VideoUvMapping.Orient(uv, flipH, flipV, rotate90);
            uv = VideoUvMapping.Kaleidoscope(uv, neonGlow);
            return new Vector2(uv.x * crop.z + crop.x, uv.y * crop.w + crop.y);
        }

        public void Initialize(Camera camera, Transform anchor)
        {
            _camera = camera;
            _anchor = anchor;

            _filter = gameObject.AddComponent<MeshFilter>();
            _renderer = gameObject.AddComponent<MeshRenderer>();
            _renderer.shadowCastingMode = ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _renderer.lightProbeUsage = LightProbeUsage.Off;
            _renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;

            var shader = Shader.Find("KuruPlayer/VideoScreen");
            _material = new Material(shader) { name = "VideoScreen" };
            _renderer.sharedMaterial = _material;

            var hudGo = new GameObject("Clock HUD");
            hudGo.transform.SetParent(transform, false);
            _hud = hudGo.AddComponent<ScreenHud>();
            _hud.Build(camera);

            var subtitleGo = new GameObject("Subtitles");
            subtitleGo.transform.SetParent(transform, false);
            _subtitles = subtitleGo.AddComponent<SubtitleOverlay>();
            _subtitles.Build(camera);

            var pgsGo = new GameObject("PGS Subtitles");
            pgsGo.transform.SetParent(transform, false);
            _pgs = pgsGo.AddComponent<PgsOverlay>();
            _pgs.Build(camera);

            var vrGo = new GameObject("VR Video Sphere");
            _vrSphere = vrGo.AddComponent<VrVideoSphere>();
            _vrSphere.Initialize(camera);

            _depth = new DepthPipeline(CreateDepthSource());
            _builtDepthMode = AppState.DepthMode;
        }

        private IDepthSource CreateDepthSource()
        {
            if (AppState.SyntheticDepth)
                return new SyntheticDepthSource();

            if (AppState.DepthMode == 1)
                return new MotionDepthSource();

            if (AppState.DepthMode == 2)
                return new FlowDepthSource(this);

            if (AppState.DepthMode == 3)
                return new ZipDepthSource(this, false, true);

            return new ZipDepthSource(this);
        }

        /// <summary>
        /// Swaps the depth source when the user chooses Neural or the
        /// lightweight Motion mode. The neural model is only unloaded when it
        /// is actually replaced.
        /// </summary>
        private void RefreshDepthSource()
        {
            if (_builtDepthMode == AppState.DepthMode)
                return;

            _builtDepthMode = AppState.DepthMode;
            _depth?.Dispose();
            _depth = new DepthPipeline(CreateDepthSource());
            _depth.SetSourceAspect(_aspect);
            _depth.Prewarm();
            _lastDepthEnabled = false;
        }

        /// <summary>
        /// Start loading / compiling the depth model during app startup, while
        /// the video is still being prepared. The first inference is the part
        /// that resolves Sentis kernels on the GPU; doing it before playback
        /// removes the one-frame hitch when 3D is first enabled.
        /// </summary>
        public void PrewarmDepth()
        {
            _depthPrewarmStarted = true;
            _depth?.Prewarm();
        }

        /// <summary>
        /// True until the startup depth prewarm has finished (or failed). The
        /// launch splash holds its fade-out while this is true so the TFLite
        /// load/warm-up cannot hitch the panel or the intro.
        /// </summary>
        public bool DepthPrewarmPending =>
            !_depthPrewarmStarted || (_depth != null && !_depth.IsWarmupSettled);

        public void SetVideo(Texture texture)
        {
            _video = texture;
            AutoConvergence.SetSource(texture);

            if (texture != null && texture.height > 0)
                _aspect = (float)texture.width / texture.height;

            // MVC and MV-HEVC are packed full-width SBS in their RenderTexture
            // (double width); the physical screen shows one per-eye frame,
            // whose aspect is reported separately by MediaVideoBridge.
            var packedPerEye = MediaVideoBridge.IsMvcActive ||
                (MediaVideoBridge.IsLayerActive && MediaVideoBridge.LayerMode == 2);
            if (texture != null && packedPerEye &&
                MediaVideoBridge.VideoWidth > 0 && MediaVideoBridge.VideoHeight > 0)
                _aspect = (float)MediaVideoBridge.VideoWidth / MediaVideoBridge.VideoHeight;

            _depth?.SetSourceAspect(_aspect);

            if (_material != null)
                _material.SetTexture("_MainTex", texture);

            if (_vrSphere != null)
            {
                _vrSphere.SetVideo(texture);
                _vrSphere.SetFisheye(AppState.VrFisheye);
                _vrSphere.SetMode(AppState.IsVrVideo ? AppState.VrMode : VrVideoMode.Off);
            }

            // A new clip starts from the full frame; the crop detector gets a
            // fresh chance instead of carrying the previous film's rectangle.
            _crop = new Rect(0f, 0f, 1f, 1f);
            _cropCandidate = _crop;
            _cropConfirmations = 0;
            _cropTimer = 0f;
            _builtCrop = new Vector4(-1f, -1f, -1f, -1f);

            Rebuild(true, CurrentViewDistance);
        }

        /// <summary>Moves the frame across the sphere. Positive values move right / up.</summary>
        public void Orbit(float deltaYaw, float deltaElevation)
        {
            _yaw = Mathf.Repeat(_yaw + deltaYaw + 180f, 360f) - 180f;
            _elevation = Mathf.Clamp(_elevation + deltaElevation, -MaxPitch, MaxPitch);
        }

        /// <summary>Positive values pull the frame closer.</summary>
        public void Zoom(float delta)
        {
            _zoom = Mathf.Clamp(_zoom + delta, MinDistance - AppState.Profile.screenDistance,
                MaxDistance - AppState.Profile.screenDistance);
        }

        public void ResetPlacement()
        {
            _yaw = 0f;
            _elevation = 0f;
            _zoom = 0f;
        }

        private void Update()
        {
            if (_material == null)
                return;

            AutoConvergence.Tick();

            RefreshDepthSource();

            var profile = AppState.Profile;
            var vr = AppState.IsVrVideo;
            var visualizer = _visualizerActive;

            if (_vrSphere != null)
            {
                _vrSphere.Suppressed = visualizer;
                _vrSphere.SetFisheye(AppState.VrFisheye);
                _vrSphere.SetMode(vr ? AppState.VrMode : VrVideoMode.Off);
                _vrSphere.SetVideo(_video);
            }

            // In VR-video mode the sphere is the picture; the flat screen is
            // kept only as a carrier for the clock and subtitles, so it must
            // not draw its own rectangle over the sphere. Flat-screen SBS/OU
            // modes keep the normal cinema screen enabled. While the audio
            // visualizer replaces the picture both renderers are hidden.
            if (_renderer != null)
                _renderer.enabled = !vr && !visualizer;

            UpdateCrop(vr || visualizer);
            Rebuild(false, CurrentViewDistance);
            ApplyPlacement(profile);

            if (vr || visualizer)
            {
                // The 2D-to-3D converter is meaningless on an equirectangular
                // sphere, and its inference would only compete with the 4K VR
                // decoder. Keep the depth model warm but idle. The same goes
                // for a replacement visualizer: no depth or crop work.
                _lastDepthEnabled = false;
                _lastDepthRequested = false;
                return;
            }

            var depthEnabled = AppState.ThreeDEnabled && !AppState.IsFlatStereoVideo;
            // Filters -> flashlight samples the depth map only when its own
            // "Flash depth" switch is on (together with the filter and
            // flashlight). With it off the depth pipeline does no work.
            var depthRequested = (AppState.ThreeDEnabled || AppState.NightFlashDepthRequested) &&
                                 !AppState.IsFlatStereoVideo;

            // A manual switch-on must clear the stall fallback's latched
            // timestamps, otherwise the guard fires again on the very next
            // frame and the button looks broken.
            if (depthRequested && !_lastDepthRequested)
                _depth.Recover();
            _lastDepthEnabled = depthEnabled;
            _lastDepthRequested = depthRequested;

            var frameToken = FrameTokenProvider != null ? FrameTokenProvider() : -1L;
            _depth.Tick(_video, profile, depthRequested, Time.deltaTime, frameToken);

            // adb debug: show the depth map itself, so a flat or garbage
            // network output is obvious on a screenshot.
            var preview = depthEnabled && AppState.DepthPreview;

            _material.SetTexture("_MainTex", preview ? _depth.Depth : _video);
            _material.SetFloat("_MonoTex", preview ? 1f : 0f);
            _material.SetFloat("_DepthEnabled", depthEnabled && !preview ? 1f : 0f);
            // Motion damping: the depth map is one inference (~0.3 s) behind the
            // picture, so its relief belongs to an older frame while the shot
            // moves. Easing the warp off during motion keeps the 3D from
            // disagreeing with the picture; it returns when the frame settles.
            var depthScale = (DepthTuning.DepthStrength > 0f
                ? DepthTuning.DepthStrength
                : AppState.DepthScaleOverride > 0f
                    ? AppState.DepthScaleOverride
                    : profile.depthStrength) * _depth.MotionScale;

            _material.SetFloat("_DepthScale", depthScale);
            _material.SetFloat("_DepthCenter", _depth.DepthCenter);
            _material.SetFloat("_DepthContrast", DepthTuning.Contrast);
            // The old "Stereo warp" switch only skipped the mesh displacement;
            // the expensive per-pixel parallax ran in both states, so toggling
            // it changed almost nothing while costing the same. The full
            // displacement + parallax path is now always used.
            _material.SetFloat("_StereoWarp", 0f);
            // Eye separation is no longer a separate control: the IPD fader
            // scales the quality profile's base separation (the old
            // Eye separation row multiplied the same parallax a second time).
            var separation = profile.eyeSeparation;
            _material.SetFloat("_Parallax", (AppState.ParallaxOverride > 0f
                ? AppState.ParallaxOverride
                : separation * (AppState.Ipd / 64f)) * _depth.MotionScale);
            _material.SetTexture("_DepthTex", _depth.Depth);
            _material.SetTexture("_DepthTexPrev", _depth.DepthPrev);
            _material.SetFloat("_DepthBlend", _depth.Blend);
            _material.SetVector("_DepthUvScale", _depth.UvScale);
            _material.SetVector("_DepthUvOffset", _depth.UvOffset);
            _material.SetVector("_DepthShift", _depth.DepthShift);
            _material.SetFloat("_DepthZoom", _depth.DepthZoom);

            // Depth cutout: alpha-mask pixels by the depth map. The depth
            // preview button always shows the full diagnostic map, so the cut
            // is disabled there. Far/near faders are 0..1, 0 = off.
            var depthCut = depthEnabled && !preview && DepthTuning.CutActive;
            _material.SetFloat("_DepthCutEnabled", depthCut ? 1f : 0f);
            _material.SetFloat("_DepthCutFar", DepthTuning.CutFar);
            _material.SetFloat("_DepthCutNear", DepthTuning.CutNear);
            _material.SetFloat("_DepthCutNoise", DepthTuning.CutNoise);

            // Stereo composition controls. Convergence keeps the
            // subject on the screen plane, overscan hides the two eyes clamping
            // at the texture border, and the occlusion test stops foreground
            // bleeding over background edges.
            _material.SetFloat("_Convergence", AppState.Convergence);
            _material.SetFloat("_Overscan", AppState.Overscan);
            _material.SetFloat("_OcclusionAware", AppState.OcclusionAware ? 1f : 0f);

            // Optional transparent border: the frame stays the same rectangle
            // and keeps its aspect, only the outermost band fades out, so it
            // melts into the ambient shell instead of ending on a hard cut.
            var edgeFade = AppState.EdgeFadeEnabled && !preview;
            _material.SetFloat("_EdgeFade", edgeFade ? 1f : 0f);
            _material.SetFloat("_EdgeFadeWidth", AppState.EdgeFadeWidth);
            // The fade thickness is measured in the cropped frame's units, so
            // its horizontal/vertical ratio is the content aspect.
            // Edge-fade thickness is measured in the cropped frame's units, so
            // its horizontal/vertical ratio is the *canvas* aspect (rotated 90
            // swaps width/height and the fade must follow the frame, not the source).
            var rotatedCanvas = Math.Abs(AppState.Rotate90Cw) % 2 == 1;
            var videoAspect = rotatedCanvas
                ? 1f / Mathf.Max(0.01f, DisplayAspect) * Mathf.Max(0.01f, _crop.width) / Mathf.Max(0.01f, _crop.height)
                : DisplayAspect * Mathf.Max(0.01f, _crop.width) / Mathf.Max(0.01f, _crop.height);
            _material.SetFloat("_VideoAspect", videoAspect);

            // Picture controls. All are cheap per-pixel operations; sharpening
            // adds four taps only when it is actually enabled.
            _material.SetVector("_CropRect", new Vector4(_crop.x, _crop.y, _crop.width, _crop.height));
            _material.SetFloat("_Sharpness", AppState.SharpnessStrength);
            _material.SetFloat("_VideoTransparency", AppState.VideoTransparency ? 1f : 0f);
            _material.SetFloat("_TransparencyKeyMode", AppState.VideoTransparencyKeyMode);
            _material.SetFloat("_PackedStereoLayout",
                AppState.IsVrVideo && VrVideoNames.IsSbs(AppState.VrMode) && AppState.VrFisheye && !VrVideoNames.Is360(AppState.VrMode)
                    ? 1f : AppState.IsVrVideo && VrVideoNames.IsOverUnder(AppState.VrMode) ? 2f : 0f);
            // Flat-screen stereo: 1 = SBS halves, 2 = top/bottom halves.
            _material.SetFloat("_StereoLayout",
                AppState.VrMode == VrVideoMode.FlatSbs ? 1f :
                AppState.VrMode == VrVideoMode.FlatOverUnder ? 2f : 0f);
            // Alpha-packed matte: channel carrying the mask (0=R, 1=G, 2=B,
            // 3=luma) and whether empty background reads bright instead of dark.
            _material.SetFloat("_PackedChannel", AppState.PackedChannel);
            _material.SetFloat("_PackedInvert", AppState.PackedInvert ? 1f : 0f);
            // Raw sRGB values: the shader compares the sampled pixel after
            // SourceToSRGB, so SetColor's linear conversion would shift the key.
            var keyColor = AppState.TransparencyKeyColor;
            _material.SetVector("_TransparencyKeyColor", new Vector4(keyColor.r, keyColor.g, keyColor.b, 1f));
            _material.SetVector("_KeyHSV", AppState.VideoTransparencyKeyHSV);
            _material.SetFloat("_TransparencyKeyTolerance", AppState.VideoTransparencyKeyTolerance);
            _material.SetFloat("_EdgeSoftness", AppState.ChromaKeyEdgeSoftness);
            _material.SetFloat("_AreaPriority", AppState.ChromaKeyAreaPriority);
            // One-shot diagnostic: proves the fader values reach the material.
            if (!_chromaKeyLogged)
            {
                _chromaKeyLogged = true;
                Debug.Log("[KuruPlayer] ChromaKey uniforms: Tolerance=" +
                          AppState.VideoTransparencyKeyTolerance +
                          ", EdgeSoftness=" + AppState.ChromaKeyEdgeSoftness +
                          ", AreaPriority=" + AppState.ChromaKeyAreaPriority +
                          ", Mode=" + AppState.VideoTransparencyKeyModeName +
                          ", PackedChannel=" + AppState.PackedChannelName +
                          ", PackedInvert=" + AppState.PackedInvert);
            }
            _material.SetFloat("_Saturation", AppState.Saturation);
            _material.SetFloat("_Contrast", AppState.Contrast);
            _material.SetFloat("_Gamma", AppState.Gamma);
            _material.SetFloat("_Deband", AppState.Deband * 0.008f);
            _material.SetFloat("_ColorIsolationHue", AppState.ColorIsolationHue);
            _material.SetFloat("_ColorIsolationMix", AppState.ColorIsolationMix);
            _material.SetFloat("_ColorIsolationWidth", AppState.ColorIsolationWidth);
            _material.SetFloat("_GlobalHue", AppState.GlobalHue);
            ApplyTritoneUniforms(_material, AppState.TritoneMode);

            // Night filter uniforms. The beam uses the real head direction,
            // so the flashlight stays glued to the gaze in every mode.
            var headFwd = _camera != null ? _camera.transform.forward : Vector3.forward;
            var headUp = _camera != null ? _camera.transform.up : Vector3.up;
            _material.SetVector("_HeadFwd", new Vector4(headFwd.x, headFwd.y, headFwd.z, 0f));
            _material.SetVector("_HeadUp", new Vector4(headUp.x, headUp.y, headUp.z, 0f));
            _material.SetFloat("_NightOn", AppState.NightFilterEnabled ? 1f : 0f);
            _material.SetFloat("_NightFlashlight", AppState.NightFlashlightEnabled ? 1f : 0f);
            _material.SetFloat("_NightDarken", AppState.NightDarken);
            _material.SetFloat("_NightTint", AppState.NightTint);
            _material.SetFloat("_NightBrightness", AppState.NightBrightness);
            _material.SetFloat("_NightBeam", AppState.NightBeam);
            _material.SetFloat("_NightFlashHeight", AppState.NightFlashHeight);
            _material.SetFloat("_NightStyle", AppState.NightStyle);
            _material.SetFloat("_NightMix", AppState.NightMix);
            _material.SetFloat("_NeonGlow", AppState.NightGlow);
            _material.SetFloat("_NightUseDepth",
                AppState.NightFlashDepthRequested && depthRequested && _depth.Depth != null ? 1f : 0f);

            // Flashlight origin: either the head (slightly below the eyes) or
            // the right Touch controller's aim ray. The same source position
            // and direction are also used by the VR sphere shader.
            ComputeNightFlashlight(_camera, _anchor, out var flashSource, out var flashDirection);
            _material.SetVector("_NightSourceWorld",
                new Vector4(flashSource.x, flashSource.y, flashSource.z, 0f));
            _material.SetVector("_NightSourceDir",
                new Vector4(flashDirection.x, flashDirection.y, flashDirection.z, 0f));

            _material.SetFloat("_FlipHorizontal", AppState.FlipHorizontal ? 1f : 0f);
            _material.SetFloat("_FlipVertical", AppState.FlipVertical ? 1f : 0f);
            _material.SetFloat("_Rotate90CW", AppState.Rotate90Cw);
            // Auto-Convergence is a per-eye stereo correction; on the flat
            // screen the frame is shown as-is, so the uniform stays zero (a
            // whole-frame shift there would just crop and slide the picture).
            _material.SetFloat("_AutoConvergenceShift", 0f);
            // Native flat-screen stereo (flat SBS/OU, MVC 3D Blu-ray/MKV) has
            // no depth map whose parallax could be scaled by IPD, so the shader
            // uses this per-eye horizontal trim inside each eye's own half.
            // Same scale as the VR sphere shader: 64 mm is neutral.
            _material.SetFloat("_IpdShift", (AppState.Ipd - 64f) * 0.00025f);
            _material.SetFloat("_NightNeonFillHue", AppState.NightNeonFillHue);
            _material.SetFloat("_NightNeonLineHue", AppState.NightNeonLineHue);
            _material.SetFloat("_NightIrHue", AppState.NightIrHue);
            _material.SetFloat("_NightIrContrast", AppState.NightIrContrast);
        }

        /// <summary>
        /// Resolves the active flashlight origin for the Night filter.
        /// Head mode starts slightly below the eyes and casts along the gaze;
        /// controller mode uses the right Touch aim pose and its pointing ray
        /// (falling back to the gaze while that controller is not tracked).
        /// </summary>
        public static void ComputeNightFlashlight(Camera camera, Transform xrSpace,
            out Vector3 source, out Vector3 direction)
        {
            var head = camera != null ? camera.transform : null;
            var headPosition = head != null ? head.position : Vector3.zero;

            if (AppState.NightFlashSource == 1)
            {
                var hand = XrHandInput.Read(XRNode.RightHand, xrSpace, headPosition);
                if (hand.tracked && hand.aim.sqrMagnitude > 0.0001f)
                {
                    source = hand.position;
                    direction = hand.aim.normalized;
                    return;
                }
            }

            var up = head != null ? head.up : Vector3.up;
            direction = head != null ? head.forward : Vector3.forward;
            source = headPosition - up * AppState.NightFlashHeight;
        }

        // Tritone presets: shadows / midtones / highlights. The fourth warms
        // the midtone so faces sit in peach rather than falling to neon.
        private static readonly Color TriShadow1 = Hex(0x0B091E);
        private static readonly Color TriMid1 = Hex(0x00D8D6);
        private static readonly Color TriHigh1 = Hex(0xFF1E7A);
        private static readonly Color TriShadow2 = Hex(0x071A1D);
        private static readonly Color TriMid2 = Hex(0x1CE882);
        private static readonly Color TriHigh2 = Hex(0xE62E8A);
        private static readonly Color TriShadow3 = Hex(0x0E1226);
        private static readonly Color TriMid3 = Hex(0xD97A54);
        private static readonly Color TriHigh3 = Hex(0xFFE89E);

        private static Color Hex(int rgb)
        {
            return new Color(
                ((rgb >> 16) & 0xFF) / 255f,
                ((rgb >> 8) & 0xFF) / 255f,
                (rgb & 0xFF) / 255f,
                1f);
        }

        public static void ApplyTritoneUniforms(Material material, int mode)
        {
            if (material == null)
                return;

            Color shadow = TriShadow1;
            Color mid = TriMid1;
            Color high = TriHigh1;
            var midPoint = 0.5f;

            if (mode == 2)
            {
                shadow = TriShadow2;
                mid = TriMid2;
                high = TriHigh2;
            }
            else if (mode == 3)
            {
                shadow = TriShadow3;
                mid = TriMid3;
                high = TriHigh3;

                // Peach midtone marker lands at 60% luminance so skin tones
                // stay warm instead of dropping into the cold highlights.
                midPoint = 0.60f;
            }

            material.SetFloat("_TritoneMode", mode);
            material.SetColor("_TriShadow", shadow);
            material.SetColor("_TriMid", mid);
            material.SetColor("_TriHigh", high);
            material.SetFloat("_TriMidPoint", midPoint);
        }

        /// <summary>
        /// Runs the black-bar detector and applies a confirmed rectangle.
        /// One analysis is a 64x36 blit plus an async readback every 1.2-1.5 s,
        /// which is invisible next to video decode. The expensive part - a
        /// mesh rebuild - happens only when the rectangle actually changes.
        /// </summary>
        private const int CropProbeWidth = 96;
        private const int CropProbeHeight = 54;

        private void UpdateCrop(bool vr)
        {
            if (_video == null || vr)
            {
                if (_crop.width < 0.999f || _crop.height < 0.999f)
                {
                    _crop = new Rect(0f, 0f, 1f, 1f);
                    Rebuild(true, CurrentViewDistance);
                }

                _lastCropEnabled = AppState.CropEnabled;
                _lastCropAuto = AppState.CropAuto;
                return;
            }

            var enabled = AppState.CropEnabled;
            var auto = AppState.CropAuto;

            if (!enabled)
            {
                if (_crop.width < 0.999f || _crop.height < 0.999f)
                {
                    _crop = new Rect(0f, 0f, 1f, 1f);
                    Rebuild(true, CurrentViewDistance);
                }

                _cropConfirmations = 0;
                _cropTimer = 0f;
                _lastCropEnabled = false;
                _lastCropAuto = auto;
                return;
            }

            // A switch-on, or a switch from manual to auto, scans at once.
            var resetPhase = enabled != _lastCropEnabled || auto != _lastCropAuto;

            _lastCropEnabled = enabled;
            _lastCropAuto = auto;

            if (resetPhase)
            {
                _cropTimer = 99f;
                _cropConfirmations = 0;
                _cropScans = 0;
                _cropCandidate = new Rect(0f, 0f, 1f, 1f);
            }

            _cropTimer += Time.unscaledDeltaTime;

            // Manual mode still needs the second (confirming) scan. The old
            // early-out stopped after the first readback, so "Crop black bars"
            // alone could never satisfy the two-sample hysteresis; only Auto
            // re-scan, which keeps polling, ever applied a rectangle.
            if (!auto && _cropScans >= 3 && !resetPhase)
                return;

            var interval = auto ? 1.5f : 1.2f;

            if (_cropTimer < interval || _cropRequestPending)
                return;

            _cropTimer = 0f;
            RequestCropAnalysis();
        }

        private void RequestCropAnalysis()
        {
            if (_cropRequestPending || _video == null)
                return;

            if (_cropTarget == null)
            {
                _cropTarget = new RenderTexture(CropProbeWidth, CropProbeHeight, 0, RenderTextureFormat.ARGB32)
                {
                    name = "CropProbe",
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    useMipMap = false,
                    autoGenerateMips = false
                };

                _cropTarget.Create();
            }

            _cropScans++;
            Graphics.Blit(_video, _cropTarget);
            _cropRequestPending = true;
            AsyncGPUReadback.Request(_cropTarget, 0, TextureFormat.RGBA32, OnCropReadback);
        }

        private void OnCropReadback(AsyncGPUReadbackRequest request)
        {
            _cropRequestPending = false;

            if (request.hasError || _video == null)
                return;

            var data = request.GetData<byte>();
            var width = _cropTarget != null ? _cropTarget.width : CropProbeWidth;
            var height = _cropTarget != null ? _cropTarget.height : CropProbeHeight;

            // Analyse one eye in its local frame. MVC / MV-HEVC and flat SBS
            // pack both eyes side by side; flat OU packs them top/bottom.
            // The shader applies _CropRect inside each eye before selecting
            // the packed half, so the detected rectangle is per-eye local.
            var layout = AppState.VrMode == VrVideoMode.FlatSbs ? 1 :
                         AppState.VrMode == VrVideoMode.FlatOverUnder ? 2 : 0;
            var frameX = 0;
            var frameY = 0;
            var frameW = layout == 1 ? width / 2 : width;
            var frameH = layout == 2 ? height / 2 : height;
            if (frameW < 4 || frameH < 4 || data.Length < width * height * 4)
                return;

            // Row means and spreads. Pure black bars are both dark and flat;
            // a dark scene with detail has a wider spread and is left alone.
            var rowMean = new float[frameH];
            var rowSpread = new float[frameH];
            double frameSum = 0.0;

            for (var y = 0; y < frameH; y++)
            {
                double sum = 0.0;
                double sumSq = 0.0;

                for (var x = 0; x < frameW; x++)
                {
                    var i = ((frameY + y) * width + frameX + x) * 4;
                    var luma = (data[i] * 0.2126f + data[i + 1] * 0.7152f + data[i + 2] * 0.0722f) / 255f;

                    sum += luma;
                    sumSq += luma * luma;
                }

                var mean = (float)(sum / frameW);
                rowMean[y] = mean;
                rowSpread[y] = Mathf.Sqrt(Mathf.Max(0f, (float)(sumSq / frameW) - mean * mean));
                frameSum += mean;
            }

            var frameMean = (float)(frameSum / frameH);

            var top = 0;
            var bottom = frameH - 1;

            while (top <= bottom && top < frameH * 0.45f && IsBar(rowMean[top], rowSpread[top]))
                top++;

            while (bottom >= top && bottom > frameH * 0.55f && IsBar(rowMean[bottom], rowSpread[bottom]))
                bottom--;

            var contentHeight = bottom - top + 1;

            if (contentHeight < frameH * 0.5f)
            {
                return;
            }

            // Column means only over content rows, otherwise letterbox bars
            // would dominate every column and hide a pillarbox.
            var colMean = new float[frameW];
            var colSpread = new float[frameW];

            for (var x = 0; x < frameW; x++)
            {
                double sum = 0.0;
                double sumSq = 0.0;

                for (var y = top; y <= bottom; y++)
                {
                    var i = ((frameY + y) * width + frameX + x) * 4;
                    var luma = (data[i] * 0.2126f + data[i + 1] * 0.7152f + data[i + 2] * 0.0722f) / 255f;

                    sum += luma;
                    sumSq += luma * luma;
                }

                var mean = (float)(sum / contentHeight);
                colMean[x] = mean;
                colSpread[x] = Mathf.Sqrt(Mathf.Max(0f, (float)(sumSq / contentHeight) - mean * mean));
            }

            var left = 0;
            var right = frameW - 1;

            while (left <= right && left < frameW * 0.45f && IsBar(colMean[left], colSpread[left]))
                left++;

            while (right >= left && right > frameW * 0.55f && IsBar(colMean[right], colSpread[right]))
                right--;

            var contentWidth = right - left + 1;

            if (contentWidth < frameW * 0.25f)
            {
                return;
            }

            // Reject a rectangle that would cut into an almost uniform dark
            // frame: without a minimum amount of content detail this is a fade,
            // not letterboxing.
            if (top > 0 || bottom < frameH - 1 || left > 0 || right < frameW - 1)
            {
                double detail = 0.0;
                var samples = 0;

                for (var y = top; y <= bottom; y += 2)
                {
                    for (var x = left; x <= right; x += 2)
                    {
                        var i = ((frameY + y) * width + frameX + x) * 4;
                        detail += data[i] * 0.2126 + data[i + 1] * 0.7152 + data[i + 2] * 0.0722;
                        samples++;
                    }
                }

                if (samples == 0 || detail / samples < 10.0)
                {
                    return;
                }
            }

            var rect = new Rect(
                (float)left / frameW,
                (float)top / frameH,
                (float)contentWidth / frameW,
                (float)contentHeight / frameH);

            rect.x = Mathf.Clamp01(rect.x);
            rect.y = Mathf.Clamp01(rect.y);
            rect.width = Mathf.Clamp(rect.width, 0.25f, 1f - rect.x);
            rect.height = Mathf.Clamp(rect.height, 0.25f, 1f - rect.y);

            // Snap any edge that is already within 2% of the current rect.
            // The detector has a few percent of jitter on dark/soft content;
            // without this deadband Auto re-scan rebuilt the mesh every few
            // seconds and the picture visibly jumped sideways.
            rect = StabilizeRect(rect, _crop, 0.03f);

            // Expanding out of a crop on a dark frame is almost always the
            // detector losing the edge, not the bars disappearing. Ignore it
            // unless the frame has enough light to be trusted.
            var expanding = rect.width * rect.height > _crop.width * _crop.height + 0.01f;

            if (expanding && frameMean < 0.09f)
                return;

            // Hysteresis: a bar has to be seen repeatedly. Auto needs one
            // more confirmation when it wants to grow the window, so a short
            // dark shot cannot pop the bars back for a moment.
            var required = AppState.CropAuto ? (expanding ? 4 : 3) : 2;

            if (RectClose(rect, _cropCandidate, 0.03f))
                _cropConfirmations++;
            else
            {
                _cropCandidate = rect;
                _cropConfirmations = 1;
            }

            if (_cropConfirmations >= required && !RectClose(rect, _crop, 0.03f))
            {
                _crop = rect;
                Rebuild(true, CurrentViewDistance);
                Debug.Log($"[KuruPlayer] crop {rect.x:0.000},{rect.y:0.000} " +
                          $"{rect.width:0.000}x{rect.height:0.000}");
            }
        }

        /// <summary>
        /// Keeps the current edge when the newly detected one is within the
        /// deadband, so small detector noise cannot move the picture.
        /// </summary>
        private static Rect StabilizeRect(Rect candidate, Rect current, float deadband)
        {
            var left = Mathf.Abs(candidate.x - current.x) < deadband ? current.x : candidate.x;
            var bottom = Mathf.Abs(candidate.y - current.y) < deadband ? current.y : candidate.y;
            var right = Mathf.Abs(candidate.xMax - current.xMax) < deadband
                ? current.xMax
                : candidate.xMax;
            var top = Mathf.Abs(candidate.yMax - current.yMax) < deadband
                ? current.yMax
                : candidate.yMax;

            return Rect.MinMaxRect(left, bottom, right, top);
        }

        private static bool IsBar(float mean, float spread)
        {
            return mean < 0.045f && spread < 0.030f;
        }

        private static bool RectClose(Rect a, Rect b, float tolerance)
        {
            return Mathf.Abs(a.x - b.x) <= tolerance &&
                   Mathf.Abs(a.y - b.y) <= tolerance &&
                   Mathf.Abs(a.width - b.width) <= tolerance &&
                   Mathf.Abs(a.height - b.height) <= tolerance;
        }

        private void ApplyPlacement(QualityProfile profile)
        {
            var head = _camera != null ? _camera.transform : null;
            var locked = AppState.HeadLocked && head != null;

            // "Follow head": the frame stays at a fixed offset in head space.
            // Dragging still changes _yaw/_elevation, so the user can move it
            // to a comfortable spot and it keeps following from there. The
            // control panel is not part of this; it stays world-docked.
            //
            // Switching the mode ON re-centres the picture: yaw, elevation
            // and zoom return to their startup values (straight ahead,
            // default distance). Switching it OFF converts the head-relative
            // angles back to world angles so the picture stays where the user
            // sees it instead of teleporting.
            if (locked != _wasHeadLocked && head != null)
            {
                if (locked)
                {
                    _yaw = 0f;
                    _elevation = 0f;
                    _zoom = 0f;
                }
                else if (_placed)
                {
                    var toScreen = transform.position - head.position;

                    if (toScreen.sqrMagnitude > 0.0001f)
                    {
                        DirectionToAngles(toScreen.normalized, out _yaw, out _elevation);
                        _yaw = Mathf.Repeat(_yaw + 180f, 360f) - 180f;
                        _elevation = Mathf.Clamp(_elevation, -MaxPitch, MaxPitch);
                    }
                }

                _wasHeadLocked = locked;
            }

            // Read after the toggle above so enabling "Follow head" (which
            // resets the zoom) places the frame at the default distance in
            // the same frame instead of snapping on the next one.
            var distance = Mathf.Clamp(profile.screenDistance + _zoom, MinDistance, MaxDistance);

            // The slider in the depth tab shifts the picture centre up or
            // down; it applies in both placement modes so the calibration
            // stays the same when "Follow head" is toggled.
            var basePosition = _anchor != null ? _anchor.position : Vector3.zero;

            // Follow the actual head height continuously instead of caching a
            // single sample at startup. With a device-space tracking origin the
            // camera sits at y=0 while the cached default was 1.6 m, which put
            // the picture centre a head above the viewer's eyes. A gentle
            // low-pass keeps the frame at eye level without copying head bob.
            if (_camera != null)
            {
                var eyeNow = _camera.transform.position.y - basePosition.y;

                if (!_eyeHeightCaptured || Mathf.Abs(eyeNow - _eyeHeight) > 0.6f)
                {
                    _eyeHeight = eyeNow;
                    _eyeHeightCaptured = true;
                }
                else
                {
                    var follow = 1f - Mathf.Exp(-3f * Time.deltaTime);
                    _eyeHeight = Mathf.Lerp(_eyeHeight, eyeNow, follow);
                }
            }

            var eyeHeight = _eyeHeight + AppState.EyeHeightOffset;

            if (AppState.DiagnosticsVisible)
            {
                _centerLogTimer -= Time.unscaledDeltaTime;

                if (_centerLogTimer <= 0f)
                {
                    _centerLogTimer = 1f;
                    UnityEngine.Debug.Log(
                        $"[Center] locked={locked} eyeHeight={_eyeHeight:F3} " +
                        $"offset={AppState.EyeHeightOffset:F3} elevation={_elevation:F3} " +
                        $"head={(head != null ? head.position.ToString("F3") : "none")} " +
                        $"anchor={basePosition.ToString("F3")} output={transform.position.ToString("F3")} " +
                        $"eyeNow={(head != null ? head.position.y - basePosition.y : 0f):F3}");
                }
            }

            if (locked)
            {
                // True head-relative placement. The old yaw-only offset could
                // point one way while LookRotation faced another, and left the
                // curved mesh shearing/curving in place when pitch or roll was
                // not accounted for. Compose local offset + local rotation in
                // head space; translation, rotation, pitch and roll then follow
                // together. Front face is -Z, local +Z points from eye to panel.
                var localRotation = Quaternion.Euler(-_elevation, _yaw, 0f);
                var localDirection = localRotation * Vector3.forward;
                var offset = localDirection * distance;

                transform.localScale = Vector3.one;
                transform.position = head.position +
                                     (head.rotation * offset) +
                                     Vector3.up * AppState.EyeHeightOffset;
                transform.rotation = head.rotation * localRotation;
                _placed = true;
                return;
            }

            var worldDirection = Quaternion.Euler(-_elevation, _yaw, 0f) * Vector3.forward;

            transform.localScale = Vector3.one;
            transform.position = basePosition + Vector3.up * eyeHeight + worldDirection * distance;
            // Front face is -Z, so +Z points away from the viewer.
            transform.rotation = Quaternion.LookRotation(worldDirection, Vector3.up);
            _placed = true;
        }

        /// <summary>Converts a unit direction into the yaw/elevation pair
        /// used by ApplyPlacement. Positive yaw is to the right, positive
        /// elevation is up.</summary>
        private static void DirectionToAngles(Vector3 direction, out float yaw, out float elevation)
        {
            yaw = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
            elevation = Mathf.Asin(Mathf.Clamp(direction.y, -1f, 1f)) * Mathf.Rad2Deg;
        }

        private void Rebuild(bool force, float viewDistance)
        {
            var profile = AppState.Profile;
            var columns = Mathf.Clamp(profile.meshColumns > 0 ? profile.meshColumns : Columns, 16, 512);
            var rows = Mathf.Clamp(profile.meshRows > 0 ? profile.meshRows : Rows, 8, 512);

            // Rotate 90 turns the *canvas*: a 16:9 source becomes a tall 9:16
            // frame. The mesh swaps width/height (and its segment density) so
            // the picture is not squeezed into the old wide rectangle; the
            // shader UV quarter-turn then maps the source onto the tall quad
            // without distortion. Even counts (0,2) leave the frame as-is.
            var rotated = Math.Abs(AppState.Rotate90Cw) % 2 == 1;
            _rotatedCanvas = rotated;
            var canvasAspect = rotated ? 1f / Mathf.Max(0.01f, DisplayAspect) : DisplayAspect;
            // Distance matters only while the screen is folded; when it is
            // flat the mesh is independent of where the viewer stands.
            var folded = AppState.CurvatureAmount > 0.0001f;
            var crop = _crop;
            var cropVector = new Vector4(crop.x, crop.y, crop.width, crop.height);

            if (!force &&
                Mathf.Approximately(_builtFov, profile.screenWidthDegrees) &&
                Mathf.Approximately(_builtAspect, canvasAspect) &&
                _builtRotatedCanvas == rotated &&
                Mathf.Approximately(_builtCurvature, AppState.CurvatureAmount) &&
                (!folded || Mathf.Abs(_builtDistance - viewDistance) < 0.01f) &&
                _builtColumns == columns &&
                _builtRows == rows &&
                _builtCrop == cropVector)
            {
                return;
            }

            _builtFov = profile.screenWidthDegrees;
            _builtAspect = canvasAspect;
            _builtRotatedCanvas = rotated;
            _builtCurvature = AppState.CurvatureAmount;
            _builtDistance = viewDistance;
            _builtColumns = columns;
            _builtRows = rows;
            _builtCrop = cropVector;

            // Fit the frame to the source aspect, but never let a tall (4:3 or
            // narrower) source exceed a comfortable vertical angle.
            var halfWidth = Mathf.Tan(profile.screenWidthDegrees * 0.5f * Mathf.Deg2Rad);
            var halfHeight = halfWidth / Mathf.Max(0.1f, canvasAspect);
            var meshColumns = rotated ? rows : columns;
            var meshRows = rotated ? columns : rows;

            var maxHalfHeight = Mathf.Tan(MaxVerticalDegrees * 0.5f * Mathf.Deg2Rad);
            if (halfHeight > maxHalfHeight)
            {
                halfHeight = maxHalfHeight;
                halfWidth = halfHeight * canvasAspect;
            }

            _effectiveWidthDegrees = 2f * Mathf.Atan(halfWidth) * Mathf.Rad2Deg;

            var fullWidth = 2f * profile.screenDistance * halfWidth;
            var fullHeight = 2f * profile.screenDistance * halfHeight;

            // Crop the *mesh*, not the image: the content keeps its original
            // angular size and the window shrinks onto it, so removing the
            // bars never zooms the picture. UVs stay 0..1 across the cropped
            // mesh and _CropRect tells the shader where to sample the source.
            var width = fullWidth * crop.width;
            var height = fullHeight * crop.height;

            if (_planeMesh != null)
                Destroy(_planeMesh);

            _filter.sharedMesh = _planeMesh = BuildScreenMesh(width, height, meshColumns, meshRows, viewDistance);

            // Overlays live in full-frame metres: subtitles sit just below the
            // cropped picture in the space the bars used to occupy, and the
            // clock stays put instead of jumping every time the detector
            // refines the rectangle.
            _hud?.SetFrame(fullWidth, fullHeight, viewDistance);
            _subtitles?.SetFrame(fullWidth, fullHeight, viewDistance);
            _pgs?.SetFrame(fullWidth, fullHeight, viewDistance);

            if (force)
            {
                Debug.Log($"[KuruPlayer] Screen {width:F2}x{height:F2} m at {AppState.Profile.screenDistance:F1} m, " +
                          $"h-FOV {_effectiveWidthDegrees:F1} deg, source aspect {DisplayAspect:F2}.");
            }
        }

        private void OnDestroy()
        {
            _depth?.Dispose();

            if (_material != null)
                Destroy(_material);
            if (_planeMesh != null)
                Destroy(_planeMesh);
        }

        private static Mesh BuildScreenMesh(float width, float height, int columns, int rows,
            float viewDistance)
        {
            var vertices = new Vector3[(columns + 1) * (rows + 1)];
            var uvs = new Vector2[vertices.Length];
            var triangles = new int[columns * rows * 6];

            // Curvature bends the mesh into a shallow cylinder: the left and
            // right sides come toward the viewer. The mapping keeps the arc
            // length equal to the flat width, so the picture is not stretched
            // along the bend; only its surface depth changes.
            var halfWidth = width * 0.5f;

            var index = 0;
            for (var y = 0; y <= rows; y++)
            {
                var v = (float)y / rows;
                var yFlat = (v - 0.5f) * height;

                for (var x = 0; x <= columns; x++)
                {
                    var u = (float)x / columns;
                    var xFlat = (u - 0.5f) * width;

                    vertices[index] = AppState.CurvaturePoint(xFlat, yFlat, halfWidth, viewDistance);
                    uvs[index] = new Vector2(u, v);
                    index++;
                }
            }

            var t = 0;
            for (var y = 0; y < rows; y++)
            {
                for (var x = 0; x < columns; x++)
                {
                    var a = y * (columns + 1) + x;
                    var b = a + 1;
                    var c = a + (columns + 1);
                    var d = c + 1;

                    // Front face points toward -Z (the viewer).
                    triangles[t++] = a;
                    triangles[t++] = c;
                    triangles[t++] = b;

                    triangles[t++] = b;
                    triangles[t++] = c;
                    triangles[t++] = d;
                }
            }

            var mesh = new Mesh { name = "VideoScreen" };
            mesh.vertices = vertices;
            mesh.uv = uvs;
            mesh.triangles = triangles;
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}





