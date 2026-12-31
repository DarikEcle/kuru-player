using System;
using UnityEngine;

namespace KuruPlayer
{
    /// <summary>
    /// USB temperature guard: while a video/audio file from a USB volume is
    /// playing, the HUD shows "USBtemp:NN" next to the clock. A high reading
    /// raises a toast + orange HUD marker; a critical reading pauses playback
    /// and shows the orange alert window. Latches clear after hysteresis so
    /// the warning does not repeat every poll.
    /// </summary>
    public sealed partial class AppUI
    {
        private const float UsbTempAlertSeconds = 20f;

        private string _usbTempPath = "";
        private bool _usbTempActive;
        private float _usbTempPathRefreshAt;
        private bool _usbTempWarnLatched;
        private bool _usbTempCriticalLatched;

        /// <summary>Called every frame from AppUI.Update (also while UI is hidden).</summary>
        private void TickUsbThermal()
        {
            if (!UsbThermalMonitor.Enabled)
            {
                _usbTempActive = false;
                return;
            }
            var fromUsb = IsUsbMediaPlayback();
            UsbThermalMonitor.Tick(Time.unscaledDeltaTime, fromUsb);

            if (!fromUsb)
            {
                _usbTempWarnLatched = false;
                _usbTempCriticalLatched = false;
                return;
            }

            if (!UsbThermalMonitor.HasReading)
                return;

            var temp = UsbThermalMonitor.TemperatureCelsius;
            var warnReset = UsbThermalMonitor.WarningCelsius - UsbThermalMonitor.ResetDropCelsius;
            var critReset = UsbThermalMonitor.CriticalCelsius - UsbThermalMonitor.ResetDropCelsius;
            if (temp < warnReset)
                _usbTempWarnLatched = false;
            if (temp < critReset)
                _usbTempCriticalLatched = false;

            var rounded = Mathf.RoundToInt(temp);

            if (UsbThermalMonitor.IsWarning && !_usbTempWarnLatched)
            {
                _usbTempWarnLatched = true;
                ShowToast($"USB temperature is high: {rounded} C", 4f);
                Debug.Log($"[KuruPlayer] USB temp warning {temp:0.0} C source={UsbThermalMonitor.Source}");
            }

            if (UsbThermalMonitor.IsCritical && !_usbTempCriticalLatched)
            {
                _usbTempCriticalLatched = true;

                var paused = false;
                if (_video != null && _video.IsPlaying)
                {
                    _video.Pause();
                    paused = true;
                }

                var message = $"USB temperature {rounded} C is too high.\n" +
                              (paused ? "Playback paused" : "Playback stopped") +
                              " to let the device cool down.\nPress trigger anywhere or Close.";
                ShowSystemAlert(1, "USB temperature high", message, UsbTempAlertSeconds);
                // Clear the shared timer-alert kind latch so the notice is a
                // pure warning (DismissTimerAlert must not cancel SleepTimer).
                _timerAlertKind = 1;
                Debug.Log($"[KuruPlayer] USB temp critical {temp:0.0} C source={UsbThermalMonitor.Source}: " +
                          (paused ? "playback paused" : "nothing playing"));
            }
        }

        private bool IsUsbMediaPlayback()
        {
            var current = _video != null && !_imageMode ? _video.CurrentPath : null;
            if (string.IsNullOrEmpty(current))
            {
                _usbTempPath = "";
                _usbTempActive = false;
                return false;
            }

            if (!string.Equals(current, _usbTempPath, StringComparison.Ordinal) ||
                Time.unscaledTime >= _usbTempPathRefreshAt)
            {
                _usbTempPathRefreshAt = Time.unscaledTime + 10f;
                _usbTempPath = current;

                var resolved = ResolveSourcePath(current);
                if (string.IsNullOrEmpty(resolved))
                    resolved = current;

                var active = MediaLibrary.IsExternalRootPath(resolved);
                if (active != _usbTempActive)
                    Debug.Log($"[KuruPlayer] USB temperature media={active} path={resolved}");
                _usbTempActive = active;
            }

            return _usbTempActive;
        }
    }
}
