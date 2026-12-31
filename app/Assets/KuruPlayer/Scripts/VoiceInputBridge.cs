using System;
using UnityEngine;

namespace KuruPlayer
{
    /// <summary>
    /// C# facade for the Android Vosk dictation bridge (AmbientVoiceInput.java).
    /// The model is unpacked on the first press and loaded only while a
    /// dictation session is active; the native side releases the model and the
    /// microphone before reporting Done, Error or Idle.
    /// </summary>
    public static class VoiceInputBridge
    {
        public enum State
        {
            Idle = 0,
            Preparing = 1,
            Loading = 2,
            Listening = 3,
            Finishing = 4,
            Done = 5,
            Error = 6
        }

        public static bool IsSupported
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return Application.platform == RuntimePlatform.Android;
#else
                return false;
#endif
            }
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private static AndroidJavaClass _bridge;

        private static AndroidJavaClass Bridge
        {
            get
            {
                if (_bridge == null)
                    _bridge = new AndroidJavaClass("AmbientVoiceInput");
                return _bridge;
            }
        }

        private static AndroidJavaObject CurrentActivity()
        {
            using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                return unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
        }
#endif

        public static bool Start()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!IsSupported) return false;
            try
            {
                using (var activity = CurrentActivity())
                    return Bridge.CallStatic<bool>("start", activity);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] Voice start failed: " + ex.Message);
                return false;
            }
#else
            return false;
#endif
        }

        public static void Stop()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!IsSupported) return;
            try { Bridge.CallStatic("stop"); }
            catch (Exception ex) { Debug.LogWarning("[KuruPlayer] Voice stop failed: " + ex.Message); }
#endif
        }

        public static void Cancel()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!IsSupported) return;
            try { Bridge.CallStatic("cancel"); }
            catch (Exception ex) { Debug.LogWarning("[KuruPlayer] Voice cancel failed: " + ex.Message); }
#endif
        }

        public static State GetState()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!IsSupported) return State.Idle;
            try
            {
                var value = Bridge.CallStatic<int>("getState");
                if (value < (int)State.Idle || value > (int)State.Error)
                    return State.Idle;
                return (State)value;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] Voice state failed: " + ex.Message);
                return State.Idle;
            }
#else
            return State.Idle;
#endif
        }

        public static string GetPartial()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!IsSupported) return "";
            try { return Bridge.CallStatic<string>("getPartial") ?? ""; }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] Voice partial failed: " + ex.Message);
                return "";
            }
#else
            return "";
#endif
        }

        public static string TakeResult()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!IsSupported) return null;
            try { return Bridge.CallStatic<string>("takeResult"); }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] Voice result failed: " + ex.Message);
                return null;
            }
#else
            return null;
#endif
        }

        public static string TakeError()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!IsSupported) return null;
            try { return Bridge.CallStatic<string>("takeError"); }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] Voice error failed: " + ex.Message);
                return ex.Message;
            }
#else
            return null;
#endif
        }

        // ------------------------------------------------------ model management
        // Java returns JSON strings; the UI parses them with JsonUtility so
        // all file / network work stays in Android's process and away from
        // Unity's main thread for downloads/imports.

        public static string GetEngine()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!IsSupported) return "tinyasr";
            try
            {
                using (var activity = CurrentActivity())
                    return Bridge.CallStatic<string>("getEngine", activity) ?? "tinyasr";
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] Voice engine read failed: " + ex.Message);
                return "tinyasr";
            }
#else
            return "tinyasr";
#endif
        }

        public static string SetEngine(string engine) =>
            CallWithActivity("setEngine", engine ?? "tinyasr");

        public static string GetSpeechLanguage()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!IsSupported) return "auto";
            try
            {
                using (var activity = CurrentActivity())
                    return Bridge.CallStatic<string>("getLanguageMode", activity) ?? "auto";
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] Speech language read failed: " + ex.Message);
                return "auto";
            }
#else
            return "auto";
#endif
        }

        public static string SetSpeechLanguage(string mode) =>
            CallWithActivity("setLanguageMode", mode ?? "auto");

        public static string ListModels() => CallWithActivity("listModels");

        public static string ScanCatalog() => CallWithActivity("scanCatalog");

        public static string SelectModel(string id) =>
            CallWithActivity("selectModel", id ?? "");

        public static string DeleteModel(string id) =>
            CallWithActivity("deleteModel", id ?? "");

        public static string StartDownload(string id) =>
            CallWithActivity("startDownload", id ?? "");

        public static string StartInstallFromPath(string path) =>
            CallWithActivity("startInstallFromPath", path ?? "");

        public static string PollJob(string jobId) =>
            CallStaticText("pollJob", jobId ?? "");

        public static string CancelJob(string jobId) =>
            CallStaticText("cancelJob", jobId ?? "");

        private static string CallWithActivity(string method, params object[] extra)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!IsSupported) return ErrorJson("Android only");
            try
            {
                using (var activity = CurrentActivity())
                {
                    var args = new object[extra.Length + 1];
                    args[0] = activity;
                    if (extra.Length > 0) Array.Copy(extra, 0, args, 1, extra.Length);
                    return Bridge.CallStatic<string>(method, args) ?? "";
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] Voice " + method + " failed: " + ex.Message);
                return ErrorJson(ex.Message);
            }
#else
            return ErrorJson("Android only");
#endif
        }

        /// <summary>Debug: native TinyASR load + optional raw PCM (float32 LE 16 kHz mono) transcription.</summary>
        public static string TinyAsrSelfTest(string rawPcmPath)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!IsSupported) return "Android only";
            try
            {
                using (var activity = CurrentActivity())
                using (var tiny = new AndroidJavaClass("AmbientTinyAsr"))
                    return tiny.CallStatic<string>("selfTest", activity, rawPcmPath ?? "") ?? "";
            }
            catch (Exception ex)
            {
                return "tinyasr selftest failed: " + ex.Message;
            }
#else
            return "Android only";
#endif
        }

        private static string CallStaticText(string method, params object[] args)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!IsSupported) return ErrorJson("Android only");
            try { return Bridge.CallStatic<string>(method, args) ?? ""; }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] Voice " + method + " failed: " + ex.Message);
                return ErrorJson(ex.Message);
            }
#else
            return ErrorJson("Android only");
#endif
        }

        private static string ErrorJson(string message)
        {
            var text = (message ?? "error").Replace("\\", "\\\\").Replace("\"", "\\\"")
                .Replace("\r", " ").Replace("\n", " ");
            return "{\"ok\":false,\"error\":\"" + text + "\"}";
        }
    }
}
