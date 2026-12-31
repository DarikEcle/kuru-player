using UnityEngine;
using UnityEngine.Rendering;

namespace KuruPlayer
{
    /// <summary>
    /// Auto-Convergence: measures the horizontal offset between the two eyes
    /// of a stereo source and exposes half of it as <see cref="CurrentShift"/>
    /// (source-uv x units). Video shaders apply it as uv.x +/- shift per eye,
    /// so the two eyes end up shifted by the full measured offset without
    /// each eye carrying the whole correction (that doubled every error).
    ///
    /// Tick (~30 Hz): downsample the source to a small RT, async GPU readback,
    /// then a 1D SAD block match over a +/-5% eye-width window around the
    /// central ROI. The integer minimum is refined with a parabolic fit, so
    /// the estimate is sub-pixel instead of snapped to the coarse RT grid.
    /// Measurements are rejected when the frame has no detail or when the
    /// match is not clearly better than "no shift"; accepted values pass a
    /// 5-sample median, a deadzone and a per-tick slew limit before they move
    /// the picture. That is what keeps convergence from twitching.
    /// </summary>
    public static class AutoConvergence
    {
        public const int LayoutNone = 0;
        public const int LayoutSbs = 1;
        public const int LayoutOverUnder = 2;

        // Full source frame -> this RT. Each SBS eye is W/2 wide, each OU eye
        // is H/2 tall, so both layouts keep the same horizontal resolution.
        private const int W = 384;
        private const int H = 64;

        private const float TickInterval = 1f / 30f;

        // Search window as a fraction of one eye's width.
        private const float MaxShiftFraction = 0.05f;

        // Median window: 5 accepted measurements (~1/6 s at 30 Hz).
        private const int HistorySize = 5;

        // Maximum movement of the smoothed shift per accepted tick, in uv.
        // 0.0012 uv is ~7 px on a 5760-wide frame, so a 1% correction settles
        // in about a third of a second and can never jump.
        private const float SlewPerTick = 0.0012f;

        private const float MaxShiftUv = 0.08f;

        private static Texture _source;
        private static int _layout = LayoutNone;

        /// <summary>Per-eye uv shift the shaders apply (half the disparity).</summary>
        public static float CurrentShift { get; private set; }

        /// <summary>Last accepted disparity in source pixels (diagnostics).</summary>
        public static float LastShiftPx { get; private set; }

        /// <summary>Measurements rejected by the confidence gate (diagnostics).</summary>
        public static int RejectCount { get; private set; }

        private static float _smoothed;
        private static float _lastTick = -1f;
        private static bool _pending;
        private static RenderTexture _rt;

        private static readonly float[] _history = new float[HistorySize];
        private static readonly float[] _scratch = new float[HistorySize];
        private static int _historyCount;
        private static int _historyIndex;

        private static float[] _left = new float[0];
        private static float[] _right = new float[0];
        private static float[] _sad = new float[0];

        public static void SetSource(Texture src) { _source = src; }

        public static void SetLayout(int layout)
        {
            if (layout == _layout)
                return;

            _layout = layout;

            // A different layout is a different measurement; never carry the
            // previous shift into it.
            Reset();
        }

        public static bool IsActive => AppState.AutoConvergence;

        public static void Tick()
        {
            if (!IsActive || _source == null || _layout == LayoutNone)
            {
                _pending = false;
                return;
            }

            float now = Time.unscaledTime;
            if (_lastTick >= 0f && now - _lastTick < TickInterval) return;
            if (_pending) return;
            _lastTick = now;

            RequestReadback();
        }

        private static void RequestReadback()
        {
            if (_source == null) return;

            if (_rt == null || _rt.width != W || _rt.height != H)
            {
                if (_rt != null) _rt.Release();
                _rt = new RenderTexture(W, H, 0, RenderTextureFormat.ARGB32)
                {
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
                _rt.Create();
            }

            Graphics.Blit(_source, _rt);
            _pending = true;
            AsyncGPUReadback.Request(_rt, 0, TextureFormat.RGBA32, OnReadback);
        }

        private static void OnReadback(AsyncGPUReadbackRequest req)
        {
            _pending = false;
            if (req.hasError || _source == null || !IsActive) return;
            if (_layout != LayoutSbs && _layout != LayoutOverUnder) return;

            var data = req.GetData<byte>();
            if (!data.IsCreated || data.Length < W * H * 4) return;

            float disparityPx;
            if (!Analyze(data, out disparityPx))
            {
                RejectCount++;
                return;
            }

            LastShiftPx = disparityPx;

            // Shaders shift each eye by +/- CurrentShift, so half of the
            // measured disparity per eye yields exactly one disparity total.
            float target = disparityPx / (2f * W);
            Push(target);
        }

        /// <summary>
        /// One pass over the readback: extracts both eyes' luma into a fixed
        /// ROI, runs SAD for every shift in range, refines the winner and
        /// gates it on detail and match gain.
        /// </summary>
        private static bool Analyze(Unity.Collections.NativeArray<byte> data, out float disparityPx)
        {
            disparityPx = 0f;

            bool sbs = _layout == LayoutSbs;
            int eyeW = sbs ? W / 2 : W;
            int eyeH = sbs ? H : H / 2;

            // Central band of each eye: detail without the letterbox edges.
            int cols = Mathf.Clamp(Mathf.RoundToInt(eyeW * 0.62f), 32, 160);
            int rows = Mathf.Clamp(Mathf.RoundToInt(eyeH * 0.7f), 8, 44);

            int maxShift = Mathf.Clamp(Mathf.RoundToInt(eyeW * MaxShiftFraction), 2, (cols - 8) / 2);
            int innerW = cols - 2 * maxShift;
            if (maxShift < 2 || innerW < 16)
                return false;

            int leftX0 = sbs ? (eyeW - cols) / 2 : (W - cols) / 2;
            int rightX0 = sbs ? eyeW + (eyeW - cols) / 2 : (W - cols) / 2;

            int leftY0, rightY0;
            if (sbs)
            {
                leftY0 = rightY0 = (H - rows) / 2;
            }
            else
            {
                // Top half is the left eye (see VrVideo.shader), bottom right.
                leftY0 = H / 2 + (H / 2 - rows) / 2;
                rightY0 = (H / 2 - rows) / 2;
            }

            int cells = cols * rows;
            EnsureBuffers(cells, 2 * maxShift + 1);

            var left = _left;
            var right = _right;

            for (int y = 0; y < rows; y++)
            {
                int row = y * cols;
                int ly = Mathf.Clamp(leftY0 + y, 0, H - 1);
                int ry = Mathf.Clamp(rightY0 + y, 0, H - 1);

                for (int x = 0; x < cols; x++)
                {
                    left[row + x] = Luma(data, Mathf.Clamp(leftX0 + x, 0, W - 1), ly);
                    right[row + x] = Luma(data, Mathf.Clamp(rightX0 + x, 0, W - 1), ry);
                }
            }

            // Contrast gate: a flat black frame or a plain gradient cannot
            // produce a trustworthy match, and guessing there is exactly what
            // made the old version twitch.
            double sum = 0.0, sumSq = 0.0;
            for (int i = 0; i < cells; i++)
            {
                double v = left[i];
                sum += v;
                sumSq += v * v;
            }

            double mean = sum / cells;
            double variance = sumSq / cells - mean * mean;
            if (variance < 0.0004) // rms < 0.02
                return false;

            // SAD over the same inner window for every shift, so no shift is
            // favoured by having more overlapping samples.
            var sad = _sad;
            int sadCount = 2 * maxShift + 1;
            int x0 = maxShift;
            int x1 = cols - maxShift;
            int samples = rows * (x1 - x0);

            for (int s = -maxShift; s <= maxShift; s++)
            {
                float total = 0f;
                for (int y = 0; y < rows; y++)
                {
                    int row = y * cols;
                    for (int x = x0; x < x1; x++)
                    {
                        float d = left[row + x] - right[row + x - s];
                        total += d < 0f ? -d : d;
                    }
                }

                sad[s + maxShift] = total / samples;
            }

            int best = 0;
            for (int i = 1; i < sadCount; i++)
                if (sad[i] < sad[best]) best = i;

            float zeroSad = sad[maxShift];        // s = 0
            float bestSad = sad[best];

            // The match must beat "do nothing" by a visible margin, otherwise
            // the surface is ambiguous (repetitive texture, motion blur) and
            // moving the eyes would only add drift.
            float gain = zeroSad - bestSad;
            if (best != maxShift && gain < 0.002f)
                return false;

            // Parabolic refinement around the integer minimum.
            float sub = 0f;
            if (best > 0 && best < sadCount - 1)
            {
                float ym = sad[best - 1];
                float y0 = bestSad;
                float yp = sad[best + 1];
                float denom = ym - 2f * y0 + yp;

                // Convex and reasonably sharp; a flat valley has no sub-pixel
                // meaning and is left at the integer position.
                if (denom > 0.0002f)
                {
                    sub = 0.5f * (ym - yp) / denom;
                    sub = Mathf.Clamp(sub, -0.5f, 0.5f);
                }
            }

            disparityPx = best - maxShift + sub;

            // A disparity this close to zero is not worth moving anything.
            if (Mathf.Abs(disparityPx) < 0.35f)
                disparityPx = 0f;

            return true;
        }

        /// <summary>Median of the recent measurements, then deadzone + slew.</summary>
        private static void Push(float target)
        {
            _history[_historyIndex] = target;
            _historyIndex = (_historyIndex + 1) % HistorySize;
            if (_historyCount < HistorySize) _historyCount++;

            int n = 0;
            for (int i = 0; i < _historyCount; i++)
            {
                if (i == _historyIndex && _historyCount < HistorySize)
                    continue; // empty slot
                _scratch[n++] = _history[i];
            }

            if (n == 0) return;

            // Insertion sort: n <= 5.
            for (int i = 1; i < n; i++)
            {
                float v = _scratch[i];
                int j = i - 1;
                while (j >= 0 && _scratch[j] > v)
                {
                    _scratch[j + 1] = _scratch[j];
                    j--;
                }
                _scratch[j + 1] = v;
            }

            float median = n % 2 == 1
                ? _scratch[n / 2]
                : 0.5f * (_scratch[n / 2 - 1] + _scratch[n / 2]);

            float sourceWidth = _source != null ? Mathf.Max(1, _source.width) : W;
            float deadzoneUv = Mathf.Clamp(AppState.AutoConvergenceDeadzone, 1f, 8f) / sourceWidth;

            if (Mathf.Abs(median - _smoothed) <= deadzoneUv)
                return;

            float speed = Mathf.Clamp(AppState.AutoConvergenceSpeed, 2f, 4f);
            float k = 1f - Mathf.Exp(-speed * TickInterval);

            float next = _smoothed + (median - _smoothed) * k;
            next = Mathf.Clamp(next, _smoothed - SlewPerTick, _smoothed + SlewPerTick);
            _smoothed = Mathf.Clamp(next, -MaxShiftUv, MaxShiftUv);

            CurrentShift = _smoothed;
        }

        private static void EnsureBuffers(int cells, int sadCount)
        {
            if (_left.Length < cells)
            {
                _left = new float[cells];
                _right = new float[cells];
            }

            if (_sad.Length < sadCount)
                _sad = new float[sadCount];
        }

        private static float Luma(Unity.Collections.NativeArray<byte> data, int x, int y)
        {
            int i = (y * W + x) * 4;
            return (0.2126f * data[i] + 0.7152f * data[i + 1] + 0.0722f * data[i + 2]) / 255f;
        }

        public static void Reset()
        {
            _smoothed = 0f;
            CurrentShift = 0f;
            LastShiftPx = 0f;
            _lastTick = -1f;
            _pending = false;
            _historyCount = 0;
            _historyIndex = 0;
            System.Array.Clear(_history, 0, _history.Length);
        }
    }
}
