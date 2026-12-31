using System;
using UnityEngine;

namespace KuruPlayer
{
    public interface IDepthSource
    {
        string DisplayName { get; }
        Vector2 UvScale { get; }
        Vector2 UvOffset { get; }
        float AverageMilliseconds { get; }

        /// <summary>Bumped each time a new map is written into the target.</summary>
        int Version { get; }

        /// <summary>True when the backend has stopped producing usable maps.</summary>
        bool IsStalled { get; }

        void Initialize();
        void SetSourceAspect(float aspect);
        void UpdateDepth(Texture video, RenderTexture depth, float deltaTime, long frameToken);

        /// <summary>
        /// Cheap per-frame work: advance the temporal blend and upload a new
        /// map only when one actually arrived. Must not loop over pixels or
        /// touch the GPU every frame.
        /// </summary>
        void TickDisplay(float deltaTime, RenderTexture depth);
        void AdvanceBlend(float deltaTime);

        /// <summary>Reset stall/timeout state when 3D is switched on again.</summary>
        void Recover();
    }

    /// <summary>Source that loads asynchronously and can report readiness.</summary>
    public interface IWarmupDepthSource
    {
        bool WarmupSettled { get; }
    }

    /// <summary>
    /// Optional per-displayed-frame hook for sources that must track every new
    /// video frame (FlowDepthSource) instead of only the throttled keyframe
    /// cadence. Existing sources do not implement it and are unaffected.
    /// </summary>
    public interface IPerFrameDepthSource
    {
        void TickFrame(Texture video, RenderTexture depth, float deltaTime, long frameToken);
    }

    /// <summary>
    /// Both inference backends expose the same temporal controls, so the
    /// pipeline can switch between them without knowing which model is loaded.
    /// </summary>
    public interface ITemporalDepthSource : IDepthSource
    {
        Texture PreviousTexture { get; }
        float Blend { get; }
        Vector2 WarpUv { get; }
        float DepthZoom { get; }
        float MotionScale { get; }
        float DepthMean { get; }
        void Prewarm();
    }

    /// <summary>
    /// Placeholder source used to validate the warp / stereo / disocclusion
    /// path. This is NOT a monocular depth model.
    /// </summary>
    public sealed class SyntheticDepthSource : IDepthSource
    {
        private Material _material;
        private Texture _lastVideo;
        private long _lastFrameToken = long.MinValue;

        public string DisplayName => "Synthetic preview";
        public Vector2 UvScale => Vector2.one;
        public Vector2 UvOffset => Vector2.zero;
        public float AverageMilliseconds => 0f;
        public int Version => 0;
        public bool IsStalled => false;

        public void SetSourceAspect(float aspect)
        {
        }

        public void Initialize()
        {
            var shader = Shader.Find("KuruPlayer/SyntheticDepth");
            if (shader != null)
            {
                _material = new Material(shader)
                {
                    name = "SyntheticDepth",
                    hideFlags = HideFlags.HideAndDontSave
                };
            }
        }

        public void UpdateDepth(Texture video, RenderTexture depth, float deltaTime, long frameToken)
        {
            if (video == null || depth == null || _material == null)
                return;

            if (!ReferenceEquals(video, _lastVideo))
            {
                _lastVideo = video;
                _lastFrameToken = long.MinValue;
            }

            if (frameToken >= 0 && frameToken == _lastFrameToken)
                return;

            _lastFrameToken = frameToken;
            Graphics.Blit(video, depth, _material);
        }

        public void TickDisplay(float deltaTime, RenderTexture depth)
        {
        }

        public void AdvanceBlend(float deltaTime)
        {
        }

        public void Recover()
        {
        }
    }

    /// <summary>
    /// Owns the displayed depth texture and throttles how often the neural
    /// source is asked for a new map.
    ///
    /// Temporal smoothing is done WITHOUT per-frame CPU work: the neural source
    /// uploads a newly inferred map once, the previous map is kept in a second
    /// texture, and the screen shader lerps between them (_DepthTexPrev /
    /// _DepthBlend). The old implementation rebuilt a 35k-element byte array,
    /// re-uploaded a Texture2D and blitted every single frame, which collided
    /// with the compositor and was the main source of micro-stutter.
    /// </summary>
    public sealed class DepthPipeline
    {
        private readonly IDepthSource _source;

        private RenderTexture _depth;
        private float _accum;
        private int _width;
        private int _height;
        private bool _initialized;

        public DepthPipeline(IDepthSource source)
        {
            _source = source;
        }

        public Texture Depth => _depth;

        /// <summary>The map that belongs to the previous inference.</summary>
        public Texture DepthPrev => (_source as ITemporalDepthSource)?.PreviousTexture ?? _depth;

        /// <summary>0 = show previous map, 1 = show newest map.</summary>
        public float Blend => (_source as ITemporalDepthSource)?.Blend ?? 1f;

        /// <summary>UV shift applied so the map follows the current frame.</summary>
        public Vector2 DepthShift => (_source as ITemporalDepthSource)?.WarpUv ?? Vector2.zero;
        public float DepthZoom => (_source as ITemporalDepthSource)?.DepthZoom ?? 1f;

        /// <summary>True when the depth source is not a pending neural warmup.</summary>
        public bool IsWarmupSettled =>
            !(_source is IWarmupDepthSource warmup) || warmup.WarmupSettled;

        public string SourceName => _source.DisplayName;
        public Vector2 UvScale => _source.UvScale;
        public Vector2 UvOffset => _source.UvOffset;
        public float AverageMilliseconds => _source.AverageMilliseconds;
        public float MotionScale => (_source as ITemporalDepthSource)?.MotionScale ?? 1f;

        /// <summary>Mean of the depth values actually uploaded to the GPU.</summary>
        public float DepthCenter => (_source as ITemporalDepthSource)?.DepthMean ?? 0.5f;

        /// <summary>
        /// Load the model before the user turns 3D on. Sentis resolves and
        /// compiles its kernels on the first inference; doing that while a
        /// video is already playing is a visible one-frame hitch. Called from
        /// PlayerBootstrap during startup while the media is still preparing.
        /// </summary>
        public void Prewarm()
        {
            if (_initialized)
                return;

            _initialized = true;

            if (_source is ITemporalDepthSource neural)
                neural.Prewarm();
            else
                _source.Initialize();
        }

        public void SetSourceAspect(float aspect)
        {
            _source.SetSourceAspect(aspect);
        }

        /// <summary>
        /// Clear any latched stall state when the user turns 3D back on.
        /// Called on the rising edge of the switch in VideoScreenController.
        /// </summary>
        public void Recover()
        {
            _accum = 0f;
            _source.Recover();
        }

        public void Tick(Texture video, QualityProfile profile, bool enabled, float deltaTime, long frameToken = -1L)
        {
            if (!enabled || video == null)
                return;

            // A backend that has stopped answering must not keep competing with
            // the compositor. Fall back to smooth 2D playback.
            if (_source.IsStalled)
            {
                Debug.LogWarning("[KuruPlayer] Depth pipeline stalled; returning to 2D playback.");
                AppState.SetThreeD(false);
                return;
            }

            if (!_initialized)
                Prewarm();

            // The network always outputs the same 252x140 map, so the display
            // target does not change with the quality preset. Resizing it used
            // to destroy RenderTextures while an inference was in flight.
            EnsureTarget(320, 180);

            // One float update per frame, no pixel loop and no texture upload
            // unless a new map landed since the previous frame.
            _source.AdvanceBlend(deltaTime);
            _source.TickDisplay(deltaTime, _depth);

            if (_source is IPerFrameDepthSource frameSource)
                frameSource.TickFrame(video, _depth, deltaTime, frameToken);

            _accum += deltaTime;
            var interval = 1f / Mathf.Max(1f, profile.depthUpdatesPerSecond);

            if (_accum < interval)
                return;

            // Frame-time pressure relief. We do not start extra inference on
            // an already-late frame; the accumulator keeps what was earned, so
            // work shifts to a frame with headroom instead of adding to a spike.
            if (deltaTime > 1f / 45f)
                return;

            // Subtract the interval instead of zeroing it: resetting the
            // accumulator biases the capture phase and can pair two captures
            // into one frame after a long one.
            _accum = Mathf.Min(_accum - interval, interval);
            _source.UpdateDepth(video, _depth, deltaTime, frameToken);
        }

        private void EnsureTarget(int width, int height)
        {
            width = Mathf.Clamp(width, 64, 1024);
            height = Mathf.Clamp(height, 64, 1024);

            if (_depth != null && _width == width && _height == height)
                return;

            Release();

            _depth = NewTarget(width, height, $"Depth_{width}x{height}");
            _width = width;
            _height = height;

            // Fresh RenderTextures hold undefined pixels. Until the first map
            // arrives the screen would sample those as wild depths.
            var previous = RenderTexture.active;
            RenderTexture.active = _depth;
            GL.Clear(true, false, new Color(0.5f, 0.5f, 0.5f, 1f));
            RenderTexture.active = previous;
        }

        private static RenderTexture NewTarget(int width, int height, string name)
        {
            var target = new RenderTexture(width, height, 0, RenderTextureFormat.R8)
            {
                name = name,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false,
                autoGenerateMips = false
            };

            target.Create();
            return target;
        }

        public void Release()
        {
            if (_depth == null)
                return;

            _depth.Release();
            UnityEngine.Object.Destroy(_depth);
            _depth = null;
        }

        public void Dispose()
        {
            Release();

            if (_source is IDisposable disposable)
                disposable.Dispose();
        }
    }
}
