using System;
using UnityEngine;

namespace KuruPlayer
{
    /// <summary>
    /// USB temperature monitor for playback from a USB drive. Polls the Java
    /// AmbientUsbTemp helper (USB thermal sysfs when readable, otherwise the
    /// battery/charging temperature as a proxy on Horizon OS) every few
    /// seconds and exposes the value to the HUD and to the overheat guard.
    /// </summary>
    public static class UsbThermalMonitor
    {
        /// <summary>Disabled: the battery/charging proxy is misleading on Quest.</summary>
        public const bool Enabled = false;
        public const float WarningCelsius = 60f;
        public const float CriticalCelsius = 65f;
        /// <summary>Hysteresis: latches clear only after dropping this much.</summary>
        public const float ResetDropCelsius = 5f;

        private const float PollInterval = 3f;

        /// <summary>True while the currently playing video/audio file is on a USB volume.</summary>
        public static bool MediaFromUsb { get; private set; }

        /// <summary>Latest temperature in Celsius, or NaN when unknown/not USB.</summary>
        public static float TemperatureCelsius { get; private set; } = float.NaN;

        /// <summary>"usb" when the real USB sensor was readable, "battery" for the proxy.</summary>
        public static string Source { get; private set; } = "";

        public static bool HasReading =>
            !float.IsNaN(TemperatureCelsius) && TemperatureCelsius > -40f && TemperatureCelsius < 150f;

        public static bool IsWarning => HasReading && TemperatureCelsius >= WarningCelsius;
        public static bool IsCritical => HasReading && TemperatureCelsius >= CriticalCelsius;

        public static int Level => !HasReading ? 0 : TemperatureCelsius >= CriticalCelsius ? 2 : TemperatureCelsius >= WarningCelsius ? 1 : 0;

        public static string HudText =>
            HasReading ? "USBtemp:" + Mathf.RoundToInt(TemperatureCelsius) : "USBtemp:--";

        private static AndroidJavaClass _cls;
        private static bool _initTried;
        private static bool _errorLogged;
        private static float _nextPoll;

        /// <summary>Called every frame from AppUI.Update.</summary>
        public static void Tick(float unscaledDeltaTime, bool fromUsb)
        {
            if (fromUsb != MediaFromUsb)
            {
                MediaFromUsb = fromUsb;
                _nextPoll = 0f;
                if (!fromUsb)
                {
                    TemperatureCelsius = float.NaN;
                    Source = "";
                }
            }

            if (!fromUsb)
                return;

            _nextPoll -= unscaledDeltaTime;
            if (_nextPoll > 0f)
                return;

            _nextPoll = PollInterval;
            Poll();
        }

        public static void Reset()
        {
            MediaFromUsb = false;
            TemperatureCelsius = float.NaN;
            Source = "";
            _nextPoll = 0f;
        }

        private static void Poll()
        {
            if (Application.platform != RuntimePlatform.Android || Application.isEditor)
            {
                TemperatureCelsius = float.NaN;
                Source = "";
                return;
            }

            try
            {
                if (!_initTried)
                {
                    _initTried = true;
                    try { _cls = new AndroidJavaClass("AmbientUsbTemp"); }
                    catch (Exception ex)
                    {
                        _cls = null;
                        if (!_errorLogged)
                        {
                            _errorLogged = true;
                            Debug.LogWarning("[KuruPlayer] USB temperature helper unavailable: " + ex.Message);
                        }
                    }
                }

                if (_cls == null)
                {
                    TemperatureCelsius = float.NaN;
                    Source = "";
                    return;
                }

                var value = _cls.CallStatic<float>("readCelsius");
                var source = _cls.CallStatic<string>("source") ?? "";
                if (!float.IsNaN(value) && value > -40f && value < 150f)
                {
                    TemperatureCelsius = value;
                    Source = source;
                }
                else
                {
                    TemperatureCelsius = float.NaN;
                    Source = "";
                }
            }
            catch (Exception ex)
            {
                TemperatureCelsius = float.NaN;
                Source = "";
                if (!_errorLogged)
                {
                    _errorLogged = true;
                    Debug.LogWarning("[KuruPlayer] USB temperature read failed: " + ex.Message);
                }
            }
        }
    }
}
