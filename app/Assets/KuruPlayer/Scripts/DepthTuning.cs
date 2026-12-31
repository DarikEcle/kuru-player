using System;
using UnityEngine;

namespace KuruPlayer
{
    /// <summary>
    /// A snapshot of every depth-panel knob plus the stereo composition values
    /// that live in AppState. Serialized into PlayerPrefs by the three preset
    /// slots, so a good setting survives closing the app.
    /// </summary>
    [Serializable]
    public sealed class DepthPresetData
    {
        public float MapAlpha;
        public float BlendSeconds;
        public float MapChangeThreshold;
        public float MotionDamping;
        public float MotionScaleSpeed;
        public float WarpShift;
        public float DepthStrength;
        public float EyeSeparation;
        public float Contrast;
        public float SpatialDenoise;
        public float Extrapolate;
        public bool StereoWarp;
        public float Convergence;
        public float Overscan;
        public bool OcclusionAware;
        // Depth cutout: far-to-near cut, near-to-far cut, noise filter.
        public float CutFar;
        public float CutNear;
        public float CutNoise;
        // Hybrid (flow) mode knobs. Old presets deserialize them as 0, which
        // Apply() maps back to the defaults.
        public float FlowErrRange;
        public float FuseBaseWeight;
        // Schema version: 2 forces the softer 0.75 depth contrast default on
        // settings/presets saved by older builds.
        public int Version;
    }

    /// <summary>
    /// Live knobs for the temporal depth compositor. The in-app "Depth tweaks"
    /// panel cycles these at runtime, so tuning does not need a rebuild.
    /// The working values are plain statics; the three preset slots are saved
    /// to PlayerPrefs.
    /// </summary>
    public static class DepthTuning
    {
        // 1 = no exponential averaging at all (the map is used as-is).
        public static float MapAlpha = 0.25f;
        public static float BlendSeconds = 0.06f;
        public static float MapChangeThreshold = 0.08f;
        public static float MotionDamping = 0.20f;
        public static float MotionScaleSpeed = 8f;
        public static float WarpShift = 1f;

        // -1 = use the quality profile's value.
        public static float DepthStrength = -1f;
        public static float EyeSeparation = -1f;

        // 1 = unchanged; <1 softens the relief (0.75 is the default: higher
        // values amplified edge artefacts around objects).
        public static float Contrast = 0.75f;
        // Bilateral range sigma for the second spatial pass; <=0 -> plain blur.
        public static float SpatialDenoise = 0.02f;
        // Extra shift along measured motion to hide pipeline latency; 0 = off.
        public static float Extrapolate = 0f;

        // Depth cutout. The depth map is 0 = far, 1 = near.
        // CutFar removes everything below its threshold (far first, moving
        // toward the viewer); CutNear removes everything above its threshold
        // (near first, moving toward the background). CutNoise smooths the
        // depth used for the decision and feathers the cut edges so noisy
        // maps do not produce speckled, flickering holes.
        public const float DefaultCutNoise = 0.5f;
        private const float CutEnabledEpsilon = 0.0005f;
        public static float CutFar = 0f;
        public static float CutNear = 0f;
        public static float CutNoise = DefaultCutNoise;

        // Meta-style pure per-eye backward-warp stereo; skip 3D displacement.
        public static bool StereoWarp;

        // Hybrid (flow) mode. FlowErrRange is the photometric error at which
        // block-match confidence reaches zero (lower = trust the fresh key
        // more under noisy matches); FuseBaseWeight is how strongly a fresh
        // keyframe corrects the flow-predicted map (1 = key replaces it).
        public static float FlowErrRange = 0.08f;
        public static float FuseBaseWeight = 0.65f;
        public const float DefaultFlowErrRange = 0.08f;
        public const float DefaultFuseBaseWeight = 0.65f;

        private static readonly float[] MapAlphaValues = { 1f, 0.85f, 0.7f, 0.55f, 0.4f, 0.25f };
        private static readonly float[] BlendValues = { 0.03f, 0.06f, 0.1f, 0.15f, 0.25f };
        private static readonly float[] ThresholdValues = { 0.005f, 0.01f, 0.02f, 0.04f, 0.08f };
        private static readonly float[] DampingValues = { 0f, 0.1f, 0.2f, 0.35f, 0.5f };
        private static readonly float[] SpeedValues = { 1.2f, 2.2f, 3.5f, 5f, 8f };
        private static readonly float[] WarpValues = { 0f, 0.5f, 0.75f, 1f, 1.25f, 1.5f };
        private static readonly float[] StrengthValues = { -1f, 0.08f, 0.12f, 0.18f, 0.22f, 0.28f };
        private static readonly float[] SeparationValues = { -1f, 0.010f, 0.014f, 0.0195f, 0.026f };
        private static readonly float[] ContrastValues = { 0.75f, 1f, 1.15f, 1.3f, 1.5f, 1.8f };
        private static readonly float[] DenoiseValues = { 0f, 0.01f, 0.02f, 0.04f, 0.08f };
        private static readonly float[] ExtrapolateValues = { 0f, 0.25f, 0.5f, 0.75f, 1f };
        private static readonly float[] FlowErrValues = { 0.03f, 0.05f, 0.08f, 0.12f, 0.18f };
        private static readonly float[] FuseWeightValues = { 0.35f, 0.5f, 0.65f, 0.8f, 0.95f, 1f };

        private static bool _currentLoaded;

        private static float Cycle(float current, float[] values)
        {
            var index = 0;
            for (var i = 0; i < values.Length; i++)
                if (Mathf.Approximately(current, values[i])) { index = i; break; }
            return values[(index + 1) % values.Length];
        }

        public static void CycleMapAlpha() { MapAlpha = Cycle(MapAlpha, MapAlphaValues); SaveCurrent(); }
        public static void CycleBlend() { BlendSeconds = Cycle(BlendSeconds, BlendValues); SaveCurrent(); }
        public static void CycleThreshold() { MapChangeThreshold = Cycle(MapChangeThreshold, ThresholdValues); SaveCurrent(); }
        public static void CycleDamping() { MotionDamping = Cycle(MotionDamping, DampingValues); SaveCurrent(); }
        public static void CycleSpeed() { MotionScaleSpeed = Cycle(MotionScaleSpeed, SpeedValues); SaveCurrent(); }
        public static void CycleWarp() { WarpShift = Cycle(WarpShift, WarpValues); SaveCurrent(); }
        public static void CycleStrength() { DepthStrength = Cycle(DepthStrength, StrengthValues); SaveCurrent(); }
        public static void CycleSeparation() { EyeSeparation = Cycle(EyeSeparation, SeparationValues); SaveCurrent(); }
        public static void CycleContrast() { Contrast = Cycle(Contrast, ContrastValues); SaveCurrent(); }
        public static void CycleDenoise() { SpatialDenoise = Cycle(SpatialDenoise, DenoiseValues); SaveCurrent(); }
        public static void CycleExtrapolate() { Extrapolate = Cycle(Extrapolate, ExtrapolateValues); SaveCurrent(); }
        public static void CycleFlowErrRange() { FlowErrRange = Cycle(FlowErrRange, FlowErrValues); SaveCurrent(); }
        public static void CycleFuseBaseWeight() { FuseBaseWeight = Cycle(FuseBaseWeight, FuseWeightValues); SaveCurrent(); }

        public static void ToggleStereoWarp()
        {
            StereoWarp = !StereoWarp;
            SaveCurrent();
        }

        /// <summary>True when at least one depth cutout fader is active.</summary>
        public static bool CutActive =>
            CutFar > CutEnabledEpsilon || CutNear > CutEnabledEpsilon;

        /// <summary>
        /// Drag-friendly setters: save=false skips the PlayerPrefs write while
        /// the beam is moving, and the UI calls SaveCurrent() on release.
        /// Engaging a cut for the first time turns passthrough on, so cut-out
        /// pixels reveal the real room like other transparency modes do.
        /// </summary>
        public static void SetCutFar(float value, bool save = true)
        {
            var clamped = Mathf.Clamp01(value);
            var wasOff = CutFar <= CutEnabledEpsilon;
            CutFar = clamped;

            if (wasOff && clamped > CutEnabledEpsilon)
                AppState.SetPassthrough(true);

            if (save)
                SaveCurrent();
        }

        public static void SetCutNear(float value, bool save = true)
        {
            var clamped = Mathf.Clamp01(value);
            var wasOff = CutNear <= CutEnabledEpsilon;
            CutNear = clamped;

            if (wasOff && clamped > CutEnabledEpsilon)
                AppState.SetPassthrough(true);

            if (save)
                SaveCurrent();
        }

        public static void SetCutNoise(float value, bool save = true)
        {
            CutNoise = Mathf.Clamp01(value);

            if (save)
                SaveCurrent();
        }

        public static void Reset()
        {
            MapAlpha = 0.25f;
            BlendSeconds = 0.06f;
            MapChangeThreshold = 0.08f;
            MotionDamping = 0.20f;
            MotionScaleSpeed = 8f;
            WarpShift = 1f;
            DepthStrength = -1f;
            EyeSeparation = -1f;
            Contrast = 0.75f;
            SpatialDenoise = 0.02f;
            Extrapolate = 0f;
            CutFar = 0f;
            CutNear = 0f;
            CutNoise = DefaultCutNoise;
            StereoWarp = false;
            FlowErrRange = 0.08f;
            FuseBaseWeight = 0.65f;
            SaveCurrent();
        }

        private static string PresetKey(int slot) => "kuruplayer.depthpreset." + slot;
        private const string CurrentKey = "kuruplayer.depthcurrent";

        private const int CurrentSchemaVersion = 2;

        private static DepthPresetData Snapshot()
        {
            return new DepthPresetData
            {
                Version = CurrentSchemaVersion,
                MapAlpha = MapAlpha,
                BlendSeconds = BlendSeconds,
                MapChangeThreshold = MapChangeThreshold,
                MotionDamping = MotionDamping,
                MotionScaleSpeed = MotionScaleSpeed,
                WarpShift = WarpShift,
                DepthStrength = DepthStrength,
                EyeSeparation = EyeSeparation,
                Contrast = Contrast,
                SpatialDenoise = SpatialDenoise,
                Extrapolate = Extrapolate,
                StereoWarp = StereoWarp,
                Convergence = AppState.Convergence,
                Overscan = AppState.Overscan,
                OcclusionAware = AppState.OcclusionAware,
                CutFar = CutFar,
                CutNear = CutNear,
                CutNoise = CutNoise,
                FlowErrRange = FlowErrRange,
                FuseBaseWeight = FuseBaseWeight
            };
        }

        private static void Apply(DepthPresetData data)
        {
            MapAlpha = data.MapAlpha;
            BlendSeconds = data.BlendSeconds;
            MapChangeThreshold = data.MapChangeThreshold;
            MotionDamping = data.MotionDamping;
            MotionScaleSpeed = data.MotionScaleSpeed;
            WarpShift = data.WarpShift;
            DepthStrength = data.DepthStrength;
            EyeSeparation = data.EyeSeparation;
            // Older saves had the old 1.15 default: migrate to the gentle 0.75.
            Contrast = data.Version >= CurrentSchemaVersion
                ? data.Contrast
                : 0.75f;
            SpatialDenoise = data.SpatialDenoise;
            Extrapolate = data.Extrapolate;
            StereoWarp = data.StereoWarp;
            // Old presets predate the cut controls, so missing fields simply
            // deserialize as 0: cuts stay off and the noise filter is off too.
            CutFar = Mathf.Clamp01(data.CutFar);
            CutNear = Mathf.Clamp01(data.CutNear);
            CutNoise = Mathf.Clamp01(data.CutNoise);
            FlowErrRange = data.FlowErrRange > 0f
                ? Mathf.Clamp(data.FlowErrRange, 0.02f, 0.25f)
                : DefaultFlowErrRange;
            FuseBaseWeight = data.FuseBaseWeight > 0f
                ? Mathf.Clamp01(data.FuseBaseWeight)
                : DefaultFuseBaseWeight;

            // Eye separation was folded into the IPD fader (it multiplied the
            // same parallax twice). Old presets may still carry a value;
            // ignore it and always use the quality profile's base separation.
            EyeSeparation = -1f;

            AppState.SetConvergence(data.Convergence);
            AppState.SetOverscan(data.Overscan);
            AppState.SetOcclusionAware(data.OcclusionAware);
        }

        /// <summary>
        /// Persist the live working values (not only the three preset slots) so
        /// the app starts with the same depth-panel setup it had when closed.
        /// </summary>
        public static void SaveCurrent()
        {
            if (!_currentLoaded)
                return;

            PlayerPrefs.SetString(CurrentKey, JsonUtility.ToJson(Snapshot()));
            PlayerPrefs.Save();
        }

        public static void LoadCurrent()
        {
            if (_currentLoaded)
                return;

            _currentLoaded = true;
            var json = PlayerPrefs.GetString(CurrentKey, string.Empty);

            if (string.IsNullOrEmpty(json))
                return;

            try
            {
                var data = JsonUtility.FromJson<DepthPresetData>(json);

                if (data != null)
                    Apply(data);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[KuruPlayer] depth settings restore failed: {ex.Message}");
            }
        }

        public static bool HasPreset(int slot)
        {
            if (slot < 0 || slot > 2)
                return false;

            return !string.IsNullOrEmpty(PlayerPrefs.GetString(PresetKey(slot), string.Empty));
        }

        public static void SavePreset(int slot)
        {
            if (slot < 0 || slot > 2)
                return;

            PlayerPrefs.SetString(PresetKey(slot), JsonUtility.ToJson(Snapshot()));
            PlayerPrefs.Save();
        }

        public static bool LoadPreset(int slot)
        {
            if (!HasPreset(slot))
                return false;

            var data = JsonUtility.FromJson<DepthPresetData>(PlayerPrefs.GetString(PresetKey(slot)));

            if (data == null)
                return false;

            Apply(data);
            SaveCurrent();
            return true;
        }

        public static string AlphaLabel => MapAlpha >= 0.999f ? "off" : MapAlpha.ToString("0.00");
        public static string BlendLabel => BlendSeconds.ToString("0.00") + " s";
        public static string ThresholdLabel => MapChangeThreshold.ToString("0.000");
        public static string DampingLabel => MotionDamping.ToString("0.00");
        public static string SpeedLabel => MotionScaleSpeed.ToString("0.0");
        public static string WarpLabel => WarpShift.ToString("0.00");
        public static string StrengthLabel => DepthStrength < 0f ? "profile" : DepthStrength.ToString("0.00");
        public static string SeparationLabel => EyeSeparation < 0f ? "profile" : EyeSeparation.ToString("0.000");
        public static string ContrastLabel => Contrast.ToString("0.00");
        public static string DenoiseLabel => SpatialDenoise <= 0f ? "off" : SpatialDenoise.ToString("0.000");
        public static string ExtrapolateLabel => Extrapolate.ToString("0.00");
        public static string FlowErrLabel => FlowErrRange.ToString("0.000");
        public static string FuseWeightLabel => FuseBaseWeight.ToString("0.00");
        public static string CutFarLabel => CutFar <= CutEnabledEpsilon ? "off" : (CutFar * 100f).ToString("0") + "%";
        public static string CutNearLabel => CutNear <= CutEnabledEpsilon ? "off" : (CutNear * 100f).ToString("0") + "%";
        public static string CutNoiseLabel => CutNoise <= CutEnabledEpsilon ? "off" : (CutNoise * 100f).ToString("0") + "%";
    }
}
