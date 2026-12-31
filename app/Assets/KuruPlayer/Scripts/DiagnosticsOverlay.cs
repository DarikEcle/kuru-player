using System;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KuruPlayer
{
    /// <summary>
    /// Small always-on-top readout for tuning 3D on the headset. It is a
    /// head-following world-space canvas, so it stays in view while the user
    /// looks around; the Settings/Picture tab toggles it.
    ///
    /// Everything here is sampled 4 times a second and the text is rebuilt
    /// only when the values change, so the overlay itself cannot become the
    /// stutter it is meant to diagnose.
    /// </summary>
    public sealed class DiagnosticsOverlay : MonoBehaviour
    {
        private const int SampleCount = 240;
        private const float RefreshInterval = 0.25f;

        private readonly float[] _frameMs = new float[SampleCount];
        private readonly float[] _sorted = new float[SampleCount];

        private VideoPlayerController _video;
        private VideoScreenController _screen;
        private TextMeshProUGUI _text;
        private CanvasGroup _group;
        private int _cursor;
        private int _filled;
        private float _timer;
        private int _overBudget;
        private string _lastBody = string.Empty;
        private string _bitratePath;
        private double _bitrateSeconds;
        private double _bitrateMbps;

        public void Build(Camera camera, VideoPlayerController video, VideoScreenController screen)
        {
            _video = video;
            _screen = screen;

            transform.SetParent(camera != null ? camera.transform : transform, false);
            // Noticeably below eye level; the user reads the picture, not the
            // numbers, but can dip the gaze without re-aiming the head.
            transform.localPosition = new Vector3(0f, -0.20f, 0.72f);
            transform.localRotation = Quaternion.identity;

            var canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = camera;
            canvas.sortingOrder = 70;

            _group = gameObject.AddComponent<CanvasGroup>();
            _group.blocksRaycasts = false;
            _group.interactable = false;

            var rect = (RectTransform)transform;
            rect.sizeDelta = new Vector2(860f, 300f);
            rect.localScale = Vector3.one * 0.00052f;

            var background = new GameObject("DiagBg", typeof(RectTransform), typeof(Image));
            background.transform.SetParent(transform, false);
            var bgRect = (RectTransform)background.transform;
            bgRect.anchorMin = Vector2.zero;
            bgRect.anchorMax = Vector2.one;
            bgRect.offsetMin = Vector2.zero;
            bgRect.offsetMax = Vector2.zero;
            var bg = background.GetComponent<Image>();
            bg.color = new Color(0.02f, 0.03f, 0.04f, 0.62f);
            bg.raycastTarget = false;

            var textGo = new GameObject("DiagText", typeof(RectTransform));
            textGo.transform.SetParent(transform, false);
            var textRect = (RectTransform)textGo.transform;
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = new Vector2(14f, 10f);
            textRect.offsetMax = new Vector2(-14f, -10f);

            _text = textGo.AddComponent<TextMeshProUGUI>();
            if (TMP_Settings.defaultFontAsset != null)
                _text.font = TMP_Settings.defaultFontAsset;

            _text.fontSize = 19f;
            _text.color = new Color(0.72f, 1f, 0.86f, 1f);
            _text.alignment = TextAlignmentOptions.TopLeft;
            _text.raycastTarget = false;
            _text.overflowMode = TextOverflowModes.Overflow;
            _text.text = string.Empty;

            _group.alpha = 0f;
        }

        private void Update()
        {
            var dt = Time.unscaledDeltaTime;

            if (dt > 0.0001f)
            {
                var ms = dt * 1000f;
                _frameMs[_cursor] = ms;
                _cursor = (_cursor + 1) % SampleCount;

                if (_filled < SampleCount)
                    _filled++;

                // Anything past a 45 FPS budget is a frame the user can feel.
                if (ms > 22f)
                    _overBudget++;
            }

            var visible = AppState.DiagnosticsVisible;
            _group.alpha = Mathf.Lerp(_group.alpha, visible ? 1f : 0f, 0.2f);

            if (!visible || _text == null)
                return;

            _timer += dt;

            if (_timer < RefreshInterval)
                return;

            _timer = 0f;
            Refresh();
        }

        private void Refresh()
        {
            var p50 = Percentile(0.50f);
            var p95 = Percentile(0.95f);
            var p99 = Percentile(0.99f);
            var fps = FrameStats.LastFps > 0f ? FrameStats.LastFps : 1f / Mathf.Max(0.0001f, Time.smoothDeltaTime);
            var over = _filled > 0 ? _overBudget * 100f / Mathf.Max(1, _filled) : 0f;
            _overBudget = 0;

            var thermal = PlayerBootstrap.ThermalStatus;
            var depthMs = _screen != null ? _screen.DepthMilliseconds : 0f;
            var depthName = _screen != null ? _screen.DepthSourceName : "none";
            var motion = _screen != null ? _screen.DepthMotionScale : 1f;
            var vr = AppState.VrModeName;
            var crop = _screen != null ? _screen.CropRect : new Rect(0f, 0f, 1f, 1f);
            var cropOn = AppState.CropEnabled && (crop.width < 0.999f || crop.height < 0.999f);

            var width = _video != null ? _video.VideoWidth : 0;
            var height = _video != null ? _video.VideoHeight : 0;
            var duration = _video != null ? _video.Duration : 0.0;
            var path = _video != null ? _video.CurrentPath : null;

            var bitrate = BitrateMbps(path, duration);
            var audio = _video != null
                ? (_video.UsesExternalAudio ? "Media3/FFmpeg" : "Unity")
                : "--";

            var depth3D = AppState.ThreeDEnabled
                ? $"{depthName} {depthMs:0} ms  motion {motion:0.00}"
                : $"idle  ({depthName} {depthMs:0} ms)";

            var resolution = width > 0 ? $"{width}x{height}" : "--";

            var body =
                $"FPS {fps:0.0}   frame p50 {p50:0.0}  p95 {p95:0.0}  p99 {p99:0.0} ms\n" +
                $">22 ms {over:0.0}%   thermal {ThermalName(thermal)}   frames {_filled}/{SampleCount}\n" +
                $"3D {depth3D}\n" +
                $"video {resolution}   audio {audio}   bitrate {bitrate:0.0} Mbit/s\n" +
                $"VR {vr}   crop {(cropOn ? $"{crop.width:0.00}x{crop.height:0.00}" : "off")}\n" +
                $"ambient {(AppState.AmbientEnabled ? "on" : "off")}   {AppState.Profile.displayName}   " +
                $"curve {AppState.CurvatureAmount:0.00}   IPD {AppState.Ipd:0} mm";

            if (body != _lastBody)
            {
                _lastBody = body;
                _text.text = body;
            }
        }

        private double BitrateMbps(string path, double duration)
        {
            if (string.IsNullOrEmpty(path) || duration < 1.0)
                return 0.0;

            if (string.Equals(path, _bitratePath, StringComparison.Ordinal) &&
                Mathf.Abs((float)(duration - _bitrateSeconds)) < 0.5f)
            {
                return _bitrateMbps;
            }

            _bitratePath = path;
            _bitrateSeconds = duration;

            try
            {
                var bytes = new FileInfo(path).Length;
                _bitrateMbps = bytes * 8.0 / duration / 1000000.0;
            }
            catch
            {
                _bitrateMbps = 0.0;
            }

            return _bitrateMbps;
        }

        private static string ThermalName(int status) => status switch
        {
            0 => "none",
            1 => "light",
            2 => "moderate",
            3 => "severe",
            4 => "critical",
            5 => "emergency",
            6 => "shutdown",
            _ => status.ToString()
        };

        private float Percentile(float fraction)
        {
            if (_filled == 0)
                return 0f;

            Array.Copy(_frameMs, _sorted, _filled);
            Array.Sort(_sorted, 0, _filled);

            var index = Mathf.Clamp(Mathf.RoundToInt((_filled - 1) * Mathf.Clamp01(fraction)), 0, _filled - 1);
            return _sorted[index];
        }
    }
}
