using System;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KuruPlayer
{
    /// <summary>
    /// Translucent clock + battery + FPS/stale (e.g. "72/12") readout
    /// that sits just above the top-right corner of the video frame. It is
    /// a world-space canvas child of the screen, so it follows the picture
    /// when the frame is orbited or zoomed. The Settings column has
    /// separate Clock and FPS toggles for the two readouts.
    /// </summary>
    public sealed class ScreenHud : MonoBehaviour
    {
        // Large, readable HUD. No backing panel: text sits directly on the
        // picture (was a small font + translucent dark strip).
        private const float CanvasWidth = 1200f;
        private const float CanvasHeight = 104f;
        private const float CanvasScale = 0.0018f;

        private RectTransform _rect;
        private CanvasGroup _group;
        private TextMeshProUGUI _text;

        private float _nextClock;
        private float _nextBattery;
        private int _batteryPercent = -1;
        private string _batteryText = "--";
        private float _x;
        private float _xTarget;
        private float _y;
        private float _distance = 4.2f;
        private float _frameHalfWidth;
        private float _frameWorldWidth;
        private float _lastCurvature = -1f;
        private bool _lastHeadLocked;
        private bool _lastEcoMode;
        private bool _lastClockShown;
        private bool _lastFpsShown;
        private bool _lastWarningActive;
        private bool _lastTimerActive;
        private int _lastTimerSeconds;
        private string _lastUsbText = "";
        private int _lastUsbLevel = -1;
        private float _moveProgress = 1f;
        private float _moveFromX;

        // Local measured frame rate, refreshed every second. Used when the
        // OVR Metrics snapshot does not provide average_frame_rate.
        private int _fpsFrames;
        private float _fpsElapsed;
        private float _localFps;

        // OVR Metrics (average FPS + stale-frame counter) is polled once a
        // second in FrameStats and read from AppState's cache here, so this
        // HUD adds no JNI traffic of its own.

        public void Build(Camera camera)
        {
            var canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = camera;
            canvas.sortingOrder = 40;

            _group = gameObject.AddComponent<CanvasGroup>();
            _group.blocksRaycasts = false;
            _group.interactable = false;

            _rect = (RectTransform)transform;
            _rect.sizeDelta = new Vector2(CanvasWidth, CanvasHeight);
            _rect.localScale = Vector3.one * CanvasScale;

            // No dark background strip: readable text only.

            var textGo = new GameObject("Readout", typeof(RectTransform));
            textGo.transform.SetParent(transform, false);
            var textRect = (RectTransform)textGo.transform;
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = new Vector2(18f, 0f);
            textRect.offsetMax = new Vector2(-18f, 0f);

            _text = textGo.AddComponent<TextMeshProUGUI>();
            if (TMP_Settings.defaultFontAsset != null)
                _text.font = TMP_Settings.defaultFontAsset;

            _text.fontSize = 52f;
            _text.color = new Color(0.98f, 0.99f, 1f, 1f);
            _text.alignment = TextAlignmentOptions.MidlineLeft;
            _text.raycastTarget = false;
            _text.overflowMode = TextOverflowModes.Overflow;
            _text.textWrappingMode = TextWrappingModes.NoWrap;

            _lastCurvature = AppState.CurvatureAmount;
            _lastHeadLocked = AppState.HeadLocked;
            _lastEcoMode = AppState.EcoMode;
            _lastClockShown = AppState.ClockHudVisible;
            _lastFpsShown = AppState.FpsHudVisible;
            _lastTimerActive = SleepTimer.Active;
            _lastTimerSeconds = SleepTimer.RemainingWholeSeconds;
            _lastUsbText = "";
            _lastUsbLevel = -1;

            RefreshBattery();
            _nextBattery = Time.unscaledTime + 30f;
            RefreshClock();
            ApplyAlignment(true);
        }

        /// <summary>Called when the frame mesh is rebuilt, in metres.</summary>
        public void SetFrame(float width, float height, float viewDistance)
        {
            if (_rect == null)
                return;

            var worldWidth = CanvasWidth * CanvasScale;
            var worldHeight = CanvasHeight * CanvasScale;

            _frameHalfWidth = width * 0.5f;
            _frameWorldWidth = worldWidth;
            _y = height * 0.5f + worldHeight * 0.5f + 0.045f;
            _distance = Mathf.Max(0.1f, viewDistance);

            // Jump straight to the right spot on a frame resize instead of
            // sliding there; only the Follow-head toggle animates.
            ApplyAlignment(true);
            _lastCurvature = AppState.CurvatureAmount;
        }

        /// <summary>
        /// Two fixed spots at the same height. Normal mode: top-left corner.
        /// Follow-head: centred above the picture, because the frame tracks
        /// the head and a corner readout would swing around with it. No
        /// animation on startup - only an explicit toggle slides.
        /// </summary>
        private void ApplyAlignment(bool instant)
        {
            var locked = AppState.HeadLocked;

            _text.alignment = locked ? TextAlignmentOptions.Center : TextAlignmentOptions.MidlineLeft;
            _xTarget = locked
                ? 0f
                : -_frameHalfWidth + _frameWorldWidth * 0.5f + 0.04f;

            if (instant)
            {
                _x = _xTarget;
                _moveProgress = 1f;
                ApplyFold();
            }
            else
            {
                _moveFromX = _x;
                _moveProgress = 0f;
            }
        }

        /// <summary>
        /// Puts the HUD on the bent surface above the projected top-right
        /// corner, tilted with the cylinder so it still reads as part of the
        /// screen. Its scale follows the distance compression so the angular
        /// size stays constant as the screen bends.
        /// </summary>
        private void ApplyFold()
        {
            var point = AppState.CurvaturePoint(_x, _y, _frameHalfWidth, _distance);
            var scale = AppState.CurvatureScale(_x, _frameHalfWidth, _distance);
            var tilt = AppState.CurvatureDegrees(_x, _frameHalfWidth, _distance);

            _rect.localRotation = Quaternion.Euler(0f, tilt, 0f);
            _rect.localPosition = new Vector3(point.x, point.y, point.z - 0.02f);
            _rect.localScale = Vector3.one * (CanvasScale * scale);
        }

        private void Update()
        {
            if (_text == null)
                return;

            // Measure local FPS continuously so the readout is ready whenever
            // the user turns it on.
            var dt = Time.unscaledDeltaTime;
            if (dt > 0f)
            {
                _fpsFrames++;
                _fpsElapsed += dt;
                if (_fpsElapsed >= 1f)
                {
                    _localFps = _fpsFrames / _fpsElapsed;
                    _fpsFrames = 0;
                    _fpsElapsed = 0f;
                }
            }

            // The curvature button changes the screen bend live, so the HUD
            // has to follow it without waiting for a mesh rebuild.
            if (!Mathf.Approximately(_lastCurvature, AppState.CurvatureAmount))
            {
                _lastCurvature = AppState.CurvatureAmount;
                ApplyFold();
            }

            // Follow-head moves the readout to the middle at the same height.
            // A short lerp stops it from teleporting; the text alignment flips
            // at the start so the block stays centred while it travels.
            if (AppState.HeadLocked != _lastHeadLocked)
            {
                _lastHeadLocked = AppState.HeadLocked;
                ApplyAlignment(false);
            }

            if (_moveProgress < 1f)
            {
                _moveProgress = Mathf.Min(1f, _moveProgress + Time.unscaledDeltaTime / 0.25f);
                var t = _moveProgress * _moveProgress * (3f - 2f * _moveProgress);
                _x = Mathf.Lerp(_moveFromX, _xTarget, t);
                ApplyFold();
            }

            var clockShown = AppState.ClockHudVisible;
            var fpsShown = AppState.FpsHudVisible;

            if (_lastEcoMode != AppState.EcoMode)
            {
                _lastEcoMode = AppState.EcoMode;
                Compose();
            }

            if (_lastClockShown != clockShown)
            {
                _lastClockShown = clockShown;
                Compose();
            }

            if (_lastFpsShown != fpsShown)
            {
                _lastFpsShown = fpsShown;
                Compose();
            }

            // Overload warning appears and expires without waiting for the
            // next one-second clock refresh.
            var warningActive = AppState.RenderScaleWarningActive;
            if (_lastWarningActive != warningActive)
            {
                _lastWarningActive = warningActive;
                Compose();
            }

            // Active sleep timer: countdown marker next to the clock, updated
            // as soon as a second ticks over (independent of the 1 s clock).
            var timerActive = SleepTimer.Active;
            var timerSeconds = SleepTimer.RemainingWholeSeconds;
            if (_lastTimerActive != timerActive ||
                (timerActive && _lastTimerSeconds != timerSeconds))
            {
                _lastTimerActive = timerActive;
                _lastTimerSeconds = timerSeconds;
                Compose();
            }

            // USB temperature marker (only while playing from a USB volume):
            // updated when the rounded value, warning level or active state
            // changes, so the HUD is not re-meshed every frame.
            var usbActive = UsbThermalMonitor.Enabled && UsbThermalMonitor.MediaFromUsb;
            var usbText = usbActive ? UsbThermalMonitor.HudText : "";
            var usbLevel = usbActive ? UsbThermalMonitor.Level : -1;
            if (_lastUsbText != usbText || _lastUsbLevel != usbLevel)
            {
                _lastUsbText = usbText;
                _lastUsbLevel = usbLevel;
                Compose();
            }

            // VR video has no room for a cinema HUD; hide it, except keep the
            // readout while Eco is on. An active timer or USB temperature
            // marker also keeps the line up when Clock and FPS are off.
            var visible = (clockShown || fpsShown || timerActive || usbActive) &&
                          (!AppState.IsVrVideo || AppState.EcoMode);
            _group.alpha = visible ? 1f : 0f;
            _group.blocksRaycasts = false;

            if (!visible)
                return;

            if (Time.unscaledTime >= _nextClock)
                RefreshClock();

            if (Time.unscaledTime >= _nextBattery)
            {
                _nextBattery = Time.unscaledTime + 30f;
                RefreshBattery();
            }
        }

        private void RefreshClock()
        {
            _nextClock = Time.unscaledTime + 1f;
            Compose();
        }

        private void RefreshBattery()
        {
            _batteryPercent = ReadBatteryPercent();
            _batteryText = _batteryPercent >= 0 ? $"{_batteryPercent}%" : "--";
            Compose();
        }

        private void Compose()
        {
            if (_text == null)
                return;

            var line = new StringBuilder(72);

            var usbActive = UsbThermalMonitor.Enabled && UsbThermalMonitor.MediaFromUsb;

            if (AppState.ClockHudVisible)
            {
                line.Append(DateTime.Now.ToString("HH:mm"));
                if (usbActive)
                {
                    line.Append("  ");
                    AppendUsbTempReadout(line);
                }
                if (SleepTimer.Active)
                {
                    line.Append("  ");
                    AppendTimerReadout(line);
                }
                line.Append("      ");
                line.Append(_batteryText);
            }
            else
            {
                var wrote = false;
                if (usbActive)
                {
                    AppendUsbTempReadout(line);
                    wrote = true;
                }
                if (SleepTimer.Active)
                {
                    if (wrote)
                        line.Append("  ");
                    AppendTimerReadout(line);
                }
            }

            if (AppState.FpsHudVisible)
            {
                if (line.Length > 0)
                    line.Append("   ");
                if (AppState.OvrMetricsAvailable && AppState.OvrMetricsAverageFps > 0)
                    line.Append(AppState.OvrMetricsAverageFps);
                else if (_localFps > 0f)
                    line.Append(Mathf.RoundToInt(_localFps));
                else
                    line.Append("--");
                line.Append('/');
                if (AppState.OvrMetricsAvailable)
                    line.Append(AppState.OvrMetricsStaleFrames);
                else
                    line.Append("--");

                // Unified headset load (0..100 %) sits right next to FPS and
                // shares its toggle: real app GPU time / frame budget from OVR
                // Metrics when available, otherwise the model estimate.
                // Cyan = comfortable, orange = close to the limit, red = 95 %+.
                var load = Mathf.RoundToInt(Mathf.Clamp(AppState.LoadPercent, 0f, 100f));
                var loadColor = load >= 95 ? "#FF5A4E" : (load >= 80 ? "#FFA638" : "#7CD2FF");
                line.Append("  <size=42><color=").Append(loadColor).Append('>')
                    .Append(load).Append("%</color></size>");
                if (AppState.RenderScaleWarningActive)
                {
                    var warn = AppState.RenderScaleWarningHud;
                    if (!string.IsNullOrEmpty(warn))
                        line.Append("  <size=38><color=#FF5A4E>").Append(warn).Append("</color></size>");
                }
            }

            if (AppState.EcoMode)
            {
                if (line.Length > 0)
                    line.Append("      ");
                line.Append("Eco-mode");
            }

            _text.text = line.ToString();
        }

        /// <summary>Orange "T m:ss" / "T h:mm:ss" countdown next to the clock.</summary>
        private static void AppendTimerReadout(StringBuilder line)
        {
            line.Append("<size=44><color=#FFA638>");
            line.Append(SleepTimer.HudText);
            line.Append("</color></size>");
        }

        /// <summary>Cyan normally, orange when high, red when critical.</summary>
        private static void AppendUsbTempReadout(StringBuilder line)
        {
            var level = UsbThermalMonitor.Level;
            var color = level >= 2 ? "#FF5A4E" : (level == 1 ? "#FFA638" : "#7CD2FF");
            line.Append("<size=44><color=").Append(color).Append('>');
            line.Append(UsbThermalMonitor.HudText);
            line.Append("</color></size>");
        }

        /// <summary>
        /// SystemInfo.batteryLevel is unreliable on some Android builds, so
        /// BatteryManager is asked directly. Unlike a BATTERY_CHANGED receiver
        /// this needs no runtime receiver flags on Android 14+. Returns -1
        /// when neither source knows.
        /// </summary>
        private static int ReadBatteryPercent()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var manager = activity.Call<AndroidJavaObject>("getSystemService", "battery"))
                {
                    if (manager != null)
                    {
                        // BatteryManager.BATTERY_PROPERTY_CAPACITY = 4.
                        var capacity = manager.Call<int>("getIntProperty", 4);

                        if (capacity >= 0 && capacity <= 100)
                            return capacity;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[KuruPlayer] battery read failed: {ex.Message}");
            }
#endif

            var level01 = SystemInfo.batteryLevel;
            return level01 >= 0f ? Mathf.Clamp(Mathf.RoundToInt(level01 * 100f), 0, 100) : -1;
        }
    }
}
