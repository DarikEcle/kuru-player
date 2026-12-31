using System;
using UnityEngine;

namespace KuruPlayer
{
    /// <summary>
    /// Hybrid depth: ZipDepth keyframes plus a causal motion-compensated
    /// predictor ("depth as video": I-frames from the network, P-frames from
    /// GPU block matching).
    ///
    /// Every new video frame gets a backward flow field (current -> previous)
    /// on a 160x90 canvas. The accumulated depth map is warped forward into
    /// the current frame's coordinates, so the displayed depth always belongs
    /// to the frame on screen. When a ZipDepth map arrives it is tagged with
    /// the frame serial it was captured for, warped through the stored flow
    /// chain to the current frame and fused there. No EMA, no display-time
    /// cross-fade and no global warp are used on this path.
    ///
    /// Frame identity: the raw player frame counter (FrameToken) is only used
    /// to notice that a new picture arrived. ExoPlayer increments its counter
    /// for frames that are later dropped, so it is NOT guaranteed to advance
    /// by one; the flow ring is therefore indexed by our own serial that
    /// advances once per observed video frame. A static texture (image
    /// viewer, token -1) is handled as one frame and never streams flow.
    /// </summary>
    public sealed class FlowDepthSource : ITemporalDepthSource, IWarmupDepthSource, IPerFrameDepthSource, IDisposable
    {
        // Flow canvas (same letterboxed 16:9 space as the ZipDepth input).
        private const int CanvasW = 160;
        private const int CanvasH = 90;
        private const int CoarseW = 80;
        private const int CoarseH = 45;
        private const int TinyW = 40;
        private const int TinyH = 23;

        // Internal depth accumulation resolution = ZipDepth output resolution.
        private const int DepthW = 512;
        private const int DepthH = 288;

        private const int RingSize = 32;
        private const int RingMask = RingSize - 1;

        private const int PassLuma = 0;
        private const int PassDownsample = 1;
        private const int PassFlow = 2;
        private const int PassWarp = 3;
        private const int PassFuse = 4;
        private const int PassFlowSmooth = 5;

        // A raw token jump larger than this is a seek/cut, not dropped frames.
        // Decoders can advance their counter by several counts per shown
        // frame, and a short hitch skips a few videos frames too; only a big
        // forward jump is treated as a new stream.
        private const long MaxForwardTokenJump = 48;

        private const float DefaultFlowErrRange = 0.08f;
        private const float DefaultFuseBaseWeight = 0.65f;
        // 3-level pyramid: +-4 tiny (16 canvas px) + +-2 coarse (4) + +-1
        // fine = +-21 px on the 160x90 canvas (~13% of the width per frame),
        // covering much faster motion than the old 2-level search.
        private const float TinyRadius = 4f;
        private const float CoarseRadius = 2f;
        private const float FineRadius = 1f;

        private sealed class FlowSlot
        {
            public RenderTexture flow;
            public long serial = long.MinValue;
            public bool valid;
        }

        private readonly ZipDepthSource _zip;
        private Material _material;
        private bool _initialized;
        private bool _gpuReady;
        private bool _fallbackRequested;

        private RenderTexture _luma;
        private RenderTexture _lumaPrev;
        private RenderTexture _lumaCoarse;
        private RenderTexture _lumaPrevCoarse;
        private RenderTexture _lumaTiny;
        private RenderTexture _lumaPrevTiny;
        private RenderTexture _flowTiny;
        private RenderTexture _flowCoarse;
        private RenderTexture _flowFine;
        private readonly FlowSlot[] _ring = new FlowSlot[RingSize];

        private RenderTexture _depthAccum;
        private RenderTexture _depthTmp;
        private RenderTexture _keyA;
        private RenderTexture _keyB;
        private Texture2D _keyTex;
        private Texture2D _neutral;

        private Texture _lastVideo;
        private bool _hasStream;
        private bool _staticMode;
        private long _lastRawToken = long.MinValue;
        private long _serial;
        private long _chainStartSerial = long.MinValue;
        private long _minKeySerial = long.MinValue;
        private bool _snapNextKey;
        private bool _hasAccum;
        private int _version;

        // Diagnostic counters (logged only with kuruplayer.depthlog).
        private int _flowFrames;
        private int _keysFused;
        private int _keysStale;
        private int _keysDropped;
        private int _resets;
        private int _staticFrames;
        private float _nextLogAt;

        public FlowDepthSource(MonoBehaviour host)
        {
            _zip = new ZipDepthSource(host, true);
        }

        public string DisplayName => _gpuReady ? _zip.DisplayName + " + Flow" : _zip.DisplayName;
        public Vector2 UvScale => _zip.UvScale;
        public Vector2 UvOffset => _zip.UvOffset;
        public float AverageMilliseconds => _zip.AverageMilliseconds;
        public int Version => _version;
        public bool IsStalled => _zip.IsStalled;
        public bool WarmupSettled => _zip.WarmupSettled;

        // The accumulated map is already in the current frame's coordinates:
        // the screen shader must sample it directly (no blend, shift or zoom).
        public Texture PreviousTexture => _hasAccum ? (Texture)_depthAccum : _neutral;
        public float Blend => 1f;
        public Vector2 WarpUv => Vector2.zero;
        public float DepthZoom => 1f;
        public float MotionScale => 1f;
        public float DepthMean => 0.5f;

        public void SetSourceAspect(float aspect)
        {
            _zip.SetSourceAspect(aspect);
        }

        public void Initialize()
        {
            if (!_initialized)
            {
                _initialized = true;
                EnsureGpu();
            }

            _zip.Initialize();
        }

        public void Prewarm()
        {
            if (!_initialized)
            {
                _initialized = true;
                EnsureGpu();
            }

            _zip.Prewarm();
        }

        public void Recover()
        {
            _zip.Recover();
            ResetFlowState();
        }

        /// <summary>Called at the profile's keyframe cadence: ask ZipDepth for a map.</summary>
        public void UpdateDepth(Texture video, RenderTexture depth, float deltaTime, long frameToken)
        {
            if (!_initialized)
                return;

            // The keyframe is tagged with our own serial, so a key can always
            // be mapped back into the flow ring regardless of how the player's
            // raw frame counter jumps.
            _zip.UpdateDepth(video, depth, deltaTime, _serial);
        }

        public void TickDisplay(float deltaTime, RenderTexture depth)
        {
        }

        public void AdvanceBlend(float deltaTime)
        {
        }

        /// <summary>Per displayed frame: flow, prediction, keyframe correction.</summary>
        public void TickFrame(Texture video, RenderTexture depth, float deltaTime, long frameToken)
        {
            if (!_initialized)
                return;

            if (!_gpuReady)
            {
                if (!_fallbackRequested)
                {
                    _fallbackRequested = true;
                    Debug.LogWarning("[KuruPlayer] DepthFlow shader unavailable; falling back to Neural.");
                    AppState.SetDepthMode(0);
                }
                return;
            }

            if (video == null || depth == null)
                return;

            var videoChanged = !ReferenceEquals(video, _lastVideo);
            if (videoChanged)
            {
                _lastVideo = video;
                _hasStream = false;
                _staticMode = false;
            }

            if (frameToken < 0)
            {
                // Static texture (image viewer / backend without frame ids):
                // run at most one keyframe, never a per-display-frame flow.
                TickStatic(video, depth);
                return;
            }

            if (_staticMode)
            {
                _hasStream = false;
                _staticMode = false;
            }

            if (!_hasStream)
            {
                BeginStream(frameToken, video, depth);
                return;
            }

            if (frameToken == _lastRawToken)
            {
                // A ZipDepth result / cut report can land between two video
                // frames. Apply it immediately instead of leaving the screen on
                // the previous map until the next video frame (up to ~40 ms).
                HandleSceneCut();
                TryConsumeKeyframe(depth, true);
                return;
            }

            if (frameToken < _lastRawToken || frameToken - _lastRawToken > MaxForwardTokenJump)
            {
                // Seek, wrap or a long gap: no continuous motion between the
                // old and the new picture. Start a fresh stream.
                DrainKeyframe();
                BeginStream(frameToken, video, depth);
                return;
            }

            _lastRawToken = frameToken;
            _serial++;

            // Hard scene cut reported by the keyframe capture: drop pre-cut
            // keys and snap the first post-cut key in at full strength.
            HandleSceneCut();

            ComputeLumaPyramid(video);
            ComputeFlow(_serial);
            _flowFrames++;

            var slot = Slot(_serial);

            // 1. Predict: carry the accumulated map forward with this frame's flow.
            if (_hasAccum)
            {
                WarpDepth(_depthAccum, _depthTmp, slot.flow);
                Swap(ref _depthAccum, ref _depthTmp);
            }

            // 2. Correct: fuse a fresh keyframe, warped from its capture serial
            //    to the current frame through the stored flow chain.
            TryConsumeKeyframe(depth, false);

            SwapLuma();
            Graphics.Blit(_hasAccum ? (Texture)_depthAccum : _neutral, depth);

            if (AppState.DepthLog && Time.realtimeSinceStartup >= _nextLogAt)
            {
                _nextLogAt = Time.realtimeSinceStartup + 2f;
                Debug.Log($"[KuruPlayer] Flow: frames={_flowFrames} fused={_keysFused} " +
                          $"stale={_keysStale} dropped={_keysDropped} resets={_resets} " +
                          $"static={_staticFrames} accum={_hasAccum}");
                _flowFrames = 0;
                _keysFused = 0;
                _keysStale = 0;
                _keysDropped = 0;
                _resets = 0;
                _staticFrames = 0;
            }
        }

        /// <summary>
        /// Takes the newest ZipDepth keyframe (tagged with the serial of the
        /// frame it was captured for), warps it through the stored flow chain
        /// into the current frame's coordinates and fuses it. Returns true
        /// when a map was applied.
        /// </summary>
        private void HandleSceneCut()
        {
            if (!_zip.ConsumeSceneCut(out var cutToken))
                return;
            if (cutToken > _minKeySerial)
                _minKeySerial = cutToken;
            _snapNextKey = true;
        }

        private bool TryConsumeKeyframe(RenderTexture depth, bool blitNow)
        {
            if (!_zip.TryTakeKeyframe(out var map, out var keySerial, out _))
                return false;

            if (keySerial > _serial || keySerial < _chainStartSerial || keySerial < _minKeySerial)
            {
                // Stale key from before a reset / cut / seek: drop it.
                _keysStale++;
                return false;
            }

            if (!ChainComplete(keySerial, _serial) || !UploadKey(map))
            {
                _keysDropped++;
                return false;
            }

            Graphics.Blit(_keyTex, _keyA);
            var src = _keyA;
            if (keySerial < _serial)
            {
                var dst = _keyB;
                for (var t = keySerial + 1; t <= _serial; t++)
                {
                    WarpDepth(src, dst, Slot(t).flow);
                    Swap(ref src, ref dst);
                }
            }

            if (_hasAccum)
            {
                Fuse(_depthAccum, src, Slot(_serial).flow, _depthTmp, _snapNextKey);
                Swap(ref _depthAccum, ref _depthTmp);
            }
            else
            {
                Graphics.Blit(src, _depthAccum);
                _hasAccum = true;
            }

            _snapNextKey = false;
            _version++;
            _keysFused++;

            if (blitNow)
                Graphics.Blit(_depthAccum, depth);
            return true;
        }

        private void BeginStream(long rawToken, Texture video, RenderTexture depth)
        {
            DrainKeyframe();
            _serial++;
            ResetChain(_serial);
            _resets++;

            ComputeLumaPyramid(video);
            SwapLuma();

            Graphics.Blit(_neutral, depth);
            _hasStream = true;
            _staticMode = false;
            _lastRawToken = rawToken;
        }

        private void TickStatic(Texture video, RenderTexture depth)
        {
            if (!_staticMode || !_hasStream)
            {
                _serial++;
                ResetChain(_serial);
                _hasAccum = false;
                _hasStream = true;
                _staticMode = true;
                _lastRawToken = -1;
                _resets++;
                Graphics.Blit(_neutral, depth);
            }

            // Poll for the single keyframe of this still picture. Nothing else
            // runs per display frame while the texture stays the same.
            if (_zip.TryTakeKeyframe(out var map, out var keySerial, out _))
            {
                if (keySerial == _serial && UploadKey(map))
                {
                    Graphics.Blit(_keyTex, _depthAccum);
                    _hasAccum = true;
                    _version++;
                    _keysFused++;
                    Graphics.Blit(_depthAccum, depth);
                }
                else
                {
                    _keysStale++;
                }
            }

            if (AppState.DepthLog && Time.realtimeSinceStartup >= _nextLogAt)
            {
                _nextLogAt = Time.realtimeSinceStartup + 2f;
                Debug.Log($"[KuruPlayer] Flow: static mode, fused={_keysFused} stale={_keysStale} " +
                          $"accum={_hasAccum}");
                _keysFused = 0;
                _keysStale = 0;
            }
        }

        // ------------------------------------------------------------------
        // GPU pipeline
        // ------------------------------------------------------------------

        private void EnsureGpu()
        {
            if (_gpuReady)
                return;

            var shader = Shader.Find("KuruPlayer/DepthFlow");
            if (shader == null)
            {
                Debug.LogError("[KuruPlayer] DepthFlow shader not found.");
                return;
            }

            _material = new Material(shader)
            {
                name = "DepthFlow",
                hideFlags = HideFlags.HideAndDontSave
            };

            try
            {
                _luma = NewRt(CanvasW, CanvasH, RenderTextureFormat.R8, "FlowLuma");
                _lumaPrev = NewRt(CanvasW, CanvasH, RenderTextureFormat.R8, "FlowLumaPrev");
                _lumaCoarse = NewRt(CoarseW, CoarseH, RenderTextureFormat.R8, "FlowLumaCoarse");
                _lumaPrevCoarse = NewRt(CoarseW, CoarseH, RenderTextureFormat.R8, "FlowLumaPrevCoarse");
                _lumaTiny = NewRt(TinyW, TinyH, RenderTextureFormat.R8, "FlowLumaTiny");
                _lumaPrevTiny = NewRt(TinyW, TinyH, RenderTextureFormat.R8, "FlowLumaPrevTiny");

                _flowTiny = NewRt(TinyW, TinyH, RenderTextureFormat.ARGBHalf, "FlowTiny");
                _flowCoarse = NewRt(CoarseW, CoarseH, RenderTextureFormat.ARGBHalf, "FlowCoarse");
                _flowFine = NewRt(CanvasW, CanvasH, RenderTextureFormat.ARGBHalf, "FlowFine");

                for (var i = 0; i < RingSize; i++)
                {
                    _ring[i] = new FlowSlot
                    {
                        flow = NewRt(CanvasW, CanvasH, RenderTextureFormat.ARGBHalf, "FlowRing" + i)
                    };
                }

                _depthAccum = NewRt(DepthW, DepthH, RenderTextureFormat.R8, "FlowDepthAccum");
                _depthTmp = NewRt(DepthW, DepthH, RenderTextureFormat.R8, "FlowDepthTmp");
                _keyA = NewRt(DepthW, DepthH, RenderTextureFormat.R8, "FlowKeyA");
                _keyB = NewRt(DepthW, DepthH, RenderTextureFormat.R8, "FlowKeyB");

                _keyTex = new Texture2D(DepthW, DepthH, TextureFormat.R8, false, true)
                {
                    name = "FlowKeyUpload",
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };

                _neutral = new Texture2D(1, 1, TextureFormat.R8, false, true)
                {
                    name = "FlowNeutral",
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
                _neutral.LoadRawTextureData(new byte[] { 128 });
                _neutral.Apply(false, true);

                _gpuReady = true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[KuruPlayer] DepthFlow GPU init failed: {ex.Message}");
                _gpuReady = false;
            }
        }

        private static RenderTexture NewRt(int width, int height, RenderTextureFormat format, string name)
        {
            var rt = new RenderTexture(width, height, 0, format, RenderTextureReadWrite.Linear)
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

        private void ComputeLumaPyramid(Texture video)
        {
            var scale = _zip.UvScale;
            var offset = _zip.UvOffset;

            _material.SetVector("_VideoScale", new Vector4(scale.x, scale.y, 0f, 0f));
            _material.SetVector("_VideoOffset", new Vector4(offset.x, offset.y, 0f, 0f));
            Graphics.Blit(video, _luma, _material, PassLuma);

            Graphics.Blit(_luma, _lumaCoarse, _material, PassDownsample);
            Graphics.Blit(_lumaCoarse, _lumaTiny, _material, PassDownsample);
        }

        private void ComputeFlow(long serial)
        {
            var errRange = DepthTuning.FlowErrRange > 0f ? DepthTuning.FlowErrRange : DefaultFlowErrRange;

            // Tiny 40x23: full search +-4 px (about +-16 canvas px).
            FlowPass(_lumaTiny, _lumaPrevTiny, null, TinyW, TinyH,
                0f, 2f, TinyRadius, errRange, _flowTiny);

            // Coarse 80x45: predicted from tiny, refine +-2 px.
            FlowPass(_lumaCoarse, _lumaPrevCoarse, _flowTiny, CoarseW, CoarseH,
                1f, 2f, CoarseRadius, errRange, _flowCoarse);

            // Fine 160x90: predicted from coarse, refine +-1 px. The raw
            // integer field is then smoothed (edge-preserving, confidence
            // weighted) before it is stored in the ring: raw block-match flow
            // makes the warped depth ripple on textured surfaces, while the
            // smoothed field carries the same motion without the jitter.
            FlowPass(_luma, _lumaPrev, _flowCoarse, CanvasW, CanvasH,
                1f, 2f, FineRadius, errRange, _flowFine);

            var slot = Slot(serial);
            Graphics.Blit(_flowFine, slot.flow, _material, PassFlowSmooth);

            slot.serial = serial;
            slot.valid = true;
        }

        private void FlowPass(RenderTexture cur, RenderTexture prev, RenderTexture prevFlow,
            int width, int height, float hasPred, float predScale, float radius, float errRange,
            RenderTexture dst)
        {
            _material.SetTexture("_CurTex", cur);
            _material.SetTexture("_PrevTex", prev);

            if (prevFlow != null)
                _material.SetTexture("_PrevFlow", prevFlow);
            else
                _material.SetTexture("_PrevFlow", cur);

            _material.SetVector("_CurTexSize", new Vector4(1f / width, 1f / height, 0f, 0f));
            _material.SetVector("_PrevTexSize", new Vector4(1f / width, 1f / height, 0f, 0f));
            _material.SetFloat("_HasPred", hasPred);
            _material.SetFloat("_PredScale", predScale);
            _material.SetFloat("_Radius", radius);
            _material.SetFloat("_ErrRange", errRange);

            Graphics.Blit(cur, dst, _material, PassFlow);
        }

        private void WarpDepth(RenderTexture src, RenderTexture dst, RenderTexture flow)
        {
            _material.SetTexture("_DepthTex", src);
            _material.SetTexture("_FlowTex", flow);
            _material.SetVector("_FlowTexSize", new Vector4(1f / CanvasW, 1f / CanvasH, 0f, 0f));
            _material.SetFloat("_Fallback", 0.5f);

            Graphics.Blit(src, dst, _material, PassWarp);
        }

        private void Fuse(RenderTexture pred, RenderTexture key, RenderTexture flow, RenderTexture dst,
            bool snap)
        {
            _material.SetTexture("_PredTex", pred);
            _material.SetTexture("_KeyTex", key);
            _material.SetTexture("_FlowTex", flow);
            _material.SetFloat("_BaseWeight",
                DepthTuning.FuseBaseWeight > 0f ? DepthTuning.FuseBaseWeight : DefaultFuseBaseWeight);
            _material.SetFloat("_Snap", snap ? 1f : 0f);

            Graphics.Blit(pred, dst, _material, PassFuse);
        }

        private bool UploadKey(byte[] map)
        {
            if (map == null || map.Length != DepthW * DepthH || _keyTex == null)
                return false;

            _keyTex.LoadRawTextureData(map);
            _keyTex.Apply(false);
            return true;
        }

        // ------------------------------------------------------------------
        // Flow chain / ring bookkeeping
        // ------------------------------------------------------------------

        private FlowSlot Slot(long serial)
        {
            return _ring[(int)(serial & RingMask)];
        }

        private bool ChainComplete(long keySerial, long currentSerial)
        {
            if (currentSerial - keySerial > RingSize - 1)
                return false;

            for (var t = keySerial + 1; t <= currentSerial; t++)
            {
                var s = Slot(t);
                if (!s.valid || s.serial != t)
                    return false;
            }

            return true;
        }

        private void ResetChain(long serial)
        {
            for (var i = 0; i < RingSize; i++)
            {
                _ring[i].valid = false;
                _ring[i].serial = long.MinValue;
            }

            _chainStartSerial = serial;
            _minKeySerial = serial;
            _snapNextKey = false;
            _hasAccum = false;
        }

        private void ResetFlowState()
        {
            for (var i = 0; i < RingSize; i++)
            {
                // Recover() can run before the first GPU init (e.g. a video
                // starts straight from an intent while depth is requested).
                if (_ring[i] == null)
                    continue;
                _ring[i].valid = false;
                _ring[i].serial = long.MinValue;
            }

            _lastVideo = null;
            _hasStream = false;
            _staticMode = false;
            _hasAccum = false;
            _lastRawToken = long.MinValue;
            _serial = 0;
            _chainStartSerial = long.MinValue;
        }

        private void DrainKeyframe()
        {
            _zip.TryTakeKeyframe(out _, out _, out _);
        }

        private void SwapLuma()
        {
            Swap(ref _luma, ref _lumaPrev);
            Swap(ref _lumaCoarse, ref _lumaPrevCoarse);
            Swap(ref _lumaTiny, ref _lumaPrevTiny);
        }

        private static void Swap(ref RenderTexture a, ref RenderTexture b)
        {
            var t = a;
            a = b;
            b = t;
        }

        public void Dispose()
        {
            _initialized = false;
            _gpuReady = false;

            try
            {
                _zip.Dispose();
            }
            catch (Exception)
            {
            }

            Release(ref _luma);
            Release(ref _lumaPrev);
            Release(ref _lumaCoarse);
            Release(ref _lumaPrevCoarse);
            Release(ref _lumaTiny);
            Release(ref _lumaPrevTiny);
            Release(ref _flowTiny);
            Release(ref _flowCoarse);
            Release(ref _flowFine);

            for (var i = 0; i < RingSize; i++)
            {
                if (_ring[i] != null)
                {
                    Release(ref _ring[i].flow);
                    _ring[i] = null;
                }
            }

            Release(ref _depthAccum);
            Release(ref _depthTmp);
            Release(ref _keyA);
            Release(ref _keyB);

            if (_keyTex != null)
            {
                UnityEngine.Object.Destroy(_keyTex);
                _keyTex = null;
            }

            if (_neutral != null)
            {
                UnityEngine.Object.Destroy(_neutral);
                _neutral = null;
            }

            if (_material != null)
            {
                UnityEngine.Object.Destroy(_material);
                _material = null;
            }
        }

        private static void Release(ref RenderTexture rt)
        {
            if (rt == null)
                return;

            rt.Release();
            UnityEngine.Object.Destroy(rt);
            rt = null;
        }
    }
}
