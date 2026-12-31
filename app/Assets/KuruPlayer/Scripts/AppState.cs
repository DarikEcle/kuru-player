using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace KuruPlayer
{
    /// <summary>
    /// Small, serializable application state. Kept deliberately simple for the first milestone.
    /// </summary>
    public static class AppState
    {
        private const string QualityKey = "kuruplayer.quality";
        private const string AmbientKey = "kuruplayer.ambient";
        private const string ThreeDKey = "kuruplayer.3d";
        private const string IntensityKey = "kuruplayer.intensity";
        private const string ProjectionKey = "kuruplayer.projection";
        private const string EdgeFadeKey = "kuruplayer.edgeblur";
        private const string EdgeFadeLevelKey = "kuruplayer.edgeblurdepth";
        private const string SpatialKey = "kuruplayer.spatialaudio";
        private const string EqLowKey = "kuruplayer.eqlow";
        private const string EqMidKey = "kuruplayer.eqmid";
        private const string EqHighKey = "kuruplayer.eqhigh";
        private const string LastFolderKey = "kuruplayer.lastfolder";
        private const string ReverbModeKey = "kuruplayer.reverbmode";
        private const string ReverbMixKey = "kuruplayer.reverbmix";
        private const string ReverbSubKey = "kuruplayer.reverbsub";
        private const string ReverbBassKey = "kuruplayer.reverbbass";
        private const string ReverbHighKey = "kuruplayer.reverbhigh";
        private const string IpdKey = "kuruplayer.ipd";
        private const string VolumeKey = "kuruplayer.volume";
        private const string BoostKey = "kuruplayer.boost";
        private const string LoopKey = "kuruplayer.loop";
        private const string AutoNextKey = "kuruplayer.autonext";
        private const string ConvergenceKey = "kuruplayer.convergence";
        private const string OverscanKey = "kuruplayer.overscan";
        private const string OcclusionAwareKey = "kuruplayer.occlusionaware";
        private const string ClockKey = "kuruplayer.clock";
        private const string FpsKey = "kuruplayer.fpshud";
        private const string RenderScaleValueKey = "kuruplayer.renderscale_value";
        private const string RenderScaleAutoKey = "kuruplayer.renderscale_auto";
        private const string FoveationBoostKey = "kuruplayer.foveation_boost";
        private const string CurvatureKey = "kuruplayer.curvature";
        private const string HeadLockKey = "kuruplayer.headlocked";
        private const string EyeHeightKey = "kuruplayer.eyeheight";
        private const string CropKey = "kuruplayer.crop";
        private const string CropAutoKey = "kuruplayer.cropauto";
        private const string VrModeKey = "kuruplayer.vrmode";
        private const string VrAutoKey = "kuruplayer.vrauto";
        private const string VrFisheyeKey = "kuruplayer.vrfisheye";
        private const string AutoConvergenceKey = "kuruplayer.autoconvergence";
        private const string AutoConvergenceSpeedKey = "kuruplayer.autoconvergencespeed";
        private const string AutoConvergenceDeadzoneKey = "kuruplayer.autoconvergencedeadzone";
        private const string HighRefreshKey = "kuruplayer.highrefresh";
        private const string PassthroughKey = "kuruplayer.passthrough";
        private const string VideoTransparencyKey = "kuruplayer.videotransparency";
        private const string VideoTransparencyKeyModeKey = "kuruplayer.videotransparencykeymode";
        private const string VideoTransparencyKeyColorKey = "kuruplayer.videotransparencykeycolor";
        private const string VideoTransparencyKeyTolKey = "kuruplayer.videotransparencykeytol";
        private const string TransparencyModeKey = "kuruplayer.transparencymode";
        private const string TransparencyPackedChannelKey = "kuruplayer.transparencypackedchannel";
        private const string TransparencyPackedInvertKey = "kuruplayer.transparencypackedinvert";
        private const string ChromaKeyEdgeSoftnessKey = "chroma_edge_softness";
        private const string ChromaKeyAreaPriorityKey = "chroma_area_priority";
        private const string SharpnessKey = "kuruplayer.sharpness";
        private const string SaturationKey = "kuruplayer.saturation";
        private const string ContrastKey = "kuruplayer.contrast";
        private const string GammaKey = "kuruplayer.gamma";
        private const string DebandKey = "kuruplayer.deband";
        private const string ColorIsolationHueKey = "kuruplayer.colorisolationhue";
        private const string ColorIsolationMixKey = "kuruplayer.colorisolationmix";
        private const string ColorIsolationWidthKey = "kuruplayer.colorisolationwidth";
        private const string GlobalHueKey = "kuruplayer.globalhue";
        private const string TritoneModeKey = "kuruplayer.tritonemode";
        private const string NightOnKey = "kuruplayer.nighton";
        private const string NightFlashKey = "kuruplayer.nightflash";
        private const string NightFlashDepthKey = "kuruplayer.nightflashdepth";
        private const string NightFlashSourceKey = "kuruplayer.nightflashsrc";
        private const string HandVisualKey = "kuruplayer.handvisual";
        private const string AudioVisualModeKey = "kuruplayer.avmode";
        private const string AudioVisualShapeKey = "kuruplayer.avshape";
        private const string AudioVisualPaletteKey = "kuruplayer.avpalette";
        private const string AudioVisualHueKey = "kuruplayer.avhue";
        private const string AudioVisualHueAutoKey = "kuruplayer.avhueauto";
        private const string AudioVisualReactivityKey = "kuruplayer.avreact";
        private const string AudioVisualReplaceKey = "kuruplayer.avreplace";
        private const string NightDarkenKey = "kuruplayer.nightdarken";
        private const string NightTintKey = "kuruplayer.nighttint";
        private const string NightBrightKey = "kuruplayer.nightbright";
        private const string NightBeamKey = "kuruplayer.nightbeam";
        private const string NightFlashHeightKey = "kuruplayer.nightflashheight";
        private const string NightStyleKey = "kuruplayer.nightstyle";
        private const string NightMixKey = "kuruplayer.nightmix";
        private const string NightGlowKey = "kuruplayer.nightglow";
        private const string FlipHorizontalKey = "kuruplayer.fliphorizontal";
        private const string FlipVerticalKey = "kuruplayer.flipvertical";
        private const string Rotate90CwKey = "kuruplayer.rotate90cw";
        private const string NightNeonFillHueKey = "kuruplayer.nightneonfillhue";
        private const string NightNeonLineHueKey = "kuruplayer.nightneonlinehue";
        private const string NightIrHueKey = "kuruplayer.nightirhue";
        private const string NightIrContrastKey = "kuruplayer.nightircontrast";
        private const string LowPowerKey = "kuruplayer.lowpower";
        private const string DiagnosticsKey = "kuruplayer.diagnostics";
        private const string LastWatchedKey = "kuruplayer.lastwatched";
        private const string DepthBackendKey = "kuruplayer.depthbackend";
        private const string DepthModeKey = "kuruplayer.depthmode";
        private const string SubtitleDelayKey = "kuruplayer.subtitledelay";
        private const string AudioDelayKey = "kuruplayer.audiodelay";
        private const string SubtitleScaleKey = "kuruplayer.subtitlescale";
        private const string SubtitleColorKey = "kuruplayer.subtitlecolor";
        private const string ProgressPrefix = "kuruplayer.progress.";
        private const string ResumeGenerationKey = "kuruplayer.resumegen";

        /// <summary>How far the user can move the picture centre up or down, in metres.</summary>
        public const float EyeHeightLimit = 0.30f;
        private const string UiPanelXKey = "kuruplayer.uipanelx";
        private const string UiPanelYKey = "kuruplayer.uipanely";
        private const string UiPanelZKey = "kuruplayer.uipanelz";
        private const string TextViewerXKey = "kuruplayer.textviewerx";
        private const string TextViewerYKey = "kuruplayer.textviewery";
        private const string TextViewerZKey = "kuruplayer.textviewerz";

        public static event Action Changed;

        private static bool _ecoMode;
        private static EcoSnapshot _ecoSnapshot;

        private sealed class EcoSnapshot
        {
            public bool AmbientEnabled;
            public bool ThreeDEnabled;
            public bool EdgeFadeEnabled;
            public int CurvatureLevel;
            public bool CropEnabled;
            public bool CropAuto;
            public bool SpatialAudio;
            public float EqLow;
            public float EqMid;
            public float EqHigh;
            public int ReverbMode;
            public float ReverbMix;
            public float ReverbSub;
            public float ReverbBass;
            public float ReverbHigh;
            public float GainBoost;
            public bool Passthrough;
            public bool VideoTransparency;
            public Color TransparencyKeyColor;
            public Vector3 TransparencyKeyHSV;
            public float Sharpness;
            public float Saturation;
            public float Contrast;
            public float Gamma;
            public float Deband;
            public float ColorIsolationHue;
            public float ColorIsolationMix;
            public float ColorIsolationWidth;
            public float GlobalHue;
            public int TritoneMode;
            public bool NightOn;
            public bool Diagnostics;
            public bool ClockHud;
            public bool FpsHud;
            public int RefreshRateHz;
            public bool LowPower;
            public float RenderScaleOverride;
            public int HandVisual;
        }

        private static QualityPreset _quality = QualityPreset.Performance;
        private static ProjectionMode _projection = ProjectionMode.Flat;
        private static bool _ambientEnabled = true;
        private static bool _threeDEnabled;
        private static float _ambientIntensity = 0.85f;
        private static bool _edgeFadeEnabled = true;
        private static int _edgeFadeLevel;
        private static bool _spatialAudio;
        private static float _eqLow;
        private static float _eqMid;
        private static float _eqHigh;
        private static string _lastFolder = string.Empty;
        private static int _reverbMode;
        private static float _reverbMix = 0.35f;
        private static float _reverbSub;
        private static float _reverbBass;
        private static float _reverbHigh;
        private static float _ipd = 64f;
        private static float _volume = 1f;
        private static float _boost;
        private static bool _loopEnabled;
        private static bool _autoNextEnabled;
        private static float _convergence = 0.5f;
        private static float _overscan = 0.99f;
        private static bool _occlusionAware = true;
        private static bool _clockHud = true;
        private static bool _fpsHud = true;
        private static float _renderScaleManual = 1.5f;
        private static bool _renderScaleAuto;
        private static bool _foveationBoost = true;
        private static float _renderScaleApplied = 1.5f;
        private static float _autoSuppressedScale;
        private static bool _sourceResolutionKnown;
        private static int _sourceWidth;
        private static int _sourceHeight;
        private static float _loadPercent;
        private static float _overloadTimer;
        private static float _fpsDeficitTimer;
        private static float _nextOverloadDropAt;
        private static float _autoPendingScale;
        private static float _autoPendingTime;
        private static float _autoRecoverTimer;
        private static float _warningUntil;
        private static string _warningText = "";
        private static string _warningShort = "";
        private static int _noticeSeq;
        private static string _noticeText = "";

        // Single per-second OVR Metrics snapshot, polled once in FrameStats and
        // read from here by the HUD and the overload guard (no extra JNI calls
        // per frame).
        private static bool _ovrMetricsAvailable;
        private static int _ovrAverageFps;
        private static int _ovrStaleFrames;
        private static int _ovrStaleConsecutive;
        private static int _ovrDisplayHz;
        private static int _ovrGpuTimeUs;
        private static int _ovrGpuUtilPct;
        private static float _ovrAppLoadPct;
        private static int _ovrLowFpsStreak;
        private static int _curvatureLevel = 3;
        private static bool _headLocked;
        private static float _eyeHeightOffset;
        private static bool _cropEnabled;
        private static bool _cropAuto;
        private static VrVideoMode _vrMode;
        private static bool _vrAutoDetect = true;
        private static bool _vrFisheye;
        private static bool _autoConvergence;
        private static float _autoConvergenceSpeed = 3.0f;
        private static float _autoConvergenceDeadzone = 3.0f;
        private static int _refreshRateHz;   // 0 = profile, 100, 120
        private static bool _passthrough;
        private static bool _videoTransparency;
        private static int _videoTransparencyKeyMode = TransparencyKeyAlphaPacked;
        private static int _packedChannel = PackedChannelRed;
        private static bool _packedInvert;
        private static Color _transparencyKeyColor = Color.gray;
        private static Vector3 _videoTransparencyKeyHSV = Vector3.zero;
        private static float _videoTransparencyKeyTolerance = 0.12f;
        private static float _chromaKeyEdgeSoftness = 0.3f;
        private static float _chromaKeyAreaPriority = 0.0f; // 0 = off
        private static float _sharpness = 1f;
        private static float _saturation = 1f;
        private static float _contrast = 1f;
        private static float _gamma = 1f;
        private static float _deband;
        private static float _colorIsolationHue;   // 0 = off, then 0..1 selects the kept hue
        private static float _colorIsolationMix = 1f;   // 0 = original, 1 = full effect
        private static float _colorIsolationWidth = 0.5f; // hue coverage width
        private static float _globalHue;            // final global hue rotation
        private static int _tritoneMode;    // 0 = off, 1..3 = preset
        private static bool _nightOn;
        private static bool _nightFlashlight = true;
        private static bool _nightFlashDepth;
        private static HandVisualMode _handVisual = HandVisualMode.Off;
        private static AudioVisualMode _audioVisualMode = AudioVisualMode.AssemblagePoint;
        private static AudioVisualShape _audioVisualShape = AudioVisualShape.Circle;
        private static AudioVisualPalette _audioVisualPalette = AudioVisualPalette.Auto;
        private static float _audioVisualHue = 0.5f;   // 0.5 = original scene palettes
        private static bool _audioVisualHueAuto = true; // music-drifted colour across scenes
        private static float _audioVisualReactivity = 0.7f;
        private static bool _audioVisualReplaceVideo;
        private static float _nightDarken = 0.55f;
        private static float _nightTint = 0.45f;
        private static float _nightBrightness = 1f;
        private static float _nightBeam = 0.35f;
        private static float _nightFlashHeight = 0.12f;
        private static int _nightFlashSource;   // 0 = head, 1 = pointing controller
        private static int _nightStyle;
        private static float _nightMix = 0.5f;
        private static float _nightGlow;
        private static bool _flipHorizontal;
        private static bool _flipVertical;
        private static int _rotate90Cw;   // 0,1,2,3 quarter-turns clockwise
        // Style bits: 1 = Neon, 2 = IR, 4 = HDR; they can combine.
        private static float _nightNeonFillHue = 0.58f;
        private static float _nightNeonLineHue = 0.66f;
        private static float _nightIrHue = 0.5f;
        private static float _nightIrContrast = 0.65f;
        private static bool _diagnostics;
        private static bool _lowPower;
        private static float _subtitleDelay;
        private static float _audioDelay;
        private static float _subtitleScale = 1f;
        private static int _subtitleColor;
        private static int _depthBackend;
        private static int _depthMode = 2;   // fresh install: 3D off, mode preset to Hybrid (flow)
        private static int _resumeGeneration;
        private static string _lastWatched = string.Empty;
        private static readonly Dictionary<string, double> _progress = new Dictionary<string, double>();
        private static float _uiPanelX = float.NaN;
        private static float _uiPanelY = float.NaN;
        private static float _uiPanelZ = float.NaN;
        private static float _textViewerX = float.NaN;
        private static float _textViewerY = float.NaN;
        private static float _textViewerZ = float.NaN;
        private static bool _loaded;

        public static QualityPreset Quality
        {
            get
            {
                EnsureLoaded();
                return _quality;
            }
        }

        public static QualityProfile Profile => QualityProfiles.Get(Quality);

        public static bool AmbientEnabled
        {
            get
            {
                EnsureLoaded();
                return _ambientEnabled;
            }
        }

        public static bool ThreeDEnabled
        {
            get
            {
                EnsureLoaded();
                return _threeDEnabled;
            }
        }

        public static ProjectionMode Projection
        {
            get
            {
                EnsureLoaded();
                return _projection;
            }
        }

        public static bool IsVr180 => Projection != ProjectionMode.Flat;

        /// <summary>
        /// Fades the border of the video rectangle to transparent so it melts
        /// into the ambient shell instead of ending on a hard cut. Purely
        /// cosmetic: the frame still keeps its own aspect and is never scaled.
        /// </summary>
        public static bool EdgeFadeEnabled
        {
            get
            {
                EnsureLoaded();
                return _edgeFadeEnabled;
            }
        }

        /// <summary>0 = soft, 1 = wide.</summary>
        public static int EdgeFadeLevel
        {
            get
            {
                EnsureLoaded();
                return _edgeFadeLevel;
            }
        }

        public static string EdgeFadeLevelName => _edgeFadeLevel == 0 ? "soft" : "wide";

        /// <summary>
        /// Width of the transparent border as a fraction of frame height. Kept
        /// small so the fade hugs the window edge instead of eating into the
        /// picture.
        /// </summary>
        public static float EdgeFadeWidth => _edgeFadeLevel == 0 ? 0.06f : 0.12f;

        /// <summary>True: sound comes from the frame and turns with the head.</summary>
        public static bool SpatialAudio
        {
            get
            {
                EnsureLoaded();
                return _spatialAudio;
            }
        }

        /// <summary>Three-band EQ gains in dB, range -12..+12.</summary>
        public static float EqLow
        {
            get { EnsureLoaded(); return _eqLow; }
        }

        public static float EqMid
        {
            get { EnsureLoaded(); return _eqMid; }
        }

        public static float EqHigh
        {
            get { EnsureLoaded(); return _eqHigh; }
        }

        /// <summary>0 = off, 1 = plate, 2 = hall, 3 = large room.</summary>
        public static int ReverbMode
        {
            get { EnsureLoaded(); return _reverbMode; }
        }

        /// <summary>Wet mix of the reverb, 0..1.</summary>
        public static float ReverbMix
        {
            get { EnsureLoaded(); return _reverbMix; }
        }

        /// <summary>Wet-signal tone: sub / bass / high, -12..+12 dB.</summary>
        public static float ReverbSub { get { EnsureLoaded(); return _reverbSub; } }
        public static float ReverbBass { get { EnsureLoaded(); return _reverbBass; } }
        public static float ReverbHigh { get { EnsureLoaded(); return _reverbHigh; } }

        public static void SetReverbTone(int band, float db)
        {
            EnsureLoaded();
            db = Mathf.Clamp(db, -12f, 12f);

            switch (band)
            {
                case 0: _reverbSub = db; break;
                case 1: _reverbBass = db; break;
                default: _reverbHigh = db; break;
            }

            Save();
            Changed?.Invoke();
        }

        public static void CycleReverb()
        {
            EnsureLoaded();
            _reverbMode = (_reverbMode + 1) % 4;
            Save();
            Changed?.Invoke();
        }

        public static void SetReverbMix(float value)
        {
            EnsureLoaded();
            _reverbMix = Mathf.Clamp01(value);
            Save();
            Changed?.Invoke();
        }

        /// <summary>Effective stereo separation for the depth parallax, in mm.</summary>
        public static float Ipd
        {
            get { EnsureLoaded(); return _ipd; }
        }

        public static void SetIpd(float mm)
        {
            EnsureLoaded();
            _ipd = Mathf.Clamp(mm, 32f, 80f);
            Save();
            Changed?.Invoke();
        }

        public static void ResetIpd()
        {
            SetIpd(64f);
        }

        public const float SubtitleDelayLimit = 30f;
        public const float AudioDelayLimit = 30f;
        public const float SubtitleScaleMin = 0.5f;
        public const float SubtitleScaleMax = 2f;
        public const int SubtitleColorCount = 5;
        public static readonly string[] SubtitleColorNames = { "White", "Green", "Red", "Blue", "Purple" };
        private static readonly Color[] SubtitlePalette =
        {
            Color.white,
            new Color(0.30f, 1f, 0.38f, 1f),
            new Color(1f, 0.27f, 0.25f, 1f),
            new Color(0.35f, 0.62f, 1f, 1f),
            new Color(0.80f, 0.45f, 1f, 1f)
        };

        /// <summary>Positive values show subtitles earlier (ahead of the picture); negative values show them later (behind).</summary>
        public static float SubtitleDelay
        {
            get { EnsureLoaded(); return _subtitleDelay; }
        }

        /// <summary>Uniform size multiplier for text and PGS subtitles.</summary>
        public static float SubtitleScale
        {
            get { EnsureLoaded(); return _subtitleScale; }
        }

        public static int SubtitleColorIndex
        {
            get { EnsureLoaded(); return _subtitleColor; }
        }

        public static Color SubtitleTint
        {
            get
            {
                EnsureLoaded();
                return SubtitlePalette[Mathf.Clamp(_subtitleColor, 0, SubtitleColorCount - 1)];
            }
        }

        public static Color SubtitleTintAt(int index)
        {
            return SubtitlePalette[Mathf.Clamp(index, 0, SubtitleColorCount - 1)];
        }

        public static string SubtitleColorName =>
            SubtitleColorNames[Mathf.Clamp(SubtitleColorIndex, 0, SubtitleColorCount - 1)];

        public static void SetSubtitleDelay(float seconds)
        {
            EnsureLoaded();
            var value = Mathf.Clamp(seconds, -SubtitleDelayLimit, SubtitleDelayLimit);
            value = Mathf.Round(value * 100f) / 100f;

            if (Mathf.Approximately(_subtitleDelay, value))
                return;

            _subtitleDelay = value;
            Save();
            Changed?.Invoke();
        }

        public static void NudgeSubtitleDelay(float delta)
        {
            EnsureLoaded();
            SetSubtitleDelay(_subtitleDelay + delta);
        }

        /// <summary>Positive values play audio earlier (ahead of the picture); negative values play it later (behind).</summary>
        public static float AudioDelay
        {
            get { EnsureLoaded(); return _audioDelay; }
        }

        public static void SetAudioDelay(float seconds)
        {
            EnsureLoaded();
            var value = Mathf.Clamp(seconds, -AudioDelayLimit, AudioDelayLimit);
            value = Mathf.Round(value * 100f) / 100f;

            if (Mathf.Approximately(_audioDelay, value))
                return;

            _audioDelay = value;
            Save();
            Changed?.Invoke();
        }

        public static void NudgeAudioDelay(float delta)
        {
            EnsureLoaded();
            SetAudioDelay(_audioDelay + delta);
        }

        public static void SetSubtitleScale(float scale, bool persist = true)
        {
            EnsureLoaded();
            var value = Mathf.Clamp(scale, SubtitleScaleMin, SubtitleScaleMax);

            if (!Mathf.Approximately(_subtitleScale, value))
                _subtitleScale = value;

            if (!persist)
                return;

            Save();
            Changed?.Invoke();
        }

        public static void FlushSubtitleScale()
        {
            EnsureLoaded();
            Save();
            Changed?.Invoke();
        }

        public static void SetSubtitleColor(int index)
        {
            EnsureLoaded();
            index = Mathf.Clamp(index, 0, SubtitleColorCount - 1);

            if (_subtitleColor == index)
                return;

            _subtitleColor = index;
            Save();
            Changed?.Invoke();
        }

        /// <summary>
        /// Playback rate for the clip that is open right now. Deliberately not
        /// persisted: a new film always starts at 1x. Setting it notifies the
        /// UI so the transport button always shows the real rate.
        /// </summary>
        public static float PlaybackSpeed
        {
            get { return _playbackSpeed; }
            set
            {
                var clamped = Mathf.Clamp(value, 0.25f, 4f);

                if (Mathf.Approximately(_playbackSpeed, clamped))
                    return;

                _playbackSpeed = clamped;
                Changed?.Invoke();
            }
        }

        private static float _playbackSpeed = 1f;

        /// <summary>Master output level and a limited boost for quiet clips.</summary>
        public static float MasterVolume
        {
            get { EnsureLoaded(); return _volume; }
        }

        public static float GainBoost
        {
            get { EnsureLoaded(); return _boost; }
        }

        public static void SetMasterVolume(float value)
        {
            SetMasterVolume(value, true);
        }

        /// <summary>
        /// persist:false updates the live value only. Dragging a fader or
        /// holding the stick must not write PlayerPrefs (and rebuild the UI)
        /// every frame - that was the short FPS/depth stall while changing
        /// volume. Call <see cref="FlushMasterVolume"/> once on release.
        /// </summary>
        public static void SetMasterVolume(float value, bool persist)
        {
            EnsureLoaded();
            _volume = Mathf.Clamp01(value);

            if (!persist)
                return;

            Save();
            Changed?.Invoke();
        }

        public static void FlushMasterVolume()
        {
            EnsureLoaded();
            Save();
            Changed?.Invoke();
        }

        public static void SetGainBoost(float db)
        {
            EnsureLoaded();
            _boost = Mathf.Clamp(db, 0f, 12f);
            Save();
            Changed?.Invoke();
        }

        /// <summary>
        /// Loop the current file. Off by default: when the clip ends the
        /// picture stops on black instead of silently restarting.
        /// </summary>
        public static bool LoopEnabled
        {
            get
            {
                EnsureLoaded();
                return _loopEnabled;
            }
        }

        public static void ToggleLoop()
        {
            EnsureLoaded();
            _loopEnabled = !_loopEnabled;

            // Looping the same file and advancing to the next one are
            // mutually exclusive; the last button pressed wins.
            if (_loopEnabled)
                _autoNextEnabled = false;

            Save();
            Changed?.Invoke();
        }

        /// <summary>
        /// When a clip ends and loop is off, continue with the next video in
        /// the browser list instead of stopping on black. Off by default.
        /// </summary>
        public static bool AutoNextEnabled
        {
            get
            {
                EnsureLoaded();
                return _autoNextEnabled;
            }
        }

        public static void ToggleAutoNext()
        {
            EnsureLoaded();
            _autoNextEnabled = !_autoNextEnabled;

            if (_autoNextEnabled)
                _loopEnabled = false;

            Save();
            Changed?.Invoke();
        }

        /// <summary>Last folder opened in the file browser, restored on start.</summary>
        public static string LastFolder
        {
            get
            {
                EnsureLoaded();
                return _lastFolder;
            }

            set
            {
                EnsureLoaded();
                _lastFolder = value ?? string.Empty;
                PlayerPrefs.SetString(LastFolderKey, _lastFolder);
                PlayerPrefs.Save();
            }
        }

        public static void ToggleSpatialAudio()
        {
            EnsureLoaded();
            _spatialAudio = !_spatialAudio;
            Save();
            Changed?.Invoke();
        }

        public static void ResetEq()
        {
            EnsureLoaded();
            _eqLow = 0f;
            _eqMid = 0f;
            _eqHigh = 0f;
            Save();
            Changed?.Invoke();
        }

        public static void SetEq(int band, float db)
        {
            EnsureLoaded();
            db = Mathf.Clamp(db, -12f, 12f);

            switch (band)
            {
                case 0: _eqLow = db; break;
                case 1: _eqMid = db; break;
                default: _eqHigh = db; break;
            }

            Save();
            Changed?.Invoke();
        }

        /// <summary>
        /// Debug switch (adb intent only): use the cheap synthetic depth probe
        /// instead of the neural network, so frame cost can be compared without
        /// inference in the picture.
        /// </summary>
        public static bool SyntheticDepth { get; set; }

        /// <summary>adb debug: draw the depth map itself instead of the video.</summary>
        public static bool DepthPreview { get; set; }

        /// <summary>adb debug: log scene-cut / stale-map decisions to logcat.</summary>
        public static bool DepthLog { get; set; }

        /// <summary>
        /// adb debug: absolute depth displacement in metres, overriding the
        /// preset. 0 keeps the preset value. Lets the warp be tuned on the
        /// headset without a rebuild per attempt.
        /// </summary>
        public static float DepthScaleOverride { get; set; }

        /// <summary>adb debug: absolute per-eye UV parallax; 0 keeps the preset.</summary>
        public static float ParallaxOverride { get; set; }

        /// <summary>
        /// Depth that stays on the screen plane (convergence); it keeps
        /// close-up objects from being pushed off the edge of the frame.
        /// </summary>
        public static float Convergence
        {
            get { EnsureLoaded(); return _convergence; }
        }

        /// <summary>
        /// Sample the picture slightly inside its border before applying the
        /// per-eye shift. Removes the edge smear of deep conversions.
        /// </summary>
        public static float Overscan
        {
            get { EnsureLoaded(); return _overscan; }
        }

        /// <summary>
        /// Ease the shift back where the displaced sample is much nearer than
        /// the pixel being drawn (foreground spilling over a background edge).
        /// </summary>
        public static bool OcclusionAware
        {
            get { EnsureLoaded(); return _occlusionAware; }
        }

        public static void SetConvergence(float value)
        {
            EnsureLoaded();
            _convergence = Mathf.Clamp(value, 0.2f, 0.8f);
            Save();
            Changed?.Invoke();
        }

        public static void SetOverscan(float value)
        {
            EnsureLoaded();
            _overscan = Mathf.Clamp(value, 0.95f, 1f);
            Save();
            Changed?.Invoke();
        }

        public static void SetOcclusionAware(bool enabled)
        {
            EnsureLoaded();
            if (_occlusionAware == enabled)
                return;

            _occlusionAware = enabled;
            Save();
            Changed?.Invoke();
        }

        public static void ToggleOcclusionAware()
        {
            SetOcclusionAware(!OcclusionAware);
        }

        /// <summary>
        /// Run depth inference on the GPU (compute shaders). A single ResNet
        /// block on the CPU backend costs 200-350 ms of main-thread time, which
        /// is what makes 3D mode hitch. Measured on the headset: CPU worst frame
        /// 222-431 ms, GPU worst frame 42-56 ms at ~70 fps. Falls back to CPU
        /// automatically if the device rejects it.
        /// </summary>
        public static bool GpuDepth { get; set; } = true;

        /// <summary>
        /// ZipDepth backend. CPU and NNAPI measured 250 ms+ per inference on
        /// the Quest 3 against 80-90 ms on the OpenGL/GPU delegate, so only
        /// the fast path is exposed now. The native bridge still falls back to
        /// CPU if the GPU delegate cannot be created, but it is never chosen
        /// as a preference.
        /// </summary>
        public static int DepthBackendPreference
        {
            get { EnsureLoaded(); return 2; }
        }

        public static string DepthBackendName => "GPU only";

        public static void CycleDepthBackend()
        {
            // Kept for old bindings / adb intents; there is only one backend
            // worth using on this device.
            EnsureLoaded();
            _depthBackend = 2;
            Save();
            Changed?.Invoke();
        }

        /// <summary>
        /// 0 = neural (ZipDepth), 1 = lightweight Depth from Motion,
        /// 2 = Hybrid (flow), 3 = experimental Neural NPU path (NNAPI probe
        /// with GPU fallback + detailed timing breakdown). The motion mode
        /// uses frame-to-frame parallax on the GPU only; it is approximate but
        /// costs a few small blits instead of an inference.
        /// </summary>
        public static int DepthMode
        {
            get { EnsureLoaded(); return _depthMode; }
        }

        public static string DepthModeName
        {
            get
            {
                switch (_depthMode)
                {
                    case 1: return "Motion (lite)";
                    case 2: return "Hybrid (flow)";
                    case 3: return "Neural NPU";
                    default: return "Neural";
                }
            }
        }

        public static void CycleDepthMode()
        {
            EnsureLoaded();
            _depthMode = (_depthMode + 1) % 4;
            Save();
            Changed?.Invoke();
        }

        public static void SetDepthMode(int mode)
        {
            EnsureLoaded();
            mode = Mathf.Clamp(mode, 0, 3);

            if (_depthMode == mode)
                return;

            _depthMode = mode;
            Save();
            Changed?.Invoke();
        }

        /// <summary>
        /// adb debug: invert the model's depth polarity. Different monocular
        /// models define "near" differently; a wrong sign produces relief that
        /// looks unrelated to the picture.
        /// </summary>
        public static bool InvertDepth { get; set; }

        /// <summary>
        /// Small translucent clock + battery readout above the top-right corner
        /// of the frame. Kept on by default; the Settings column has a toggle.
        /// </summary>
        public static bool ClockHudVisible
        {
            get { EnsureLoaded(); return _clockHud; }
        }

        public static void ToggleClockHud()
        {
            EnsureLoaded();
            _clockHud = !_clockHud;
            Save();
            Changed?.Invoke();
        }

        /// <summary>
        /// FPS + STALE readout on the same HUD line as clock + battery.
        /// On by default; the Settings column has a separate toggle.
        /// </summary>
        public static bool FpsHudVisible
        {
            get { EnsureLoaded(); return _fpsHud; }
        }

        public static void ToggleFpsHud()
        {
            EnsureLoaded();
            _fpsHud = !_fpsHud;
            Save();
            Changed?.Invoke();
        }

        // ---------------------------------------------------------------
        // Render scale: manual supersampling presets plus an automatic mode
        // driven by the source resolution, the active extra effects and one
        // estimated headset load tracker.
        // ---------------------------------------------------------------

        public const float DefaultRenderScale = 1.5f;
        /// <summary>Auto keeps the estimated load under 88 % of the budget.</summary>
        public const float RenderScaleAutoBudget = 0.88f;
        /// <summary>Sustained real/estimated load at or above 95 % is too heavy.</summary>
        public const float RenderScaleHeavyLoad = 0.95f;
        /// <summary>Auto may probe a higher preset only below 60 % estimated load.</summary>
        public const float RenderScaleRecoverLoad = 0.60f;
        /// <summary>Same recovery threshold when real OVR Metrics GPU time is available.</summary>
        public const float RenderScaleMeasuredRecoverLoad = 0.70f;

        public static readonly float[] RenderScalePresets =
        {
            0.2f, 0.3f, 0.5f, 0.75f, 1f, 1.25f, 1.5f, 2f, 2.5f, 3f, 4f
        };

        /// <summary>
        /// Experimental toggle: force the render scale to 2.0x and turn on
        /// fixed foveated rendering (High), so the centre of the view gets
        /// 2.0x while the periphery is shaded cheaper. When off, the normal
        /// Auto/manual selection is used and foveation is Off.
        /// </summary>
        public const float FoveationBoostScale = 2f;

        public static bool FoveationBoost
        {
            get { EnsureLoaded(); return _foveationBoost; }
        }

        public static float SnapRenderScale(float value, float fallback = DefaultRenderScale)
        {
            if (float.IsNaN(value) || float.IsInfinity(value) || value <= 0f)
                return fallback;
            var best = RenderScalePresets[0];
            var bestDelta = Mathf.Abs(best - value);
            for (var i = 1; i < RenderScalePresets.Length; i++)
            {
                var delta = Mathf.Abs(RenderScalePresets[i] - value);
                if (delta < bestDelta)
                {
                    best = RenderScalePresets[i];
                    bestDelta = delta;
                }
            }
            return best;
        }

        private static float NextRenderScaleAbove(float value)
        {
            for (var i = 0; i < RenderScalePresets.Length; i++)
                if (RenderScalePresets[i] > value + 0.001f)
                    return RenderScalePresets[i];
            return RenderScalePresets[RenderScalePresets.Length - 1];
        }

        /// <summary>Manual preset (remembered even while Auto is on).</summary>
        public static float ManualRenderScale
        {
            get { EnsureLoaded(); return _renderScaleManual; }
        }

        public static bool RenderScaleAuto
        {
            get { EnsureLoaded(); return _renderScaleAuto; }
        }

        /// <summary>Selected preset (manual value or the auto pick), before any debug override.</summary>
        public static float RenderScale
        {
            get { EnsureLoaded(); return _renderScaleApplied; }
        }

        /// <summary>Scale actually sent to URP, including the adb debug override and the FFR 2x toggle.</summary>
        public static float RenderScaleActual =>
            RenderScaleOverride > 0f
                ? RenderScaleOverride
                : FoveationBoost ? FoveationBoostScale : RenderScale;

        public static bool RenderScaleOverridden => RenderScaleOverride > 0f;

        /// <summary>Estimated headset load 0..100 (clamped) of the current configuration.</summary>
        public static float LoadPercent
        {
            get { EnsureLoaded(); return _loadPercent; }
        }

        public static bool SourceResolutionKnown
        {
            get { EnsureLoaded(); return _sourceResolutionKnown; }
        }

        public static int SourceWidth
        {
            get { EnsureLoaded(); return _sourceWidth; }
        }

        public static int SourceHeight
        {
            get { EnsureLoaded(); return _sourceHeight; }
        }

        public static string SourceResolutionText
        {
            get
            {
                EnsureLoaded();
                return _sourceResolutionKnown
                    ? _sourceWidth + "x" + _sourceHeight + " (" + SourceTierName() + ")"
                    : "unknown";
            }
        }

        private static string SourceTierName()
        {
            var h = Mathf.Min(_sourceWidth, _sourceHeight);
            if (h <= 360) return "<=360p";
            if (h <= 480) return "480p";
            if (h <= 544) return "540p";
            if (h <= 720) return "720p";
            if (h <= 1080) return "1080p";
            if (h <= 1440) return "1440p";
            return ">1440p";
        }

        private static float AutoCeilingForSource()
        {
            if (!_sourceResolutionKnown)
                return DefaultRenderScale;
            var h = Mathf.Min(_sourceWidth, _sourceHeight);
            if (h <= 360) return 1f;
            if (h <= 480) return 1.25f;
            if (h <= 544) return 1.5f;
            if (h <= 720) return 2f;
            if (h <= 1080) return 2.5f;
            return 3f;
        }

        private static float SourceDecoderCostFor(float shortSide)
        {
            if (shortSide <= 360f) return 0.5f;
            if (shortSide <= 480f) return 1f;
            if (shortSide <= 720f) return 2f;
            if (shortSide <= 1080f) return 4f;
            if (shortSide <= 1440f) return 6f;
            return 9f;
        }

        private static float ExtraLoadMultiplier()
        {
            var m = 1f;
            if (_threeDEnabled) m *= 1.35f;
            if (!_threeDEnabled && _nightOn && _nightFlashlight && _nightFlashDepth) m *= 1.35f;
            if (_videoTransparency) m *= 1.15f;
            if (_nightOn) m *= 1.12f;
            if (_colorIsolationHue > 0.0001f) m *= 1.08f;
            if (_tritoneMode != 0) m *= 1.04f;
            if (_globalHue > 0.0001f) m *= 1.03f;
            if (_sharpness > 0.01f) m *= 1.08f;
            if (_deband > 0.01f) m *= 1.04f;
            if (IsVrVideo) m *= 1.06f;
            else if (_curvatureLevel != 0) m *= 1.03f;
            if (_ambientEnabled) m *= 1.03f;
            if (_audioVisualReplaceVideo) m *= 1.10f;
            return m;
        }

        private static float FilterLoadMultiplier()
        {
            var m = 1f;
            if (_colorIsolationHue > 0.0001f) m *= 1.08f;
            if (_tritoneMode != 0) m *= 1.04f;
            if (_globalHue > 0.0001f) m *= 1.03f;
            if (_sharpness > 0.01f) m *= 1.08f;
            if (_deband > 0.01f) m *= 1.04f;
            return m;
        }

        /// <summary>Human-readable list of the effect multipliers counted into the load.</summary>
        public static string ExtraLoadDescription
        {
            get
            {
                EnsureLoaded();
                var sb = new System.Text.StringBuilder(64);
                if (_threeDEnabled) AppendLoadPart(sb, "3D x1.35");
                if (!_threeDEnabled && _nightOn && _nightFlashlight && _nightFlashDepth)
                    AppendLoadPart(sb, "Flash depth x1.35");
                if (_videoTransparency) AppendLoadPart(sb, "Color key x1.15");
                if (_nightOn) AppendLoadPart(sb, "Night x1.12");
                var filters = FilterLoadMultiplier();
                if (filters > 1.0001f)
                    AppendLoadPart(sb, "Filters x" + filters.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                if (IsVrVideo) AppendLoadPart(sb, "VR x1.06");
                else if (_curvatureLevel != 0) AppendLoadPart(sb, "Curve x1.03");
                if (_ambientEnabled) AppendLoadPart(sb, "Ambient x1.03");
                if (_audioVisualReplaceVideo) AppendLoadPart(sb, "Visualizer x1.10");
                return sb.Length == 0 ? "none" : sb.ToString();
            }
        }

        private static void AppendLoadPart(System.Text.StringBuilder sb, string part)
        {
            if (sb.Length > 0) sb.Append(", ");
            sb.Append(part);
        }

        /// <summary>Heuristic GPU/headset load in percent for a render scale (may exceed 100).</summary>
        public static float EstimatedLoadPercent(float scale)
        {
            EnsureLoaded();
            var ratio = Mathf.Max(0.01f, scale) / 1.5f;
            ratio *= ratio;
            var decoder = _sourceResolutionKnown
                ? SourceDecoderCostFor(Mathf.Min(_sourceWidth, _sourceHeight))
                : 2f;
            return 10f + 36f * ratio * ExtraLoadMultiplier() + decoder;
        }

        /// <summary>Auto preset for the current source and effects (ignores overload suppression).</summary>
        public static float AutoRenderScale
        {
            get
            {
                EnsureLoaded();
                return ComputeAutoPreset();
            }
        }

        public static float AutoSourceCap
        {
            get
            {
                EnsureLoaded();
                return AutoCeilingForSource();
            }
        }

        private static float ComputeAutoPreset()
        {
            if (!_sourceResolutionKnown)
                return DefaultRenderScale;
            var cap = AutoCeilingForSource();
            var budget = RenderScaleAutoBudget * 100f + 0.01f;
            var best = RenderScalePresets[0];
            for (var i = 0; i < RenderScalePresets.Length; i++)
            {
                var p = RenderScalePresets[i];
                if (p > cap + 0.001f) break;
                if (EstimatedLoadPercent(p) <= budget)
                    best = p;
            }
            return best;
        }

        private static float ComputeAutoSelected()
        {
            var ideal = ComputeAutoPreset();
            return _autoSuppressedScale > 0f ? Mathf.Min(ideal, _autoSuppressedScale) : ideal;
        }

        private static void ResetRenderScaleRuntimeTimers()
        {
            _autoPendingScale = 0f;
            _autoPendingTime = 0f;
            _autoRecoverTimer = 0f;
            _overloadTimer = 0f;
            _fpsDeficitTimer = 0f;
        }

        public static void SetManualRenderScale(float value)
        {
            EnsureLoaded();
            value = SnapRenderScale(value);
            _renderScaleAuto = false;
            _autoSuppressedScale = 0f;
            ResetRenderScaleRuntimeTimers();
            _renderScaleManual = value;
            Save();
            ApplyRuntimeQuality();
            Changed?.Invoke();
        }

        public static void SetRenderScaleAuto(bool on)
        {
            EnsureLoaded();
            _renderScaleAuto = on;
            _autoSuppressedScale = 0f;
            ResetRenderScaleRuntimeTimers();
            Save();
            ApplyRuntimeQuality();
            Debug.Log("[KuruPlayer] render scale auto " + (on ? "ON" : "OFF") +
                      " source=" + (_sourceResolutionKnown ? _sourceWidth + "x" + _sourceHeight : "unknown") +
                      " selected=" + _renderScaleApplied.ToString("0.00") + "x");
            Changed?.Invoke();
        }

        public static void ToggleRenderScaleAuto()
        {
            SetRenderScaleAuto(!RenderScaleAuto);
        }

        public static void SetFoveationBoost(bool on)
        {
            EnsureLoaded();
            if (_foveationBoost == on)
                return;
            _foveationBoost = on;
            ResetRenderScaleRuntimeTimers();
            _overloadTimer = 0f;
            _fpsDeficitTimer = 0f;
            Save();
            ApplyRuntimeQuality();
            var supported = false;
#if UNITY_ANDROID && !UNITY_EDITOR
            try { supported = OVRManager.fixedFoveatedRenderingSupported; }
            catch { }
#endif
            Debug.Log("[KuruPlayer] FFR 2x boost " + (on ? "ON" : "OFF") +
                      " renderScale=" + RenderScaleActual.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) +
                      "x foveation=" + (on ? "High" : "Off") +
                      " supported=" + supported +
                      " base=" + _renderScaleApplied.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) +
                      "x auto=" + _renderScaleAuto);
            Changed?.Invoke();
        }

        public static void ToggleFoveationBoost()
        {
            SetFoveationBoost(!FoveationBoost);
        }

        /// <summary>
        /// Remembers the resolution of the picture on screen for Auto mode.
        /// 0x0 means "not available" (Auto then uses 1.50x).
        /// </summary>
        public static void SetVideoSourceResolution(int width, int height)
        {
            EnsureLoaded();
            var known = width >= 16 && height >= 16;
            if (known)
            {
                width = Mathf.Max(16, width);
                height = Mathf.Max(16, height);
            }
            else
            {
                width = 0;
                height = 0;
            }

            if (_sourceResolutionKnown == known && _sourceWidth == width && _sourceHeight == height)
                return;

            _sourceResolutionKnown = known;
            _sourceWidth = width;
            _sourceHeight = height;
            _autoSuppressedScale = 0f;
            ResetRenderScaleRuntimeTimers();

            Debug.Log("[KuruPlayer] video source resolution " +
                      (known ? width + "x" + height : "unknown") +
                      (_renderScaleAuto
                          ? " (auto render scale " + ComputeAutoSelected().ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "x)"
                          : ""));
            if (_renderScaleAuto)
                ApplyRuntimeQuality();
        }

        public static void ClearVideoSourceResolution()
        {
            SetVideoSourceResolution(0, 0);
        }

        private static void RaiseRenderScaleWarning(string text, string hudText)
        {
            _warningText = text ?? "";
            _warningShort = hudText ?? "";
            _warningUntil = Time.unscaledTime + 6f;
            _noticeText = _warningText;
            _noticeSeq++;
            Debug.Log("[KuruPlayer] " + _warningText);
        }

        public static bool RenderScaleWarningActive => Time.unscaledTime < _warningUntil;

        public static string RenderScaleWarningText
        {
            get { return RenderScaleWarningActive ? _warningText : ""; }
        }

        public static string RenderScaleWarningHud
        {
            get { return RenderScaleWarningActive ? _warningShort : ""; }
        }

        public static int RenderScaleNoticeSeq => _noticeSeq;

        public static string RenderScaleNoticeText => _noticeText;

        // ------------------------------------------------ OVR Metrics cache

        /// <summary>
        /// Stores one OVR Metrics snapshot polled by FrameStats (once a second).
        /// ScreenHud and the load guard only read these cached values, so the
        /// extra indicators add no per-frame JNI/SDK work.
        /// </summary>
        public static void ReportOvrMetrics(bool valid, int averageFps, int staleFrames,
            int staleConsecutive, int displayHz, int gpuTimeUs, int gpuUtilPct)
        {
            EnsureLoaded();
            if (!valid)
            {
                if (_ovrMetricsAvailable)
                    Debug.Log("[KuruPlayer] OVR Metrics snapshot unavailable; load falls back to estimate");
                _ovrMetricsAvailable = false;
                _ovrAverageFps = 0;
                _ovrStaleFrames = 0;
                _ovrStaleConsecutive = 0;
                _ovrDisplayHz = 0;
                _ovrGpuTimeUs = 0;
                _ovrGpuUtilPct = 0;
                _ovrAppLoadPct = 0f;
                _ovrLowFpsStreak = 0;
                return;
            }

            if (!_ovrMetricsAvailable)
                Debug.Log("[KuruPlayer] OVR Metrics active: load is measured from app GPU time");

            var hz = displayHz > 0
                ? displayHz
                : (Application.targetFrameRate > 0 ? Application.targetFrameRate : 72);
            _ovrMetricsAvailable = true;
            _ovrAverageFps = Mathf.Max(0, averageFps);
            _ovrStaleFrames = Mathf.Max(0, staleFrames);
            _ovrStaleConsecutive = Mathf.Max(0, staleConsecutive);
            _ovrDisplayHz = hz;
            _ovrGpuTimeUs = Mathf.Max(0, gpuTimeUs);
            _ovrGpuUtilPct = Mathf.Clamp(gpuUtilPct, 0, 100);
            _ovrAppLoadPct = gpuTimeUs > 0
                ? gpuTimeUs * 100f / (1000000f / hz)
                : 0f;

            var target = Application.targetFrameRate > 0 ? Application.targetFrameRate : hz;
            if (hz > 0 && _ovrAverageFps > 0 && _ovrAverageFps < target * 0.95f)
                _ovrLowFpsStreak = Mathf.Min(10, _ovrLowFpsStreak + 1);
            else
                _ovrLowFpsStreak = 0;
        }

        public static bool OvrMetricsAvailable { get { EnsureLoaded(); return _ovrMetricsAvailable; } }
        public static bool LoadIsMeasured { get { EnsureLoaded(); return _ovrMetricsAvailable && _ovrGpuTimeUs > 0; } }
        public static int OvrMetricsAverageFps { get { EnsureLoaded(); return _ovrAverageFps; } }
        public static int OvrMetricsStaleFrames { get { EnsureLoaded(); return _ovrStaleFrames; } }
        public static int OvrMetricsStaleConsecutive { get { EnsureLoaded(); return _ovrStaleConsecutive; } }
        public static int OvrMetricsDisplayHz { get { EnsureLoaded(); return _ovrDisplayHz; } }
        public static float AppGpuTimeMs { get { EnsureLoaded(); return _ovrGpuTimeUs / 1000f; } }
        public static int DeviceGpuUtilizationPercent { get { EnsureLoaded(); return _ovrGpuUtilPct; } }

        public static float FrameBudgetMs
        {
            get
            {
                EnsureLoaded();
                var hz = _ovrDisplayHz > 0
                    ? _ovrDisplayHz
                    : (Application.targetFrameRate > 0 ? Application.targetFrameRate : 72);
                return 1000f / Mathf.Max(1, hz);
            }
        }

        /// <summary>
        /// Unified headset load: real app GPU time as a share of the frame
        /// budget when OVR Metrics is available, otherwise the model estimate.
        /// May exceed 100 (the HUD clamps the displayed number to 100 %).
        /// </summary>
        public static float LoadRawPercent
        {
            get
            {
                EnsureLoaded();
                if (_ovrMetricsAvailable && _ovrGpuTimeUs > 0)
                    return _ovrAppLoadPct;
                return EstimatedLoadPercent(RenderScaleActual);
            }
        }

        /// <summary>Model-only estimate for the current scale (secondary info in the window).</summary>
        public static float ModelLoadPercent
        {
            get
            {
                EnsureLoaded();
                return EstimatedLoadPercent(RenderScaleActual);
            }
        }

        public static string LoadSourceName => LoadIsMeasured ? "OVR Metrics" : "estimate";

        private static float PreviousRenderScalePreset(float current)
        {
            var previous = 0f;
            for (var i = 0; i < RenderScalePresets.Length; i++)
            {
                if (RenderScalePresets[i] >= current - 0.001f)
                    break;
                previous = RenderScalePresets[i];
            }
            return previous;
        }

        private static void DropRenderScaleForOverload(float loadPercent, string label)
        {
            var from = _renderScaleApplied;
            var next = PreviousRenderScalePreset(from);
            var pct = Mathf.RoundToInt(Mathf.Clamp(loadPercent, 0f, 999f));
            var isLoad = label == "load";
            var head = isLoad ? "High load " + pct + "%"
                : "FPS drop (load " + pct + "%)";
            var shortHead = isLoad ? "! " + pct + "%" : "! FPS";

            if (next <= 0f)
            {
                RaiseRenderScaleWarning(head + ": render scale is already at minimum 0.20x", "! HIGH LOAD");
                _nextOverloadDropAt = Time.unscaledTime + 5f;
                return;
            }

            if (_renderScaleAuto)
                _autoSuppressedScale = next;
            else
            {
                _renderScaleManual = next;
                Save();
            }

            ResetRenderScaleRuntimeTimers();
            // One preset at a time: let the new scale settle for two seconds
            // before deciding whether another step is actually needed.
            _nextOverloadDropAt = Time.unscaledTime + 2.0f;
            ApplyRuntimeQuality();

            var fromText = from.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            var nextText = next.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            RaiseRenderScaleWarning(
                head + ": render scale " + fromText + "x -> " + nextText + "x",
                shortHead + " -> " + nextText + "x");
        }

        private static void TickAutoRenderScale(float dt)
        {
            if (!_renderScaleAuto || RenderScaleOverride > 0f)
                return;

            var selected = ComputeAutoSelected();
            if (!Mathf.Approximately(selected, _renderScaleApplied))
            {
                if (Mathf.Approximately(selected, _autoPendingScale))
                    _autoPendingTime += dt;
                else
                {
                    _autoPendingScale = selected;
                    _autoPendingTime = 0f;
                }

                if (_autoPendingTime >= 0.35f)
                {
                    var from = _renderScaleApplied;
                    _autoPendingScale = 0f;
                    _autoPendingTime = 0f;
                    ApplyRuntimeQuality();
                    Debug.Log("[KuruPlayer] render-scale auto " +
                              from.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "x -> " +
                              selected.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "x " +
                              "(source " + SourceResolutionText + ", load " +
                              Mathf.RoundToInt(Mathf.Min(100f, LoadRawPercent)) + "% " + LoadSourceName + ")");
                }
            }
            else
            {
                _autoPendingScale = 0f;
                _autoPendingTime = 0f;
            }

            // After an overload drop Auto stays below the safe scale, then
            // probes one preset up once the load has been comfortably low.
            if (_autoSuppressedScale > 0f)
            {
                var ideal = ComputeAutoPreset();
                var measured = _ovrMetricsAvailable && _ovrGpuTimeUs > 0;
                var loadNow = LoadRawPercent;
                var recoverBelow = (measured ? RenderScaleMeasuredRecoverLoad : RenderScaleRecoverLoad) * 100f;
                if (ideal > _autoSuppressedScale + 0.001f && loadNow < recoverBelow)
                {
                    _autoRecoverTimer += dt;
                    if (_autoRecoverTimer >= 8f)
                    {
                        _autoRecoverTimer = 0f;
                        var next = NextRenderScaleAbove(_autoSuppressedScale);
                        _autoSuppressedScale = next >= ideal - 0.001f ? 0f : next;
                        _autoPendingScale = 0f;
                        _autoPendingTime = 0f;
                        Debug.Log("[KuruPlayer] render-scale auto recovery toward " +
                                  ideal.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "x");
                    }
                }
                else
                {
                    _autoRecoverTimer = 0f;
                }
            }
            else
            {
                _autoRecoverTimer = 0f;
            }
        }

        /// <summary>
        /// Called every frame by FrameStats: refreshes the unified headset load
        /// indicator, keeps Auto in sync with source / effects and lowers the
        /// render scale one preset at a time with a warning when real GPU time
        /// (OVR Metrics) or the fallback estimate stays too heavy.
        /// </summary>
        public static void TickRenderLoad(float dt)
        {
            EnsureLoaded();
            if (dt <= 0f || dt > 0.5f)
                return;

            if (_renderScaleAuto && RenderScaleOverride <= 0f)
                TickAutoRenderScale(dt);

            var modelPercent = EstimatedLoadPercent(RenderScaleActual);
            var measured = _ovrMetricsAvailable && _ovrGpuTimeUs > 0;
            var loadPercent = measured ? _ovrAppLoadPct : modelPercent;
            _loadPercent = Mathf.Clamp(loadPercent, 0f, 100f);

            var target = Application.targetFrameRate > 0 ? Application.targetFrameRate : 72;
            bool fpsDrop;
            if (measured)
            {
                // Real app GPU time is authoritative. Stale-frame counters
                // are informational only (10-30 stale frames per poll are
                // normal on Quest 3 and can reach ~70 while GPU time is fine),
                // and a local FPS dip with comfortable GPU load is usually
                // CPU/decoder/pacing work that lowering render scale does not
                // fix (e.g. 3D mode at 70-85 FPS with load ~50-75%). Only a
                // sustained >=95% GPU load lowers the scale.
                fpsDrop = false;
                _fpsDeficitTimer = 0f;
            }
            else if (_ovrMetricsAvailable)
            {
                // OVR Metrics without GPU time: low-FPS polls (~2 s).
                fpsDrop = _ovrLowFpsStreak >= 2;
                _fpsDeficitTimer = 0f;
            }
            else
            {
                // Fallback without OVR Metrics: frame-time shortfall.
                var budgetMs = 1000f / Mathf.Max(1, target);
                if (dt * 1000f > budgetMs * 1.15f)
                    _fpsDeficitTimer = Mathf.Min(4f, _fpsDeficitTimer + dt);
                else
                    _fpsDeficitTimer = Mathf.Max(0f, _fpsDeficitTimer - dt * 2f);
                fpsDrop = _fpsDeficitTimer >= 1.5f;
            }

            var loadHeavy = loadPercent >= RenderScaleHeavyLoad * 100f;
            var overloaded = loadHeavy || fpsDrop;
            if (overloaded)
                _overloadTimer += dt;
            else
                _overloadTimer = Mathf.Max(0f, _overloadTimer - dt);

            var holdNeeded = fpsDrop ? 0.4f : 1.5f;
            // While the experimental FFR 2x toggle is on, keep the forced
            // 2.0x scale steady so the load test is not mixed with drops.
            if (!_foveationBoost &&
                _overloadTimer >= holdNeeded &&
                Time.unscaledTime >= _nextOverloadDropAt &&
                RenderScaleOverride <= 0f)
            {
                var label = fpsDrop && !loadHeavy ? "FPS drop" : "load";
                _overloadTimer = 0f;
                _fpsDeficitTimer = 0f;
                _ovrLowFpsStreak = 0;
                DropRenderScaleForOverload(loadPercent, label);
            }
        }

        // ---------------------------------------------------------------
        // Controller hand visuals: opaque mittens or pincers drawn on the
        // Touch controllers. Input never changes; Off hides them entirely.
        // ---------------------------------------------------------------

        public static HandVisualMode HandVisual
        {
            get { EnsureLoaded(); return _handVisual; }
        }

        public static string HandVisualName => HandVisualNames.Name(_handVisual);

        public static void CycleHandVisual()
        {
            EnsureLoaded();
            _handVisual = (HandVisualMode)(((int)_handVisual + 1) % 3);
            Save();
            Changed?.Invoke();
        }

        public static void SetHandVisual(HandVisualMode mode)
        {
            EnsureLoaded();
            _handVisual = (HandVisualMode)Mathf.Clamp((int)mode, 0, 2);
            Save();
            Changed?.Invoke();
        }

        // ---------------------------------------------------------------
        // Audio visualizer: procedural music-reactive scenes for audio
        // tracks and, optionally, instead of the video picture.
        // ---------------------------------------------------------------

        public static AudioVisualMode AudioVisualMode
        {
            get { EnsureLoaded(); return _audioVisualMode; }
        }

        public static string AudioVisualModeName => AudioVisualNames.Name(_audioVisualMode);

        public static AudioVisualShape AudioVisualShape
        {
            get { EnsureLoaded(); return _audioVisualShape; }
        }

        public static string AudioVisualShapeName => AudioVisualNames.ShapeName(_audioVisualShape);

        public static AudioVisualPalette AudioVisualPalette
        {
            get { EnsureLoaded(); return _audioVisualPalette; }
        }

        public static string AudioVisualPaletteName => AudioVisualNames.PaletteName(_audioVisualPalette);

        /// <summary>Base hue rotation for the visualizer, 0..1 (0.5 = neutral).</summary>
        public static float AudioVisualHue
        {
            get { EnsureLoaded(); return _audioVisualHue; }
        }

        /// <summary>True: hue also drifts with the music (Auto next to Hue).</summary>
        public static bool AudioVisualHueAuto
        {
            get { EnsureLoaded(); return _audioVisualHueAuto; }
        }

        /// <summary>How strongly the scene reacts to the music, 0..1.</summary>
        public static float AudioVisualReactivity
        {
            get { EnsureLoaded(); return _audioVisualReactivity; }
        }

        /// <summary>True when video playback is hidden behind the visualizer.</summary>
        public static bool AudioVisualReplacesVideo
        {
            get { EnsureLoaded(); return _audioVisualReplaceVideo; }
        }

        public static void SetAudioVisualMode(AudioVisualMode mode)
        {
            EnsureLoaded();
            mode = (AudioVisualMode)Mathf.Clamp((int)mode, 0, 8);
            if (_audioVisualMode == mode)
                return;
            _audioVisualMode = mode;
            Save();
            Changed?.Invoke();
        }

        public static void SetAudioVisualShape(AudioVisualShape shape)
        {
            EnsureLoaded();
            shape = (AudioVisualShape)Mathf.Clamp((int)shape, 0, 2);
            if (_audioVisualShape == shape)
                return;
            _audioVisualShape = shape;
            Save();
            Changed?.Invoke();
        }

        public static void SetAudioVisualPalette(AudioVisualPalette palette)
        {
            EnsureLoaded();
            palette = (AudioVisualPalette)Mathf.Clamp((int)palette, 0, 2);
            if (_audioVisualPalette == palette)
                return;
            _audioVisualPalette = palette;
            Save();
            Changed?.Invoke();
        }

        public static void SetAudioVisualHue(float value, bool save = true)
        {
            EnsureLoaded();
            value = Mathf.Clamp01(value);
            if (Mathf.Approximately(_audioVisualHue, value))
                return;
            _audioVisualHue = value;
            if (save)
                Save();
            Changed?.Invoke();
        }

        public static void ToggleAudioVisualHueAuto()
        {
            EnsureLoaded();
            _audioVisualHueAuto = !_audioVisualHueAuto;
            Save();
            Changed?.Invoke();
        }

        public static void SetAudioVisualHueAuto(bool auto)
        {
            EnsureLoaded();
            if (_audioVisualHueAuto == auto)
                return;
            _audioVisualHueAuto = auto;
            Save();
            Changed?.Invoke();
        }

        public static void ToggleAudioVisualReplacesVideo()
        {
            EnsureLoaded();
            _audioVisualReplaceVideo = !_audioVisualReplaceVideo;
            Save();
            Changed?.Invoke();
        }

        public static void SetAudioVisualReplacesVideo(bool replace)
        {
            EnsureLoaded();
            if (_audioVisualReplaceVideo == replace)
                return;
            _audioVisualReplaceVideo = replace;
            Save();
            Changed?.Invoke();
        }

        /// <summary>
        /// Slider setter: persist:false updates live only and the panel flushes
        /// through <see cref="FlushPicture"/> when the trigger is released.
        /// </summary>
        public static void SetAudioVisualReactivity(float value, bool persist = true)
        {
            EnsureLoaded();
            _audioVisualReactivity = Mathf.Clamp01(value);
            if (persist)
                Save();
        }

        /// <summary>0 = flat, 1 = light, 2 = medium, 3 = strong.</summary>
        public static int CurvatureLevel
        {
            get { EnsureLoaded(); return _curvatureLevel; }
        }

        public static string CurvatureName => _curvatureLevel switch
        {
            1 => "light",
            2 => "medium",
            3 => "strong",
            _ => "flat"
        };

        /// <summary>
        /// Curvature strength. The screen is bent into a vertical cylinder
        /// whose sides wrap toward the viewer (see CurvaturePoint); the arc
        /// length of the surface still equals the flat picture width, so the
        /// image is not stretched along the bend.
        /// </summary>
        public static float CurvatureAmount
        {
            get
            {
                // VR sphere/dome video already wraps the picture around the
                // viewer; flattening it into a bent cinema screen would distort
                // the projection. Flat-screen stereo (SBS/OU and MVC 3D
                // Blu-ray/MKV) is still an ordinary cinema screen, so the
                // Curve setting bends it like 2D and depth-converted video.
                if (IsVrVideo)
                    return 0f;

                return _curvatureLevel switch
                {
                    1 => 0.20f,
                    2 => 0.40f,
                    3 => 0.62f,
                    _ => 0f
                };
            }
        }

        private static float _cachedArcAmount = -1f;
        private static float _cachedArcHalfWidth = -1f;
        private static float _cachedArcDistance = -1f;
        private static float _cachedArcAngle;

        /// <summary>
        /// Half-angle (radians) of the cylinder from centre to edge for the
        /// current strength, frame and zoom. The strength scale maps to a
        /// visible arc; the depth cap keeps the sides from reaching the eye
        /// when the screen is zoomed close.
        /// </summary>
        private static float CurvatureArcRadians(float halfWidth, float viewDistance)
        {
            var amount = CurvatureAmount;

            if (amount <= 0.0001f || halfWidth <= 0.0001f)
                return 0f;

            if (Mathf.Approximately(amount, _cachedArcAmount) &&
                Mathf.Approximately(halfWidth, _cachedArcHalfWidth) &&
                Mathf.Approximately(viewDistance, _cachedArcDistance))
            {
                return _cachedArcAngle;
            }

            var arc = Mathf.Clamp(amount * 1.6f, 0f, 1f);
            var cap = Mathf.Max(0.05f, viewDistance) * 0.75f;

            if ((halfWidth / arc) * (1f - Mathf.Cos(arc)) > cap)
            {
                var low = 0.0001f;
                var high = arc;

                for (var i = 0; i < 24; i++)
                {
                    var mid = (low + high) * 0.5f;
                    var depth = (halfWidth / mid) * (1f - Mathf.Cos(mid));

                    if (depth > cap)
                        high = mid;
                    else
                        low = mid;
                }

                arc = low;
            }

            _cachedArcAmount = amount;
            _cachedArcHalfWidth = halfWidth;
            _cachedArcDistance = viewDistance;
            _cachedArcAngle = arc;
            return arc;
        }

        /// <summary>
        /// How far (in metres, toward the viewer) the edge of the screen is
        /// pulled out of the picture plane by the bend: zero in the centre,
        /// growing quadratically toward the left/right edge.
        /// </summary>
        public static float CurvatureFold(float x, float halfWidth, float viewDistance)
        {
            var arc = CurvatureArcRadians(halfWidth, viewDistance);

            if (arc <= 0.0001f || halfWidth <= 0.0001f)
                return 0f;

            var radius = halfWidth / arc;
            var theta = Mathf.Clamp(x / halfWidth, -1f, 1f) * arc;
            return radius * (1f - Mathf.Cos(theta));
        }

        /// <summary>
        /// Scale for an overlay painted on the bent surface: shrink it by the
        /// distance it moved toward the eye so its apparent size on screen
        /// stays what it is on a flat frame.
        /// </summary>
        public static float CurvatureScale(float x, float halfWidth, float viewDistance)
        {
            var depth = CurvatureFold(x, halfWidth, viewDistance);
            var distance = Mathf.Max(0.01f, viewDistance);
            return Mathf.Clamp((distance - depth) / distance, 0.2f, 1f);
        }

        /// <summary>
        /// Surface tilt (degrees) at local x. Overlays rotate by this around
        /// local Y so they lie flat against the cylinder.
        /// </summary>
        public static float CurvatureDegrees(float x, float halfWidth, float viewDistance)
        {
            var arc = CurvatureArcRadians(halfWidth, viewDistance);

            if (arc <= 0.0001f || halfWidth <= 0.0001f)
                return 0f;

            var theta = Mathf.Clamp(x / halfWidth, -1f, 1f) * arc;
            return theta * Mathf.Rad2Deg;
        }

        /// <summary>
        /// Maps a point of the flat picture plane onto the bent screen. The
        /// viewer is at local z = -viewDistance; the sides curve toward the
        /// eye. Arc length is preserved, so the picture is not stretched.
        /// </summary>
        public static Vector3 CurvaturePoint(float x, float y, float halfWidth, float viewDistance)
        {
            var arc = CurvatureArcRadians(halfWidth, viewDistance);

            if (arc <= 0.0001f || halfWidth <= 0.0001f)
                return new Vector3(x, y, 0f);

            var radius = halfWidth / arc;
            var theta = Mathf.Clamp(x / halfWidth, -1f, 1f) * arc;
            return new Vector3(radius * Mathf.Sin(theta), y, -radius * (1f - Mathf.Cos(theta)));
        }

        public static void CycleCurvature()
        {
            EnsureLoaded();
            _curvatureLevel = (_curvatureLevel + 1) % 4;
            Save();
            Changed?.Invoke();
        }

        /// <summary>
        /// Keep the video frame in front of the head. The controller can still
        /// drag it to a comfortable offset; that offset then follows the head.
        /// The control panel is deliberately not parented to the head.
        /// </summary>
        public static bool HeadLocked
        {
            get
            {
                EnsureLoaded();
                return _headLocked;
            }
        }

        public static void ToggleHeadLock()
        {
            EnsureLoaded();
            _headLocked = !_headLocked;
            Save();
            Changed?.Invoke();
        }

        public static void SetHeadLocked(bool enabled)
        {
            EnsureLoaded();

            if (_headLocked == enabled)
                return;

            _headLocked = enabled;
            Save();
            Changed?.Invoke();
        }

        /// <summary>
        /// Manual vertical correction for the picture centre, in metres.
        /// Positive raises the frame, negative lowers it. Persisted so a
        /// comfortable calibration survives restarts.
        /// </summary>
        public static float EyeHeightOffset
        {
            get
            {
                EnsureLoaded();
                return _eyeHeightOffset;
            }
        }

        public static void SetEyeHeightOffset(float metres)
        {
            SetEyeHeightOffset(metres, true);
        }

        public static void SetEyeHeightOffset(float metres, bool persist)
        {
            EnsureLoaded();
            _eyeHeightOffset = Mathf.Clamp(metres, -EyeHeightLimit, EyeHeightLimit);

            if (!persist)
                return;

            Save();
            Changed?.Invoke();
        }

        public static void FlushEyeHeightOffset()
        {
            EnsureLoaded();
            Save();
            Changed?.Invoke();
        }

        /// <summary>
        /// Removes baked-in black bars from the picture. The frame is rebuilt
        /// around the detected content rectangle without zooming the image:
        /// letterbox bars simply stop being drawn and the window shrinks to
        /// the content. Off by default because some films use black as a
        /// deliberate part of the frame.
        /// </summary>
        public static bool CropEnabled
        {
            get { EnsureLoaded(); return _cropEnabled; }
        }

        /// <summary>Re-analyses the frame periodically while crop is on.</summary>
        public static bool CropAuto
        {
            get { EnsureLoaded(); return _cropAuto; }
        }

        public static void ToggleCrop()
        {
            EnsureLoaded();
            _cropEnabled = !_cropEnabled;
            Save();
            Changed?.Invoke();
        }

        public static void ToggleCropAuto()
        {
            EnsureLoaded();
            _cropAuto = !_cropAuto;

            if (_cropAuto)
                _cropEnabled = true;

            Save();
            Changed?.Invoke();
        }

        /// <summary>VR projection of the video itself (not the ambient shell).</summary>
        public static VrVideoMode VrMode
        {
            get { EnsureLoaded(); return _vrMode; }
        }

        /// <summary>True for sphere/dome VR video modes (180/360).</summary>
        public static bool IsVrVideo
        {
            get
            {
                EnsureLoaded();
                return VrVideoNames.IsSphere(_vrMode);
            }
        }

        /// <summary>True when the flat screen shows SBS/OU stereo halves.</summary>
        public static bool IsFlatStereoVideo
        {
            get
            {
                EnsureLoaded();
                return VrVideoNames.IsFlat(_vrMode);
            }
        }

        public static string VrModeName => VrVideoNames.Name(_vrMode);

        /// <summary>Pick 180/360 and SBS/OU from the file name on open.</summary>
        public static bool VrAutoDetect
        {
            get { EnsureLoaded(); return _vrAutoDetect; }
        }

        public static void ToggleVrAutoDetect()
        {
            EnsureLoaded();
            _vrAutoDetect = !_vrAutoDetect;
            Save();
            Changed?.Invoke();
        }

        /// <summary>
        /// Per-eye source frames are equidistant 180 fisheye instead of
        /// equirectangular. Works with mono / SBS / over-under 180 + 360
        /// stereo layouts; conversion happens in the VR video shader.
        /// </summary>
        public static bool VrFisheye
        {
            get { EnsureLoaded(); return _vrFisheye; }
        }

        public static void SetVrFisheye(bool value)
        {
            EnsureLoaded();
            if (_vrFisheye == value)
                return;
            _vrFisheye = value;
            Save();
            Changed?.Invoke();
        }

        public static void ToggleVrFisheye()
        {
            EnsureLoaded();
            SetVrFisheye(!_vrFisheye);
        }

        /// <summary>
        /// Auto-Convergence: estimate the inter-eye shift from the source and
        /// apply it as a uv.x adjustment (flat) or a yaw counter-rotation
        /// (VR180/360). Enabled per Mods window.
        /// </summary>
        public static bool AutoConvergence
        {
            get { EnsureLoaded(); return _autoConvergence; }
        }

        public static void ToggleAutoConvergence()
        {
            EnsureLoaded();
            _autoConvergence = !_autoConvergence;
            // Switching Auto-Convergence off resets the IPD to the
            // default (64 mm) and clears the analyzer's residual shift.
            if (!_autoConvergence)
            {
                _ipd = 64f;
                KuruPlayer.AutoConvergence.Reset();
            }
            Save();
            Changed?.Invoke();
        }

        /// <summary>Target shift rate for the temporal smoothing, 2.0 - 4.0.</summary>
        public static float AutoConvergenceSpeed
        {
            get { EnsureLoaded(); return _autoConvergenceSpeed; }
            set
            {
                EnsureLoaded();
                _autoConvergenceSpeed = Mathf.Clamp(value, 2.0f, 4.0f);
                Save();
            }
        }

        /// <summary>Deadzone before the smoothed shift starts moving, in px.</summary>
        public static float AutoConvergenceDeadzone
        {
            get { EnsureLoaded(); return _autoConvergenceDeadzone; }
            set
            {
                EnsureLoaded();
                _autoConvergenceDeadzone = Mathf.Clamp(value, 1.0f, 8.0f);
                Save();
            }
        }

        /// <summary>
        /// Show real world (Quest passthrough) instead of black / ambient
        /// background; opaque picture, UI and any transparent video pixels
        /// composite on top. Source-alpha transparency is a separate switch.
        /// </summary>
        public static bool Passthrough
        {
            get { EnsureLoaded(); return _passthrough; }
        }

        public static void TogglePassthrough()
        {
            SetPassthrough(!_passthrough);
        }

        /// <summary>
        /// Explicit passthrough switch. Alpha-packed transparency turns this on
        /// automatically so keyed foreground objects composite over the real
        /// camera image instead of a black or ambient backdrop.
        /// </summary>
        public static void SetPassthrough(bool on, bool save = true)
        {
            EnsureLoaded();
            if (_passthrough == on)
                return;
            _passthrough = on;
            if (save) Save();
            Changed?.Invoke();
        }

        /// <summary>
        /// Propagate per-pixel transparency from video sources that carry an
        /// alpha channel, an alpha-packed matte channel (red by default), or a
        /// picked colour key; transparent parts of the picture (e.g. transparent
        /// 180 VR environment) reveal the real passthrough world. Fully opaque
        /// sources are unchanged.
        /// </summary>
        public static bool VideoTransparency
        {
            get { EnsureLoaded(); return _videoTransparency; }
        }

        public static void ToggleVideoTransparency()
        {
            SetVideoTransparency(!_videoTransparency);
        }

        public static void SetVideoTransparency(bool on, bool save = true)
        {
            EnsureLoaded();
            if (_videoTransparency == on)
                return;
            _videoTransparency = on;
            // Transparent video is meant to composite over the real room;
            // enable passthrough together with it. The Passthrough button
            // remains an explicit override afterwards.
            if (on) _passthrough = true;
            if (save) Save();
            Changed?.Invoke();
        }

        // Transparency source: alpha-packed matte in a colour channel (default),
        // real source alpha, or a picked colour key. Keyed modes can add
        // transparent pixels; they cannot recover a hidden transparency mask.
        public const int TransparencyKeySourceAlpha = 0;
        public const int TransparencyKeyPickedColor = 1;
        public const int TransparencyKeyAlphaPacked = 2;

        // Channel carrying the packed matte; red is the usual convention.
        public const int PackedChannelRed = 0;
        public const int PackedChannelGreen = 1;
        public const int PackedChannelBlue = 2;
        public const int PackedChannelLuma = 3;

        public static int VideoTransparencyKeyMode
        {
            get { EnsureLoaded(); return _videoTransparencyKeyMode; }
        }

        public static string VideoTransparencyKeyModeName =>
            VideoTransparencyKeyMode == TransparencyKeyAlphaPacked ? "Alpha-packed"
            : VideoTransparencyKeyMode == TransparencyKeyPickedColor ? "Picked color"
            : "Source alpha";

        public static int PackedChannel
        {
            get { EnsureLoaded(); return _packedChannel; }
        }

        public static string PackedChannelName => PackedChannel switch
        {
            PackedChannelGreen => "Green",
            PackedChannelBlue => "Blue",
            PackedChannelLuma => "Luma",
            _ => "Red"
        };

        /// <summary>Treat the packed channel as inverted (bright = empty background).</summary>
        public static bool PackedInvert
        {
            get { EnsureLoaded(); return _packedInvert; }
        }

        public static Color TransparencyKeyColor
        {
            get { EnsureLoaded(); return _transparencyKeyColor; }
        }

        /// <summary>Precomputed HSV of the picked key colour (x = hue, y = saturation; z = value is unused by the shader).</summary>
        public static Vector3 VideoTransparencyKeyHSV
        {
            get { EnsureLoaded(); return _videoTransparencyKeyHSV; }
        }

        public static void CycleVideoTransparencyKeyMode()
        {
            EnsureLoaded();
            // Alpha-packed -> Source alpha -> Picked color -> Alpha-packed
            var next = _videoTransparencyKeyMode == TransparencyKeyAlphaPacked
                ? TransparencyKeySourceAlpha
                : _videoTransparencyKeyMode == TransparencyKeySourceAlpha
                    ? TransparencyKeyPickedColor
                    : TransparencyKeyAlphaPacked;
            SetTransparencyKeyMode(next);
        }

        public static void CyclePackedChannel()
        {
            EnsureLoaded();
            _packedChannel = (_packedChannel + 1) % 4;
            Save();
            Changed?.Invoke();
        }

        public static void TogglePackedInvert()
        {
            EnsureLoaded();
            _packedInvert = !_packedInvert;
            Save();
            Changed?.Invoke();
        }

        public static void UsePickedTransparencyColor() => SetTransparencyKeyMode(TransparencyKeyPickedColor);

        public static void SetTransparencyKeyMode(int mode)
        {
            EnsureLoaded();
            mode = Mathf.Clamp(mode, 0, 2);
            var changed = _videoTransparencyKeyMode != mode;
            _videoTransparencyKeyMode = mode;
            // Selecting alpha-packed while transparency is active must reveal
            // the real environment, not a black/ambient backdrop.
            if (mode == TransparencyKeyAlphaPacked && _videoTransparency && !_passthrough)
            {
                _passthrough = true;
                changed = true;
            }
            if (!changed)
                return;
            Save();
            Changed?.Invoke();
        }

        public static void SetTransparencyKeyColor(Color color, bool save = true)
        {
            EnsureLoaded();
            color.a = 1f;
            if (color == _transparencyKeyColor && _videoTransparencyKeyMode == TransparencyKeyPickedColor)
                return;
            _transparencyKeyColor = color;
            // Precompute HSV once per colour change; the shader keys on
            // hue + saturation only (value/brightness ignored).
            Color.RGBToHSV(color, out var keyHue, out var keySat, out var keyValue);
            _videoTransparencyKeyHSV = new Vector3(keyHue, keySat, keyValue);
            _videoTransparencyKeyMode = TransparencyKeyPickedColor;   // eyedropper selects custom key
            if (save) Save();
            Changed?.Invoke();
        }

        public static float VideoTransparencyKeyTolerance
        {
            get { EnsureLoaded(); return _videoTransparencyKeyTolerance; }
        }

        // Key strength: stored in shader units 0..1 (linear mapping from slider;
        // previously calibrated for YCbCr distances with pow(1.5) in AppUI,
        // now directly maps to HSV chroma-distance units in the shader).
        public static void SetVideoTransparencyKeyTolerance(float value, bool save = true)
        {
            EnsureLoaded();
            value = Mathf.Clamp(value, 0f, 1f);

            if (Mathf.Approximately(_videoTransparencyKeyTolerance, value))
                return;

            _videoTransparencyKeyTolerance = value;

            if (save)
                Save();

            Changed?.Invoke();
        }

        /// <summary>Width of the chroma-key transition band (0 = crisp, 1 = soft).</summary>
        public static float ChromaKeyEdgeSoftness
        {
            get { EnsureLoaded(); return _chromaKeyEdgeSoftness; }
        }

        /// <summary>8-neighbourhood area priority for keying; 0 = off.</summary>
        public static float ChromaKeyAreaPriority
        {
            get { EnsureLoaded(); return _chromaKeyAreaPriority; }
        }

        public static void SetChromaKeyEdgeSoftness(float value, bool save = true)
        {
            EnsureLoaded();
            value = Mathf.Clamp01(value);

            if (Mathf.Approximately(_chromaKeyEdgeSoftness, value))
                return;

            _chromaKeyEdgeSoftness = value;

            if (save)
                Save();

            Changed?.Invoke();
        }

        public static void SetChromaKeyAreaPriority(float value, bool save = true)
        {
            EnsureLoaded();
            value = Mathf.Clamp01(value);

            if (Mathf.Approximately(_chromaKeyAreaPriority, value))
                return;

            _chromaKeyAreaPriority = value;

            if (save)
                Save();

            Changed?.Invoke();
        }

        /// <summary>
        /// Ask for a 100/120 Hz display + app frame rate (Quest 3 supports
        /// 120; 100 only when systemDisplayFrequenciesAvailable lists it;
        /// otherwise closest available / highest below). No frame synthesis:
        /// smoother output requires the GPU to keep up. Battery, heat and
        /// FPS/STALE must be checked per scene; 3D converter cost unchanged.
        /// </summary>
        public static bool HighRefreshRate
        {
            get { EnsureLoaded(); return _refreshRateHz == 120; }
        }

        public static int RefreshRateHz
        {
            get { EnsureLoaded(); return _refreshRateHz; }
        }

        public static bool RefreshRate100
        {
            get { EnsureLoaded(); return _refreshRateHz == 100; }
        }

        public static bool RefreshRate120
        {
            get { EnsureLoaded(); return _refreshRateHz == 120; }
        }

        /// <summary>
        /// Eco: temporarily disable non-essential rendering, picture,
        /// transparency, ambient, reverb/EQ/spatial, night, diagnostics,
        /// crop scanning, passthrough, high refresh and
        /// reset neutral picture levels. Playback + controls stay. On
        /// disable restore everything Eco changed. Nothing Eco changes is
        /// persisted while Eco is on.
        /// </summary>
        public static bool EcoMode
        {
            get { EnsureLoaded(); return _ecoMode; }
        }

        public static void ToggleEco()
        {
            EnsureLoaded();

            if (!_ecoMode)
            {
                _ecoSnapshot = CaptureEcoSnapshot();
                _ecoMode = true;
                ApplyEcoSavings();
            }
            else
            {
                var snapshot = _ecoSnapshot;
                _ecoMode = false;
                _ecoSnapshot = null;

                if (snapshot != null)
                    RestoreEcoSnapshot(snapshot);

                Save();
            }

            ApplyRefreshRate();
            ApplyRuntimeQuality();
            Changed?.Invoke();
        }

        private static EcoSnapshot CaptureEcoSnapshot()
        {
            return new EcoSnapshot
            {
                AmbientEnabled = _ambientEnabled,
                ThreeDEnabled = _threeDEnabled,
                EdgeFadeEnabled = _edgeFadeEnabled,
                CurvatureLevel = _curvatureLevel,
                CropEnabled = _cropEnabled,
                CropAuto = _cropAuto,
                SpatialAudio = _spatialAudio,
                EqLow = _eqLow,
                EqMid = _eqMid,
                EqHigh = _eqHigh,
                ReverbMode = _reverbMode,
                ReverbMix = _reverbMix,
                ReverbSub = _reverbSub,
                ReverbBass = _reverbBass,
                ReverbHigh = _reverbHigh,
                GainBoost = _boost,
                Passthrough = _passthrough,
                VideoTransparency = _videoTransparency,
                TransparencyKeyColor = _transparencyKeyColor,
                TransparencyKeyHSV = _videoTransparencyKeyHSV,
                Sharpness = _sharpness,
                Saturation = _saturation,
                Contrast = _contrast,
                Gamma = _gamma,
                Deband = _deband,
                ColorIsolationWidth = _colorIsolationWidth,
                GlobalHue = _globalHue,
                ColorIsolationHue = _colorIsolationHue,
                ColorIsolationMix = _colorIsolationMix,
                TritoneMode = _tritoneMode,
                NightOn = _nightOn,
                Diagnostics = _diagnostics,
                ClockHud = _clockHud,
                FpsHud = _fpsHud,
                RefreshRateHz = _refreshRateHz,
                LowPower = _lowPower,
                RenderScaleOverride = RenderScaleOverride,
                HandVisual = (int)_handVisual
            };
        }

        private static void ApplyEcoSavings()
        {
            _ambientEnabled = false;
            _threeDEnabled = false;
            _edgeFadeEnabled = false;
            _curvatureLevel = 0;
            _cropEnabled = false;
            _cropAuto = false;
            _spatialAudio = false;
            _eqLow = 0f;
            _eqMid = 0f;
            _eqHigh = 0f;
            _reverbMode = 0;
            _reverbMix = 0f;
            _reverbSub = 0f;
            _reverbBass = 0f;
            _reverbHigh = 0f;
            _boost = 0f;
            _passthrough = false;
            _videoTransparency = false;
            _sharpness = 0f;
            _saturation = 1f;
            _contrast = 1f;
            _gamma = 1f;
            _deband = 0f;
            _colorIsolationWidth = 0.5f;
            _colorIsolationHue = 0f;
            _colorIsolationMix = 1f;
            _globalHue = 0f;
            _tritoneMode = 0;
            _nightOn = false;
            _diagnostics = false;
            _clockHud = true;
            _refreshRateHz = 0;
            _lowPower = true;
            RenderScaleOverride = 0f;
            _handVisual = HandVisualMode.Off;
        }

        private static void RestoreEcoSnapshot(EcoSnapshot snapshot)
        {
            _ambientEnabled = snapshot.AmbientEnabled;
            _threeDEnabled = snapshot.ThreeDEnabled;
            _edgeFadeEnabled = snapshot.EdgeFadeEnabled;
            _curvatureLevel = snapshot.CurvatureLevel;
            _cropEnabled = snapshot.CropEnabled;
            _cropAuto = snapshot.CropAuto;
            _spatialAudio = snapshot.SpatialAudio;
            _eqLow = snapshot.EqLow;
            _eqMid = snapshot.EqMid;
            _eqHigh = snapshot.EqHigh;
            _reverbMode = snapshot.ReverbMode;
            _reverbMix = snapshot.ReverbMix;
            _reverbSub = snapshot.ReverbSub;
            _reverbBass = snapshot.ReverbBass;
            _reverbHigh = snapshot.ReverbHigh;
            _boost = snapshot.GainBoost;
            _passthrough = snapshot.Passthrough;
            _videoTransparency = snapshot.VideoTransparency;
            _transparencyKeyColor = snapshot.TransparencyKeyColor;
            _videoTransparencyKeyHSV = snapshot.TransparencyKeyHSV;
            _sharpness = snapshot.Sharpness;
            _saturation = snapshot.Saturation;
            _contrast = snapshot.Contrast;
            _gamma = snapshot.Gamma;
            _deband = snapshot.Deband;
            _colorIsolationWidth = snapshot.ColorIsolationWidth;
            _globalHue = snapshot.GlobalHue;
            _colorIsolationHue = snapshot.ColorIsolationHue;
            _colorIsolationMix = snapshot.ColorIsolationMix;
            _tritoneMode = snapshot.TritoneMode;
            _nightOn = snapshot.NightOn;
            _diagnostics = snapshot.Diagnostics;
            _clockHud = snapshot.ClockHud;
            _fpsHud = snapshot.FpsHud;
            _refreshRateHz = snapshot.RefreshRateHz;
            _lowPower = snapshot.LowPower;
            RenderScaleOverride = snapshot.RenderScaleOverride;
            _handVisual = (HandVisualMode)snapshot.HandVisual;
        }

        public static void ToggleRefreshRate(int hz)
        {
            EnsureLoaded();
            int target = hz == 100 ? 100 : hz == 120 ? 120 : 0;
            _refreshRateHz = _refreshRateHz == target ? 0 : target;
            Save();
            ApplyRefreshRate();
            Changed?.Invoke();
        }

        public static void ToggleHighRefreshRate()
        {
            ToggleRefreshRate(120);
        }

        public static void ApplyRefreshRate()
        {
            EnsureLoaded();
            int preferred = _refreshRateHz > 0 ? _refreshRateHz : Profile.targetFrameRate;
            Application.targetFrameRate = preferred;
            SetDisplayFrequency(preferred);
            ApplyXrPerformanceHints();
        }

        private static bool _xrHintErrorLogged;

        /// <summary>
        /// XR runtime hints: keep CPU+GPU at SustainedHigh in both modes,
        /// and leave foveation Off (dynamic High caused UI aliasing).
        /// Under OpenXR MetaXRFoveationFeature needs a live session, so
        /// PlayerBootstrap re-applies this shortly after startup as well.
        /// </summary>
        public static void ApplyXrPerformanceHints()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                // SustainedHigh keeps the runtime scheduling stable in both
                // modes. Foveation is Off unless the user turns on the
                // experimental FFR 2x toggle: then fixed High (dynamic High
                // introduced UI edge aliasing; MetaXRFoveationFeature maps
                // HighTop to High, so High is the effective maximum).
                OVRManager.suggestedCpuPerfLevel = OVRManager.ProcessorPerformanceLevel.SustainedHigh;
                OVRManager.suggestedGpuPerfLevel = OVRManager.ProcessorPerformanceLevel.SustainedHigh;
                OVRManager.foveatedRenderingLevel = _foveationBoost
                    ? OVRManager.FoveatedRenderingLevel.High
                    : OVRManager.FoveatedRenderingLevel.Off;
                OVRManager.useDynamicFoveatedRendering = false;
            }
            catch (Exception ex)
            {
                if (!_xrHintErrorLogged)
                {
                    _xrHintErrorLogged = true;
                    Debug.LogWarning($"[KuruPlayer] XR performance hints unavailable: {ex.Message}");
                }
            }
#endif
        }

        private static void SetDisplayFrequency(int preferred)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                float target = preferred;

                var available = OVRPlugin.systemDisplayFrequenciesAvailable;

                if (available != null && available.Length > 0)
                {
                    bool hasPreferred = false;
                    float highestBelow = -1f;
                    float highest = -1f;

                    foreach (var f in available)
                    {
                        if (f <= 0f) continue;
                        if (Mathf.Approximately(f, preferred)) { hasPreferred = true; break; }
                        if (f < preferred && f > highestBelow) highestBelow = f;
                        if (f > highest) highest = f;
                    }

                    if (hasPreferred) target = preferred;
                    else if (highestBelow > 0f) target = highestBelow;
                    else if (highest > 0f) target = highest;
                }

                OVRPlugin.systemDisplayFrequency = target;
            }
            catch
            {
                // Not on a headset, or the platform refused; keep app rate.
            }
#endif
        }

        public static void CycleVrMode()
        {
            EnsureLoaded();
            _vrMode = (VrVideoMode)(((int)_vrMode + 1) % 9);

            if (_vrMode != VrVideoMode.Off)
                _threeDEnabled = false;

            Save();
            Changed?.Invoke();
        }

        public static void SetVrMode(VrVideoMode mode)
        {
            EnsureLoaded();
            mode = (VrVideoMode)Mathf.Clamp((int)mode, 0, 8);

            if (_vrMode == mode)
                return;

            var previous = _vrMode;
            _vrMode = mode;

            if (_vrMode != VrVideoMode.Off)
                _threeDEnabled = false;

            Debug.Log($"[KuruPlayer] VR mode {previous} -> {_vrMode}");
            Save();
            Changed?.Invoke();
        }

        /// <summary>
        /// Name-based auto detection. Files from VR cameras and encoders almost
        /// always carry 180/360 and the stereo layout in the name; explicit
        /// metadata in MKV/MP4 is not available from Unity's extractor, so the
        /// filename is the reliable cross-container source.
        /// </summary>
        /// <summary>
        /// Applies a VR layout hint that came from media-server metadata
        /// (Plex/Jellyfin/Emby Video3DFormat or a detected file name). Called
        /// after filename auto-detection so server metadata wins.
        /// </summary>
        public static void ApplyVrHint(string hint)
        {
            EnsureLoaded();
            if (!_vrAutoDetect || string.IsNullOrEmpty(hint))
                return;

            var value = hint.Trim().ToLowerInvariant();
            VrVideoMode target;
            if (value.Contains("mvc") || value.Contains("sbs") || value.Contains("side"))
            {
                // Keep a spherical SBS projection chosen from the file name
                // (e.g. "VR_SBS_180"): server metadata only knows side-by-side,
                // not the sphere. Generic clips get the flat stereo screen.
                if (_vrMode == VrVideoMode.Sbs180 || _vrMode == VrVideoMode.Sbs360)
                {
                    Debug.Log($"[KuruPlayer] VR media-server hint '{value}' keeps {VrModeName}");
                    return;
                }
                target = VrVideoMode.FlatSbs;
            }
            else if (value.Contains("ou") || value.Contains("tb") || value.Contains("tab") ||
                     value.Contains("top") || value.Contains("over"))
            {
                if (_vrMode == VrVideoMode.OverUnder180 || _vrMode == VrVideoMode.OverUnder360)
                {
                    Debug.Log($"[KuruPlayer] VR media-server hint '{value}' keeps {VrModeName}");
                    return;
                }
                target = VrVideoMode.FlatOverUnder;
            }
            else
            {
                return;
            }

            SetVrMode(target);
            Save();
            Debug.Log($"[KuruPlayer] VR media-server hint '{value}' -> {VrModeName}");
        }

        public static void AutoDetectVr(string path)
        {
            EnsureLoaded();

            if (!_vrAutoDetect || string.IsNullOrEmpty(path))
                return;

            var name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
            var hasSbs = TokenMatch(name, "sbs") || name.Contains("side-by-side") ||
                         name.Contains("side_by_side") || TokenMatch(name, "hsbs") ||
                         TokenMatch(name, "lr") || name.Contains("left-right");
            var hasOu = TokenMatch(name, "ou") || TokenMatch(name, "tb") ||
                        name.Contains("top-bottom") || name.Contains("top_bottom") ||
                        name.Contains("over-under") || name.Contains("over_under") ||
                        name.Contains("htab") || TokenMatch(name, "hou");
            var has180 = name.Contains("180");
            var has360 = name.Contains("360");
            var hasFisheye = name.Contains("fisheye") || name.Contains("fishye") ||
                             TokenMatch(name, "fish");
            var hasMono = name.Contains("mono");
            var vrWord = TokenMatch(name, "vr");
            var threeD = TokenMatch(name, "3d");
            // Generic "3d" / "vr" alone does not mean a dome: 3D Blu-ray
            // MVC and HTAB files are flat-screen stereo. Explicit
            // 180/360/fisheye (or VR together with a layout/3D token)
            // selects a sphere; stereo tokens without those select flat
            // SBS/OU.
            var hasStereo = hasSbs || hasOu;
            var sphereToken = has180 || has360 || hasFisheye ||
                              (vrWord && (hasStereo || hasMono || threeD));
            var hasVr = sphereToken || hasStereo;
            var sphere360 = has360;

            // Packed alpha files use a terminal _alpha / -alpha / .alpha
            // suffix (or "alphapacked"). An "alpha" token in the middle of a
            // name (for example "hevc_with_alpha_layer") describes a separate
            // HEVC alpha layer, not a packed SBS layout, and must not switch
            // the clip to 180 fisheye / packed transparency.
            var hasAlpha = name.EndsWith("alpha") ||
                           name.Contains("alphapacked") || name.Contains("packedalpha");
            var autoPacked = hasAlpha && !hasOu && !sphere360;

            if (autoPacked)
            {
                SetTransparencyKeyMode(TransparencyKeyAlphaPacked);
                SetVideoTransparency(true);
                SetPassthrough(true);
            }

            if (!hasVr)
            {
                if (autoPacked)
                {
                    // A packed Alpha file is stereo fisheye even when the
                    // filename only carries the _alpha suffix.
                    SetVrFisheye(true);
                    SetVrMode(VrVideoMode.Sbs180);
                    Save();
                    Debug.Log($"[KuruPlayer] Alpha-packed auto-detect '{Path.GetFileName(path)}' -> SBS 180 fisheye");
                }
                else if (_vrMode != VrVideoMode.Off)
                {
                    SetVrMode(VrVideoMode.Off);
                }

                return;
            }

            SetVrFisheye(hasFisheye || autoPacked);

            VrVideoMode target;

            if (autoPacked)
                target = sphere360 ? VrVideoMode.Sbs360 : VrVideoMode.Sbs180;
            else if (!sphereToken)
                target = hasSbs ? VrVideoMode.FlatSbs : VrVideoMode.FlatOverUnder;
            else if (hasSbs)
                target = sphere360 ? VrVideoMode.Sbs360 : VrVideoMode.Sbs180;
            else if (hasOu)
                target = sphere360 ? VrVideoMode.OverUnder360 : VrVideoMode.OverUnder180;
            else if (hasMono)
                target = sphere360 ? VrVideoMode.Mono360 : VrVideoMode.Mono180;
            else
                target = sphere360 ? VrVideoMode.Mono360 : VrVideoMode.Mono180;

            SetVrMode(target);
            Save();
            Debug.Log($"[KuruPlayer] VR auto-detect '{Path.GetFileName(path)}' -> {VrModeName}");
        }

        /// <summary>
        /// Frame-shape fallback for 3D files whose name has no SBS/OU/3D tag.
        /// A full top-bottom frame is tall (about 0.89 for 16:9 per-eye
        /// frames) and a full side-by-side frame is ultra-wide (about 3.56).
        /// Half layouts keep the normal frame aspect and are left to the name.
        /// </summary>
        public static bool AutoDetectStereoLayout(int width, int height)
        {
            EnsureLoaded();
            if (!_vrAutoDetect || _vrMode != VrVideoMode.Off || width <= 0 || height <= 0)
                return false;

            var aspect = (float)width / height;
            VrVideoMode target;
            if (aspect >= 3.0f)
                target = VrVideoMode.FlatSbs;
            else if (width >= 1280 && aspect <= 0.97f && aspect >= 0.65f)
                target = VrVideoMode.FlatOverUnder;
            else
                return false;

            SetVrMode(target);
            Save();
            Debug.Log($"[KuruPlayer] stereo layout auto-detect {width}x{height} " +
                      $"(aspect {aspect:F2}) -> {VrModeName}");
            return true;
        }

        /// <summary>0..1, applied as a five-tap unsharp mask in the screen shader.</summary>
        public static float Sharpness
        {
            get { EnsureLoaded(); return _sharpness; }
        }

        /// <summary>
        /// Sharpening strength handed to the shaders. The slider keeps its
        /// 0..1 range, but the old maximum now sits at the middle of the
        /// travel: 50% on the slider equals the old 100%, and the upper half
        /// keeps adding strength up to twice the old maximum. Safe to exceed
        /// 1 here - the shader property only uses Range() for the inspector.
        /// </summary>
        public static float SharpnessStrength
        {
            get { EnsureLoaded(); return _sharpness * 2f; }
        }

        public static float Saturation
        {
            get { EnsureLoaded(); return _saturation; }
        }

        public static float Contrast
        {
            get { EnsureLoaded(); return _contrast; }
        }

        public static float Gamma
        {
            get { EnsureLoaded(); return _gamma; }
        }

        /// <summary>0 = off, 1 = subtle dithering that breaks 8-bit banding.</summary>
        public static float Deband
        {
            get { EnsureLoaded(); return _deband; }
        }

        /// <summary>0..1 width of the Сolor Isolation hue band (color coverage).</summary>
        public static float ColorIsolationWidth
        {
            get { EnsureLoaded(); return _colorIsolationWidth; }
        }

        /// <summary>
        /// 0 = Сolor Isolation off, otherwise a fraction along the hue ring picking
        /// the one colour the effect keeps; everything else is cut to mono.
        /// </summary>
        public static float ColorIsolationHue
        {
            get { EnsureLoaded(); return _colorIsolationHue; }
        }

        public static bool ColorIsolationEnabled => _colorIsolationHue > 0.0001f;

        /// <summary>0 = off, otherwise a hue rotation applied after every filter.</summary>
        public static float GlobalHue
        {
            get { EnsureLoaded(); return _globalHue; }
        }

        /// <summary>
        /// 0 = original frame, 1 = full Сolor Isolation. Blends the filtered result
        /// over the untouched source so the effect can be dialled back.
        /// </summary>
        public static float ColorIsolationMix
        {
            get { EnsureLoaded(); return _colorIsolationMix; }
        }

        /// <summary>0 = off, 1..3 = Tritone preset (shadows/mid/highlights).</summary>
        public static int TritoneMode
        {
            get { EnsureLoaded(); return _tritoneMode; }
        }

        // ---------------------------------------------------------------
        // Night filter. One shader pass, no extra render targets: darkening,
        // a cool tint, a head-attached flashlight cone and three optional
        // looks (Neon edges / IR / HDR imitation). All values are cheap
        // per-pixel maths, so the cost stays within the video shader.
        // ---------------------------------------------------------------

        public static bool NightFilterEnabled
        {
            get { EnsureLoaded(); return _nightOn; }
        }

        /// <summary>Self-contained flashlight cone inside the Night filter.</summary>
        public static bool NightFlashlightEnabled
        {
            get { EnsureLoaded(); return _nightFlashlight; }
        }

        /// <summary>Depth-aware flashlight: needs the depth pipeline even with 3D off.</summary>
        public static bool NightFlashlightDepthEnabled
        {
            get { EnsureLoaded(); return _nightFlashDepth; }
        }

        /// <summary>True only when the depth map is actually needed by the flashlight.</summary>
        public static bool NightFlashDepthRequested
        {
            get
            {
                EnsureLoaded();
                return _nightOn && _nightFlashlight && _nightFlashDepth;
            }
        }

        public static float NightDarken
        {
            get { EnsureLoaded(); return _nightDarken; }
        }

        public static float NightTint
        {
            get { EnsureLoaded(); return _nightTint; }
        }

        public static float NightBrightness
        {
            get { EnsureLoaded(); return _nightBrightness; }
        }

        public static float NightBeam
        {
            get { EnsureLoaded(); return _nightBeam; }
        }

        /// <summary>How far the head-attached flashlight source sits below the eye, in metres.</summary>
        public static float NightFlashHeight
        {
            get { EnsureLoaded(); return _nightFlashHeight; }
        }

        /// <summary>0 = flashlight follows the head, 1 = follows the right controller aim ray.</summary>
        public static int NightFlashSource
        {
            get { EnsureLoaded(); return _nightFlashSource; }
        }

        public static string NightFlashSourceName =>
            _nightFlashSource == 1 ? "Controller" : "Head";

        public static int NightStyle
        {
            get { EnsureLoaded(); return _nightStyle; }
        }

        /// <summary>Style bitmask: Neon=1, IR=2, HDR=4; styles combine.</summary>
        public const int NightStyleNeon = 1;
        public const int NightStyleIr = 2;
        public const int NightStyleHdr = 4;

        public static string NightStyleName
        {
            get
            {
                EnsureLoaded();

                var names = new List<string>();

                if ((_nightStyle & NightStyleNeon) != 0)
                    names.Add("Neon");
                if ((_nightStyle & NightStyleIr) != 0)
                    names.Add("IR");
                if ((_nightStyle & NightStyleHdr) != 0)
                    names.Add("HDR");

                return names.Count == 0 ? "None" : string.Join(" + ", names);
            }
        }

        public static float NightMix
        {
            get { EnsureLoaded(); return _nightMix; }
        }

        public static float NightGlow
        {
            get { EnsureLoaded(); return _nightGlow; }
        }

        public static float NightNeonFillHue
        {
            get { EnsureLoaded(); return _nightNeonFillHue; }
        }

        public static float NightNeonLineHue
        {
            get { EnsureLoaded(); return _nightNeonLineHue; }
        }

        public static float NightIrHue
        {
            get { EnsureLoaded(); return _nightIrHue; }
        }

        public static float NightIrContrast
        {
            get { EnsureLoaded(); return _nightIrContrast; }
        }

        public static void SetNightFlashSource(int source)
        {
            EnsureLoaded();
            _nightFlashSource = Mathf.Clamp(source, 0, 1);
            Save();
            Changed?.Invoke();
        }

        public static void ToggleNightFlashSource()
        {
            EnsureLoaded();
            _nightFlashSource = _nightFlashSource == 0 ? 1 : 0;
            Save();
            Changed?.Invoke();
        }

        public static void ToggleNightFilter()
        {
            EnsureLoaded();
            _nightOn = !_nightOn;
            Save();
            Changed?.Invoke();
        }

        public static void SetNightFlashlight(bool on)
        {
            EnsureLoaded();
            if (_nightFlashlight == on)
                return;
            _nightFlashlight = on;
            Save();
            Changed?.Invoke();
        }

        public static void ToggleNightFlashlight()
        {
            SetNightFlashlight(!NightFlashlightEnabled);
        }

        public static void SetNightFlashDepth(bool on)
        {
            EnsureLoaded();
            if (_nightFlashDepth == on)
                return;
            _nightFlashDepth = on;
            Save();
            Changed?.Invoke();
        }

        public static void ToggleNightFlashDepth()
        {
            SetNightFlashDepth(!NightFlashlightDepthEnabled);
        }

        public static void SetNightDarken(float value, bool persist = true)
        {
            EnsureLoaded();
            _nightDarken = Mathf.Clamp(value, 0f, 1f);

            if (persist)
                CommitNight();
        }

        public static void SetNightTint(float value, bool persist = true)
        {
            EnsureLoaded();
            _nightTint = Mathf.Clamp01(value);

            if (persist)
                CommitNight();
        }

        public static void SetNightBrightness(float value, bool persist = true)
        {
            EnsureLoaded();
            _nightBrightness = Mathf.Clamp(value, 0.2f, 2f);

            if (persist)
                CommitNight();
        }

        public static void SetNightBeam(float value, bool persist = true)
        {
            EnsureLoaded();
            _nightBeam = Mathf.Clamp01(value);

            if (persist)
                CommitNight();
        }

        public static void SetNightFlashHeight(float value, bool persist = true)
        {
            EnsureLoaded();
            _nightFlashHeight = Mathf.Clamp(value, 0f, 1f);

            if (persist)
                CommitNight();
        }

        public static void SetNightMix(float value, bool persist = true)
        {
            EnsureLoaded();
            _nightMix = Mathf.Clamp01(value);

            if (persist)
                CommitNight();
        }

        public static void SetNightGlow(float value, bool persist = true)
        {
            EnsureLoaded();
            _nightGlow = Mathf.Clamp01(value);

            if (persist)
                CommitNight();
        }

        // Frame orientation + Kaleidoscope share picture output; orientation is
        // applied before Kaleidoscope. All three persist per user.
        public static bool FlipHorizontal
        {
            get { EnsureLoaded(); return _flipHorizontal; }
        }

        public static bool FlipVertical
        {
            get { EnsureLoaded(); return _flipVertical; }
        }

        public static int Rotate90Cw
        {
            get { EnsureLoaded(); return _rotate90Cw; }
        }

        public static void ToggleFlipHorizontal()
        {
            EnsureLoaded(); _flipHorizontal = !_flipHorizontal; Save(); Changed?.Invoke();
        }

        public static void ToggleFlipVertical()
        {
            EnsureLoaded(); _flipVertical = !_flipVertical; Save(); Changed?.Invoke();
        }

        public static void Rotate90Clockwise()
        {
            EnsureLoaded(); _rotate90Cw = (_rotate90Cw + 1) % 4; Save(); Changed?.Invoke();
        }

        public static void SetNightNeonFillHue(float value, bool persist = true)
        {
            EnsureLoaded();
            _nightNeonFillHue = Mathf.Clamp01(value);

            if (persist)
                CommitNight();
        }

        public static void SetNightNeonLineHue(float value, bool persist = true)
        {
            EnsureLoaded();
            _nightNeonLineHue = Mathf.Clamp01(value);

            if (persist)
                CommitNight();
        }

        public static void SetNightIrHue(float value, bool persist = true)
        {
            EnsureLoaded();
            _nightIrHue = Mathf.Clamp01(value);

            if (persist)
                CommitNight();
        }

        public static void SetNightIrContrast(float value, bool persist = true)
        {
            EnsureLoaded();
            _nightIrContrast = Mathf.Clamp01(value);

            if (persist)
                CommitNight();
        }

        public static void SetNightStyle(int style)
        {
            EnsureLoaded();
            _nightStyle = Mathf.Clamp(style, 0, 7);
            Save();
            Changed?.Invoke();
        }

        public static void ToggleNightStyle(int flag)
        {
            EnsureLoaded();
            _nightStyle = Mathf.Clamp(_nightStyle ^ flag, 0, 7);
            Save();
            Changed?.Invoke();
        }

        public static void CycleNightStyle()
        {
            EnsureLoaded();
            _nightStyle = (_nightStyle + 1) % 8;
            Save();
            Changed?.Invoke();
        }

        public static void FlushNight()
        {
            EnsureLoaded();
            CommitNight();
        }

        private static void CommitNight()
        {
            Save();
            Changed?.Invoke();
        }

        /// <summary>
        /// Slider setters. persist:false updates the live value only, so a
        /// fader drag does not rebuild PlayerPrefs on every frame; the panel
        /// calls <see cref="FlushPicture"/> once the trigger is released.
        /// </summary>
        public static void SetSharpness(float value, bool persist = true)
        {
            EnsureLoaded();
            _sharpness = Mathf.Clamp01(value);

            if (persist)
                CommitPicture();
        }

        public static void SetSaturation(float value, bool persist = true)
        {
            EnsureLoaded();
            _saturation = Mathf.Clamp(value, 0.5f, 1.5f);

            if (persist)
                CommitPicture();
        }

        public static void SetContrast(float value, bool persist = true)
        {
            EnsureLoaded();
            _contrast = Mathf.Clamp(value, 0.5f, 1.5f);

            if (persist)
                CommitPicture();
        }

        public static void SetGamma(float value, bool persist = true)
        {
            EnsureLoaded();
            _gamma = Mathf.Clamp(value, 0.5f, 1.5f);

            if (persist)
                CommitPicture();
        }

        /// <summary>0..1 Сolor Isolation hue band width (color coverage).</summary>
        public static void SetColorIsolationWidth(float value, bool persist = true)
        {
            EnsureLoaded();
            _colorIsolationWidth = Mathf.Clamp01(value);

            if (persist)
                CommitPicture();
        }

        /// <summary>0 = off; higher values rotate the fully graded picture.</summary>
        public static void SetGlobalHue(float value, bool persist = true)
        {
            EnsureLoaded();
            _globalHue = Mathf.Clamp01(value);

            if (persist)
                CommitPicture();
        }

        /// <summary>
        /// 0 = Сolor Isolation off. Any value above 0 picks the kept hue around the
        /// ring, so the fader also acts as its own auto-off position.
        /// </summary>
        public static void SetColorIsolationHue(float value, bool persist = true)
        {
            EnsureLoaded();
            _colorIsolationHue = Mathf.Clamp01(value);

            if (persist)
                CommitPicture();
        }

        /// <summary>0 = original frame, 1 = full Сolor Isolation filter.</summary>
        public static void SetColorIsolationMix(float value, bool persist = true)
        {
            EnsureLoaded();
            _colorIsolationMix = Mathf.Clamp01(value);

            if (persist)
                CommitPicture();
        }

        public static void CycleTritone()
        {
            EnsureLoaded();
            _tritoneMode = (_tritoneMode + 1) % 4;

            if (_tritoneMode < 0)
                _tritoneMode = 0;

            CommitPicture();
        }

        public static void FlushPicture()
        {
            EnsureLoaded();
            CommitPicture();
        }

        private static void CommitPicture()
        {
            Save();
            Changed?.Invoke();
        }

        public static void CycleSharpness()
        {
            EnsureLoaded();
            _sharpness = _sharpness < 0.08f ? 0.25f
                : _sharpness < 0.33f ? 0.5f
                : _sharpness < 0.58f ? 0.75f
                : 0f;
            Save();
            Changed?.Invoke();
        }

        public static void CycleSaturation()
        {
            EnsureLoaded();
            _saturation = _saturation < 0.9f ? 1f
                : _saturation < 1.08f ? 1.15f
                : _saturation < 1.24f ? 1.3f
                : 0.8f;
            Save();
            Changed?.Invoke();
        }

        public static void CycleContrast()
        {
            EnsureLoaded();
            _contrast = _contrast < 0.96f ? 1f
                : _contrast < 1.06f ? 1.1f
                : _contrast < 1.16f ? 1.2f
                : 0.9f;
            Save();
            Changed?.Invoke();
        }

        public static void CycleGamma()
        {
            EnsureLoaded();
            _gamma = _gamma < 0.96f ? 1f
                : _gamma < 1.06f ? 1.1f
                : _gamma < 1.16f ? 1.2f
                : 0.9f;
            Save();
            Changed?.Invoke();
        }

        public static void CycleDeband()
        {
            EnsureLoaded();
            _deband = _deband < 0.25f ? 0.5f : _deband < 0.75f ? 1f : 0f;
            Save();
            Changed?.Invoke();
        }

        public static void ResetPicture()
        {
            EnsureLoaded();
            _sharpness = 1f;
            _saturation = 1f;
            _contrast = 1f;
            _gamma = 1f;
            _deband = 0f;
            _colorIsolationWidth = 0.5f;
            _colorIsolationHue = 0f;
            _colorIsolationMix = 1f;
            _globalHue = 0f;
            _tritoneMode = 0;
            _nightGlow = 0f;      // Kaleidoscope in Visuals
            _flipHorizontal = false;
            _flipVertical = false;
            _rotate90Cw = 0;
            Save();
            Changed?.Invoke();
        }

        /// <summary>
        /// Ambient off / low power combined convenience. It lowers XR render
        /// scale and removes unnecessary work but never reduces the depth
        /// schedule - 3D correctness is kept; the user can additionally toggle
        /// ambient off.
        /// </summary>
        public static bool LowPowerMode
        {
            get { EnsureLoaded(); return _lowPower; }
        }

        /// <summary>
        /// Native XR eye scale when no UI supersampling is applied.
        /// </summary>
        public const float NativeRenderScale = 1.0f;

        /// <summary>UI supersampling factor when the interface is visible.</summary>
        public const float SupersampleScale = 1.5f;

        /// <summary>UI supersampling factor when the interface is visible and 3D is on.</summary>
        public const float ThreeDUiScale = 1.5f;

        /// <summary>
        /// Keep the same supersampling whether the interface is visible or
        /// hidden. Hiding the UI must not drop the eye buffer from 1.5 to
        /// native 1.0: that made the media picture visibly softer the moment
        /// the interface disappeared.
        /// </summary>
        public const bool UiOnlySupersampling = false;

        /// <summary>Whether the menu/overlay interface is on screen (diagnostics only).</summary>
        public static bool InterfaceVisible { get; private set; }

        /// <summary>
        /// True when the UI is rendered through its own supersampled render
        /// target; the eye buffer can then stay at native render scale.
        /// </summary>
        public static bool UiOffscreenActive { get; set; }

        /// <summary>adb A/B override for anti-aliasing tests; 0 keeps the default.</summary>
        public static float RenderScaleOverride { get; set; }

        /// <summary>adb A/B override for multisampling; -1 keeps the default.</summary>
        public static int MsaaOverride { get; set; } = -1;

        public static void ToggleLowPower()
        {
            EnsureLoaded();
            _lowPower = !_lowPower;
            Save();
            Changed?.Invoke();
        }

        /// <summary>
        /// Restores the depth panel's Low power and Deband rows to their
        /// fresh-install values (both off); called by ResetDepth.
        /// </summary>
        public static void ResetDepthOptions()
        {
            EnsureLoaded();
            _lowPower = false;
            _deband = 0f;
            Save();
            Changed?.Invoke();
        }

        public static bool DiagnosticsVisible
        {
            get { EnsureLoaded(); return _diagnostics; }
        }

        public static void ToggleDiagnostics()
        {
            EnsureLoaded();
            _diagnostics = !_diagnostics;
            Save();
            Changed?.Invoke();
        }

        /// <summary>Last file that was actually watched, for the Continue row.</summary>
        public static string LastWatchedPath
        {
            get { EnsureLoaded(); return _lastWatched; }
        }

        /// <summary>
        /// True when a lower-cased token appears as its own segment in a file
        /// name (split on - _ . space [ ] ( ) { }), not as a substring.
        /// "Around" must not read as over-under "ou".
        /// </summary>
        public static bool TokenMatch(string haystack, string token)
        {
            if (string.IsNullOrEmpty(haystack) || string.IsNullOrEmpty(token))
                return false;

            var start = -1;

            for (var i = 0; i <= haystack.Length; i++)
            {
                var inside = i < haystack.Length && IsTokenChar(haystack[i]);

                if (inside && start < 0)
                    start = i;
                else if (!inside && start >= 0)
                {
                    var length = i - start;

                    if (length == token.Length &&
                        string.Compare(haystack, start, token, 0, token.Length,
                            StringComparison.Ordinal) == 0)
                        return true;

                    start = -1;
                }
            }

            return false;
        }

        private static bool IsTokenChar(char c) =>
            (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');

        private static string ProgressKey(string path)
        {
            // Stable FNV-1a hash; PlayerPrefs keys are global and a full path
            // would be awkward to escape on every save.
            ulong hash = 1469598103934665603UL;

            foreach (var c in path)
            {
                hash ^= c;
                hash *= 1099511628211UL;
            }

            return ProgressPrefix + hash.ToString("x16");
        }

        /// <summary>
        /// Progress entries are "seconds|duration|generation|path". Older builds
        /// wrote "seconds|duration|path" without a generation; those count as
        /// generation 0. Clearing resume positions bumps the generation so every
        /// stored entry from before the reset is ignored at once (PlayerPrefs
        /// cannot enumerate its keys).
        /// </summary>
        private static bool TryParseProgress(string raw, out double seconds, out double duration)
        {
            seconds = 0.0;
            duration = 0.0;
            if (string.IsNullOrEmpty(raw))
                return false;

            var parts = raw.Split('|');
            if (parts.Length < 2 ||
                !double.TryParse(parts[0], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out seconds) ||
                !double.TryParse(parts[1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out duration))
                return false;

            var storedGeneration = 0;
            if (parts.Length >= 4 &&
                !int.TryParse(parts[2], System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out storedGeneration))
                return false;

            return storedGeneration == _resumeGeneration;
        }

        public static double GetProgressSeconds(string path)
        {
            EnsureLoaded();

            if (string.IsNullOrEmpty(path))
                return 0.0;

            if (_progress.TryGetValue(path, out var cached))
                return cached;

            var raw = PlayerPrefs.GetString(ProgressKey(path), string.Empty);

            if (TryParseProgress(raw, out var seconds, out var duration))
            {
                // Guard against stale PlayerPrefs after the file was replaced.
                if (seconds > 0 && duration > 0)
                {
                    _progress[path] = seconds;
                    return seconds;
                }
            }

            return 0.0;
        }

        public static double GetProgressDuration(string path)
        {
            EnsureLoaded();

            if (string.IsNullOrEmpty(path))
                return 0.0;

            var raw = PlayerPrefs.GetString(ProgressKey(path), string.Empty);
            return TryParseProgress(raw, out _, out var duration) && duration > 0.0 ? duration : 0.0;
        }

        public static void SetProgress(string path, double seconds, double duration, bool flush = true,
            string lastWatched = null, string legacyPath = null)
        {
            EnsureLoaded();

            if (string.IsNullOrEmpty(path) || duration < 1.0)
                return;

            if (seconds < 20.0 || seconds > duration - 20.0)
            {
                ClearProgress(path, legacyPath);
                return;
            }

            _progress[path] = seconds;

            // "Continue" keeps the full local path when the file exists, so
            // local playback resumes from any folder; remote sources store
            // the source-independent name + size key instead.
            var watched = !string.IsNullOrEmpty(lastWatched) ? lastWatched : path;
            _lastWatched = watched;

            PlayerPrefs.SetString(ProgressKey(path),
                seconds.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "|" +
                duration.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "|" +
                _resumeGeneration.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + path);
            PlayerPrefs.SetString(LastWatchedKey, watched);

            // One-time migration cleanup: the old full-path entry is
            // superseded by the name + size key and must not go stale.
            if (!string.IsNullOrEmpty(legacyPath) &&
                !string.Equals(legacyPath, path, StringComparison.Ordinal))
            {
                _progress.Remove(legacyPath);
                PlayerPrefs.DeleteKey(ProgressKey(legacyPath));
            }

            // Periodic autosaves stay in memory; a pause/exit flushes them.
            // PlayerPrefs.Save() writes to disk synchronously, so calling it
            // every few seconds during playback was itself a stutter source.
            if (flush)
                PlayerPrefs.Save();
        }

        public static void ClearProgress(string path, string legacyPath = null)
        {
            EnsureLoaded();

            if (string.IsNullOrEmpty(path) && string.IsNullOrEmpty(legacyPath))
                return;

            if (!string.IsNullOrEmpty(path))
            {
                _progress.Remove(path);
                PlayerPrefs.DeleteKey(ProgressKey(path));
            }

            if (!string.IsNullOrEmpty(legacyPath) &&
                !string.Equals(legacyPath, path, StringComparison.Ordinal))
            {
                _progress.Remove(legacyPath);
                PlayerPrefs.DeleteKey(ProgressKey(legacyPath));
            }

            if (LastWatchedMatches(path) || LastWatchedMatches(legacyPath))
            {
                _lastWatched = string.Empty;
                PlayerPrefs.DeleteKey(LastWatchedKey);
            }

            PlayerPrefs.Save();
        }

        private static bool LastWatchedMatches(string candidate)
        {
            if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(_lastWatched))
                return false;

            if (string.Equals(_lastWatched, candidate, StringComparison.Ordinal))
                return true;

            // Local "Continue" entries keep the full path while progress is
            // keyed by name + size.
            try
            {
                return File.Exists(_lastWatched) &&
                       string.Equals(ProgressKeyFor(_lastWatched, 0), candidate,
                           StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Source-independent resume key: normalized file name plus byte size.
        /// The same file played from local storage, SMB, WebDAV, a URL or a
        /// media server maps to the same key, so playback continues across
        /// sources. Size 0 means "unknown" and falls back to a name-only key.
        /// </summary>
        public static string ProgressKeyFor(string nameOrPath, long sizeBytes)
        {
            var name = ProgressFileName(nameOrPath);
            if (string.IsNullOrEmpty(name))
                return "";

            if (sizeBytes <= 0 && !string.IsNullOrEmpty(nameOrPath))
            {
                try
                {
                    if (File.Exists(nameOrPath))
                        sizeBytes = new FileInfo(nameOrPath).Length;
                }
                catch { }
            }

            return name + "|" + (sizeBytes > 0
                ? sizeBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : "0");
        }

        private static string ProgressFileName(string nameOrPath)
        {
            var value = (nameOrPath ?? "").Trim();
            if (value.Length == 0)
                return "";

            // Loopback proxy URLs carry the original name in ?fn=...; prefer
            // it over the random proxy token.
            var q = value.IndexOf('?');
            if (q >= 0)
            {
                var query = value.Substring(q + 1);
                var hash = query.IndexOf('#');
                if (hash >= 0) query = query.Substring(0, hash);
                foreach (var part in query.Split('&'))
                {
                    if (part.StartsWith("fn=", StringComparison.OrdinalIgnoreCase))
                    {
                        var hinted = part.Substring(3);
                        try { hinted = Uri.UnescapeDataString(hinted.Replace('+', ' ')); } catch { }
                        if (!string.IsNullOrEmpty(hinted))
                        {
                            value = hinted;
                            break;
                        }
                    }
                }
            }

            var cut = value.IndexOfAny(new[] { '?', '#' });
            if (cut >= 0)
                value = value.Substring(0, cut);

            value = value.Replace('\\', '/');
            var slash = value.LastIndexOf('/');
            if (slash >= 0)
                value = value.Substring(slash + 1);

            try { value = Uri.UnescapeDataString(value); } catch { }
            return value.Trim().ToLowerInvariant();
        }

        private static bool TryResumeByKey(string key, out double seconds)
        {
            seconds = 0.0;
            if (string.IsNullOrEmpty(key))
                return false;

            var duration = GetProgressDuration(key);
            var position = GetProgressSeconds(key);

            if (duration < 600.0 || position < 30.0 || position > duration - 60.0)
                return false;

            seconds = position;
            return true;
        }

        /// <summary>
        /// Looks up a resume position by file name + size (any source). Local
        /// files also fall back to the legacy full-path key written by older
        /// builds.
        /// </summary>
        public static bool TryGetResumeFor(string nameOrPath, long sizeBytes, out double seconds)
        {
            seconds = 0.0;
            if (string.IsNullOrEmpty(nameOrPath))
                return false;

            var key = ProgressKeyFor(nameOrPath, sizeBytes);
            if (!string.IsNullOrEmpty(key) && TryResumeByKey(key, out seconds))
                return true;

            if (File.Exists(nameOrPath) && TryResumeByKey(nameOrPath, out seconds))
                return true;

            seconds = 0.0;
            return false;
        }

        /// <summary>True when a file is long enough to offer "Continue watching".</summary>
        public static bool TryGetResume(string path, out double seconds)
        {
            seconds = 0.0;

            if (string.IsNullOrEmpty(path))
                return false;

            if (File.Exists(path))
            {
                long size = 0;
                try { size = new FileInfo(path).Length; } catch { }
                if (TryResumeByKey(ProgressKeyFor(path, size), out seconds))
                    return true;
            }

            return TryResumeByKey(path, out seconds);
        }

        /// <summary>Position of the control panel, saved when it is grabbed.</summary>
        public static bool HasUiPanelPosition =>
            !float.IsNaN(_uiPanelX) && !float.IsNaN(_uiPanelY) && !float.IsNaN(_uiPanelZ);

        public static Vector3 UiPanelPosition => new Vector3(_uiPanelX, _uiPanelY, _uiPanelZ);

        public static void SetUiPanelPosition(Vector3 position)
        {
            EnsureLoaded();
            _uiPanelX = position.x;
            _uiPanelY = position.y;
            _uiPanelZ = position.z;
            PlayerPrefs.SetFloat(UiPanelXKey, _uiPanelX);
            PlayerPrefs.SetFloat(UiPanelYKey, _uiPanelY);
            PlayerPrefs.SetFloat(UiPanelZKey, _uiPanelZ);
            PlayerPrefs.Save();
        }

        /// <summary>Last position of the draggable text viewer window.</summary>
        public static bool HasTextViewerPosition =>
            !float.IsNaN(_textViewerX) && !float.IsNaN(_textViewerY) && !float.IsNaN(_textViewerZ);

        public static Vector3 TextViewerPosition => new Vector3(_textViewerX, _textViewerY, _textViewerZ);

        public static void SetTextViewerPosition(Vector3 position)
        {
            EnsureLoaded();
            _textViewerX = position.x;
            _textViewerY = position.y;
            _textViewerZ = position.z;
            PlayerPrefs.SetFloat(TextViewerXKey, _textViewerX);
            PlayerPrefs.SetFloat(TextViewerYKey, _textViewerY);
            PlayerPrefs.SetFloat(TextViewerZKey, _textViewerZ);
            PlayerPrefs.Save();
        }

        /// <summary>Path/name of a recently opened text file (slot order = most recent first).</summary>
        [Serializable]
        public sealed class RecentTextFileEntry
        {
            public string Path;
            public string Name;
        }

        private const string RecentTextFilesKey = "kuruplayer.recenttextfiles";
        private const int RecentTextFilesMax = 3;

        public static List<RecentTextFileEntry> LoadRecentTextFiles()
        {
            var list = new List<RecentTextFileEntry>();
            var saved = PlayerPrefs.GetString(RecentTextFilesKey, "");
            if (saved.Length == 0)
                return list;

            foreach (var raw in saved.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0)
                    continue;

                RecentTextFileEntry entry = null;
                try { entry = JsonUtility.FromJson<RecentTextFileEntry>(line); }
                catch { entry = null; }
                if (entry == null || string.IsNullOrEmpty(entry.Path))
                    continue;

                list.Add(new RecentTextFileEntry
                {
                    Path = entry.Path,
                    Name = string.IsNullOrEmpty(entry.Name) ? "" : entry.Name
                });
                if (list.Count >= RecentTextFilesMax)
                    break;
            }

            return list;
        }

        public static void AddRecentTextFile(string path, string name)
        {
            if (string.IsNullOrEmpty(path))
                return;

            var list = LoadRecentTextFiles();
            for (var i = list.Count - 1; i >= 0; i--)
            {
                if (string.Equals(list[i].Path, path, StringComparison.OrdinalIgnoreCase))
                    list.RemoveAt(i);
            }

            list.Insert(0, new RecentTextFileEntry { Path = path, Name = name ?? "" });
            while (list.Count > RecentTextFilesMax)
                list.RemoveAt(list.Count - 1);

            var lines = new List<string>();
            foreach (var entry in list)
                lines.Add(JsonUtility.ToJson(entry));

            PlayerPrefs.SetString(RecentTextFilesKey, string.Join("\n", lines.ToArray()));
            PlayerPrefs.Save();
        }

        public sealed class RecentFolderEntry
        {
            public string Path;
            public string Name;
        }

        private const string RecentFoldersKey = "kuruplayer.recentfolders";
        // Keep one extra so the three buttons still show three previous
        // folders after the current folder is filtered out.
        private const int RecentFoldersStored = 4;

        public static List<RecentFolderEntry> LoadRecentFolders()
        {
            var list = new List<RecentFolderEntry>();
            var saved = PlayerPrefs.GetString(RecentFoldersKey, "");
            if (saved.Length == 0)
                return list;

            foreach (var raw in saved.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0)
                    continue;
                RecentFolderEntry entry = null;
                try { entry = JsonUtility.FromJson<RecentFolderEntry>(line); }
                catch { entry = null; }
                if (entry == null || string.IsNullOrEmpty(entry.Path))
                    continue;
                list.Add(new RecentFolderEntry
                {
                    Path = entry.Path,
                    Name = string.IsNullOrEmpty(entry.Name) ? "" : entry.Name
                });
                if (list.Count >= RecentFoldersStored)
                    break;
            }
            return list;
        }

        public static void AddRecentFolder(string path, string name)
        {
            if (string.IsNullOrEmpty(path))
                return;

            var list = LoadRecentFolders();
            for (var i = list.Count - 1; i >= 0; i--)
            {
                if (string.Equals(list[i].Path, path, StringComparison.OrdinalIgnoreCase))
                    list.RemoveAt(i);
            }
            list.Insert(0, new RecentFolderEntry { Path = path, Name = name ?? "" });
            while (list.Count > RecentFoldersStored)
                list.RemoveAt(list.Count - 1);

            var lines = new List<string>();
            foreach (var entry in list)
                lines.Add(JsonUtility.ToJson(entry));
            PlayerPrefs.SetString(RecentFoldersKey, string.Join("\n", lines.ToArray()));
            PlayerPrefs.Save();
        }

        public static float AmbientIntensity
        {
            get
            {
                EnsureLoaded();
                return _ambientIntensity;
            }
        }

        /// <summary>
        /// Resets every player setting to the same values a fresh install starts
        /// with (Quality Performance, 3D off, Depth mode preset Hybrid, flat
        /// projection, default picture/audio/visualizer/night values, panel and
        /// text-window positions). Playback history, resume positions and
        /// credentials are cleared by their own reset categories.
        /// </summary>
        public static void ResetSettingsToDefaults()
        {
            EnsureLoaded();
            _ecoMode = false;
            _ecoSnapshot = null;

            _quality = QualityPreset.Performance;
            _projection = ProjectionMode.Flat;
            _ambientEnabled = true;
            _threeDEnabled = false;
            _ambientIntensity = 0.85f;
            _edgeFadeEnabled = true;
            _edgeFadeLevel = 0;
            _spatialAudio = false;
            _eqLow = 0f;
            _eqMid = 0f;
            _eqHigh = 0f;
            _reverbMode = 0;
            _reverbMix = 0.35f;
            _reverbSub = 0f;
            _reverbBass = 0f;
            _reverbHigh = 0f;
            _ipd = 64f;
            _volume = 1f;
            _boost = 0f;
            _loopEnabled = false;
            _autoNextEnabled = false;
            _convergence = 0.5f;
            _overscan = 0.99f;
            _occlusionAware = true;
            _clockHud = true;
            _fpsHud = true;
            _renderScaleManual = DefaultRenderScale;
            // Every player start begins in Auto mode.
            _renderScaleAuto = true;
            _foveationBoost = true;
            _renderScaleApplied = DefaultRenderScale;
            _autoSuppressedScale = 0f;
            _sourceResolutionKnown = false;
            _sourceWidth = 0;
            _sourceHeight = 0;
            _loadPercent = 0f;
            ResetRenderScaleRuntimeTimers();
            _curvatureLevel = 3;
            _headLocked = false;
            _eyeHeightOffset = 0f;
            _cropEnabled = false;
            _cropAuto = false;
            _vrMode = default(VrVideoMode);
            _vrAutoDetect = true;
            _vrFisheye = false;
            _autoConvergence = false;
            _autoConvergenceSpeed = 3.0f;
            _autoConvergenceDeadzone = 3.0f;
            _refreshRateHz = 0;
            _passthrough = false;
            _videoTransparency = false;
            _videoTransparencyKeyMode = TransparencyKeyAlphaPacked;
            _packedChannel = PackedChannelRed;
            _packedInvert = false;
            _transparencyKeyColor = Color.gray;
            Color.RGBToHSV(_transparencyKeyColor, out var resetHue, out var resetSat, out var resetVal);
            _videoTransparencyKeyHSV = new Vector3(resetHue, resetSat, resetVal);
            _videoTransparencyKeyTolerance = 0.12f;
            _chromaKeyEdgeSoftness = 0.3f;
            _chromaKeyAreaPriority = 0f;
            _sharpness = 1f;
            _saturation = 1f;
            _contrast = 1f;
            _gamma = 1f;
            _deband = 0f;
            _colorIsolationHue = 0f;
            _colorIsolationMix = 1f;
            _colorIsolationWidth = 0.5f;
            _globalHue = 0f;
            _tritoneMode = 0;
            _nightOn = false;
            _nightFlashlight = true;
            _nightFlashDepth = false;
            _handVisual = HandVisualMode.Off;
            _audioVisualMode = AudioVisualMode.AssemblagePoint;
            _audioVisualShape = AudioVisualShape.Circle;
            _audioVisualPalette = AudioVisualPalette.Auto;
            _audioVisualHue = 0.5f;
            _audioVisualHueAuto = true;
            _audioVisualReactivity = 0.7f;
            _audioVisualReplaceVideo = false;
            _nightDarken = 0.55f;
            _nightTint = 0.45f;
            _nightBrightness = 1f;
            _nightBeam = 0.35f;
            _nightFlashHeight = 0.12f;
            _nightFlashSource = 0;
            _nightStyle = 0;
            _nightMix = 0.5f;
            _nightGlow = 0f;
            _flipHorizontal = false;
            _flipVertical = false;
            _rotate90Cw = 0;
            _nightNeonFillHue = 0.58f;
            _nightNeonLineHue = 0.66f;
            _nightIrHue = 0.5f;
            _nightIrContrast = 0.65f;
            _diagnostics = false;
            _lowPower = false;
            _subtitleDelay = 0f;
            _audioDelay = 0f;
            _subtitleScale = 1f;
            _subtitleColor = 0;
            _depthBackend = 2;
            _depthMode = 2;

            _uiPanelX = float.NaN;
            _uiPanelY = float.NaN;
            _uiPanelZ = float.NaN;
            _textViewerX = float.NaN;
            _textViewerY = float.NaN;
            _textViewerZ = float.NaN;
            PlayerPrefs.DeleteKey(UiPanelXKey);
            PlayerPrefs.DeleteKey(UiPanelYKey);
            PlayerPrefs.DeleteKey(UiPanelZKey);
            PlayerPrefs.DeleteKey(TextViewerXKey);
            PlayerPrefs.DeleteKey(TextViewerYKey);
            PlayerPrefs.DeleteKey(TextViewerZKey);

            Save();
            PlayerPrefs.Save();
            Changed?.Invoke();
        }

        /// <summary>Clears "recent folders/files" and the last browsed folder.</summary>
        public static void ClearVisitHistory()
        {
            EnsureLoaded();
            _lastFolder = string.Empty;
            PlayerPrefs.DeleteKey(LastFolderKey);
            PlayerPrefs.DeleteKey(RecentTextFilesKey);
            PlayerPrefs.DeleteKey(RecentFoldersKey);
            PlayerPrefs.Save();
        }

        /// <summary>
        /// Drops every saved resume position and the "Continue watching" entry.
        /// Bumps the generation stored in progress values, so old entries that
        /// cannot be enumerated through PlayerPrefs are ignored as well.
        /// </summary>
        public static void ClearAllResumePositions()
        {
            EnsureLoaded();
            _resumeGeneration++;
            PlayerPrefs.SetInt(ResumeGenerationKey, _resumeGeneration);
            foreach (var key in _progress.Keys)
                PlayerPrefs.DeleteKey(ProgressKey(key));
            _progress.Clear();
            _lastWatched = string.Empty;
            PlayerPrefs.DeleteKey(LastWatchedKey);
            PlayerPrefs.Save();
            Changed?.Invoke();
        }

        public static void EnsureLoaded()
        {
            if (_loaded)
                return;

            _loaded = true;
            _quality = (QualityPreset)PlayerPrefs.GetInt(QualityKey, (int)QualityPreset.Performance);
            _ambientEnabled = PlayerPrefs.GetInt(AmbientKey, 1) != 0;
            _threeDEnabled = PlayerPrefs.GetInt(ThreeDKey, 0) != 0;
            _ambientIntensity = PlayerPrefs.GetFloat(IntensityKey, 0.85f);
            _projection = (ProjectionMode)PlayerPrefs.GetInt(ProjectionKey, (int)ProjectionMode.Flat);
            _edgeFadeEnabled = PlayerPrefs.GetInt(EdgeFadeKey, 1) != 0;
            _edgeFadeLevel = Mathf.Clamp(PlayerPrefs.GetInt(EdgeFadeLevelKey, 0), 0, 1);
            _spatialAudio = PlayerPrefs.GetInt(SpatialKey, 0) != 0;
            // The EQ starts flat on every launch. Restoring old fader values
            // activates the DSP before the first video frame and produced a
            // click plus a silent source on some starts.
            _eqLow = 0f;
            _eqMid = 0f;
            _eqHigh = 0f;
            _lastFolder = PlayerPrefs.GetString(LastFolderKey, string.Empty);
            _reverbMode = Mathf.Clamp(PlayerPrefs.GetInt(ReverbModeKey, 0), 0, 3);
            _reverbMix = Mathf.Clamp01(PlayerPrefs.GetFloat(ReverbMixKey, 0.35f));
            _reverbSub = Mathf.Clamp(PlayerPrefs.GetFloat(ReverbSubKey, 0f), -12f, 12f);
            _reverbBass = Mathf.Clamp(PlayerPrefs.GetFloat(ReverbBassKey, 0f), -12f, 12f);
            _reverbHigh = Mathf.Clamp(PlayerPrefs.GetFloat(ReverbHighKey, 0f), -12f, 12f);
            _ipd = Mathf.Clamp(PlayerPrefs.GetFloat(IpdKey, 64f), 32f, 80f);
            _volume = Mathf.Clamp01(PlayerPrefs.GetFloat(VolumeKey, 1f));
            _boost = Mathf.Clamp(PlayerPrefs.GetFloat(BoostKey, 0f), 0f, 12f);
            _loopEnabled = PlayerPrefs.GetInt(LoopKey, 0) != 0;
            _autoNextEnabled = PlayerPrefs.GetInt(AutoNextKey, 0) != 0;
            _convergence = Mathf.Clamp(PlayerPrefs.GetFloat(ConvergenceKey, 0.5f), 0.2f, 0.8f);
            _overscan = Mathf.Clamp(PlayerPrefs.GetFloat(OverscanKey, 0.99f), 0.95f, 1f);
            _occlusionAware = PlayerPrefs.GetInt(OcclusionAwareKey, 1) != 0;
            _clockHud = PlayerPrefs.GetInt(ClockKey, 1) != 0;
            _fpsHud = PlayerPrefs.GetInt(FpsKey, 1) != 0;
            _renderScaleManual = SnapRenderScale(PlayerPrefs.GetFloat(RenderScaleValueKey, DefaultRenderScale));
            // Player off/on always resets the mode to Auto from the start.
            // The manual preset is still remembered for turning Auto off
            // during the session.
            _renderScaleAuto = true;
            _foveationBoost = PlayerPrefs.GetInt(FoveationBoostKey, 1) != 0;
            _renderScaleApplied = _renderScaleManual;
            _autoSuppressedScale = 0f;
            _sourceResolutionKnown = false;
            _sourceWidth = 0;
            _sourceHeight = 0;
            _loadPercent = 0f;
            ResetRenderScaleRuntimeTimers();
            _curvatureLevel = Mathf.Clamp(PlayerPrefs.GetInt(CurvatureKey, 3), 0, 3);
            _headLocked = PlayerPrefs.GetInt(HeadLockKey, 0) != 0;
            _eyeHeightOffset = Mathf.Clamp(PlayerPrefs.GetFloat(EyeHeightKey, 0f),
                -EyeHeightLimit, EyeHeightLimit);
            _cropEnabled = PlayerPrefs.GetInt(CropKey, 0) != 0;
            _cropAuto = PlayerPrefs.GetInt(CropAutoKey, 0) != 0;
            _vrMode = (VrVideoMode)Mathf.Clamp(PlayerPrefs.GetInt(VrModeKey, 0), 0, 8);
            _vrAutoDetect = PlayerPrefs.GetInt(VrAutoKey, 1) != 0;
            _vrFisheye = PlayerPrefs.GetInt(VrFisheyeKey, 0) != 0;
            _autoConvergence = PlayerPrefs.GetInt(AutoConvergenceKey, 0) != 0;
            var savedConvergenceSpeed = PlayerPrefs.GetFloat(AutoConvergenceSpeedKey, 3.0f);
            _autoConvergenceSpeed = Mathf.Clamp(savedConvergenceSpeed, 2.0f, 4.0f);
            var savedConvergenceDeadzone = PlayerPrefs.GetFloat(AutoConvergenceDeadzoneKey, 3.0f);
            _autoConvergenceDeadzone = Mathf.Clamp(savedConvergenceDeadzone, 1.0f, 8.0f);
            int storedRefreshRate = PlayerPrefs.GetInt(HighRefreshKey, 0);
            _refreshRateHz = storedRefreshRate == 100 ? 100 :
                storedRefreshRate == 120 ? 120 :
                storedRefreshRate == 1 ? 120 : 0;   // legacy bool = 120 Hz
            _passthrough = PlayerPrefs.GetInt(PassthroughKey, 0) != 0;
            _videoTransparency = PlayerPrefs.GetInt(VideoTransparencyKey, 0) != 0;

            var savedKeyMode = PlayerPrefs.GetInt(VideoTransparencyKeyModeKey, 0);
            if (PlayerPrefs.HasKey(TransparencyModeKey))
            {
                _videoTransparencyKeyMode = Mathf.Clamp(
                    PlayerPrefs.GetInt(TransparencyModeKey, TransparencyKeyAlphaPacked), 0, 2);
            }
            else if (PlayerPrefs.HasKey(VideoTransparencyKeyModeKey))
            {
                // Older builds stored 0 = source alpha, >0 = picked colour.
                _videoTransparencyKeyMode = savedKeyMode > 0
                    ? TransparencyKeyPickedColor : TransparencyKeySourceAlpha;
                if (savedKeyMode > 0 && !PlayerPrefs.HasKey(VideoTransparencyKeyColorKey))
                {
                    // Legacy Black / Gray / White key modes migrate to matching picked colors.
                    if (savedKeyMode == 1) _transparencyKeyColor = Color.black;
                    else if (savedKeyMode == 2) _transparencyKeyColor = Color.gray;
                    else if (savedKeyMode == 3) _transparencyKeyColor = Color.white;
                }
            }
            else
            {
                // Fresh install: alpha-packed matte in the red channel.
                _videoTransparencyKeyMode = TransparencyKeyAlphaPacked;
            }
            _packedChannel = Mathf.Clamp(
                PlayerPrefs.GetInt(TransparencyPackedChannelKey, PackedChannelRed), 0, 3);
            _packedInvert = PlayerPrefs.GetInt(TransparencyPackedInvertKey, 0) != 0;

            var savedKeyColor = PlayerPrefs.GetString(VideoTransparencyKeyColorKey, "");
            if (!string.IsNullOrEmpty(savedKeyColor) &&
                ColorUtility.TryParseHtmlString("#" + savedKeyColor, out var pickedColor))
            {
                pickedColor.a = 1f;
                _transparencyKeyColor = pickedColor;
            }

            // Keep the shader's precomputed key HSV in sync with the restored colour.
            Color.RGBToHSV(_transparencyKeyColor, out var loadedHue, out var loadedSat, out var loadedValue);
            _videoTransparencyKeyHSV = new Vector3(loadedHue, loadedSat, loadedValue);

            _videoTransparencyKeyTolerance = Mathf.Clamp(PlayerPrefs.GetFloat(VideoTransparencyKeyTolKey, 0.12f), 0f, 1f);
            _chromaKeyEdgeSoftness = Mathf.Clamp01(PlayerPrefs.GetFloat(ChromaKeyEdgeSoftnessKey, 0.3f));
            _chromaKeyAreaPriority = Mathf.Clamp01(PlayerPrefs.GetFloat(ChromaKeyAreaPriorityKey, 0.0f));
            _sharpness = Mathf.Clamp01(PlayerPrefs.GetFloat(SharpnessKey, 1f));
            _saturation = Mathf.Clamp(PlayerPrefs.GetFloat(SaturationKey, 1f), 0.5f, 1.6f);
            _contrast = Mathf.Clamp(PlayerPrefs.GetFloat(ContrastKey, 1f), 0.7f, 1.5f);
            _gamma = Mathf.Clamp(PlayerPrefs.GetFloat(GammaKey, 1f), 0.7f, 1.5f);
            _deband = Mathf.Clamp01(PlayerPrefs.GetFloat(DebandKey, 0f));
            _colorIsolationHue = Mathf.Clamp01(PlayerPrefs.GetFloat(ColorIsolationHueKey, 0f));
            _globalHue = Mathf.Clamp01(PlayerPrefs.GetFloat(GlobalHueKey, 0f));
            _colorIsolationMix = Mathf.Clamp01(PlayerPrefs.GetFloat(ColorIsolationMixKey, 1f));
            _colorIsolationWidth = Mathf.Clamp01(PlayerPrefs.GetFloat(ColorIsolationWidthKey, 0.5f));
            _tritoneMode = Mathf.Clamp(PlayerPrefs.GetInt(TritoneModeKey, 0), 0, 3);
            _nightOn = PlayerPrefs.GetInt(NightOnKey, 0) != 0;
            _nightFlashlight = PlayerPrefs.GetInt(NightFlashKey, 1) != 0;
            _nightFlashDepth = PlayerPrefs.GetInt(NightFlashDepthKey, 0) != 0;
            _handVisual = (HandVisualMode)Mathf.Clamp(
                PlayerPrefs.GetInt(HandVisualKey, (int)HandVisualMode.Off), 0, 2);
            // Sound Wave moved from 11 to 8 when Sunset New Wave, Retro
            // Dungeon and Night City were removed; old values of those three
            // scenes fall back to Assemblage Point.
            var savedVisualMode = PlayerPrefs.GetInt(AudioVisualModeKey, (int)AudioVisualMode.AssemblagePoint);
            if (savedVisualMode == 11)
                savedVisualMode = (int)AudioVisualMode.SoundWave;
            else if (savedVisualMode < 0 || savedVisualMode > 8)
                savedVisualMode = (int)AudioVisualMode.AssemblagePoint;
            _audioVisualMode = (AudioVisualMode)savedVisualMode;
            _audioVisualShape = (AudioVisualShape)Mathf.Clamp(
                PlayerPrefs.GetInt(AudioVisualShapeKey, (int)AudioVisualShape.Circle), 0, 2);
            _audioVisualPalette = (AudioVisualPalette)Mathf.Clamp(
                PlayerPrefs.GetInt(AudioVisualPaletteKey, (int)AudioVisualPalette.Auto), 0, 2);
            _audioVisualHue = Mathf.Clamp01(PlayerPrefs.GetFloat(AudioVisualHueKey, 0.5f));
            _audioVisualHueAuto = PlayerPrefs.GetInt(AudioVisualHueAutoKey, 1) != 0;
            _audioVisualReactivity = Mathf.Clamp01(PlayerPrefs.GetFloat(AudioVisualReactivityKey, 0.7f));
            // Never remembered across launches: the visualizer always starts
            // hidden behind the video and has to be enabled again in-session.
            _audioVisualReplaceVideo = false;
            _nightDarken = Mathf.Clamp(PlayerPrefs.GetFloat(NightDarkenKey, 0.55f), 0f, 1f);
            _nightTint = Mathf.Clamp01(PlayerPrefs.GetFloat(NightTintKey, 0.45f));
            _nightBrightness = Mathf.Clamp(PlayerPrefs.GetFloat(NightBrightKey, 1f), 0.2f, 2f);
            _nightBeam = Mathf.Clamp01(PlayerPrefs.GetFloat(NightBeamKey, 0.35f));
            _nightFlashHeight = Mathf.Clamp(PlayerPrefs.GetFloat(NightFlashHeightKey, 0.12f), 0f, 1f);
            _nightFlashSource = Mathf.Clamp(PlayerPrefs.GetInt(NightFlashSourceKey, 0), 0, 1);
            _nightStyle = Mathf.Clamp(PlayerPrefs.GetInt(NightStyleKey, 0), 0, 7);
            _nightMix = Mathf.Clamp01(PlayerPrefs.GetFloat(NightMixKey, 0.5f));
            _nightGlow = Mathf.Clamp01(PlayerPrefs.GetFloat(NightGlowKey, 0f));
            _flipHorizontal = PlayerPrefs.GetInt(FlipHorizontalKey, 0) != 0;
            _flipVertical = PlayerPrefs.GetInt(FlipVerticalKey, 0) != 0;
            _rotate90Cw = Mathf.Clamp(PlayerPrefs.GetInt(Rotate90CwKey, 0), 0, 3);
            _nightNeonFillHue = Mathf.Clamp01(PlayerPrefs.GetFloat(NightNeonFillHueKey, 0.58f));
            _nightNeonLineHue = Mathf.Clamp01(PlayerPrefs.GetFloat(NightNeonLineHueKey, 0.66f));
            _nightIrHue = Mathf.Clamp01(PlayerPrefs.GetFloat(NightIrHueKey, 0.5f));
            var savedIrContrast = PlayerPrefs.GetFloat(NightIrContrastKey, 0.65f);
            // Migrate the old 0.2-3 range; new values are already 0-1.
            _nightIrContrast = savedIrContrast > 1f
                ? Mathf.InverseLerp(0.2f, 3f, savedIrContrast)
                : Mathf.Clamp01(savedIrContrast);
            _diagnostics = PlayerPrefs.GetInt(DiagnosticsKey, 0) != 0;
            _lowPower = PlayerPrefs.GetInt(LowPowerKey, 0) != 0;
            _subtitleDelay = Mathf.Clamp(
                PlayerPrefs.GetFloat(SubtitleDelayKey, 0f), -SubtitleDelayLimit, SubtitleDelayLimit);
            _audioDelay = Mathf.Clamp(
                PlayerPrefs.GetFloat(AudioDelayKey, 0f), -AudioDelayLimit, AudioDelayLimit);
            _subtitleScale = Mathf.Clamp(
                PlayerPrefs.GetFloat(SubtitleScaleKey, 1f), SubtitleScaleMin, SubtitleScaleMax);
            _subtitleColor = Mathf.Clamp(
                PlayerPrefs.GetInt(SubtitleColorKey, 0), 0, SubtitleColorCount - 1);
            _depthBackend = 2;
            // Fresh installs start with 3D off, the depth mode selector already
            // on Hybrid (flow) and Quality on Performance (the field defaults).
            _depthMode = Mathf.Clamp(PlayerPrefs.GetInt(DepthModeKey, 2), 0, 3);
            _resumeGeneration = Mathf.Max(0, PlayerPrefs.GetInt(ResumeGenerationKey, 0));
            _lastWatched = PlayerPrefs.GetString(LastWatchedKey, string.Empty);
            _progress.Clear();
            _uiPanelX = PlayerPrefs.GetFloat(UiPanelXKey, float.NaN);
            _uiPanelY = PlayerPrefs.GetFloat(UiPanelYKey, float.NaN);
            _uiPanelZ = PlayerPrefs.GetFloat(UiPanelZKey, float.NaN);
            _textViewerX = PlayerPrefs.GetFloat(TextViewerXKey, float.NaN);
            _textViewerY = PlayerPrefs.GetFloat(TextViewerYKey, float.NaN);
            _textViewerZ = PlayerPrefs.GetFloat(TextViewerZKey, float.NaN);

            // Restore the depth-panel working values exactly as they were when
            // the app was closed. The three preset slots are separate.
            DepthTuning.LoadCurrent();
        }

        public static void CycleQuality()
        {
            EnsureLoaded();
            _quality = (QualityPreset)(((int)_quality + 1) % QualityProfiles.All.Length);
            Save();
            Changed?.Invoke();
        }

        public static void SetQuality(QualityPreset preset)
        {
            EnsureLoaded();
            _quality = preset;
            Save();
            Changed?.Invoke();
        }

        public static void ToggleAmbient()
        {
            EnsureLoaded();
            _ambientEnabled = !_ambientEnabled;
            Save();
            Changed?.Invoke();
        }

        public static void SetThreeD(bool enabled)
        {
            EnsureLoaded();
            if (_threeDEnabled == enabled)
                return;

            _threeDEnabled = enabled;
            Save();
            Changed?.Invoke();

            // 3D changes the XR CPU/GPU/foveation hints (see
            // ApplyXrPerformanceHints); the UI supersampling rules still
            // decide the render scale.
            ApplyRuntimeQuality();
        }

        public static void ToggleThreeD()
        {
            SetThreeD(!ThreeDEnabled);
        }

        public static void ToggleEdgeFade()
        {
            EnsureLoaded();
            _edgeFadeEnabled = !_edgeFadeEnabled;
            Save();
            Changed?.Invoke();
        }

        /// <summary>adb debug: force the edge-fade flag without a rebuild.</summary>
        public static void SetEdgeFade(bool enabled)
        {
            EnsureLoaded();
            _edgeFadeEnabled = enabled;
            Save();
            Changed?.Invoke();
        }

        /// <summary>adb debug: 0 = soft, 1 = wide.</summary>
        public static void SetEdgeFadeLevel(int level)
        {
            EnsureLoaded();
            _edgeFadeLevel = Mathf.Clamp(level, 0, 1);
            Save();
            Changed?.Invoke();
        }

        public static void CycleEdgeFadeLevel()
        {
            EnsureLoaded();
            _edgeFadeLevel = (_edgeFadeLevel + 1) % 2;
            Save();
            Changed?.Invoke();
        }

        public static void CycleProjection()
        {
            EnsureLoaded();
            _projection = (ProjectionMode)(((int)_projection + 1) % 3);
            Save();
            Changed?.Invoke();
        }

        public static void SetProjection(ProjectionMode mode)
        {
            EnsureLoaded();
            _projection = mode;
            Save();
            Changed?.Invoke();
        }

        public static void SetAmbientIntensity(float value)
        {
            EnsureLoaded();
            _ambientIntensity = Mathf.Clamp01(value);
            Save();
            Changed?.Invoke();
        }

        private static void Save()
        {
            if (_ecoMode && _ecoSnapshot != null)
                return;   // don't serialize temporary Eco-savings values

            PlayerPrefs.SetInt(QualityKey, (int)_quality);
            PlayerPrefs.SetInt(AmbientKey, _ambientEnabled ? 1 : 0);
            PlayerPrefs.SetInt(ThreeDKey, _threeDEnabled ? 1 : 0);
            PlayerPrefs.SetFloat(IntensityKey, _ambientIntensity);
            PlayerPrefs.SetInt(ProjectionKey, (int)_projection);
            PlayerPrefs.SetInt(EdgeFadeKey, _edgeFadeEnabled ? 1 : 0);
            PlayerPrefs.SetInt(EdgeFadeLevelKey, _edgeFadeLevel);
            PlayerPrefs.SetInt(SpatialKey, _spatialAudio ? 1 : 0);
            PlayerPrefs.SetFloat(EqLowKey, _eqLow);
            PlayerPrefs.SetFloat(EqMidKey, _eqMid);
            PlayerPrefs.SetFloat(EqHighKey, _eqHigh);
            PlayerPrefs.SetInt(ReverbModeKey, _reverbMode);
            PlayerPrefs.SetFloat(ReverbMixKey, _reverbMix);
            PlayerPrefs.SetFloat(ReverbSubKey, _reverbSub);
            PlayerPrefs.SetFloat(ReverbBassKey, _reverbBass);
            PlayerPrefs.SetFloat(ReverbHighKey, _reverbHigh);
            PlayerPrefs.SetFloat(IpdKey, _ipd);
            PlayerPrefs.SetFloat(VolumeKey, _volume);
            PlayerPrefs.SetFloat(BoostKey, _boost);
            PlayerPrefs.SetInt(LoopKey, _loopEnabled ? 1 : 0);
            PlayerPrefs.SetInt(AutoNextKey, _autoNextEnabled ? 1 : 0);
            PlayerPrefs.SetFloat(ConvergenceKey, _convergence);
            PlayerPrefs.SetFloat(OverscanKey, _overscan);
            PlayerPrefs.SetInt(OcclusionAwareKey, _occlusionAware ? 1 : 0);
            PlayerPrefs.SetInt(ClockKey, _clockHud ? 1 : 0);
            PlayerPrefs.SetInt(FpsKey, _fpsHud ? 1 : 0);
            PlayerPrefs.SetFloat(RenderScaleValueKey, _renderScaleManual);
            PlayerPrefs.SetInt(RenderScaleAutoKey, _renderScaleAuto ? 1 : 0);
            PlayerPrefs.SetInt(FoveationBoostKey, _foveationBoost ? 1 : 0);
            PlayerPrefs.SetInt(CurvatureKey, _curvatureLevel);
            PlayerPrefs.SetInt(HeadLockKey, _headLocked ? 1 : 0);
            PlayerPrefs.SetFloat(EyeHeightKey, _eyeHeightOffset);
            PlayerPrefs.SetInt(CropKey, _cropEnabled ? 1 : 0);
            PlayerPrefs.SetInt(CropAutoKey, _cropAuto ? 1 : 0);
            PlayerPrefs.SetInt(VrModeKey, (int)_vrMode);
            PlayerPrefs.SetInt(VrAutoKey, _vrAutoDetect ? 1 : 0);
            PlayerPrefs.SetInt(VrFisheyeKey, _vrFisheye ? 1 : 0);
            PlayerPrefs.SetInt(AutoConvergenceKey, _autoConvergence ? 1 : 0);
            PlayerPrefs.SetFloat(AutoConvergenceSpeedKey, _autoConvergenceSpeed);
            PlayerPrefs.SetFloat(AutoConvergenceDeadzoneKey, _autoConvergenceDeadzone);
            PlayerPrefs.SetInt(HighRefreshKey, _refreshRateHz);
            PlayerPrefs.SetInt(PassthroughKey, _passthrough ? 1 : 0);
            PlayerPrefs.SetInt(VideoTransparencyKey, _videoTransparency ? 1 : 0);
            PlayerPrefs.SetInt(TransparencyModeKey, _videoTransparencyKeyMode);
            PlayerPrefs.SetInt(VideoTransparencyKeyModeKey,
                _videoTransparencyKeyMode == TransparencyKeyPickedColor ? 1 : 0);
            PlayerPrefs.SetInt(TransparencyPackedChannelKey, _packedChannel);
            PlayerPrefs.SetInt(TransparencyPackedInvertKey, _packedInvert ? 1 : 0);
            PlayerPrefs.SetString(VideoTransparencyKeyColorKey, ColorUtility.ToHtmlStringRGB(_transparencyKeyColor));
            PlayerPrefs.SetFloat(VideoTransparencyKeyTolKey, _videoTransparencyKeyTolerance);
            PlayerPrefs.SetFloat(ChromaKeyEdgeSoftnessKey, _chromaKeyEdgeSoftness);
            PlayerPrefs.SetFloat(ChromaKeyAreaPriorityKey, _chromaKeyAreaPriority);
            PlayerPrefs.SetFloat(SharpnessKey, _sharpness);
            PlayerPrefs.SetFloat(SaturationKey, _saturation);
            PlayerPrefs.SetFloat(ContrastKey, _contrast);
            PlayerPrefs.SetFloat(GammaKey, _gamma);
            PlayerPrefs.SetFloat(DebandKey, _deband);
            PlayerPrefs.SetFloat(ColorIsolationHueKey, _colorIsolationHue);
            PlayerPrefs.SetFloat(GlobalHueKey, _globalHue);
            PlayerPrefs.SetFloat(ColorIsolationMixKey, _colorIsolationMix);
            PlayerPrefs.SetFloat(ColorIsolationWidthKey, _colorIsolationWidth);
            PlayerPrefs.SetInt(TritoneModeKey, _tritoneMode);
            PlayerPrefs.SetInt(NightOnKey, _nightOn ? 1 : 0);
            PlayerPrefs.SetInt(NightFlashKey, _nightFlashlight ? 1 : 0);
            PlayerPrefs.SetInt(NightFlashDepthKey, _nightFlashDepth ? 1 : 0);
            PlayerPrefs.SetInt(HandVisualKey, (int)_handVisual);
            PlayerPrefs.SetInt(AudioVisualModeKey, (int)_audioVisualMode);
            PlayerPrefs.SetInt(AudioVisualShapeKey, (int)_audioVisualShape);
            PlayerPrefs.SetInt(AudioVisualPaletteKey, (int)_audioVisualPalette);
            PlayerPrefs.SetFloat(AudioVisualHueKey, _audioVisualHue);
            PlayerPrefs.SetInt(AudioVisualHueAutoKey, _audioVisualHueAuto ? 1 : 0);
            PlayerPrefs.SetFloat(AudioVisualReactivityKey, _audioVisualReactivity);
            // AudioVisualReplaceKey is intentionally not persisted: the
            // visualizer is always off when the player starts.
            PlayerPrefs.SetFloat(NightDarkenKey, _nightDarken);
            PlayerPrefs.SetFloat(NightTintKey, _nightTint);
            PlayerPrefs.SetFloat(NightBrightKey, _nightBrightness);
            PlayerPrefs.SetFloat(NightBeamKey, _nightBeam);
            PlayerPrefs.SetFloat(NightFlashHeightKey, _nightFlashHeight);
            PlayerPrefs.SetInt(NightFlashSourceKey, _nightFlashSource);
            PlayerPrefs.SetInt(NightStyleKey, _nightStyle);
            PlayerPrefs.SetFloat(NightMixKey, _nightMix);
            PlayerPrefs.SetFloat(NightGlowKey, _nightGlow);
            PlayerPrefs.SetInt(FlipHorizontalKey, _flipHorizontal ? 1 : 0);
            PlayerPrefs.SetInt(FlipVerticalKey, _flipVertical ? 1 : 0);
            PlayerPrefs.SetInt(Rotate90CwKey, _rotate90Cw);
            PlayerPrefs.SetFloat(NightNeonFillHueKey, _nightNeonFillHue);
            PlayerPrefs.SetFloat(NightNeonLineHueKey, _nightNeonLineHue);
            PlayerPrefs.SetFloat(NightIrHueKey, _nightIrHue);
            PlayerPrefs.SetFloat(NightIrContrastKey, _nightIrContrast);
            PlayerPrefs.SetInt(DiagnosticsKey, _diagnostics ? 1 : 0);
            PlayerPrefs.SetInt(LowPowerKey, _lowPower ? 1 : 0);
            PlayerPrefs.SetFloat(SubtitleDelayKey, _subtitleDelay);
            PlayerPrefs.SetFloat(AudioDelayKey, _audioDelay);
            PlayerPrefs.SetFloat(SubtitleScaleKey, _subtitleScale);
            PlayerPrefs.SetInt(SubtitleColorKey, _subtitleColor);
            PlayerPrefs.SetInt(DepthBackendKey, _depthBackend);
            PlayerPrefs.SetInt(DepthModeKey, _depthMode);
            PlayerPrefs.Save();
        }

        public static void SetInterfaceVisible(bool visible)
        {
            InterfaceVisible = visible;
            ApplyRuntimeQuality();
        }

        public static void ApplyRuntimeQuality()
        {
            EnsureLoaded();
            var profile = Profile;
            int preferredFrameRate = _refreshRateHz > 0 ? _refreshRateHz : profile.targetFrameRate;
            Application.targetFrameRate = preferredFrameRate;
            QualitySettings.vSyncCount = 0;
            SetDisplayFrequency(preferredFrameRate);
            ApplyXrPerformanceHints();

            // Unity 6 removed XRSettings.renderScale. URP owns the XR render
            // scale now, so drive the active pipeline asset instead.
            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (pipeline != null)
            {
                // The chosen preset (manual or Auto) is independent of UI
                // visibility: hiding the interface must never lower the media
                // picture quality. The adb debug override still wins when set.
                var selected = _renderScaleAuto ? ComputeAutoSelected() : _renderScaleManual;
                _renderScaleApplied = selected;
                var renderScale = RenderScaleOverride > 0f
                    ? RenderScaleOverride
                    : _foveationBoost ? FoveationBoostScale : selected;

                // Only touch the pipeline when the value really changes. A
                // redundant assignment is enough for URP to rebuild XR targets
                // on some versions, and that rebuild is what crashed Adreno.
                var scaleChanged = !Mathf.Approximately(pipeline.renderScale, renderScale);
                if (scaleChanged)
                    pipeline.renderScale = renderScale;

                // Fixed for the whole session: never touch the sample count at
                // runtime (see the note above).
                var msaa = MsaaOverride >= 0 ? MsaaOverride : 0;
                var msaaChanged = pipeline.msaaSampleCount != msaa;
                if (msaaChanged)
                    pipeline.msaaSampleCount = msaa;

                if (scaleChanged || msaaChanged)
                {
                    Debug.Log(
                        $"[KuruPlayer] renderScale={renderScale:0.00} msaa={pipeline.msaaSampleCount} " +
                        $"threeD={ThreeDEnabled} lowPower={LowPowerMode} override={RenderScaleOverride:0.00} " +
                        $"selected={selected:0.00} ffr2x={_foveationBoost} auto={_renderScaleAuto} source={SourceResolutionText}");
                }
            }
        }
    }
}
