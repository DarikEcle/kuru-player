using System.Globalization;
using UnityEngine;

namespace KuruPlayer
{
    /// <summary>
    /// Sleep timer state shared by the settings panel, the timer popup and
    /// the HUD. The configured duration is kept in whole minutes (0..180);
    /// the countdown runs in real (unscaled) seconds and starts as soon as a
    /// non-zero duration is set. The timer is runtime-only and turns itself
    /// off when it expires.
    /// </summary>
    public static class SleepTimer
    {
        public const int MaxMinutes = 180;

        private static int _selectedMinutes;
        private static float _remainingSeconds;

        /// <summary>Configured duration in whole minutes (0 = off).</summary>
        public static int SelectedMinutes => _selectedMinutes;

        public static float RemainingSeconds => _remainingSeconds;

        /// <summary>True while a countdown is running.</summary>
        public static bool Active => _remainingSeconds > 0f;

        /// <summary>Seconds left, rounded up so a fresh timer shows its full duration.</summary>
        public static int RemainingWholeSeconds =>
            _remainingSeconds > 0f ? Mathf.Max(1, Mathf.CeilToInt(_remainingSeconds)) : 0;

        /// <summary>Countdown as m:ss or h:mm:ss (0:00 when idle).</summary>
        public static string CountdownText
        {
            get
            {
                var total = RemainingWholeSeconds;
                if (total <= 0)
                    return "0:00";

                var hours = total / 3600;
                var minutes = (total % 3600) / 60;
                var seconds = total % 60;
                return hours > 0
                    ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", hours, minutes, seconds)
                    : string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", minutes, seconds);
            }
        }

        /// <summary>Short marker shown next to the clock on the HUD.</summary>
        public static string HudText => Active ? "T " + CountdownText : "";

        /// <summary>Sets the whole-minute duration and restarts the countdown.</summary>
        public static void SetMinutes(int minutes)
        {
            minutes = Mathf.Clamp(minutes, 0, MaxMinutes);
            if (minutes == _selectedMinutes && (minutes == 0 || Active))
                return;

            _selectedMinutes = minutes;
            _remainingSeconds = minutes * 60f;
        }

        /// <summary>
        /// Hours mini-window: changes the hour component, preserving the
        /// minutes when possible. At 3 hours the total is capped to 3:00.
        /// </summary>
        public static void AdjustHours(int direction)
        {
            if (direction == 0)
                return;

            var hours = _selectedMinutes / 60;
            var minutes = _selectedMinutes % 60;
            var nextHours = Mathf.Clamp(hours + direction, 0, MaxMinutes / 60);
            if (nextHours == hours)
                return;

            SetMinutes(Mathf.Min(MaxMinutes, nextHours * 60 + minutes));
        }

        /// <summary>
        /// Minutes mini-window: one minute per step, rolling over between
        /// hours and clamping at 0 and 3:00.
        /// </summary>
        public static void AdjustMinutes(int direction)
        {
            if (direction == 0)
                return;

            SetMinutes(_selectedMinutes + direction);
        }

        /// <summary>Counts down. Returns true on the frame the timer expires.</summary>
        public static bool Tick(float deltaSeconds)
        {
            if (_remainingSeconds <= 0f)
                return false;

            if (deltaSeconds > 0f)
                _remainingSeconds -= deltaSeconds;

            if (_remainingSeconds > 0f)
                return false;

            _remainingSeconds = 0f;
            _selectedMinutes = 0;
            return true;
        }

        /// <summary>Disables the timer immediately (0 minutes).</summary>
        public static void Cancel()
        {
            _selectedMinutes = 0;
            _remainingSeconds = 0f;
        }
    }
}
