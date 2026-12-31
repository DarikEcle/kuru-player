using System;
using UnityEngine;

namespace KuruPlayer
{
    /// <summary>
    /// C# facade for the Android auto-subtitle pipeline:
    ///   AmbientAutoSubs       - audio decode + TinyASR file transcription + translation
    ///   AmbientTranslateModels - FoxFire Translations (Bergamot) model downloads
    /// All work runs on Java worker threads; the UI polls the JSON status.
    /// </summary>
    public static class AutoSubsBridge
    {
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
        private static AndroidJavaObject Activity()
        {
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                return player.GetStatic<AndroidJavaObject>("currentActivity");
        }

        private static string CallWithActivity(string cls, string method, params object[] extra)
        {
            if (!IsSupported) return "{\"ok\":false,\"error\":\"Android only\"}";
            try
            {
                using (var activity = Activity())
                using (var c = new AndroidJavaClass(cls))
                {
                    var args = new object[extra.Length + 1];
                    args[0] = activity;
                    if (extra.Length > 0) Array.Copy(extra, 0, args, 1, extra.Length);
                    return c.CallStatic<string>(method, args) ?? "";
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] " + cls + "." + method + " failed: " + ex.Message);
                return "{\"ok\":false,\"error\":\"" + Escape(ex.Message) + "\"}";
            }
        }

        private static string CallStatic(string cls, string method, params object[] args)
        {
            if (!IsSupported) return "";
            try
            {
                using (var c = new AndroidJavaClass(cls))
                    return c.CallStatic<string>(method, args) ?? "";
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] " + cls + "." + method + " failed: " + ex.Message);
                return "";
            }
        }
#endif

        public static string StartGenerate(string path, string targetLang)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return CallWithActivity("AmbientAutoSubs", "startGenerate", path ?? "", targetLang ?? "");
#else
            return "{\"ok\":false,\"error\":\"Android only\"}";
#endif
        }

        /// <summary>
        /// Starts auto subtitles for a local file, a loopback proxy URL (SMB /
        /// NFS / WebDAV / media server) or a direct HTTP(S) URL. cacheKey keeps
        /// the output folder stable when the playable URL token changes.
        /// </summary>
        public static string StartGenerate(string path, string targetLang, string cacheKey)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return CallWithActivity("AmbientAutoSubs", "startGenerate",
                path ?? "", targetLang ?? "", cacheKey ?? "");
#else
            return "{\"ok\":false,\"error\":\"Android only\"}";
#endif
        }

        /// <summary>
        /// Offline auto subtitles for the selected audio track (ordinal from the
        /// player's audio track list; -1 = first). Decodes through Media3 +
        /// FFmpeg, so AC-3 / E-AC-3 / DTS / TrueHD work too.
        /// </summary>
        public static string StartGenerate(string path, string targetLang, string cacheKey, int audioOrdinal)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return CallWithActivity("AmbientAutoSubs", "startGenerate",
                path ?? "", targetLang ?? "", cacheKey ?? "", audioOrdinal);
#else
            return "{\"ok\":false,\"error\":\"Android only\"}";
#endif
        }

        /// <summary>
        /// Live captions from the PCM being played right now (Media3 pipeline,
        /// including AC-3 / DTS). startOffsetSeconds is the current playback
        /// position so cue timestamps line up with the film.
        /// </summary>
        public static string StartLive(string targetLang, string cacheKey,
            double startOffsetSeconds, int audioOrdinal)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return CallWithActivity("AmbientAutoSubs", "startLiveGenerate",
                targetLang ?? "", cacheKey ?? "", startOffsetSeconds, audioOrdinal);
#else
            return "{\"ok\":false,\"error\":\"Android only\"}";
#endif
        }

        public static string StartTranslate(string cuesJsonPath, string outSrtPath, string sourceLang, string targetLang)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return CallWithActivity("AmbientAutoSubs", "startTranslate",
                cuesJsonPath ?? "", outSrtPath ?? "", sourceLang ?? "", targetLang ?? "");
#else
            return "{\"ok\":false,\"error\":\"Android only\"}";
#endif
        }

        public static string Poll(string jobId)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            var json = CallStatic("AmbientAutoSubs", "pollJob", jobId ?? "");
            return string.IsNullOrEmpty(json) ? "{\"ok\":false,\"error\":\"Job not found\"}" : json;
#else
            return "{\"ok\":false,\"error\":\"Android only\"}";
#endif
        }

        public static string Cancel(string jobId)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return CallStatic("AmbientAutoSubs", "cancelJob", jobId ?? "");
#else
            return "{\"ok\":false,\"error\":\"Android only\"}";
#endif
        }

        public static string GetSubtitleLanguageState()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return CallWithActivity("AmbientAutoSubs", "getSubtitleLanguageState");
#else
            return "{\"ok\":false,\"error\":\"Android only\"}";
#endif
        }

        public static string CycleSubtitleLanguage()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return CallWithActivity("AmbientAutoSubs", "cycleSubtitleLanguage");
#else
            return "{\"ok\":false,\"error\":\"Android only\"}";
#endif
        }

        public static string StartTranslateModelImport(string folderPath)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return CallWithActivity("AmbientTranslateModels", "startImportFromFolder", folderPath ?? "");
#else
            return "{\"ok\":false,\"error\":\"Android only\"}";
#endif
        }

        public static string DetectSubtitleLanguage(string text)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return CallWithActivity("AmbientAutoSubs", "detectSubtitleLanguage", text ?? "");
#else
            return "{\"ok\":false,\"error\":\"Android only\"}";
#endif
        }

        public static string TranslateStatus(string fromLang, string toLang)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return CallWithActivity("AmbientTranslateModels", "modelStatus", fromLang ?? "", toLang ?? "");
#else
            return "{\"ok\":false,\"error\":\"Android only\"}";
#endif
        }

        public static string StartTranslateDownload(string fromLang, string toLang)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return CallWithActivity("AmbientTranslateModels", "startDownload", fromLang ?? "", toLang ?? "");
#else
            return "{\"ok\":false,\"error\":\"Android only\"}";
#endif
        }

        public static string PollTranslateDownload(string jobId)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            var json = CallStatic("AmbientTranslateModels", "pollJob", jobId ?? "");
            return string.IsNullOrEmpty(json) ? "{\"ok\":false,\"error\":\"Job not found\"}" : json;
#else
            return "{\"ok\":false,\"error\":\"Android only\"}";
#endif
        }

        public static string CancelTranslateDownload(string jobId)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return CallStatic("AmbientTranslateModels", "cancelJob", jobId ?? "");
#else
            return "{\"ok\":false,\"error\":\"Android only\"}";
#endif
        }

        private static string Escape(string text)
        {
            return (text ?? "error").Replace("\\", "\\\\").Replace("\"", "\\\"")
                .Replace("\r", " ").Replace("\n", " ");
        }
    }
}
