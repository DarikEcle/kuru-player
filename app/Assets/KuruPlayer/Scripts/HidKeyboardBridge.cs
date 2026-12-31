using System.Collections.Generic;
using UnityEngine;

namespace KuruPlayer
{
    /// <summary>
    /// Physical (USB/Bluetooth HID) keyboard input for Quest. Reads Unity's
    /// legacy Input (active because Active Input Handling includes the old
    /// system) and remaps latin keystrokes to the selected layout: English,
    /// Russian (phonetic) or Tatar.
    /// </summary>
    public static class HidKeyboardBridge
    {
        public enum Layout { English, Russian, Tatar }
        public enum LayoutPreference { Auto, English, Russian, Tatar }

        private const string PrefKey = "kuruplayer.kbd_layout";
        private static bool _prefLoaded;
        private static LayoutPreference _preference = LayoutPreference.Auto;

        public static Layout CurrentLayout { get; private set; } = Layout.English;

        public static LayoutPreference Preference
        {
            get
            {
                LoadPreference();
                return _preference;
            }
        }

        private static void LoadPreference()
        {
            if (_prefLoaded) return;
            _prefLoaded = true;
            var raw = PlayerPrefs.GetInt(PrefKey, 0);
            _preference = raw < 0 || raw > (int)LayoutPreference.Tatar
                ? LayoutPreference.Auto
                : (LayoutPreference)raw;
        }

        public static void SetPreference(LayoutPreference preference)
        {
            _preference = preference;
            _prefLoaded = true;
            PlayerPrefs.SetInt(PrefKey, (int)preference);
            PlayerPrefs.Save();
            ApplyPreference();
            Debug.Log("[KuruPlayer] keyboard layout preference: " + preference + " -> " + CurrentLayout);
        }

        /// <summary>Restores the default Auto layout preference (used by Reset settings).</summary>
        public static void ResetPreference()
        {
            _preference = LayoutPreference.Auto;
            _prefLoaded = true;
            PlayerPrefs.DeleteKey(PrefKey);
            PlayerPrefs.Save();
            ApplyPreference();
        }

        public static void CycleLayoutPreference()
        {
            var next = (LayoutPreference)(((int)Preference + 1) % 4);
            SetPreference(next);
        }

        /// <summary>Re-evaluates the Auto layout from the current speech language setting.</summary>
        public static void RefreshLayoutFromPreference()
        {
            LoadPreference();
            ApplyPreference();
        }

        private static void ApplyPreference()
        {
            switch (_preference)
            {
                case LayoutPreference.English:
                    CurrentLayout = Layout.English;
                    break;
                case LayoutPreference.Russian:
                    CurrentLayout = Layout.Russian;
                    break;
                case LayoutPreference.Tatar:
                    CurrentLayout = Layout.Tatar;
                    break;
                default:
                    CurrentLayout = ResolveAutoLayout();
                    break;
            }
        }

        private static Layout ResolveAutoLayout()
        {
            var code = "auto";
            try { code = VoiceInputBridge.GetSpeechLanguage() ?? "auto"; }
            catch { }
            code = (code ?? "auto").Trim().ToLowerInvariant();
            if (code == "ru") return Layout.Russian;
            if (code == "tt" || code == "ba") return Layout.Tatar;
            return Layout.English;
        }

        public static string PreferenceLabel()
        {
            switch (Preference)
            {
                case LayoutPreference.English: return "English";
                case LayoutPreference.Russian: return "Russian";
                case LayoutPreference.Tatar: return "Tatar";
                default: return "Auto";
            }
        }

        private static readonly Dictionary<char, char> EnToRu = new Dictionary<char, char>
        {
            {'q','й'},{'w','ц'},{'e','у'},{'r','к'},{'t','е'},{'y','н'},
            {'u','г'},{'i','ш'},{'o','щ'},{'p','з'},{'[','х'},{']','ъ'},
            {'a','ф'},{'s','ы'},{'d','в'},{'f','а'},{'g','п'},{'h','р'},
            {'j','о'},{'k','л'},{'l','д'},{';','ж'},{'\'','э'},
            {'z','я'},{'x','ч'},{'c','с'},{'v','м'},{'b','и'},{'n','т'},
            {'m','ь'},{'\\','ю'},{'`','ё'},
            {'Q','Й'},{'W','Ц'},{'E','У'},{'R','К'},{'T','Е'},{'Y','Н'},
            {'U','Г'},{'I','Ш'},{'O','Щ'},{'P','З'},{'{','Х'},{'}','Ъ'},
            {'A','Ф'},{'S','Ы'},{'D','В'},{'F','А'},{'G','П'},{'H','Р'},
            {'J','О'},{'K','Л'},{'L','Д'},{':','Ж'},{'"','Э'},
            {'Z','Я'},{'X','Ч'},{'C','С'},{'V','М'},{'B','И'},{'N','Т'},
            {'M','Ь'},{'|','Ю'},{'~','Ё'}
        };

        // Tatar layout: Russian keys with the Tatar-specific letters swapped in.
        private static readonly Dictionary<char, char> RuToTt = new Dictionary<char, char>
        {
            {'ы','ә'},{'э','ө'},{'ю','ү'},{'ж','җ'},{'н','ң'},{'х','һ'},
            {'Ы','Ә'},{'Э','Ө'},{'Ю','Ү'},{'Ж','Җ'},{'Н','Ң'},{'Х','Һ'}
        };

        public static string LayoutLabel()
        {
            switch (CurrentLayout)
            {
                case Layout.Russian: return "RU";
                case Layout.Tatar: return "TT";
                default: return "EN";
            }
        }

        public static void SetLayout(Layout layout)
        {
            CurrentLayout = layout;
            Debug.Log("[KuruPlayer] HID keyboard layout: " + layout);
        }

        public static Layout CycleLayout()
        {
            var next = CurrentLayout == Layout.Tatar
                ? Layout.English
                : (Layout)((int)CurrentLayout + 1);
            SetLayout(next);
            return next;
        }

        public static char MapChar(char c)
        {
            switch (CurrentLayout)
            {
                case Layout.Russian:
                    return EnToRu.TryGetValue(c, out var ru) ? ru : c;
                case Layout.Tatar:
                    var mid = EnToRu.TryGetValue(c, out var r) ? r : c;
                    return RuToTt.TryGetValue(mid, out var tt) ? tt : mid;
                default:
                    return c;
            }
        }

        /// <summary>
        /// Drains the pending HID input. Special keys are reported by name:
        /// Enter, Backspace, Tab, Escape, Left, Right, Up, Down, Home, End,
        /// Delete. Enter/Backspace/Tab come only from Input.inputString — the
        /// GetKeyDown checks would duplicate them (double backspace per frame).
        /// </summary>
        public static List<(char c, string special)> ReadPendingInput()
        {
            var result = new List<(char, string)>();

            var inputString = Input.inputString;
            foreach (var c in inputString)
            {
                if (c == '\n') result.Add((c, "Enter"));
                else if (c == '\b') result.Add((c, "Backspace"));
                else if (c == '\t') result.Add((c, "Tab"));
                else if (c == 27) result.Add((c, "Escape"));
                else if (c == '\r') { /* CR before LF on some keyboards: skip */ }
                else result.Add((MapChar(c), null));
            }

            if (Input.GetKeyDown(KeyCode.LeftArrow)) result.Add(((char)0, "Left"));
            if (Input.GetKeyDown(KeyCode.RightArrow)) result.Add(((char)0, "Right"));
            if (Input.GetKeyDown(KeyCode.UpArrow)) result.Add(((char)0, "Up"));
            if (Input.GetKeyDown(KeyCode.DownArrow)) result.Add(((char)0, "Down"));
            if (Input.GetKeyDown(KeyCode.Home)) result.Add(((char)0, "Home"));
            if (Input.GetKeyDown(KeyCode.End)) result.Add(((char)0, "End"));
            if (Input.GetKeyDown(KeyCode.Delete)) result.Add(((char)0, "Delete"));
            if (Input.GetKeyDown(KeyCode.Escape)) result.Add(((char)27, "Escape"));

            return result;
        }
    }
}
