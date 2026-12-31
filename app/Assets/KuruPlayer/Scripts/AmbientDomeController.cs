using UnityEngine;
using UnityEngine.Rendering;

namespace KuruPlayer
{
    /// <summary>
    /// Builds the ambient shell around the viewer and keeps a blurred,
    /// temporally smoothed version of the current video on it.
    ///
    /// The shell has two shapes:
    ///
    ///  - Plane patch (default): the blurred frame is extended outwards around
    ///    the floating video window, like light spilling from a screen.
    ///  - 180 sphere: a full hemisphere around the viewer, sampled either
    ///    equirectangularly or as an equidistant fisheye. This is the "180"
    ///    part of the projection choice - it describes the background sphere,
    ///    never the video frame, which always stays a flat rectangle.
    ///
    /// The shell is anchored to the rig, not to the head, so it behaves like a
    /// fixed environment while the viewer looks around.
    /// </summary>
    public sealed class AmbientDomeController : MonoBehaviour
    {
        private const float DomeRadius = 12f;
        private const float PatchYaw = 116f;
        private const float PatchPitch = 82f;

        private MeshRenderer _renderer;
        private Material _domeMaterial;
        private Material _extract;
        private Material _blur;
        private Material _temporal;
        private Rect _cropRect = new Rect(0f, 0f, 1f, 1f);
        private Mesh _mesh;

        private RenderTexture _work;
        private RenderTexture _swap;
        private RenderTexture _history;

        // When the adaptive resolution changes, the old targets are kept alive
        // until the new history has been rendered and bound. Releasing them
        // while _domeMaterial still points at _history would make the dome
        // sample a freed texture and flash black for one or more frames.
        private RenderTexture _retiredWork;
        private RenderTexture _retiredSwap;
        private RenderTexture _retiredHistory;

        private int _width;
        private int _height;
        private float _accum;
        private bool _hasHistory;
        private bool _forceUpdate;

        // Adaptive update rate: tracks frame time and reduces ambient
        // updates when the GPU is under pressure. At 120 Hz the budget
        // is 8.3 ms; ambient should not consume more than 1-2 ms per
        // frame on average.
        private float _lastFrameTime;
        private float _averageFrameTime;
        private int _ambientUpdateCount;
        private float _ambientUpdateTimer;
        private bool _lastThreeDEnabled;
        private const float FrameTimeWindow = 2.0f;  // 2-second rolling average
        private const float HighFrameTimeThreshold = 0.012f;  // 12 ms = below 83 FPS
        private const float CriticalFrameTimeThreshold = 0.016f;  // 16 ms = below 62 FPS
        private const float ReducedResumeThreshold = 0.012f;  // leave half-res only below 12 ms
        private const float ReduceHoldSeconds = 1.5f;
        private const float RestoreHoldSeconds = 4.0f;
        private bool _adaptiveReduced;
        private float _reduceTimer;
        private float _restoreTimer;
        private Texture _video;
        private ProjectionMode _builtProjection = (ProjectionMode)(-1);

        public Material DomeMaterial => _domeMaterial;

        /// <summary>
        /// Set by the audio visualizer while it replaces the video picture:
        /// the blurred video shell would otherwise stay visible behind it.
        /// </summary>
        public bool Suppressed { get; set; }

        public void Initialize(Transform anchor)
        {
            transform.SetParent(anchor, false);
            transform.localPosition = Vector3.zero;
            transform.localRotation = Quaternion.identity;

            var filter = gameObject.AddComponent<MeshFilter>();
            _renderer = gameObject.AddComponent<MeshRenderer>();
            _renderer.shadowCastingMode = ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _renderer.lightProbeUsage = LightProbeUsage.Off;
            _renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;

            filter.sharedMesh = _mesh = BuildDomeMesh(DomeRadius, PatchYaw, PatchPitch, 96, 48);

            _domeMaterial = new Material(Shader.Find("KuruPlayer/Dome")) { name = "AmbientDome" };
            _renderer.sharedMaterial = _domeMaterial;

            _extract = new Material(Shader.Find("KuruPlayer/Extract"));
            _blur = new Material(Shader.Find("KuruPlayer/Blur"));
            _temporal = new Material(Shader.Find("KuruPlayer/Temporal"));
        }

        public void SetCrop(Rect crop)
        {
            _cropRect = crop;
        }

        public void SetVideo(Texture video)
        {
            _video = video;
            _hasHistory = false;
            _forceUpdate = true;
        }

        public void SetScreenParams(float fovX, float aspect)
        {
            if (_domeMaterial == null)
                return;

            _domeMaterial.SetFloat("_ScreenFovX", fovX);
            _domeMaterial.SetFloat("_ScreenAspect", Mathf.Max(0.1f, aspect));
            // The blurred shell is the same picture at 0.95x the frame's
            // distance: larger blurred bands around the picture without
            // expanding the background past the chosen 116x82 patch.
            _domeMaterial.SetFloat("_BackgroundScale", 0.95f);
        }

        /// <summary>
        /// Places the shell around the viewer's eyes, aimed at the frame's
        /// centre. The ambient projection is defined in view directions, so
        /// the shell must share the eye position; aiming it at the picture
        /// (rather than copying the frame's own rotation) keeps the blur
        /// centred even when the frame is raised or lowered by an offset.
        /// </summary>
        public void SetViewerPose(Vector3 eyePosition, Vector3 frameCenter, Vector3 frameUp)
        {
            transform.position = eyePosition;

            var forward = frameCenter - eyePosition;

            if (forward.sqrMagnitude < 0.0001f)
                return;

            // A degenerate up hint (looking straight up/down) would make
            // LookRotation flip; fall back to the frame's own orientation.
            if (Mathf.Abs(Vector3.Dot(forward.normalized, frameUp)) > 0.98f)
                return;

            transform.rotation = Quaternion.LookRotation(forward, frameUp);
        }

        /// <summary>
        /// Keeps the ambient shell glued to the floating frame: when the frame
        /// is dragged around the sphere the glow follows it instead of staying
        /// pinned to the front of the room.
        /// </summary>
        public void SetOrientation(float yawDegrees, float elevationDegrees)
        {
            transform.localRotation = Quaternion.Euler(-elevationDegrees, yawDegrees, 0f);
        }

        /// <summary>
        /// Reshapes the shell for the selected background projection. Only the
        /// surrounding sphere changes; the video frame stays a flat rectangle
        /// at its native aspect in every mode.
        /// </summary>
        private void ApplyProjection(ProjectionMode mode)
        {
            if (_builtProjection == mode)
                return;

            _builtProjection = mode;

            var sphere = mode != ProjectionMode.Flat;
            var yaw = sphere ? 90f : PatchYaw;
            var pitch = sphere ? 90f : PatchPitch;

            if (_mesh != null)
                Destroy(_mesh);

            var filter = GetComponent<MeshFilter>();

            if (filter != null)
                filter.sharedMesh = _mesh = BuildDomeMesh(DomeRadius, yaw, pitch, 128, sphere ? 64 : 48);

            _domeMaterial.SetFloat("_YawLimit", yaw);
            _domeMaterial.SetFloat("_PitchLimit", pitch);
            _domeMaterial.SetFloat("_ProjectionMode", (float)(int)mode);
            _hasHistory = false;
            _forceUpdate = true;

            Debug.Log($"[KuruPlayer] Ambient shell {mode}: {yaw:0}x{pitch:0} deg.");
        }

        private void Update()
        {
            if (_domeMaterial == null)
                return;

            // VR video is already a full-frame environment; the ambient glow
            // behind a flat screen would only bleed over the sphere. With
            // Passthrough on, real world must show instead of ambient.
            if (_video == null || !AppState.AmbientEnabled || AppState.IsVrVideo
                || AppState.Passthrough || Suppressed)
            {
                if (_renderer != null)
                    _renderer.enabled = false;

                _hasHistory = false;
                // Re-enabling ambient must draw a fresh copy right away instead
                // of flashing the stale/empty history texture for one interval.
                _forceUpdate = true;
                ReleaseRetiredTargets();
                return;
            }

            if (_renderer != null)
                _renderer.enabled = true;

            ApplyProjection(AppState.Projection);

            var profile = AppState.Profile;
            var dt = Time.deltaTime;

            // Track frame time for adaptive quality.
            _lastFrameTime = Time.unscaledDeltaTime;
            _averageFrameTime = Mathf.Lerp(_averageFrameTime, _lastFrameTime, 0.1f);

            // Reset adaptive stats when 3D mode changes, so the new
            // configuration gets a fresh baseline instead of inheriting
            // old frame-time averages.
            if (_lastThreeDEnabled != AppState.ThreeDEnabled)
            {
                _lastThreeDEnabled = AppState.ThreeDEnabled;
                ResetAdaptiveStats();
            }

            AdaptResolution();

            // A rebuilt history target must be filled and bound in this same
            // frame. Leaving the material pointed at the released texture
            // while the rate gate returns early is what flashed the dome black.
            if (EnsureTargets(profile.ambientWidth, profile.ambientHeight))
                _forceUpdate = true;

            _accum += dt;

            // The ambient shell is a soft glow: 8 Hz looks identical after
            // temporal smoothing, and the saved GPU time belongs to the depth
            // network while 3D is on. Depth scheduling itself is untouched.
            var ambientRate = AppState.ThreeDEnabled
                ? Mathf.Min(8f, profile.ambientUpdatesPerSecond)
                : profile.ambientUpdatesPerSecond;

            // Adaptive reduction: if frame time is high, cut ambient rate so
            // micro-stutters at 100/120 Hz disappear when the GPU is busy.
            if (_averageFrameTime > CriticalFrameTimeThreshold)
            {
                ambientRate = Mathf.Max(5f, ambientRate * 0.25f);  // 25% of original, min 5 Hz
            }
            else if (_averageFrameTime > HighFrameTimeThreshold)
            {
                ambientRate = Mathf.Max(8f, ambientRate * 0.5f);  // 50% of original, min 8 Hz
            }

            var interval = 1f / Mathf.Max(1f, ambientRate);

            if (!_forceUpdate && _accum < interval)
                return;

            _forceUpdate = false;
            // Subtract instead of zeroing so the update phase stays stable;
            // never bank more than one interval after a long frame.
            _accum = Mathf.Clamp(_accum - interval, 0f, interval);

            // Log ambient updates for debugging (once per 10 seconds).
            _ambientUpdateCount++;
            _ambientUpdateTimer += dt;
            if (_ambientUpdateTimer >= 10f)
            {
                _ambientUpdateTimer = 0f;
                Debug.Log("[KuruPlayer] Ambient: " + _ambientUpdateCount + " updates in 10s, " +
                          "avg frame time " + (_averageFrameTime * 1000f).ToString("0.0") + " ms, " +
                          "rate " + ambientRate.ToString("0") + " Hz, resolution " + _width + "x" + _height);
                _ambientUpdateCount = 0;
            }

            _extract.SetFloat("_Saturation", 1.18f);
            _extract.SetFloat("_Gain", 1.05f);
            _extract.SetVector("_SrcRect",
                new Vector4(_cropRect.x, _cropRect.y, _cropRect.width, _cropRect.height));
            Graphics.Blit(_video, _work, _extract);

            var iterations = Mathf.Max(0, profile.ambientBlurIterations);
            for (var i = 0; i < iterations; i++)
            {
                _blur.SetFloat("_BlurRadius", 1.2f + i * 1.4f);
                Graphics.Blit(_work, _swap, _blur, 0);
                Graphics.Blit(_swap, _work, _blur, 1);
            }

            if (_hasHistory)
            {
                _temporal.SetFloat("_Blend", 0.35f);
                _temporal.SetTexture("_PrevTex", _history);
                Graphics.Blit(_work, _swap, _temporal);

                var previous = _history;
                _history = _swap;
                _swap = previous;
            }
            else
            {
                Graphics.Blit(_work, _history);
                _hasHistory = true;
            }

            _domeMaterial.SetTexture("_AmbientTex", _history);
            _domeMaterial.SetFloat("_Intensity", AppState.AmbientIntensity);

            // The new history is bound now, so the previous targets can be
            // released safely. Doing this at the end of the update (instead of
            // inside EnsureTargets) keeps the material on a live texture for
            // every rendered frame.
            ReleaseRetiredTargets();
        }

        private bool EnsureTargets(int width, int height)
        {
            width = Mathf.Clamp(width, 32, 1024);
            height = Mathf.Clamp(height, 32, 1024);
            // Dynamic resolution scaling is stateful (AdaptResolution) and
            // hysteresis-driven; never resize from the noisy average here.
            if (_adaptiveReduced)
            {
                width = Mathf.Max(128, width / 2);
                height = Mathf.Max(64, height / 2);
            }
            if (_work != null && _width == width && _height == height)
                return false;

            // Keep the current targets alive until the caller has rendered into
            // the new history and rebound _AmbientTex (see Update). Destroying
            // them here was the source of the periodic black flash: the rate
            // gate could skip the update and leave the dome on a freed texture.
            ReleaseRetiredTargets();
            _retiredWork = _work;
            _retiredSwap = _swap;
            _retiredHistory = _history;

            _work = CreateTarget(width, height, "AmbientWork");
            _swap = CreateTarget(width, height, "AmbientSwap");
            _history = CreateTarget(width, height, "AmbientHistory");

            _width = width;
            _height = height;
            _hasHistory = false;
            Debug.Log("[KuruPlayer] Ambient resolution: " + _width + "x" + _height +
                      " (avg frame time " + (_averageFrameTime * 1000f).ToString("0.0") + " ms)");
            return true;
        }

        /// <summary>
        /// Hysteresis for the adaptive ambient resolution. Changing targets
        /// destroys and recreates three RenderTextures, so it only happens on
        /// sustained load. Reacting to the raw average made the resolution
        /// toggle around the threshold and recreated the history texture every
        /// few frames, which flashed the dome black.
        /// </summary>
        private void AdaptResolution()
        {
            var dt = Time.unscaledDeltaTime;

            if (!_adaptiveReduced)
            {
                _restoreTimer = 0f;
                if (_averageFrameTime > CriticalFrameTimeThreshold)
                    _reduceTimer += dt;
                else
                    _reduceTimer = 0f;

                if (_reduceTimer >= ReduceHoldSeconds)
                {
                    _adaptiveReduced = true;
                    _reduceTimer = 0f;
                    _restoreTimer = 0f;
                    Debug.Log("[KuruPlayer] Ambient adaptive resolution: reduced (avg frame time " +
                              (_averageFrameTime * 1000f).ToString("0.0") + " ms).");
                }
                return;
            }

            _reduceTimer = 0f;
            if (_averageFrameTime < ReducedResumeThreshold)
                _restoreTimer += dt;
            else
                _restoreTimer = 0f;

            if (_restoreTimer >= RestoreHoldSeconds)
            {
                _adaptiveReduced = false;
                _reduceTimer = 0f;
                _restoreTimer = 0f;
                Debug.Log("[KuruPlayer] Ambient adaptive resolution: restored (avg frame time " +
                          (_averageFrameTime * 1000f).ToString("0.0") + " ms).");
            }
        }

        /// <summary>
        /// Resets the adaptive quality statistics. Called when the user
        /// changes quality settings or toggles 3D, so the new configuration
        /// gets a fresh baseline instead of inheriting old frame-time averages.
        /// </summary>
        public void ResetAdaptiveStats()
        {
            _averageFrameTime = 0f;
            _lastFrameTime = 0f;
            _ambientUpdateCount = 0;
            _ambientUpdateTimer = 0f;
            _reduceTimer = 0f;
            _restoreTimer = 0f;
            _adaptiveReduced = false;
        }

        private static RenderTexture CreateTarget(int width, int height, string name)
        {
            var rt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32)
            {
                name = name,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false,
                autoGenerateMips = false
            };

            rt.Create();
            return rt;
        }

        private void ReleaseTargets()
        {
            ReleaseTarget(ref _work);
            ReleaseTarget(ref _swap);
            ReleaseTarget(ref _history);
            ReleaseRetiredTargets();
            _hasHistory = false;
        }

        private void ReleaseRetiredTargets()
        {
            ReleaseTarget(ref _retiredWork);
            ReleaseTarget(ref _retiredSwap);
            ReleaseTarget(ref _retiredHistory);
        }

        private static void ReleaseTarget(ref RenderTexture target)
        {
            if (target == null)
                return;

            target.Release();
            Destroy(target);
            target = null;
        }

        private void OnDestroy()
        {
            ReleaseTargets();

            if (_domeMaterial != null)
                Destroy(_domeMaterial);
            if (_mesh != null)
                Destroy(_mesh);
            if (_extract != null)
                Destroy(_extract);
            if (_blur != null)
                Destroy(_blur);
            if (_temporal != null)
                Destroy(_temporal);
        }

        private static Mesh BuildDomeMesh(float radius, float yawLimit, float pitchLimit, int yawSegments, int pitchSegments)
        {
            var vertices = new Vector3[(yawSegments + 1) * (pitchSegments + 1)];
            var uv = new Vector2[vertices.Length];
            var triangles = new int[yawSegments * pitchSegments * 6];

            var index = 0;
            for (var y = 0; y <= pitchSegments; y++)
            {
                var pitch = Mathf.Lerp(-pitchLimit, pitchLimit, (float)y / pitchSegments);

                for (var x = 0; x <= yawSegments; x++)
                {
                    var yaw = Mathf.Lerp(-yawLimit, yawLimit, (float)x / yawSegments);
                    var direction = Quaternion.Euler(-pitch, yaw, 0f) * Vector3.forward;

                    vertices[index] = direction * radius;
                    uv[index] = new Vector2((float)x / yawSegments, (float)y / pitchSegments);
                    index++;
                }
            }

            var t = 0;
            for (var y = 0; y < pitchSegments; y++)
            {
                for (var x = 0; x < yawSegments; x++)
                {
                    var a = y * (yawSegments + 1) + x;
                    var b = a + 1;
                    var c = a + (yawSegments + 1);
                    var d = c + 1;

                    triangles[t++] = a;
                    triangles[t++] = c;
                    triangles[t++] = b;

                    triangles[t++] = b;
                    triangles[t++] = c;
                    triangles[t++] = d;
                }
            }

            var mesh = new Mesh { name = "AmbientDome" };
            mesh.vertices = vertices;
            mesh.uv = uv;
            mesh.triangles = triangles;
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
