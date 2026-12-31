using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Unity.InferenceEngine;
using UnityEngine;
using UnityEngine.Networking;

namespace KuruPlayer
{
    /// <summary>
    /// Real monocular depth from ZipDepth (MIT, fabiotosi92/ZipDepth) through
    /// TensorFlow Lite on the Quest GPU. Adapted from the Sentis source: the
    /// temporal blending, scene-cut detection, motion warp and recovery are
    /// identical; only the inference backend and its resolution changed.
    ///
    /// Two things keep the XR frame budget intact:
    ///
    ///  1. Execution is spread over many frames with Worker.ScheduleIterable:
    ///     a couple of milliseconds of layer scheduling per frame instead of
    ///     one long stall. Depth therefore updates roughly once a second, which
    ///     is fine because the depth of a shot changes slowly.
    ///  2. A GPU compute backend can be selected (kuruplayer.backend gpu). It
    ///     dispatches layers instead of computing them on the main thread, so
    ///     the periodic 200-350 ms stall disappears; the CPU backend remains the
    ///     default because it is the known-good path on this device.
    ///
    /// The CPU backend allocates with Allocator.Temp while reading results, so
    /// it must stay on the main thread - a background thread fails with
    /// "ArgumentNullException: destination".
    ///
    /// The network is serialised to the Sentis format at editor time because
    /// ONNX parsing is editor-only. Non-16:9 sources are aspect-fitted into the
    /// fixed 336x182 input, so 720p / 1080p / 4:3 / wider files all work.
    /// </summary>
    public sealed class ZipDepthSource : ITemporalDepthSource, IWarmupDepthSource, IDisposable
    {
        private const string ModelFileName = "zipdepth_base_gpu_512x288_fp16.tflite";
        // Experimental fourth 3D mode (Neural NPU): zipdepth_base_npu.pth
        // exported to unfold-free TFLite. INT8 is tried via NNAPI first; the
        // leaner NPU-architecture FP16 export is the GPU fallback. Modes 0-2
        // keep using ModelFileName above.
        private const string NpuModelFileName = "zipdepth_base_npu_512x288_int8.tflite";
        private const string NpuGpuModelFileName = "zipdepth_base_npu_512x288_fp16_v3.tflite";

        // Must match the exported TFLite model and AmbientZipDepthBridge.
        private const int InputWidth = 512;
        private const int InputHeight = 288;

        // Motion analysis runs on a half-resolution luma so the block matcher
        // keeps the same cost as before even though the model is 4x bigger.
        private const int MotionWidth = 256;
        private const int MotionHeight = 144;

        // Capture on every throttled UpdateDepth call. DepthPipeline already
        // limits calls to profile.depthUpdatesPerSecond (12/18/24) and the
        // _busy guard below is the real limiter while inference is running.
        // The old 0.05 s value accumulated *frame* deltas inside a throttled
        // call (about 15 ms per 83 ms), which added ~330 ms between captures.
        private const float CaptureInterval = 0f;

        // Main-thread time spent scheduling layers per frame. A GPU layer costs
        // ~0.03 ms to dispatch, but the GPU needs ~200 ms for the whole net, so
        // dispatching faster than that only builds a queue: the final readback
        // then blocks for the entire backlog (measured 200-230 ms, fps 18).
        // Pacing the dispatch keeps the GPU and the renderer interleaved, and
        // the readback below is asynchronous anyway.
        private const float LayerBudgetSeconds = 0.0006f;
        private const float GpuLayerBudgetSeconds = 0.0012f;

        // GPU: run the model in one dispatch instead of spreading 544 layers
        // over ~9 frames. Slicing is what made a map take 0.26 s (and updates
        // arrive only ~3.7 times a second); the CPU backend must stay sliced
        // because it runs on the main thread.
        private const bool SliceInference = true;

        // Contrast curve of the depth map. The raw normalised depth is centred
        // on the frame mean and passed through tanh, so every object moves by
        // its own depth (the picture and the relief always agree) while the
        // extremes are compressed instead of clipping into plateaus.
        private const float ShapeGain = 2.2f;

        // Above this mean per-pixel change the new map is treated as a cut and
        // the history is dropped, so a hard scene change cannot ghost. Raised
        // from 0.20: with a ~0.3 s stale map an ordinary pan already produced
        // 0.2, so the history and the bounds kept snapping -> "depth jumps".
        private const float CutThreshold = 0.34f;

        // Motion damping. The map trails the picture by one inference (~0.3 s),
        // so during fast motion the relief belongs to an older frame. Easing
        // the warp off turned every dissolve/pan into the whole surface
        // flattening and growing back, which read as the relief "rebuilding".
        // Disabled: a slightly stale relief is less noticeable than that.
        private const float MotionSmoothing = 0.35f;
        private const float MotionLow = 0.012f;
        private const float MotionHigh = 0.05f;

        // 0.70 flattened the whole relief on any pan; 0 leaves a stale map at
        // full strength and the edges tear. 0.25 was the measured balance in
        // build 66 - do not disable this again.
        private static float MotionDamping => DepthTuning.MotionDamping;

        // Scene-cut detection on the same small luma frames. A cut must reset
        // the stabilisers and SNAP the new map; cross-fading between two
        // different shots is what produced the visible "reconstruction".
        private const int SceneCutHistogramBins = 16;
        private const float SceneCutHistogramThreshold = 0.55f;
        // Spatial cut detector for abrupt content changes on a similar
        // background (e.g. a face jumping from the left to the right side):
        // a global luma histogram barely moves, but a large fraction of 16x16
        // luma blocks change and block matching cannot explain it by a pan.
        private const float CutBlockLumaDiff = 0.06f;
        private const float CutChangedBlockFraction = 0.12f;
        private const double CutShiftMinMse = 0.004;
        private const double CutShiftBestRatio = 0.5;
        private const int KeyCutGridW = 64;
        private const int KeyCutGridH = 36;

        // If the backend stops answering while 3D is on, give up and let the
        // video play smoothly in 2D instead of fighting the compositor.
        private const float StallSeconds = 12f;

        // Luma change is measured per readback (~0.05 s) but the thresholds
        // above were calibrated over one inference (~0.27 s), so the measured
        // difference is scaled to this window before comparing.
        private const float MotionReference = 0.27f;

        // Robust depth range. A single bright pixel used to set max, which
        // rescaled the whole map and made the relief visibly jump between
        // updates. Percentiles ignore those outliers, and the bounds are
        // smoothed over time so a small change cannot move the entire surface.
        private const int HistogramBins = 64;
        private const float LowPercentile = 0.02f;
        private const float HighPercentile = 0.98f;
        private const float MinDepthSpan = 0.02f;

        // Bounds and centre stay FIXED within a shot: any per-map movement of
        // them rescales the whole surface and reads as the relief slowly
        // inflating or rebuilding ("достраивание"). Affine alignment to the
        // map already on screen handles the network's scale/offset drift, so
        // the normalisation has no reason to move between maps at all. They
        // only jump on a real scene change (drift > 25% of the range).
        // Bounds follow slowly but MUST keep up with the shot. Freezing them
        // (0.00-0.02) saturates the relief and produces edge artefacts.
        private const float BoundStep = 0.08f;
        private const float CutBoundsDrift = 1.2f;

        // A frame that does not change cannot need a new depth map. This is
        // measured on the same 252x140 luma the network sees; measured noise
        // on a still shot is 0.002-0.010, a slow pan is 0.029.
        private const float StaticMotion = 0.018f;
        private const float StaticHold = 0.15f;

        // Mean byte change below which a new map is considered the same relief
        // (2.5 of 255 levels). Prevents the surface from being rebuilt by noise.
        private static float MapChangeThreshold => DepthTuning.MapChangeThreshold;

        private static readonly float[] Mean = { 0.485f, 0.456f, 0.406f };
        private static readonly float[] Std = { 0.229f, 0.224f, 0.225f };

        private readonly MonoBehaviour _host;

        // Keyframe-only mode for FlowDepthSource: inference, readback and
        // BuildDepthMap run exactly as in Neural mode, but the result is
        // tagged with the capture frame token and handed out through
        // TryTakeKeyframe() instead of going through ApplyResult/EMA/blend.
        private readonly bool _keyframeOnly;
        private readonly bool _experimental;
        // Split timings for the experimental Neural NPU mode (mode 3 only).
        private readonly Stopwatch _applyWatch = new Stopwatch();
        private readonly Stopwatch _phaseWatch = new Stopwatch();
        private float _lastPackMs;
        private float _lastWaitMs;
        private float _lastPostMs;
        private float _lastApplyMs;
        private float _lastUploadMs;
        private long _captureToken;
        private long _pendingToken;
        private byte[] _keyframeMap;
        private long _keyframeToken;
        private bool _hasKeyframe;
        private readonly int[] _kfHistogram = new int[SceneCutHistogramBins];
        private readonly int[] _kfPrevHistogram = new int[SceneCutHistogramBins];
        private bool _kfHasHistogram;
        private volatile bool _kfCutPending;
        private long _kfCutToken;

        private Model _model;
        private Worker _worker;
        private bool _usingGpu;
        private string _backendName = "CPU";
        private Tensor<float> _input;
        private float[] _values;
        private float[] _normalized;
        private float[] _relief;
        private float[] _previous;
        private float[] _blur;
        private int[] _histogram;
        private float _lowBound;
        private float _highBound;
        private bool _hasBounds;
        private float _center;
        private bool _hasCenter;
        private bool _hasPrevious;
        private Coroutine _inference;
        private Stopwatch _watch;

        private readonly float[] _motionFrame = new float[MotionWidth * MotionHeight];
        private readonly float[] _motionPrevious = new float[MotionWidth * MotionHeight];
        private bool _hasMotionPrevious;
        private float _motion;
        private float _motionTime;
        private float _motionScaleTarget = 1f;

        // Accumulated picture movement since the map now on screen was made.
        // The renderer uses it to carry that map along with the video between
        // two network results, which is what removes the visible "steps".
        private float _warpX;
        private float _warpY;

        // Movement since the inference currently in flight captured its frame.
        // When its map arrives it is this far behind the picture, so the new
        // map must start with this offset instead of with a zero one.
        private float _infWarpX;
        private float _infWarpY;

        // Same idea as the translation warp, but for a dolly / zoom. Camera
        // approach moves picture features away from the centre; a pure UV
        // offset cannot carry a stale depth map with that, so every new map
        // re-aligns its silhouettes with a jump. This zoom factor fixes it.
        private float _warpScale = 1f;
        private float _infWarpScale = 1f;
        private float _staticSince = -1f;
        private bool _static;
        private int _staticInferences;

        /// <summary>
        /// 1 = full depth, lower while the picture is moving faster than the
        /// depth map can follow. Applied to the warp strength by the screen.
        /// </summary>
        public float MotionScale { get; private set; } = 1f;

        /// <summary>
        /// How fast the picture is changing (mean luma difference per readback).
        /// The smoother uses it to decide how much it may lag behind.
        /// </summary>
        public float Motion => _motion;

        /// <summary>
        /// UV offset for sampling the shown map as if it belonged to the
        /// current video frame. Y is flipped because the depth texture is
        /// uploaded bottom-up.
        /// </summary>
        public Vector2 WarpUv => new Vector2(
            Mathf.Clamp(_warpX / MotionWidth * DepthTuning.WarpShift * (1f + DepthTuning.Extrapolate), -0.14f, 0.14f),
            Mathf.Clamp(-_warpY / MotionHeight * DepthTuning.WarpShift * (1f + DepthTuning.Extrapolate), -0.14f, 0.14f));

        /// <summary>UV scale that carries the shown map through a camera zoom.</summary>
        public float DepthZoom => Mathf.Clamp(_warpScale, 0.985f, 1.015f);

        /// <summary>
        /// Difference (0..1 of the full range) between the newest map and the
        /// one on screen. Near zero on a still shot, large after a cut; the
        /// smoother uses it to show a changed map immediately.
        /// </summary>
        public float MapChange { get; private set; }

        /// <summary>Mean of the relief bytes that were uploaded, 0..1.</summary>
        public float DepthMean { get; private set; } = 0.5f;

        private Material _preprocess;

        private RenderTexture _inputRT;
        private Texture2D _rawDepth;

        private bool _busy;
        private bool _readbackPending;
        private float _pendingTime;
        private float _timer;
        private float _averageMs;
        private int _samples;

        private Vector2 _uvScale = Vector2.one;
        private Vector2 _uvOffset = Vector2.zero;

        private Texture _lastVideo;
        private long _lastCapturedToken = long.MinValue;
        private bool _started;
        private bool _ready;
        private bool _failed;
        private bool _disposed;

        // Reused scratch buffers. Readbacks happen up to 20 times a second;
        // allocating 141 KB each time used to feed the GC and cause hitches.
        private byte[] _readbackBuffer;
        private readonly double[] _leftError = new double[21];
        private readonly double[] _rightError = new double[21];

        // Java side of ZipDepth. All inference happens on a Java worker
        // thread; Unity only submits a frame and polls for a finished map.
        private AndroidJavaObject _bridge;
        private float _bridgeMs;
        private byte[] _rgbBuffer;
        private byte[] _rgbBufferB;
        private byte[] _rgbaBufferA;
        private byte[] _rgbaBufferB;
        private byte[] _deferredRaw;
        private byte[] _pendingPixels;
        private int _rgbIndex;
        private int _rgbaIndex;
        private ExperimentalPostWorker _experimentalPost;
        private long _postGeneration;
        private long _cutGeneration;
        private long _pendingCutGeneration;
        private float _changedBlockFraction;
        private double _shiftZeroError;
        private double _shiftBestError;
        private float _captureStartedAt;
        private bool _warnedReadbackSize;

        // Luma histograms for scene-cut detection.
        private readonly int[] _sceneHistogram = new int[SceneCutHistogramBins];
        private readonly int[] _sceneHistogramPrev = new int[SceneCutHistogramBins];
        private readonly float[] _kfLuma = new float[KeyCutGridW * KeyCutGridH];
        private readonly float[] _kfLumaPrev = new float[KeyCutGridW * KeyCutGridH];
        private bool _hasSceneReference;
        private bool _sceneCutPending;

        // Warm-up runs one discarded inference at startup so Sentis has
        // compiled its GPU kernels before any video frame needs a depth map.
        private bool _warmUpRequested;
        private float _readyAt;
        private float _inferenceStartedAt;

        // Map timing / temporal blend. The two R8 textures are swapped when a
        // new map arrives; the screen shader lerps between them on the GPU.
        private Texture2D _mapA;
        private Texture2D _mapB;
        private Texture2D _currentMap;
        private Texture2D _previousMap;
        private byte[] _applied;
        private byte[] _blended;
        private bool _needsBlit;
        private bool _snapNext;
        private bool _hasMap;
        private float _mapTime;
        private float _lastDepthResultAt;
        private float _blend = 1f;

        public ZipDepthSource(MonoBehaviour host, bool keyframeOnly = false, bool experimental = false)
        {
            _host = host;
            _keyframeOnly = keyframeOnly;
            _experimental = experimental;
        }

        /// <summary>
        /// Returns the newest map produced in keyframe-only mode together with
        /// the frame token of the captured frame. The caller owns the array.
        /// </summary>
        public bool TryTakeKeyframe(out byte[] map, out long token, out int version)
        {
            version = _version;

            if (!_hasKeyframe)
            {
                map = null;
                token = 0;
                return false;
            }

            map = _keyframeMap;
            token = _keyframeToken;
            _keyframeMap = null;
            _hasKeyframe = false;
            return true;
        }

        public string DisplayName
        {
            get
            {
                if (_failed)
                    return "Depth model unavailable";
                if (!_ready)
                    return "Loading Depth Anything V2...";
                return $"ZipDepth ({_backendName})";
            }
        }

        /// <summary>
        /// False while LoadRoutine is still creating the TFLite bridge;
        /// becomes true once the model is ready, failed, or was never started.
        /// The launch splash uses this to keep the init burst behind the card.
        /// </summary>
        public bool WarmupSettled => !_started || _ready || _failed || _disposed;

        public Vector2 UvScale => _uvScale;
        public Vector2 UvOffset => _uvOffset;
        public float AverageMilliseconds => _averageMs;

        /// <summary>
        /// The network input is a fixed 16:9 canvas, so other aspects are fitted
        /// inside it with black bars; the shader skips the bars.
        /// </summary>
        public void SetSourceAspect(float aspect)
        {
            if (aspect <= 0.01f)
                return;

            var inputAspect = (float)InputWidth / InputHeight;
            var scaleX = 1f;
            var scaleY = 1f;

            if (aspect > inputAspect)
                scaleY = inputAspect / aspect;
            else
                scaleX = aspect / inputAspect;

            _uvScale = new Vector2(scaleX, scaleY);
            _uvOffset = new Vector2((1f - scaleX) * 0.5f, (1f - scaleY) * 0.5f);
        }

        public void Initialize()
        {
            if (_started)
                return;

            _started = true;

            var preprocess = Shader.Find("KuruPlayer/DepthPreprocess");

            if (preprocess == null)
            {
                Fail("depth shaders not found");
                return;
            }

            _preprocess = new Material(preprocess) { name = "DepthPreprocess" };

            _host.StartCoroutine(LoadRoutine());
        }

        /// <summary>
        /// Startup entry point: load the model and run one throwaway inference
        /// before any playback starts, so the first real 3D frame never pays
        /// for model copy, worker creation or shader compilation.
        /// </summary>
        public void Prewarm()
        {
            if (_started)
                return;

            _warmUpRequested = true;
            Initialize();
        }

        /// <summary>
        /// Called on the rising edge of the 3D switch (and after an automatic
        /// stall fallback). Without this, a stale "stalled" timestamp kept
        /// tripping the guard immediately every time the user re-enabled 3D.
        /// </summary>
        public void Recover()
        {
            if (_inference != null && _host != null)
            {
                _host.StopCoroutine(_inference);
                _inference = null;
            }

            _busy = false;
            _readbackPending = false;
            _pendingTime = 0f;
            _timer = 0f;
            _pending = null;
            _failed = false;

            var now = Time.realtimeSinceStartup;
            _inferenceStartedAt = now;
            _mapTime = now;
            _lastDepthResultAt = now;
            _readyAt = now;

            _static = false;
            _staticSince = -1f;
            _sceneCutPending = false;
            _postGeneration++;
            _cutGeneration++;
            _pendingCutGeneration = 0;
            _kfCutPending = false;
            _kfCutToken = 0;
            _kfHasHistogram = false;
            _pendingPixels = null;
            _pendingToken = 0;
            _snapNext = true;

            _warpX = 0f;
            _warpY = 0f;
            _warpScale = 1f;
            _infWarpX = 0f;
            _infWarpY = 0f;
            _infWarpScale = 1f;

            _motionScaleTarget = 1f;
            MotionScale = 1f;
        }

        /// <summary>
        /// Builds the inference worker. The GPU backend is preferred because a
        /// single ResNet block takes 200-350 ms on the CPU backend and that runs
        /// on the main thread, which is what makes 3D mode stutter. If compute
        /// shaders are unavailable the code falls back to CPU automatically.
        /// </summary>
        private void CreateWorker()
        {
            if (AppState.GpuDepth)
            {
                try
                {
                    _worker = new Worker(_model, BackendType.GPUCompute);
                    _usingGpu = true;
                    UnityEngine.Debug.Log("[KuruPlayer] Depth backend: GPU compute.");
                    return;
                }
                catch (Exception ex)
                {
                    UnityEngine.Debug.LogWarning($"[KuruPlayer] GPU depth backend failed ({ex.Message}); using CPU.");
                }
            }

            try
            {
                _worker = new Worker(_model, BackendType.CPU);
                _usingGpu = false;
                UnityEngine.Debug.Log("[KuruPlayer] Depth backend: CPU.");
            }
            catch (Exception ex)
            {
                Fail($"CPU worker creation failed: {ex.Message}");
            }
        }

        /// <summary>
        /// A GPU worker can fail halfway through a model (unsupported op), which
        /// would leave 3D dead. Drop back to CPU once and keep going.
        /// </summary>
        private bool FallBackToCpu()
        {
            // The Java bridge already falls back to a CPU interpreter when the
            // GPU delegate cannot be created; nothing to rebuild on this side.
            _usingGpu = false;
            AppState.GpuDepth = false;
            return true;
        }

        private IEnumerator LoadRoutine()
        {
            var path = Path.Combine(Application.persistentDataPath, ModelFileName);

            if (!File.Exists(path))
            {
                var source = Path.Combine(Application.streamingAssetsPath, ModelFileName);
                UnityEngine.Debug.Log("[KuruPlayer] Copying depth model (one-time)...");

                if (Application.platform == RuntimePlatform.Android)
                {
                    using (var request = UnityWebRequest.Get(source))
                    {
                        request.downloadHandler = new DownloadHandlerFile(path);
                        yield return request.SendWebRequest();

                        if (request.result != UnityWebRequest.Result.Success)
                        {
                            Fail($"model copy failed: {request.error}");
                            yield break;
                        }
                    }
                }
                else
                {
                    try
                    {
                        File.Copy(source, path, true);
                    }
                    catch (Exception ex)
                    {
                        Fail($"model copy failed: {ex.Message}");
                        yield break;
                    }
                }
            }

            if (_disposed)
                yield break;

            // Experimental mode (3D mode 3): materialize zipdepth_base_npu
            // INT8 for the NNAPI-first attempt and the leaner NPU FP16 export
            // as the GPU fallback. Modes 0-2 keep using ModelFileName above.
            string npuPath = null;
            string npuGpuPath = null;
            if (_experimental)
            {
                npuPath = Path.Combine(Application.persistentDataPath, NpuModelFileName);
                if (!File.Exists(npuPath))
                {
                    var npuSource = Path.Combine(Application.streamingAssetsPath, NpuModelFileName);
                    if (Application.platform == RuntimePlatform.Android)
                    {
                        using (var request = UnityWebRequest.Get(npuSource))
                        {
                            request.downloadHandler = new DownloadHandlerFile(npuPath);
                            yield return request.SendWebRequest();
                            if (request.result != UnityWebRequest.Result.Success)
                            {
                                UnityEngine.Debug.LogWarning("[KuruPlayer] Depth NPU model copy failed: " +
                                    request.error + "; using GPU model");
                                npuPath = null;
                            }
                        }
                    }
                    else
                    {
                        try { File.Copy(npuSource, npuPath, true); }
                        catch { npuPath = null; }
                    }
                }
                if (_disposed)
                    yield break;
            }

            // Hybrid keyframes also use the leaner GPU-compatible fp16 v3;
            // Neural (mode 0) deliberately stays on the proven old GPU model.
            if (_experimental || _keyframeOnly)
            {
                npuGpuPath = Path.Combine(Application.persistentDataPath, NpuGpuModelFileName);
                if (!File.Exists(npuGpuPath))
                {
                    var npuGpuSource = Path.Combine(Application.streamingAssetsPath, NpuGpuModelFileName);
                    if (Application.platform == RuntimePlatform.Android)
                    {
                        using (var request = UnityWebRequest.Get(npuGpuSource))
                        {
                            request.downloadHandler = new DownloadHandlerFile(npuGpuPath);
                            yield return request.SendWebRequest();
                            if (request.result != UnityWebRequest.Result.Success)
                            {
                                UnityEngine.Debug.LogWarning("[KuruPlayer] Depth NPU FP16 model copy failed: " +
                                    request.error + "; falling back to the old GPU model");
                                npuGpuPath = null;
                            }
                        }
                    }
                    else
                    {
                        try { File.Copy(npuGpuSource, npuGpuPath, true); }
                        catch { npuGpuPath = null; }
                    }
                }
                if (_disposed)
                    yield break;
            }

            var useNpuModel = _experimental && !string.IsNullOrEmpty(npuPath) && File.Exists(npuPath);
            var useNpuGpu = (_experimental || _keyframeOnly) &&
                !string.IsNullOrEmpty(npuGpuPath) && File.Exists(npuGpuPath);
            var hybridV3 = !_experimental && _keyframeOnly && useNpuGpu;
            var useSixArgBridge = _experimental || hybridV3;
            string bridgeModelPath;
            int bridgePreference;
            string bridgeFallbackPath;
            string secondaryGpuFallbackPath;
            string modelLabel;
            if (_experimental)
            {
                bridgeModelPath = useNpuModel ? npuPath : (useNpuGpu ? npuGpuPath : path);
                bridgePreference = useNpuModel ? 1 : AppState.DepthBackendPreference;
                bridgeFallbackPath = useNpuModel ? (useNpuGpu ? npuGpuPath : path) : "";
                secondaryGpuFallbackPath = useNpuModel && useNpuGpu ? path : "";
                modelLabel = useNpuModel
                    ? (useNpuGpu ? "NPU int8 + NPU fp16 GPU fallback" : "NPU int8 + old GPU fp16 fallback")
                    : (useNpuGpu ? "NPU fp16 GPU fallback (int8 asset missing)" : "GPU fallback (NPU assets missing)");
            }
            else if (hybridV3)
            {
                bridgeModelPath = npuGpuPath;
                bridgePreference = AppState.DepthBackendPreference;
                bridgeFallbackPath = npuGpuPath;
                secondaryGpuFallbackPath = path;
                modelLabel = "Hybrid GPU fp16 v3 + old GPU fp16 fallback";
            }
            else
            {
                bridgeModelPath = path;
                bridgePreference = AppState.DepthBackendPreference;
                bridgeFallbackPath = "";
                secondaryGpuFallbackPath = "";
                modelLabel = _keyframeOnly ? "Hybrid GPU fp16 (v3 asset missing)" : "GPU fp16";
            }
            UnityEngine.Debug.Log("[KuruPlayer] Depth model path: " + modelLabel);

            UnityEngine.Debug.Log("[KuruPlayer] Creating ZipDepth TFLite bridge...");

            if (Application.platform != RuntimePlatform.Android)
            {
                Fail("ZipDepth requires Android / TFLite GPU");
                yield break;
            }

            // The app linker namespace only permits /data, so the vendor
            // OpenCL runtime must be copied into the app's *internal* cache
            // (Application.temporaryCachePath is external and not permitted).
            string workDir = Application.temporaryCachePath;
            try
            {
                using (var up = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = up.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var cache = activity.Call<AndroidJavaObject>("getCacheDir"))
                    workDir = cache.Call<string>("getAbsolutePath");
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning($"[KuruPlayer] internal cache path unavailable: {ex.Message}");
            }

            using (var cls = new AndroidJavaClass("AmbientZipDepthBridge"))
            {
                // createAsync returns immediately and loads the TFLite model,
                // delegate and warm-up on the Java worker thread. The old
                // blocking create() held the Unity main thread for ~1 s, which
                // was the freeze 2 s after the interface appeared.
                // Mode 3 (experimental): preference 1 = NNAPI/Hexagon first
                // (rejection cached in workDir), then the new NPU FP16 GPU
                // fallback, with the old GPU model as a last-resort secondary
                // fallback. Modes 0-2 keep the exact 5-argument GPU call.
                if (useSixArgBridge)
                {
                    _bridge = cls.CallStatic<AndroidJavaObject>("createAsync", bridgeModelPath, AppState.GpuDepth,
                        workDir, bridgePreference, bridgeFallbackPath, secondaryGpuFallbackPath);
                }
                else
                {
                    _bridge = cls.CallStatic<AndroidJavaObject>("createAsync", bridgeModelPath, AppState.GpuDepth,
                        workDir, bridgePreference, bridgeFallbackPath);
                }

                if (_bridge == null)
                {
                    Fail($"ZipDepth bridge failed: {cls.CallStatic<string>("lastError")}");
                    yield break;
                }

                // Poll at ~10 Hz instead of every frame: the worker needs
                // hundreds of milliseconds anyway and the main thread has
                // better things to do during startup.
                var nextPoll = 0f;

                while (!_disposed)
                {
                    if (Time.realtimeSinceStartup >= nextPoll)
                    {
                        if (_bridge.Call<bool>("isReady") || _bridge.Call<bool>("hasFailed"))
                            break;
                        nextPoll = Time.realtimeSinceStartup + 0.1f;
                    }

                    yield return null;
                }

                if (_disposed)
                {
                    CloseBridge();
                    yield break;
                }

                var failed = _bridge.Call<bool>("hasFailed");
                var message = cls.CallStatic<string>("lastError");

                if (failed)
                {
                    Fail($"ZipDepth bridge failed: {message}");
                    CloseBridge();
                    yield break;
                }

                if (!string.IsNullOrEmpty(message))
                    UnityEngine.Debug.LogWarning($"[KuruPlayer] ZipDepth backend note: {message}");

                _usingGpu = _bridge.Call<bool>("isGpu");
                _backendName = _bridge.Call<string>("backend");

                UnityEngine.Debug.Log($"[KuruPlayer] Depth backend: {_backendName} " +
                                      $"(preference {AppState.DepthBackendName})");
            }

            if (_disposed)
            {
                CloseBridge();
                yield break;
            }

            _watch = new Stopwatch();

            _inputRT = new RenderTexture(InputWidth, InputHeight, 0, RenderTextureFormat.ARGB32)
            {
                name = "DepthInput",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false,
                autoGenerateMips = false
            };
            _inputRT.Create();

            _rawDepth = NewDepthTexture("DepthMapA");
            _mapA = _rawDepth;
            _mapB = NewDepthTexture("DepthMapB");
            _currentMap = _mapA;
            _previousMap = _mapB;

            _readbackBuffer = new byte[InputWidth * InputHeight * 4];
            _applied = new byte[InputWidth * InputHeight];

            _ready = true;
            _readyAt = Time.realtimeSinceStartup;
            _lastDepthResultAt = _readyAt;
            UnityEngine.Debug.Log($"[KuruPlayer] Depth model ready: {DisplayName}, {InputWidth}x{InputHeight}.");

            // Do NOT run a throwaway inference here: slicing 544 layers
            // competes with the player even on an idle menu and was the
            // startup hitch in build 67. Loading + worker creation is enough.
            _warmUpRequested = false;
        }

        private static Texture2D NewDepthTexture(string name)
        {
            return new Texture2D(InputWidth, InputHeight, TextureFormat.R8, false, true)
            {
                name = name,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
        }

        /// <summary>
        /// RGBA32 rows from AsyncGPUReadback are bottom-up; the tensor wants
        /// top-down.
        /// </summary>
        private void FillInput(byte[] rgba)
        {
            var plane = InputHeight * InputWidth;

            for (var y = 0; y < InputHeight; y++)
            {
                var srcRow = (InputHeight - 1 - y) * InputWidth;
                var dstRow = y * InputWidth;

                for (var x = 0; x < InputWidth; x++)
                {
                    var s = (srcRow + x) * 4;
                    var d = dstRow + x;

                    _values[d] = (rgba[s] / 255f - Mean[0]) / Std[0];
                    _values[plane + d] = (rgba[s + 1] / 255f - Mean[1]) / Std[1];
                    _values[2 * plane + d] = (rgba[s + 2] / 255f - Mean[2]) / Std[2];
                }
            }
        }

        /// <summary>
        /// Cheap block matching on the small luma frames we already have.
        /// Finds the translation between two consecutive captures and adds it
        /// to the warp, so the displayed depth map follows a panning picture
        /// even though the network only updates a few times a second.
        /// </summary>
        private void EstimateShift()
        {
            // Estimate motion ALWAYS. Block matching is robust while the
            // picture moves fast, which is exactly when the old relief would
            // otherwise land on the wrong pixels of the new frame; disabling
            // it during motion (_motion > 0.25) made Motion warp useless.
            if (!_hasMotionPrevious)
            {
                _warpX = Mathf.Lerp(_warpX, 0f, 0.15f);
                _warpY = Mathf.Lerp(_warpY, 0f, 0.15f);
                _warpScale = Mathf.Lerp(_warpScale, 1f, 0.15f);
                _infWarpScale = 1f;
                _shiftZeroError = 0.0;
                _shiftBestError = 0.0;
                return;
            }

            const int step = 7;
            const int margin = 8;
            const int maxShift = 10;
            var half = MotionWidth / 2;

            var best = double.MaxValue;
            var bestX = 0;
            var bestY = 0;
            var zeroError = double.MaxValue;

            // Separate errors for the left and right halves at dy = 0. A
            // camera approach pushes opposite halves in opposite directions,
            // which is invisible to a single global translation fit.
            System.Array.Clear(_leftError, 0, _leftError.Length);
            System.Array.Clear(_rightError, 0, _rightError.Length);
            var leftCount = 0;
            var rightCount = 0;

            for (var dy = -maxShift; dy <= maxShift; dy++)
            {
                for (var dx = -maxShift; dx <= maxShift; dx++)
                {
                    var error = 0.0;
                    var count = 0;
                    var leftSum = 0.0;
                    var rightSum = 0.0;

                    for (var y = margin; y < MotionHeight - margin; y += step)
                    {
                        var row = y * MotionWidth;

                        for (var x = margin; x < MotionWidth - margin; x += step)
                        {
                            var px = x + dx;
                            var py = y + dy;

                            if (px < 0 || px >= MotionWidth || py < 0 || py >= MotionHeight)
                                continue;

                            var delta = _motionFrame[row + x] - _motionPrevious[py * MotionWidth + px];
                            var squared = delta * delta;
                            error += squared;
                            count++;

                            if (dy == 0)
                            {
                                if (x < half)
                                {
                                    leftSum += squared;
                                    leftCount++;
                                }
                                else
                                {
                                    rightSum += squared;
                                    rightCount++;
                                }
                            }
                        }
                    }

                    if (count == 0)
                        continue;

                    error /= count;

                    if (dx == 0 && dy == 0)
                        zeroError = error;

                    if (error < best)
                    {
                        best = error;
                        bestX = dx;
                        bestY = dy;
                    }

                    if (dy == 0)
                    {
                        _leftError[dx + maxShift] = leftCount > 0 ? leftSum / leftCount : double.MaxValue;
                        _rightError[dx + maxShift] = rightCount > 0 ? rightSum / rightCount : double.MaxValue;
                    }
                }
            }

            _shiftZeroError = zeroError;
            _shiftBestError = best;

            // Reject a fit that is not clearly better than "no motion": it
            // would smear the map on dissolves and texture-less shots.
            if (best > zeroError * 0.8)
                return;

            // A match of current(x) against previous(x + d) means the picture
            // moved by -d; the old map has to travel the same way.
            _warpX = Mathf.Clamp(_warpX - bestX, -16f, 16f);
            _warpY = Mathf.Clamp(_warpY - bestY, -16f, 16f);
            _infWarpX = Mathf.Clamp(_infWarpX - bestX, -16f, 16f);
            _infWarpY = Mathf.Clamp(_infWarpY - bestY, -16f, 16f);

            var leftDx = 0;
            var rightDx = 0;
            var leftBest = double.MaxValue;
            var rightBest = double.MaxValue;

            for (var i = 0; i < _leftError.Length; i++)
            {
                if (_leftError[i] < leftBest)
                {
                    leftBest = _leftError[i];
                    leftDx = i - maxShift;
                }

                if (_rightError[i] < rightBest)
                {
                    rightBest = _rightError[i];
                    rightDx = i - maxShift;
                }
            }

            // Scale about the centre: left and right displacements differ by
            // (scale - 1) * halfWidth. Sample the stale map with the inverse.
            var pictureScale = 1f + (leftDx - rightDx) / (float)half;
            pictureScale = Mathf.Clamp(pictureScale, 0.94f, 1.06f);

            var samplingScale = Mathf.Clamp(1f / pictureScale, 0.94f, 1.06f);
            _warpScale = Mathf.Clamp(Mathf.Lerp(_warpScale, samplingScale, 0.025f), 0.985f, 1.015f);
            _infWarpScale = Mathf.Clamp(_infWarpScale * samplingScale, 0.985f, 1.015f);
        }

        /// <summary>
        /// Mean absolute luma change per pixel since the previous capture, i.e.
        /// over the exact window the depth map is behind the picture. Runs on
        /// every readback: it decides both the warp damping and whether the map
        /// needs to be recomputed at all.
        /// </summary>
        private bool UpdateMotion(byte[] rgba)
        {
            var cutNow = false;
            var histCut = false;
            System.Array.Clear(_sceneHistogram, 0, SceneCutHistogramBins);

            // Half-resolution luma sampled from the 512x288 bottom-up RGBA
            // readback. Keeps the block matcher at its old cost.
            for (var y = 0; y < MotionHeight; y++)
            {
                var srcRow = (InputHeight - 1 - y * 2) * InputWidth;
                var dstRow = y * MotionWidth;

                for (var x = 0; x < MotionWidth; x++)
                {
                    var s = (srcRow + x * 2) * 4;
                    var luma = (rgba[s] + rgba[s + 1] + rgba[s + 2]) * (1f / 765f);
                    _motionFrame[dstRow + x] = luma;

                    var bin = (int)(luma * (SceneCutHistogramBins - 1) + 0.5f);
                    if (bin < 0) bin = 0;
                    else if (bin >= SceneCutHistogramBins) bin = SceneCutHistogramBins - 1;
                    _sceneHistogram[bin]++;
                }
            }

            // A real cut changes the distribution of brightness, not just the
            // mean change. Using the histogram avoids mistaking a fast pan for
            // a new shot (the old _motion > 0.16 cut rule fired constantly).
            if (_hasSceneReference)
            {
                var histogramDistance = 0f;
                var total = _motionFrame.Length;

                for (var b = 0; b < SceneCutHistogramBins; b++)
                {
                    histogramDistance += Mathf.Abs(
                        _sceneHistogram[b] - _sceneHistogramPrev[b]) / total;
                }

                // `_motion` is still the previous readback's value here (it
                // is updated further below), matching the original ordering.
                if (histogramDistance > SceneCutHistogramThreshold && _motion > 0.08f)
                    histCut = true;
            }

            System.Array.Copy(_sceneHistogram, _sceneHistogramPrev, SceneCutHistogramBins);
            _hasSceneReference = true;

            if (_hasMotionPrevious)
            {
                const int blockSize = 16;
                var blocksX = MotionWidth / blockSize;
                var blocksY = MotionHeight / blockSize;
                var changedBlocks = 0;
                double diff = 0.0;

                for (var by = 0; by < blocksY; by++)
                {
                    var baseY = by * blockSize;
                    for (var bx = 0; bx < blocksX; bx++)
                    {
                        var baseX = bx * blockSize;
                        double sumAbs = 0.0;
                        for (var iy = 0; iy < blockSize; iy++)
                        {
                            var row = (baseY + iy) * MotionWidth + baseX;
                            for (var ix = 0; ix < blockSize; ix++)
                            {
                                var d = _motionFrame[row + ix] - _motionPrevious[row + ix];
                                sumAbs += d < 0.0 ? -d : d;
                            }
                        }
                        diff += sumAbs;
                        if (sumAbs / (blockSize * blockSize) > CutBlockLumaDiff)
                            changedBlocks++;
                    }
                }
                _changedBlockFraction = changedBlocks / (float)(blocksX * blocksY);

                // The readback window is ~0.05 s, the inference window was
                // ~0.27 s. Rescale to the inference window so the thresholds
                // keep the calibrated values (still 0.002-0.010, slow pan
                // 0.029, fast pan 0.075) instead of shrinking five times.
                var now = Time.realtimeSinceStartup;
                var window = Mathf.Clamp(now - _motionTime, 0.02f, 0.5f);
                _motionTime = now;

                var motion = (float)(diff / _motionFrame.Length * (MotionReference / window));
                _motion = Mathf.Lerp(_motion, motion, MotionSmoothing);
                // Weaken the relief while the picture moves faster than the
                // depth network can follow: a stale, weaker warp reads as a
                // soft background instead of an obviously lagging surface.
                var scaleTarget = 1f - MotionDamping * Mathf.SmoothStep(0f, 1f,
                    Mathf.InverseLerp(MotionLow, MotionHigh, _motion));
                // Ramped once per frame in TickDisplay, not once per readback.
                _motionScaleTarget = scaleTarget;

                // Freeze the map while the picture stands still. Without this
                // every still shot kept re-inferring and each new map shifted
                // the relief slightly, which is what read as the 3D "building
                // itself" once per second.
                var staticNow = Time.realtimeSinceStartup;

                if (!_static)
                {
                    if (_motion < StaticMotion)
                    {
                        if (_staticSince < 0f)
                            _staticSince = staticNow;

                        if (staticNow - _staticSince > StaticHold)
                        {
                            _static = true;
                            _staticSince = -1f;
                            _staticInferences = 0;
                            UnityEngine.Debug.Log("[KuruPlayer] Depth frozen: static frame.");
                        }
                    }
                    else
                    {
                        // Not frozen: any motion clears the timer.
                        _staticSince = -1f;
                    }
                }
                else if (_motion > StaticMotion * 2f)
                {
                    // Hysteresis: only clear motion resumes. A value hovering
                    // right at StaticMotion must not re-arm a fresh freeze
                    // 0.15 s after _motion dips, which read as periodic
                    // micro-freezes in a slow scene.
                    _static = false;
                    _staticSince = -1f;
                    _staticInferences = 0;
                    UnityEngine.Debug.Log("[KuruPlayer] Depth resumed.");
                }
            }

            // Motion estimate uses the two frames above, so it must run before
            // the current one replaces the previous one.
            EstimateShift();

            // Spatial cut: a large part of the frame changed and block
            // matching cannot explain it by a global camera shift (a face
            // jumping left->right on the same background has an almost
            // unchanged histogram, so the histogram rule alone misses it).
            var spatialCut = _changedBlockFraction >= CutChangedBlockFraction &&
                _shiftZeroError >= CutShiftMinMse &&
                _shiftBestError >= _shiftZeroError * CutShiftBestRatio;
            if ((histCut || spatialCut) && !_sceneCutPending)
            {
                _sceneCutPending = true;
                _cutGeneration++;
                cutNow = true;
                if (AppState.DepthLog)
                {
                    var ratio = _shiftZeroError > 1e-9 ? _shiftBestError / _shiftZeroError : 0.0;
                    UnityEngine.Debug.Log($"[KuruPlayer] Depth cut: hist={histCut} spatial={spatialCut} changed={_changedBlockFraction:0.00} shiftRatio={ratio:0.00} shiftMse={_shiftZeroError:0.0000} motion={_motion:0.000}");
                }
            }
            else if (_sceneCutPending)
            {
                cutNow = false;
            }

            System.Array.Copy(_motionFrame, _motionPrevious, _motionFrame.Length);

            if (!_hasMotionPrevious)
                _motionTime = Time.realtimeSinceStartup;

            _hasMotionPrevious = true;
            return cutNow;
        }

        /// <summary>Maps raw network depth into 0..1 using the smoothed bounds.</summary>
        private void Normalize(float[] depth, float fallback, int count)
        {
            var span = Mathf.Max(_highBound - _lowBound, MinDepthSpan);

            for (var i = 0; i < count; i++)
            {
                var v = depth[i];

                if (float.IsNaN(v) || float.IsInfinity(v))
                    v = fallback;

                _normalized[i] = Mathf.Clamp01((v - _lowBound) / span);
            }
        }

        /// <summary>
        /// 3x3 binomial blur of the normalised map. The screen is a 160x90 grid,
        /// so texel-level noise from the network is invisible as detail but
        /// shows up as the relief shimmering between inferences. Spatial
        /// smoothing removes it without any temporal lag.
        /// </summary>
        /// <summary>
        /// Edge-aware 3x3 filter: smooths flat areas without smearing object
        /// boundaries, so per-frame monocular noise drops without adding any
        /// temporal delay or shrinking contrast.
        /// </summary>
        private void BilateralMap(int count, float sigmaRange)
        {
            if (_blur == null || _blur.Length != count)
                _blur = new float[count];

            var inv = 1f / (2f * sigmaRange * sigmaRange);

            for (var y = 0; y < InputHeight; y++)
            {
                var up = Mathf.Max(y - 1, 0) * InputWidth;
                var row = y * InputWidth;
                var down = Mathf.Min(y + 1, InputHeight - 1) * InputWidth;

                for (var x = 0; x < InputWidth; x++)
                {
                    var c = _normalized[row + x];
                    var x0 = Mathf.Max(x - 1, 0);
                    var x1 = Mathf.Min(x + 1, InputWidth - 1);
                    var sum = c;
                    var wsum = 1f;

                    Acc(up + x, c, inv, ref sum, ref wsum);
                    Acc(down + x, c, inv, ref sum, ref wsum);
                    Acc(row + x0, c, inv, ref sum, ref wsum);
                    Acc(row + x1, c, inv, ref sum, ref wsum);
                    Acc(up + x0, c, inv, ref sum, ref wsum);
                    Acc(up + x1, c, inv, ref sum, ref wsum);
                    Acc(down + x0, c, inv, ref sum, ref wsum);
                    Acc(down + x1, c, inv, ref sum, ref wsum);

                    _blur[row + x] = sum / wsum;
                }
            }

            for (var i = 0; i < count; i++)
                _normalized[i] = _blur[i];
        }

        private void Acc(int index, float centre, float inv, ref float sum, ref float wsum)
        {
            var n = _normalized[index];
            var w = Mathf.Exp(-(n - centre) * (n - centre) * inv);
            sum += w * n;
            wsum += w;
        }

        private void BlurMap(int count)
        {
            if (_blur == null || _blur.Length != count)
                _blur = new float[count];

            for (var y = 0; y < InputHeight; y++)
            {
                var row = y * InputWidth;

                for (var x = 0; x < InputWidth; x++)
                {
                    var l = _normalized[row + Mathf.Max(x - 1, 0)];
                    var c = _normalized[row + x];
                    var r = _normalized[row + Mathf.Min(x + 1, InputWidth - 1)];
                    _blur[row + x] = (l + 2f * c + r) * 0.25f;
                }
            }

            for (var y = 0; y < InputHeight; y++)
            {
                var up = Mathf.Max(y - 1, 0) * InputWidth;
                var row = y * InputWidth;
                var down = Mathf.Min(y + 1, InputHeight - 1) * InputWidth;

                for (var x = 0; x < InputWidth; x++)
                    _normalized[row + x] = (_blur[up + x] + 2f * _blur[row + x] + _blur[down + x]) * 0.25f;
            }
        }

        /// <summary>
        /// Turns the raw network output into the map the screen actually uses:
        ///
        ///  1. percentile normalise to 0..1 inside the picture area, with the
        ///     bounds smoothed over time so the relief cannot jump;
        ///  2. blend with the previous map to hide jitter, unless the whole
        ///     frame changed at once (a cut), in which case the history is
        ///     dropped so the old shot cannot ghost;
        ///  3. centre on the frame's mean depth and pass through tanh.
        ///
        /// Step 3 keeps the curve monotonic, so every object is displaced by its
        /// own depth and the warp always agrees with the picture. tanh only
        /// compresses the extremes; the previous local-relief variant moved
        /// object *edges* and left object interiors flat, which read as 3D that
        /// did not belong to the frame. Rows are flipped back to bottom-up for
        /// LoadRawTextureData.
        /// </summary>
        private byte[] BuildDepthMap(float[] depth)
        {
            // Models disagree on whether a larger value means near or far.
            // A wrong sign yields relief that has nothing to do with the image.
            if (AppState.InvertDepth)
            {
                for (var i = 0; i < depth.Length; i++)
                    depth[i] = -depth[i];
            }

            var min = float.MaxValue;
            var max = float.MinValue;
            var sum = 0.0;
            var bad = 0;

            // Only the picture area counts. A 4:3 file is letterboxed inside the
            // fixed 16:9 network canvas, and the black bars would otherwise drag
            // min/max away from the real scene and flatten the whole map.
            var x0 = Mathf.Clamp(Mathf.RoundToInt(_uvOffset.x * InputWidth), 0, InputWidth - 1);
            var x1 = Mathf.Clamp(Mathf.RoundToInt((_uvOffset.x + _uvScale.x) * InputWidth), x0 + 1, InputWidth);
            var y0 = Mathf.Clamp(Mathf.RoundToInt(_uvOffset.y * InputHeight), 0, InputHeight - 1);
            var y1 = Mathf.Clamp(Mathf.RoundToInt((_uvOffset.y + _uvScale.y) * InputHeight), y0 + 1, InputHeight);

            for (var y = y0; y < y1; y++)
            {
                var row = y * InputWidth;

                for (var x = x0; x < x1; x++)
                {
                    var v = depth[row + x];

                    if (float.IsNaN(v) || float.IsInfinity(v))
                    {
                        bad++;
                        continue;
                    }

                    sum += v;
                    if (v < min) min = v;
                    if (v > max) max = v;
                }
            }

            if (min > max)
            {
                min = 0f;
                max = 1f;
            }

            if (max - min < 0.001f)
                max = min + 0.001f;

            var span = max - min;
            var count = InputWidth * InputHeight;

            if (_normalized == null || _normalized.Length != count)
            {
                _normalized = new float[count];
                _relief = new float[count];
                _previous = new float[count];
                _histogram = new int[HistogramBins];
                _hasPrevious = false;
                _hasBounds = false;
            }

            // Robust low/high bounds: 2nd and 98th percentile of the picture
            // area, so one stray pixel cannot rescale the whole relief.
            var areaCount = (x1 - x0) * (y1 - y0);
            var valid = areaCount - bad;
            var lowTarget = min;
            var highTarget = max;

            if (valid > 0)
            {
                System.Array.Clear(_histogram, 0, HistogramBins);
                var binScale = (HistogramBins - 1) / span;

                for (var y = y0; y < y1; y++)
                {
                    var row = y * InputWidth;

                    for (var x = x0; x < x1; x++)
                    {
                        var v = depth[row + x];

                        if (float.IsNaN(v) || float.IsInfinity(v))
                            continue;

                        var b = (int)((v - min) * binScale);
                        if (b < 0) b = 0;
                        else if (b >= HistogramBins) b = HistogramBins - 1;
                        _histogram[b]++;
                    }
                }

                var lowCut = Mathf.Clamp(Mathf.RoundToInt(valid * LowPercentile), 1, valid);
                var highCut = Mathf.Clamp(Mathf.RoundToInt(valid * HighPercentile), lowCut, valid);
                var acc = 0;
                var lowBin = 0;
                var highBin = HistogramBins - 1;

                for (var b = 0; b < HistogramBins; b++)
                {
                    acc += _histogram[b];

                    if (acc >= lowCut)
                    {
                        lowBin = b;
                        break;
                    }
                }

                acc = 0;

                for (var b = 0; b < HistogramBins; b++)
                {
                    acc += _histogram[b];

                    if (acc >= highCut)
                    {
                        highBin = b;
                        break;
                    }
                }

                var binSize = span / HistogramBins;
                lowTarget = min + (lowBin + 0.5f) * binSize;
                highTarget = min + (highBin + 0.5f) * binSize;

                if (highTarget - lowTarget < MinDepthSpan)
                {
                    lowTarget = min;
                    highTarget = max;
                }
            }

            // Global scale is the most visible thing a new map can move: if the
            // bounds shift, the WHOLE surface rescales, which is exactly what
            // reads as the relief "rebuilding" itself. So ordinary
            // fluctuations are followed only 6% per map (invisible), and the
            // bounds jump only on a real scene change.
            var spanNow = Mathf.Max(_highBound - _lowBound, MinDepthSpan);
            var drift = 0f;

            if (_hasBounds)
                drift = Mathf.Max(Mathf.Abs(lowTarget - _lowBound),
                    Mathf.Abs(highTarget - _highBound)) / spanNow;

            // Only a real scene change resets the stabilisers. A slow pan or
            // approach changes the percentiles too, but that is not a cut:
            // resetting here made the whole relief rescale on every map.
            // A histogram-based scene cut discards the previous scene's depth
            // instead of cross-fading it into the new one.
            var cut = !_hasBounds || drift > CutBoundsDrift || _sceneCutPending;

            if (cut)
            {
                _lowBound = lowTarget;
                _highBound = highTarget;
                _hasPrevious = false;
                _snapNext = true;
            }
            else
            {
                _lowBound = Mathf.Lerp(_lowBound, lowTarget, BoundStep);
                _highBound = Mathf.Lerp(_highBound, highTarget, BoundStep);
            }

            _hasBounds = true;

            Normalize(depth, min, count);
            BlurMap(count);
            // Hybrid keyframes are fused repeatedly by FlowDepthSource without
            // the Neural EMA pass, so a second cheap binomial pass keeps the
            // keyframe's own high-frequency noise from showing up as ripples.
            if (_keyframeOnly)
                BlurMap(count);

            // Spatial denoise used to run here: a bilateral pass over the
            // whole map cost ~10 FPS and made no visible difference, so it is
            // gone. BlurMap is the cheap smoothing that remains.

            // Global scale/offset drift is what makes the whole surface
            // "rebuild": monocular depth is only defined up to an affine
            // transform per frame, so two maps of the same shot can differ by a
            // scale and offset that the per-map percentiles turn into a visible
            // re-normalisation. Fit the new map to the one already on screen and
            // apply that correction, so only real shape changes remain.
            if (_hasPrevious && _previous.Length == count)
            {
                var residual = AlignToPrevious(count, x0, y0, x1, y1);
                _lastResidual = residual;

                if (residual > 0.6f)
                {
                    _hasPrevious = false;

                    // The map changed far more than the same shot ever does,
                    // so the histogram cut was missed. Snap it: cross-fading
                    // this map over the previous shot's relief would show the
                    // old depth over the new picture for the whole blend.
                    // A cut is not camera motion, so the warp strength is not
                    // touched.
                    _snapNext = true;
                }
            }

            System.Array.Copy(_normalized, _previous, count);
            _hasPrevious = true;

            // Centre the curve on the mean depth of the *picture area* so the
            // average displacement is zero and nothing pops just because the
            // shot happens to be close. Every object then moves by its own
            // depth: the warp and the picture can no longer disagree.
            var mean = valid > 0 ? (float)(sum / valid) : min;
            var outSpan = Mathf.Max(_highBound - _lowBound, MinDepthSpan);
            var centerTarget = Mathf.Clamp01((mean - _lowBound) / outSpan);

            // The centre shifts the whole surface too, so it follows the same
            // rule as the bounds: 6% per map, jump only on a cut.
            if (!_hasCenter || cut)
            {
                _center = centerTarget;
                _hasCenter = true;
            }
            else
            {
                _center = Mathf.Lerp(_center, centerTarget, BoundStep);
            }

            var center = _center;

            var bytes = new byte[count];
            var reliefMin = float.MaxValue;
            var reliefMax = float.MinValue;
            var reliefSum = 0.0;

            // tanh: monotonic, so near stays near and far stays far, but the
            // extremes compress smoothly instead of clipping.
            for (var i = 0; i < count; i++)
            {
                var shape = (float)Math.Tanh((_normalized[i] - center) * ShapeGain);
                var relief = 0.5f + shape * 0.5f;
                _relief[i] = relief;
                reliefSum += relief;
            }

            // The mean of a tanh is not zero when the depth distribution is
            // skewed. Without this correction every pixel can land on the same
            // side of 0.5, and the entire frame simply moves toward the viewer
            // instead of gaining volume. Zero the mean of the *displayed*
            // relief, not of the raw depth.
            var meanRelief = (float)(reliefSum / count);

            for (var y = 0; y < InputHeight; y++)
            {
                var srcRow = y * InputWidth;
                var dstRow = (InputHeight - 1 - y) * InputWidth;

                for (var x = 0; x < InputWidth; x++)
                {
                    var relief = Mathf.Clamp01(_relief[srcRow + x] - meanRelief + 0.5f);
                    bytes[dstRow + x] = (byte)(relief * 255f);

                    if (relief < reliefMin) reliefMin = relief;
                    if (relief > reliefMax) reliefMax = relief;
                }
            }

            // Built on every inference before; string interpolation on the
            // main thread for a log nobody reads during playback. The debug
            // summary below is emitted only when a verbose log is requested.
            if (_verboseStats)
            {
                _lastStats = $"raw min {min:0.000} max {max:0.000} " +
                             $"mean {(valid > 0 ? sum / valid : 0):0.000}, bad {bad}; " +
                             $"bounds {_lowBound:0.000}/{_highBound:0.000}; " +
                             $"relief {reliefMin:0.00}/{reliefMax:0.00} avg {reliefSum / count:0.00} " +
                             $"center {center:0.00}, motion {_motion:0.000}/{MotionScale:0.00}";
            }

            return bytes;
        }

        /// <summary>
        /// Fits a*map + b to the previously shown map (least squares over a
        /// sparse grid) and applies the correction in place. Returns the mean
        /// absolute residual: small for the same shot, large after a real
        /// change of picture.
        /// </summary>
        private float AlignToPrevious(int count, int x0, int y0, int x1, int y1)
        {
            const int stride = 4;
            var samples = 0;
            double sumN = 0.0, sumP = 0.0, sumNN = 0.0, sumNP = 0.0;

            for (var y = y0; y < y1; y += stride)
            {
                var row = y * InputWidth;

                for (var x = x0; x < x1; x += stride)
                {
                    var n = _normalized[row + x];
                    var p = _previous[row + x];

                    sumN += n;
                    sumP += p;
                    sumNN += n * n;
                    sumNP += n * p;
                    samples++;
                }
            }

            if (samples < 32)
                return 0f;

            var meanN = sumN / samples;
            var meanP = sumP / samples;
            var varN = sumNN / samples - meanN * meanN;
            var cov = sumNP / samples - meanN * meanP;

            if (varN < 1e-5)
                return 1f;

            // Bounded so a bad fit cannot invert or flatten the relief.
            // The full correction range is needed: clamping it makes
            // successive maps misalign and tears object boundaries.
            var scale = Mathf.Clamp((float)(cov / varN), 0.75f, 1.35f);
            var offset = Mathf.Clamp((float)(meanP - scale * meanN), -0.2f, 0.2f);

            var residual = 0.0;

            for (var y = y0; y < y1; y += stride)
            {
                var row = y * InputWidth;

                for (var x = x0; x < x1; x += stride)
                {
                    var aligned = Mathf.Clamp01(scale * _normalized[row + x] + offset);
                    residual += Mathf.Abs(aligned - _previous[row + x]);
                }
            }

            for (var i = 0; i < count; i++)
                _normalized[i] = Mathf.Clamp01(scale * _normalized[i] + offset);

            return (float)(residual / samples);
        }

        private string _lastStats = string.Empty;
        private float _lastResidual;
        private static readonly bool _verboseStats = false;

        public void UpdateDepth(Texture video, RenderTexture depth, float deltaTime, long frameToken)
        {
            if (!_ready || _failed || video == null || depth == null)
                return;

            // The startup warm-up owns the worker until it finishes. If it is
            // stuck, stop waiting after a few seconds rather than leaving 3D
            // permanently disabled.
            if (_warmUpRequested && Time.realtimeSinceStartup - _readyAt > 5f)
                _warmUpRequested = false;

            if (_warmUpRequested)
                return;

            if (!ReferenceEquals(video, _lastVideo))
            {
                _lastVideo = video;
                _lastCapturedToken = long.MinValue;
                // The background post worker owns the post history for all
                // ZipDepth modes; bumping the generation resets it before the
                // next job and discards in-flight old-video results.
                _postGeneration++;
                _cutGeneration++;
                _pendingCutGeneration = 0;
                _hasMotionPrevious = false;
                _motion = 0f;
                _warpX = 0f;
                _warpY = 0f;
                _warpScale = 1f;
                _infWarpScale = 1f;
                // A different file is a hard cut: the next map must snap in
                // instead of blending with the previous video's depth.
                _hasMap = false;
                _needsBlit = false;
                _blend = 1f;
                _infWarpX = 0f;
                _infWarpY = 0f;
                _motionScaleTarget = 1f;
                _hasKeyframe = false;
                _keyframeMap = null;
                _kfCutPending = false;
                _kfCutToken = 0;
                _kfHasHistogram = false;
                _pendingPixels = null;
                _pendingToken = 0;

                // A different file is a hard cut in the original sense: the
                // next map must snap in instead of blending with the previous
                // video's depth. (No stale-map generation tracking.)
                _sceneCutPending = false;
                _hasSceneReference = false;
                _motionTime = Time.realtimeSinceStartup;
                _static = false;
                _staticSince = -1f;
                _staticInferences = 0;
                MotionScale = 1f;
            }

            if (!_keyframeOnly)
                ApplyResult(depth);

            if (_readbackPending)
            {
                _pendingTime += deltaTime;

                // A dropped readback callback must not freeze depth forever.
                if (_pendingTime < 3f)
                    return;

                _readbackPending = false;
                UnityEngine.Debug.LogWarning("[KuruPlayer] Depth readback timed out, retrying.");
            }

            // Capture may overlap with the running inference. The GPU worker
            // has its own thread, so waiting for it to finish before asking
            // for the next frame added the readback latency to every map.

            // While paused or on a duplicate frame the picture texture is
            // unchanged: skip the preprocess blit + AsyncGPUReadback and do
            // not feed the same frame to the network again. (-1 = backend
            // cannot report a frame id; keep the legacy every-tick capture.)
            if (frameToken >= 0 && frameToken == _lastCapturedToken)
            {
                // Nothing new to infer while paused, but an unchanged picture
                // is not a stalled backend. Refresh the watchdog timestamp so
                // IsStalled cannot switch 3D off after StallSeconds of pause.
                _lastDepthResultAt = Time.realtimeSinceStartup;
                return;
            }

            _timer += deltaTime;

            if (_timer < CaptureInterval)
                return;

            _timer = 0f;
            _captureStartedAt = Time.realtimeSinceStartup;

            try
            {
                _preprocess.SetVector("_VideoScale", new Vector4(_uvScale.x, _uvScale.y, 0f, 0f));
                _preprocess.SetVector("_VideoOffset", new Vector4(_uvOffset.x, _uvOffset.y, 0f, 0f));
                Graphics.Blit(video, _inputRT, _preprocess);

                _readbackPending = true;
                _pendingTime = 0f;
                _captureToken = frameToken;
                UnityEngine.Rendering.AsyncGPUReadback.Request(_inputRT, 0, TextureFormat.RGBA32, OnInputReadback);
                _lastCapturedToken = frameToken;
            }
            catch (Exception ex)
            {
                _readbackPending = false;
                UnityEngine.Debug.LogWarning($"[KuruPlayer] Depth capture failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Keyframe-only (Hybrid) mode: luma-histogram + spatial cut detector on
        /// the same capture that is about to go to the model. Reports the cut
        /// immediately so FlowDepthSource can flatten the old relief and drop
        /// queued work while the new keyframe is inferred.
        /// </summary>
        private bool DetectKeyframeCut(byte[] rgba)
        {
            System.Array.Clear(_kfHistogram, 0, SceneCutHistogramBins);
            var total = 0;
            var stepX = InputWidth / KeyCutGridW;
            var stepY = InputHeight / KeyCutGridH;

            for (var gy = 0; gy < KeyCutGridH; gy++)
            {
                var row = gy * stepY * InputWidth;
                for (var gx = 0; gx < KeyCutGridW; gx++)
                {
                    var s = (row + gx * stepX) * 4;
                    var luma = (rgba[s] + rgba[s + 1] + rgba[s + 2]) * (1f / 765f);
                    _kfLuma[gy * KeyCutGridW + gx] = luma;
                    var bin = (int)(luma * (SceneCutHistogramBins - 1) + 0.5f);
                    if (bin < 0) bin = 0;
                    else if (bin >= SceneCutHistogramBins) bin = SceneCutHistogramBins - 1;
                    _kfHistogram[bin]++;
                    total++;
                }
            }

            var histCut = false;
            var spatialCut = false;
            var changedFraction = 0f;
            var zeroMse = 0.0;
            var bestMse = 0.0;

            if (_kfHasHistogram && total > 0)
            {
                var distance = 0f;
                for (var b = 0; b < SceneCutHistogramBins; b++)
                    distance += Mathf.Abs(_kfHistogram[b] - _kfPrevHistogram[b]) / (float)total;
                histCut = distance > 0.45f;

                const int blockSize = 4;
                var blocksX = KeyCutGridW / blockSize;
                var blocksY = KeyCutGridH / blockSize;
                var changedBlocks = 0;
                for (var by = 0; by < blocksY; by++)
                {
                    for (var bx = 0; bx < blocksX; bx++)
                    {
                        var sumAbs = 0f;
                        for (var iy = 0; iy < blockSize; iy++)
                        {
                            var row = (by * blockSize + iy) * KeyCutGridW + bx * blockSize;
                            for (var ix = 0; ix < blockSize; ix++)
                            {
                                var d = _kfLuma[row + ix] - _kfLumaPrev[row + ix];
                                sumAbs += d < 0f ? -d : d;
                            }
                        }
                        if (sumAbs / (blockSize * blockSize) > CutBlockLumaDiff)
                            changedBlocks++;
                    }
                }
                changedFraction = changedBlocks / (float)(blocksX * blocksY);

                // Cheap global-shift check on the 64x36 luma grid: a camera
                // pan is explained by a small shift (bestMse << zeroMse) and
                // must not be treated as a cut; a face jumping sides on the
                // same background is not.
                const int margin = 4;
                const int maxShift = 4;
                var samples = 0;
                for (var gy = margin; gy < KeyCutGridH - margin; gy += 2)
                {
                    var row = gy * KeyCutGridW;
                    for (var gx = margin; gx < KeyCutGridW - margin; gx += 2)
                    {
                        var d = _kfLuma[row + gx] - _kfLumaPrev[row + gx];
                        zeroMse += d * d;
                        samples++;
                    }
                }
                if (samples > 0)
                {
                    zeroMse /= samples;
                    bestMse = double.MaxValue;
                    for (var dy = -maxShift; dy <= maxShift; dy++)
                    {
                        for (var dx = -maxShift; dx <= maxShift; dx++)
                        {
                            double err = 0.0;
                            var cnt = 0;
                            for (var gy = margin; gy < KeyCutGridH - margin; gy += 2)
                            {
                                var row = gy * KeyCutGridW;
                                for (var gx = margin; gx < KeyCutGridW - margin; gx += 2)
                                {
                                    var px = gx + dx;
                                    var py = gy + dy;
                                    if (px < 0 || px >= KeyCutGridW || py < 0 || py >= KeyCutGridH)
                                        continue;
                                    var d = _kfLuma[row + gx] - _kfLumaPrev[py * KeyCutGridW + px];
                                    err += d * d;
                                    cnt++;
                                }
                            }
                            if (cnt > 0)
                            {
                                err /= cnt;
                                if (err < bestMse)
                                    bestMse = err;
                            }
                        }
                    }
                    spatialCut = changedFraction >= CutChangedBlockFraction &&
                        zeroMse >= CutShiftMinMse &&
                        bestMse >= zeroMse * CutShiftBestRatio;
                }
            }

            var cutNow = false;
            if ((histCut || spatialCut) && !_kfCutPending)
            {
                _kfCutPending = true;
                _kfCutToken = _captureToken;
                _pendingPixels = null;
                _pendingToken = 0;
                _cutGeneration++;
                _pendingCutGeneration = 0;
                cutNow = true;
                if (AppState.DepthLog)
                {
                    var ratio = zeroMse > 1e-9 ? bestMse / zeroMse : 0.0;
                    UnityEngine.Debug.Log($"[KuruPlayer] Depth cut (key): hist={histCut} spatial={spatialCut} changed={changedFraction:0.00} shiftRatio={ratio:0.00} shiftMse={zeroMse:0.0000}");
                }
            }

            System.Array.Copy(_kfHistogram, _kfPrevHistogram, SceneCutHistogramBins);
            System.Array.Copy(_kfLuma, _kfLumaPrev, _kfLuma.Length);
            _kfHasHistogram = true;
            return cutNow;
        }

        /// <summary>
        /// True once after a histogram cut was detected in keyframe mode;
        /// cutToken is the capture token of the first frame of the new scene.
        /// </summary>
        public bool ConsumeSceneCut(out long cutToken)
        {
            if (!_kfCutPending)
            {
                cutToken = 0;
                return false;
            }
            _kfCutPending = false;
            cutToken = _kfCutToken;
            return true;
        }

        /// <summary>The request data is only valid inside the callback.</summary>
        private void OnInputReadback(UnityEngine.Rendering.AsyncGPUReadbackRequest request)
        {
            _readbackPending = false;

            if (request.hasError)
            {
                UnityEngine.Debug.LogWarning("[KuruPlayer] Depth readback failed.");
                return;
            }

            if (!_ready)
                return;

            var data = request.GetData<byte>();
            if (_readbackBuffer == null || _readbackBuffer.Length != data.Length)
                _readbackBuffer = new byte[data.Length];
            data.CopyTo(_readbackBuffer);

            var readbackToken = _captureToken;
            bool cutNow;

            if (_keyframeOnly)
            {
                cutNow = DetectKeyframeCut(_readbackBuffer);
            }
            else
            {
                // Motion is measured on every readback (20 Hz), not once per
                // inference, so stopping the picture is noticed in ~0.05 s instead
                // of after the next 0.28 s inference.
                cutNow = UpdateMotion(_readbackBuffer);

                // `_static` no longer stops the stream. On slowly-changing
                // shots `_motion < StaticMotion` used to `return` here and freeze
                // the depth map periodically (the reported micro-freezes). The
                // readback + inference keeps flowing; identical re-inferred maps
                // are still filtered by MapChangeThreshold so a truly still
                // frame does not rebuild the relief.

                // This frame is now the reference for the pending map.
                _infWarpX = 0f;
                _infWarpY = 0f;
            }

            if (_inference == null)
            {
                _pendingCutGeneration = 0;
                _inference = _host.StartCoroutine(
                    InferenceRoutine(_readbackBuffer, readbackToken, _cutGeneration));
            }
            else if (_keyframeOnly || _pendingPixels == null || cutNow)
            {
                // Inference is already running on the Java worker. Keep the
                // newest frame ready so the next map does not wait for another
                // GPU readback. On a cut even an older pending frame must be
                // replaced so the new scene does not wait behind a stale shot.
                //
                // Keep the raw bottom-up RGBA rows here: InferenceRoutine is
                // the only place that converts them to the model's top-down
                // RGB layout. Converting here as well flipped the input twice,
                // so every deferred frame was inferred upside down and the
                // relief alternated orientation from map to map.
                if (_deferredRaw == null || _deferredRaw.Length != _readbackBuffer.Length)
                    _deferredRaw = new byte[_readbackBuffer.Length];
                System.Buffer.BlockCopy(_readbackBuffer, 0, _deferredRaw, 0, _readbackBuffer.Length);
                _pendingPixels = _deferredRaw;
                _pendingToken = readbackToken;
                _pendingCutGeneration = _cutGeneration;
            }
        }

        /// <summary>
        /// AsyncGPUReadback rows are bottom-up, while TFLite expects the
        /// familiar top-down RGB image. Getting this wrong produced a perfectly
        /// valid depth map of an upside-down picture - relief that had nothing
        /// to do with what was on screen.
        /// </summary>
        private void FillModelInput(byte[] pixels, byte[] destination)
        {
            var full = InputWidth * InputHeight;
            var bytesPerPixel = pixels.Length >= full * 4 ? 4 : (pixels.Length >= full * 3 ? 3 : 0);

            if (bytesPerPixel == 0)
            {
                if (!_warnedReadbackSize)
                {
                    _warnedReadbackSize = true;
                    UnityEngine.Debug.LogWarning($"[KuruPlayer] ZipDepth readback {pixels.Length} bytes, expected {full * 4}.");
                }

                System.Array.Clear(destination, 0, destination.Length);
                return;
            }

            var extra = pixels.Length - full * bytesPerPixel;
            if (extra > 0 && !_warnedReadbackSize)
            {
                _warnedReadbackSize = true;
                UnityEngine.Debug.LogWarning($"[KuruPlayer] ZipDepth readback {pixels.Length} bytes, expected {full * 4}.");
            }

            for (var y = 0; y < InputHeight; y++)
            {
                var srcRow = (InputHeight - 1 - y) * InputWidth;
                var dstRow = y * InputWidth;

                for (var x = 0; x < InputWidth; x++)
                {
                    var s = (srcRow + x) * bytesPerPixel;
                    var d = (dstRow + x) * 3;
                    destination[d] = pixels[s];
                    destination[d + 1] = pixels[s + 1];
                    destination[d + 2] = pixels[s + 2];
                }
            }
        }

        /// <summary>
        /// Submits one frame to the Java/TFLite worker and polls for the
        /// finished depth map. Inference runs on a Java thread, so no Unity
        /// frame is blocked by the network itself.
        /// </summary>
        private IEnumerator InferenceRoutine(byte[] pixels, long captureToken, long cutGeneration,
                                             bool warmUp = false)
        {
            if (_bridge == null)
                yield break;

            _busy = true;
            _watch.Restart();
            _inferenceStartedAt = Time.realtimeSinceStartup;

            _phaseWatch.Restart();
            // Hand the raw bottom-up RGBA readback to the Java worker; row flip,
            // RGBA->RGB and quantization run there (all ZipDepth modes).
            // Ping-pong buffers keep the JNI array stable while queued.
            var rgbaLength = InputWidth * InputHeight * 4;
            if (_rgbaBufferA == null || _rgbaBufferA.Length != rgbaLength)
            {
                _rgbaBufferA = new byte[rgbaLength];
                _rgbaBufferB = new byte[rgbaLength];
            }

            var rgba = (_rgbaIndex++ & 1) == 0 ? _rgbaBufferA : _rgbaBufferB;
            if (pixels == null || pixels.Length < rgbaLength)
                System.Array.Clear(rgba, 0, rgbaLength);
            else
                System.Buffer.BlockCopy(pixels, 0, rgba, 0, rgbaLength);

            var submitStart = Time.realtimeSinceStartup;
            while (!_bridge.Call<bool>("canAcceptFrame"))
            {
                if (Time.realtimeSinceStartup - submitStart > 2f)
                    break;
                yield return null;
            }

            try
            {
                _bridge.Call("submitRgba", rgba, InputWidth, InputHeight);
            }
            catch (Exception ex)
            {
                Fail($"ZipDepth submit failed: {ex.Message}");
                _busy = false;
                _inference = null;
                yield break;
            }

            _lastPackMs = (float)_phaseWatch.Elapsed.TotalMilliseconds;

            float[] raw = null;
            var waitStart = Time.realtimeSinceStartup;
            var warned = false;

            while (true)
            {
                try
                {
                    var latest = _bridge.Call<float[]>("takeLatest");
                    if (latest != null && latest.Length == InputWidth * InputHeight)
                    {
                        raw = latest;
                        break;
                    }

                    if (!warned)
                    {
                        var bridgeError = _bridge.Call<string>("getError");
                        if (!string.IsNullOrEmpty(bridgeError))
                        {
                            UnityEngine.Debug.LogWarning($"[KuruPlayer] ZipDepth: {bridgeError}");
                            warned = true;
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (!warned)
                    {
                        UnityEngine.Debug.LogWarning($"[KuruPlayer] ZipDepth poll failed: {ex.Message}");
                        warned = true;
                    }
                }

                if (Time.realtimeSinceStartup - waitStart > 5f)
                {
                    UnityEngine.Debug.LogWarning("[KuruPlayer] ZipDepth inference timed out.");
                    break;
                }

                yield return null;
            }

            _lastWaitMs = (float)((Time.realtimeSinceStartup - waitStart) * 1000.0);

            _bridgeMs = _bridge.Call<float>("getInferenceMs");
            _watch.Stop();
            var elapsed = (float)_watch.Elapsed.TotalMilliseconds;
            var captureMs = (float)((Time.realtimeSinceStartup - _captureStartedAt) * 1000.0);

            _busy = false;
            _inference = null;

            // The next frame was captured while this one was inferred, so it
            // can go straight into the network without another readback wait.
            if (_pendingPixels != null)
            {
                var next = _pendingPixels;
                var nextToken = _pendingToken;
                var nextCutGeneration = _pendingCutGeneration;
                _pendingPixels = null;
                _pendingToken = 0;
                _pendingCutGeneration = 0;
                _inference = _host.StartCoroutine(
                    InferenceRoutine(next, nextToken, nextCutGeneration));
            }

            if (raw == null)
                yield break;

            // A cut happened after this frame was captured: do not spend post
            // time or apply a map of the previous shot. The cut frame is
            // already in flight (or queued as pending) above.
            if (cutGeneration < _cutGeneration)
                yield break;

            // All ZipDepth modes: BuildDepthMap's normalization/alignment/tanh
            // pass runs on a dedicated background worker; main only polls and
            // later uploads the finished R8 map.
            if (_experimentalPost == null)
                _experimentalPost = new ExperimentalPostWorker();
            var job = new ExperimentalPostWorker.Job
            {
                Depth = raw,
                Invert = AppState.InvertDepth,
                UvOffset = _uvOffset,
                UvScale = _uvScale,
                SceneCutPending = _sceneCutPending,
                KeyframeOnly = _keyframeOnly,
                Generation = _postGeneration,
                CutGeneration = cutGeneration
            };
            _experimentalPost.Enqueue(job);
            while (!job.Done)
            {
                if (_disposed)
                    yield break;
                yield return null;
            }
            if (_disposed || job.Generation != _postGeneration ||
                job.CutGeneration != _cutGeneration)
                yield break;
            if (!string.IsNullOrEmpty(job.Error))
            {
                UnityEngine.Debug.LogWarning("[KuruPlayer] ZipDepth post failed: " + job.Error);
                yield break;
            }

            _lastPostMs = job.PostMs;
            if (job.SnapNext)
                _snapNext = true;
            _averageMs = _samples == 0 ? elapsed : Mathf.Lerp(_averageMs, elapsed, 0.2f);
            _samples++;
            _lastDepthResultAt = Time.realtimeSinceStartup;

            if (_samples % 20 == 0)
            {
                UnityEngine.Debug.Log($"[KuruPlayer] ZipDepth {elapsed:0} ms (avg {_averageMs:0} ms, n={_samples}, native {_bridgeMs:0} ms, capture {captureMs:0} ms).");
                if (_experimental)
                {
                    UnityEngine.Debug.Log($"[KuruPlayer] ZipDepth split: total {elapsed:0} ms | pack {_lastPackMs:0.0} ms | wait {_lastWaitMs:0.0} ms (native {_bridgeMs:0} ms) | post {_lastPostMs:0.0} ms | apply {_lastApplyMs:0.0} ms (upload {_lastUploadMs:0.0} ms) | backend {_backendName}");
                }
            }

            // A warm-up result belongs to a black frame and is discarded.
            if (warmUp)
            {
                _warmUpRequested = false;
                yield break;
            }

            if (_keyframeOnly)
            {
                _keyframeMap = job.Map;
                _keyframeToken = captureToken;
                _hasKeyframe = true;
                _hasMap = true;
                _version++;
            }
            else
            {
                _pending = job.Map;
            }
        }

        private byte[] _pending;

        // The screen shader lerps between two R8 textures on the GPU while
        // _DepthBlend advances. Nothing is uploaded or blitted per frame: one
        // upload + one blit per inference (~3-4 Hz) instead of at display rate.
        // This is the single biggest stability fix - the old per-frame 35k
        // byte loop, Texture2D.Apply and Graphics.Blit collided with the XR
        // compositor and showed up as micro-stutter and "rebuilding" relief.
        private static float DisplaySeconds => DepthTuning.BlendSeconds;

        // The GPU backend delivers ~12 independent noisy maps per second.
        // Showing each one at full strength made the relief twitch on every
        // update, so the map actually uploaded is an exponential moving
        // average. The screen shader still cross-fades between two textures.
        private static float MapTemporalAlpha => DepthTuning.MapAlpha;
        private string _lastBreakdown = string.Empty;

        public Texture PreviousTexture => _previousMap ?? _currentMap;
        public float Blend => _blend;

        public bool IsStalled
        {
            get
            {
                if (_failed || !_ready)
                    return false;
                if (_busy && Time.realtimeSinceStartup - _inferenceStartedAt > StallSeconds)
                    return true;
                // Use the last successful inference, not the last APPLIED map:
                // near-identical maps are skipped on purpose and must not look
                // like a stalled backend.
                return _hasMap && !_static &&
                       Time.realtimeSinceStartup - _lastDepthResultAt > StallSeconds;
            }
        }

        private void ApplyResult(RenderTexture depth)
        {
            if (_pending == null)
                return;

            var result = _pending;
            _pending = null;

            if (result.Length != InputWidth * InputHeight || _mapA == null)
                return;

            if (_experimental)
                _applyWatch.Restart();

            var first = !_hasMap;

            // Ignore noise-level changes: restarting the blend for a map that
            // is practically identical replays the whole visible morph.
            if (!first && !_snapNext && _applied != null && _applied.Length == result.Length)
            {
                double diff = 0;

                for (var i = 0; i < result.Length; i++)
                    diff += Mathf.Abs(result[i] - _applied[i]);

                var meanDiff = diff / result.Length;

                if (meanDiff < MapChangeThreshold * 255f)
                {
                    MapChange = (float)(meanDiff / 255f);
                    if (_experimental)
                        _lastApplyMs = (float)_applyWatch.Elapsed.TotalMilliseconds;
                    return;
                }
            }

            byte[] upload = result;
            if (!first && !_snapNext && _applied != null && _applied.Length == result.Length)
            {
                if (_blended == null || _blended.Length != result.Length)
                    _blended = new byte[result.Length];

                var old = _applied;

                // Carry the accumulated map by the picture motion first. A
                // plain cross-fade of two unwarped maps smears every moving
                // silhouette, which reads as a depth layer sliding over the
                // new frame and as constant "rebuilding" of the relief.
                var shiftX = Mathf.RoundToInt(_infWarpX * InputWidth / (float)MotionWidth * DepthTuning.WarpShift);
                var shiftY = Mathf.RoundToInt(_infWarpY * InputHeight / (float)MotionHeight * DepthTuning.WarpShift);

                for (var y = 0; y < InputHeight; y++)
                {
                    var sy = Mathf.Clamp(y + shiftY, 0, InputHeight - 1);
                    var srcRow = sy * InputWidth;

                    for (var x = 0; x < InputWidth; x++)
                    {
                        var sx = Mathf.Clamp(x - shiftX, 0, InputWidth - 1);
                        var i = y * InputWidth + x;
                        var oldValue = old[srcRow + sx];
                        _blended[i] = (byte)(oldValue + (result[i] - oldValue) * MapTemporalAlpha + 0.5f);
                    }
                }

                upload = _blended;
            }

            // Ping-pong the two small textures. The one currently on screen
            // becomes _DepthTexPrev; the freshly uploaded one becomes _DepthTex.
            var target = ReferenceEquals(_currentMap, _mapA) ? _mapB : _mapA;
            var uploadStarted = _experimental ? Time.realtimeSinceStartup : 0f;
            target.LoadRawTextureData(upload);
            target.Apply(false);
            if (_experimental)
                _lastUploadMs = (float)((Time.realtimeSinceStartup - uploadStarted) * 1000.0);

            _previousMap = _currentMap;
            _currentMap = target;
            _needsBlit = true;
            _hasMap = true;

            if (_applied == null || _applied.Length != result.Length)
                _applied = new byte[result.Length];
            System.Buffer.BlockCopy(upload, 0, _applied, 0, result.Length);

            double sum = 0;

            for (var i = 0; i < upload.Length; i++)
                sum += upload[i];

            DepthMean = (float)(sum / result.Length / 255.0);

            // A scene cut (or the first map) must not cross-fade with the
            // previous shot's relief - snap straight to the new map.
            _blend = (first || _snapNext) ? 1f : 0f;
            _mapTime = Time.realtimeSinceStartup;
            _snapNext = false;
            _sceneCutPending = false;

            // The new map describes the frame captured when inference began.
            // It trails the picture by the movement measured since then, so
            // the carried offset starts at that value instead of zero.
            _warpX = _infWarpX;
            _warpY = _infWarpY;
            _warpScale = _infWarpScale;
            _infWarpX = 0f;
            _infWarpY = 0f;
            _infWarpScale = 1f;

            if (_experimental)
                _lastApplyMs = (float)_applyWatch.Elapsed.TotalMilliseconds;

            _version++;
        }

        /// <summary>Cheap per-frame work: smooth strength and advance blend.</summary>
        public void AdvanceBlend(float deltaTime)
        {
            var dt = Mathf.Max(0f, deltaTime);

            // Symmetric, bounded easing. The old "fall at 12/s, recover at
            // 1.5/s plus a hard 0.28 clamp" made the whole volume visibly
            // collapse and inflate again on every pan.
            MotionScale = Mathf.MoveTowards(MotionScale, _motionScaleTarget, dt * DepthTuning.MotionScaleSpeed);

            if (_blend < 1f)
                _blend = Mathf.Clamp01(_blend + dt / DisplaySeconds);
        }

        /// <summary>
        /// Uploads the newest inferred map once. Called every frame but does
        /// work only on the frame a new map actually landed.
        /// </summary>
        public void TickDisplay(float deltaTime, RenderTexture depth)
        {
            if (depth == null)
                return;

            if (!_needsBlit || _currentMap == null)
                return;

            Graphics.Blit(_currentMap, depth);
            _needsBlit = false;
        }

        /// <summary>Bumped every time a fresh map lands in the target.</summary>
        public int Version => _version;

        private int _version;

        private void CloseBridge()
        {
            if (_bridge == null)
                return;

            try { _bridge.Call("close"); } catch (Exception) { }
            _bridge.Dispose();
            _bridge = null;
        }

        private void Fail(string message)
        {
            _failed = true;
            _ready = false;
            UnityEngine.Debug.LogError($"[KuruPlayer] {message}");
        }

        public void Dispose()
        {
            _disposed = true;
            _ready = false;
            _failed = true;

            if (_experimentalPost != null)
            {
                _experimentalPost.Dispose();
                _experimentalPost = null;
            }

            if (_inference != null && _host != null)
                _host.StopCoroutine(_inference);

            _inference = null;

            if (_bridge != null)
                CloseBridge();

            if (_preprocess != null)
                UnityEngine.Object.Destroy(_preprocess);
            if (_rawDepth != null)
                UnityEngine.Object.Destroy(_rawDepth);
            if (_mapB != null && !ReferenceEquals(_mapB, _rawDepth))
                UnityEngine.Object.Destroy(_mapB);

            _mapA = null;
            _mapB = null;
            _currentMap = null;
            _previousMap = null;
            _rawDepth = null;

            ReleaseTarget(ref _inputRT);
        }

        private static void ReleaseTarget(ref RenderTexture target)
        {
            if (target == null)
                return;

            target.Release();
            UnityEngine.Object.Destroy(target);
            target = null;
        }

        /// <summary>
        /// Mode 3 only: runs the BuildDepthMap post pass on a dedicated
        /// background thread with its own history state. Modes 0-2 continue to
        /// use the original synchronous BuildDepthMap on the main thread.
        /// </summary>
        private sealed class ExperimentalPostWorker : IDisposable
        {
            internal sealed class Job
            {
                public float[] Depth;
                public bool Invert;
                public Vector2 UvOffset;
                public Vector2 UvScale;
                public bool SceneCutPending;
                public bool KeyframeOnly;
                public long Generation;
                public long CutGeneration;
                public volatile bool Done;
                public byte[] Map;
                public bool SnapNext;
                public float PostMs;
                public string Error;
            }

            private readonly object _lock = new object();
            private readonly Queue<Job> _queue = new Queue<Job>();
            private bool _stop;
            private long _generation = long.MinValue;
            private float[] _normalized;
            private float[] _relief;
            private float[] _previous;
            private float[] _blur;
            private int[] _histogram;
            private float _lowBound;
            private float _highBound;
            private bool _hasBounds;
            private float _center;
            private bool _hasCenter;
            private bool _hasPrevious;

            public ExperimentalPostWorker()
            {
                var thread = new Thread(Loop)
                {
                    IsBackground = true,
                    Name = "ZipDepthPost"
                };
                thread.Start();
            }

            public void Enqueue(Job job)
            {
                lock (_lock)
                {
                    if (_stop)
                    {
                        job.Error = "post worker stopped";
                        job.Done = true;
                        return;
                    }
                    _queue.Enqueue(job);
                    Monitor.Pulse(_lock);
                }
            }

            private void Loop()
            {
                while (true)
                {
                    Job job;
                    lock (_lock)
                    {
                        while (_queue.Count == 0 && !_stop)
                            Monitor.Wait(_lock);
                        if (_queue.Count == 0)
                            return;
                        job = _queue.Dequeue();
                    }

                    try
                    {
                        if (job.Generation != _generation)
                        {
                            ResetHistory();
                            _generation = job.Generation;
                        }
                        var watch = Stopwatch.StartNew();
                        bool snapNext;
                        job.Map = Build(job, out snapNext);
                        watch.Stop();
                        job.SnapNext = snapNext;
                        job.PostMs = (float)watch.Elapsed.TotalMilliseconds;
                    }
                    catch (Exception ex)
                    {
                        job.Error = ex.Message;
                    }
                    finally
                    {
                        job.Done = true;
                    }
                }
            }

            private void ResetHistory()
            {
                _hasPrevious = false;
                _hasBounds = false;
                _hasCenter = false;
            }

            private byte[] Build(Job job, out bool snapNext)
            {
                var depth = job.Depth;
                snapNext = false;

                if (job.Invert)
                {
                    for (var i = 0; i < depth.Length; i++)
                        depth[i] = -depth[i];
                }

                var min = float.MaxValue;
                var max = float.MinValue;
                var sum = 0.0;
                var bad = 0;

                var x0 = Mathf.Clamp(Mathf.RoundToInt(job.UvOffset.x * InputWidth), 0, InputWidth - 1);
                var x1 = Mathf.Clamp(Mathf.RoundToInt((job.UvOffset.x + job.UvScale.x) * InputWidth), x0 + 1, InputWidth);
                var y0 = Mathf.Clamp(Mathf.RoundToInt(job.UvOffset.y * InputHeight), 0, InputHeight - 1);
                var y1 = Mathf.Clamp(Mathf.RoundToInt((job.UvOffset.y + job.UvScale.y) * InputHeight), y0 + 1, InputHeight);

                for (var y = y0; y < y1; y++)
                {
                    var row = y * InputWidth;
                    for (var x = x0; x < x1; x++)
                    {
                        var v = depth[row + x];
                        if (float.IsNaN(v) || float.IsInfinity(v))
                        {
                            bad++;
                            continue;
                        }
                        sum += v;
                        if (v < min) min = v;
                        if (v > max) max = v;
                    }
                }

                if (min > max)
                {
                    min = 0f;
                    max = 1f;
                }

                if (max - min < 0.001f)
                    max = min + 0.001f;

                var span = max - min;
                var count = InputWidth * InputHeight;

                if (_normalized == null || _normalized.Length != count)
                {
                    _normalized = new float[count];
                    _relief = new float[count];
                    _previous = new float[count];
                    _histogram = new int[HistogramBins];
                    _hasPrevious = false;
                    _hasBounds = false;
                }

                var areaCount = (x1 - x0) * (y1 - y0);
                var valid = areaCount - bad;
                var lowTarget = min;
                var highTarget = max;

                if (valid > 0)
                {
                    System.Array.Clear(_histogram, 0, HistogramBins);
                    var binScale = (HistogramBins - 1) / span;

                    for (var y = y0; y < y1; y++)
                    {
                        var row = y * InputWidth;
                        for (var x = x0; x < x1; x++)
                        {
                            var v = depth[row + x];
                            if (float.IsNaN(v) || float.IsInfinity(v))
                                continue;

                            var b = (int)((v - min) * binScale);
                            if (b < 0) b = 0;
                            else if (b >= HistogramBins) b = HistogramBins - 1;
                            _histogram[b]++;
                        }
                    }

                    var lowCut = Mathf.Clamp(Mathf.RoundToInt(valid * LowPercentile), 1, valid);
                    var highCut = Mathf.Clamp(Mathf.RoundToInt(valid * HighPercentile), lowCut, valid);
                    var acc = 0;
                    var lowBin = 0;
                    var highBin = HistogramBins - 1;

                    for (var b = 0; b < HistogramBins; b++)
                    {
                        acc += _histogram[b];
                        if (acc >= lowCut)
                        {
                            lowBin = b;
                            break;
                        }
                    }

                    acc = 0;
                    for (var b = 0; b < HistogramBins; b++)
                    {
                        acc += _histogram[b];
                        if (acc >= highCut)
                        {
                            highBin = b;
                            break;
                        }
                    }

                    var binSize = span / HistogramBins;
                    lowTarget = min + (lowBin + 0.5f) * binSize;
                    highTarget = min + (highBin + 0.5f) * binSize;

                    if (highTarget - lowTarget < MinDepthSpan)
                    {
                        lowTarget = min;
                        highTarget = max;
                    }
                }

                var spanNow = Mathf.Max(_highBound - _lowBound, MinDepthSpan);
                var drift = 0f;

                if (_hasBounds)
                {
                    drift = Mathf.Max(Mathf.Abs(lowTarget - _lowBound),
                        Mathf.Abs(highTarget - _highBound)) / spanNow;
                }

                var cut = !_hasBounds || drift > CutBoundsDrift || job.SceneCutPending;

                if (cut)
                {
                    _lowBound = lowTarget;
                    _highBound = highTarget;
                    _hasPrevious = false;
                    snapNext = true;
                }
                else
                {
                    _lowBound = Mathf.Lerp(_lowBound, lowTarget, BoundStep);
                    _highBound = Mathf.Lerp(_highBound, highTarget, BoundStep);
                }

                _hasBounds = true;

                Normalize(depth, min, count);
                BlurMap(count);
                if (job.KeyframeOnly)
                    BlurMap(count);

                if (_hasPrevious && _previous.Length == count)
                {
                    var residual = AlignToPrevious(count, x0, y0, x1, y1);
                    if (residual > 0.6f)
                    {
                        _hasPrevious = false;
                        snapNext = true;
                    }
                }

                System.Array.Copy(_normalized, _previous, count);
                _hasPrevious = true;

                var mean = valid > 0 ? (float)(sum / valid) : min;
                var outSpan = Mathf.Max(_highBound - _lowBound, MinDepthSpan);
                var centerTarget = Mathf.Clamp01((mean - _lowBound) / outSpan);

                if (!_hasCenter || cut)
                {
                    _center = centerTarget;
                    _hasCenter = true;
                }
                else
                {
                    _center = Mathf.Lerp(_center, centerTarget, BoundStep);
                }

                var center = _center;
                var bytes = new byte[count];
                var reliefSum = 0.0;

                for (var i = 0; i < count; i++)
                {
                    var shape = (float)Math.Tanh((_normalized[i] - center) * ShapeGain);
                    var relief = 0.5f + shape * 0.5f;
                    _relief[i] = relief;
                    reliefSum += relief;
                }

                var meanRelief = (float)(reliefSum / count);

                for (var y = 0; y < InputHeight; y++)
                {
                    var srcRow = y * InputWidth;
                    var dstRow = (InputHeight - 1 - y) * InputWidth;
                    for (var x = 0; x < InputWidth; x++)
                    {
                        var relief = Mathf.Clamp01(_relief[srcRow + x] - meanRelief + 0.5f);
                        bytes[dstRow + x] = (byte)(relief * 255f);
                    }
                }

                return bytes;
            }

            private void Normalize(float[] depth, float fallback, int count)
            {
                var span = Mathf.Max(_highBound - _lowBound, MinDepthSpan);

                for (var i = 0; i < count; i++)
                {
                    var v = depth[i];
                    if (float.IsNaN(v) || float.IsInfinity(v))
                        v = fallback;
                    _normalized[i] = Mathf.Clamp01((v - _lowBound) / span);
                }
            }

            private void BlurMap(int count)
            {
                if (_blur == null || _blur.Length != count)
                    _blur = new float[count];

                for (var y = 0; y < InputHeight; y++)
                {
                    var row = y * InputWidth;
                    for (var x = 0; x < InputWidth; x++)
                    {
                        var l = _normalized[row + Mathf.Max(x - 1, 0)];
                        var c = _normalized[row + x];
                        var r = _normalized[row + Mathf.Min(x + 1, InputWidth - 1)];
                        _blur[row + x] = (l + 2f * c + r) * 0.25f;
                    }
                }

                for (var y = 0; y < InputHeight; y++)
                {
                    var up = Mathf.Max(y - 1, 0) * InputWidth;
                    var row = y * InputWidth;
                    var down = Mathf.Min(y + 1, InputHeight - 1) * InputWidth;
                    for (var x = 0; x < InputWidth; x++)
                        _normalized[row + x] = (_blur[up + x] + 2f * _blur[row + x] + _blur[down + x]) * 0.25f;
                }
            }

            private float AlignToPrevious(int count, int x0, int y0, int x1, int y1)
            {
                const int stride = 4;
                var samples = 0;
                double sumN = 0.0, sumP = 0.0, sumNN = 0.0, sumNP = 0.0;

                for (var y = y0; y < y1; y += stride)
                {
                    var row = y * InputWidth;
                    for (var x = x0; x < x1; x += stride)
                    {
                        var n = _normalized[row + x];
                        var p = _previous[row + x];
                        sumN += n;
                        sumP += p;
                        sumNN += n * n;
                        sumNP += n * p;
                        samples++;
                    }
                }

                if (samples < 32)
                    return 0f;

                var meanN = sumN / samples;
                var meanP = sumP / samples;
                var varN = sumNN / samples - meanN * meanN;
                var cov = sumNP / samples - meanN * meanP;

                if (varN < 1e-5)
                    return 1f;

                var scale = Mathf.Clamp((float)(cov / varN), 0.75f, 1.35f);
                var offset = Mathf.Clamp((float)(meanP - scale * meanN), -0.2f, 0.2f);
                var residual = 0.0;

                for (var y = y0; y < y1; y += stride)
                {
                    var row = y * InputWidth;
                    for (var x = x0; x < x1; x += stride)
                    {
                        var aligned = Mathf.Clamp01(scale * _normalized[row + x] + offset);
                        residual += Mathf.Abs(aligned - _previous[row + x]);
                    }
                }

                for (var i = 0; i < count; i++)
                    _normalized[i] = Mathf.Clamp01(scale * _normalized[i] + offset);

                return (float)(residual / samples);
            }

            public void Dispose()
            {
                lock (_lock)
                {
                    _stop = true;
                    while (_queue.Count > 0)
                    {
                        var job = _queue.Dequeue();
                        job.Error = "post worker stopped";
                        job.Done = true;
                    }
                    Monitor.PulseAll(_lock);
                }
            }
        }
    }
}
