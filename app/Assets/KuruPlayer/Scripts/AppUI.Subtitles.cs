using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KuruPlayer
{
    /// <summary>
    /// Subtitle controls inside the Audio &amp; Subtitles (Tracks) wing, plus
    /// the modal browser used to attach an external .srt/.vtt/.ass/.ssa file.
    /// Timing, scale and colour live in AppState and are polled by both
    /// subtitle overlays, so they also work for PGS bitmap subtitles.
    /// </summary>
    public sealed partial class AppUI
    {
        private TextMeshProUGUI _audioDelayLabel;
        private TextMeshProUGUI _subtitleDelayLabel;
        private EqFader _subtitleScaleFader;
        private readonly List<Image> _subtitleColorSwatches = new List<Image>();
        private readonly List<TextMeshProUGUI> _subtitleColorLabels = new List<TextMeshProUGUI>();

        private const int SubtitlePickerPageSize = 10;
        private const float SubtitlePickerRowStep = 36f;
        private const float SubtitlePickerWidth = 860f;
        private const float SubtitlePickerHeight = 620f;
        private const float SubtitlePickerListWidth = SubtitlePickerWidth - 36f;

        private GameObject _subtitlePickerPanel;
        private RectTransform _subtitlePickerList;
        private TextMeshProUGUI _subtitlePickerPath;
        private TextMeshProUGUI _subtitlePickerPageLabel;
        private UiScrollBar _subtitlePickerScrollBar;
        private TextMeshProUGUI _subtitlePickerStatus;
        private readonly List<GameObject> _subtitlePickerRows = new List<GameObject>();
        private readonly List<string> _subtitlePickerPaths = new List<string>();
        private readonly List<bool> _subtitlePickerIsDir = new List<bool>();
        private readonly List<string> _subtitlePickerNames = new List<string>();
        private string _subtitlePickerFolder = string.Empty;
        private int _subtitlePickerPage;

        // ------------------------------------------------- Tracks wing controls

        /// <summary>
        /// A/V audio sync offset, right below the audio track list. Positive
        /// values play audio later than the picture, negative earlier.
        /// </summary>
        private void BuildAudioDelayControls(RectTransform panel)
        {
            _audioDelayLabel = CreateText(panel, "AudioDelayLabel", "Audio delay: 0.00 s",
                14f, TextAlignmentOptions.Left, TextMain);
            PlaceTopLeft(_audioDelayLabel.rectTransform, 20f, 284f, 196f, 22f);

            var labels = new[] { "-0.5", "-0.1", "+0.1", "+0.5", "Reset" };
            var steps = new[] { -0.5f, -0.1f, 0.1f, 0.5f, 0f };

            for (var i = 0; i < labels.Length; i++)
            {
                var step = steps[i];
                var reset = i == labels.Length - 1;

                CreateButton(panel, "AudioDelay_" + i, labels[i],
                    222f + i * 56f, 282f, 52f, 28f, () =>
                    {
                        if (reset)
                            AppState.SetAudioDelay(0f);
                        else
                            AppState.NudgeAudioDelay(step);
                    }, RowFill, 13f);
            }
        }

        private void BuildSubtitleControls(RectTransform panel)
        {
            _subtitleDelayLabel = CreateText(panel, "SubtitleDelayLabel", "Subtitle delay: 0.00 s",
                14.5f, TextAlignmentOptions.Left, TextMain);
            PlaceTopLeft(_subtitleDelayLabel.rectTransform, 20f, 455f, 480f, 20f);

            var delayLabels = new[] { "-0.5", "-0.1", "+0.1", "+0.5", "Reset" };
            var delaySteps = new[] { -0.5f, -0.1f, 0.1f, 0.5f, 0f };

            for (var i = 0; i < delayLabels.Length; i++)
            {
                var step = delaySteps[i];
                var reset = i == delayLabels.Length - 1;

                CreateButton(panel, "SubtitleDelay_" + i, delayLabels[i],
                    20f + i * 98f, 476f, 88f, 26f, () =>
                    {
                        if (reset)
                            AppState.SetSubtitleDelay(0f);
                        else
                            AppState.NudgeSubtitleDelay(step);
                    }, RowFill, 13.5f);
            }

            _subtitleScaleFader = EqFader.Create(panel, "Subtitle scale", 10, 506f,
                AppState.SubtitleScaleMin, AppState.SubtitleScaleMax, 20f, 480f);
            _subtitleScaleFader.Set(AppState.SubtitleScale);
            _faders.Add(_subtitleScaleFader);

            for (var i = 0; i < AppState.SubtitleColorCount; i++)
            {
                var index = i;
                var button = CreateButton(panel, "SubtitleColor_" + i, AppState.SubtitleColorNames[i],
                    20f + i * 98f, 556f, 88f, 28f,
                    () => AppState.SetSubtitleColor(index), AppState.SubtitleTintAt(i), 13.5f);

                _subtitleColorSwatches.Add(button.GetComponent<Image>());
                _subtitleColorLabels.Add(button.GetComponentInChildren<TextMeshProUGUI>());
            }

            CreateButton(panel, "LoadExternalSubtitle", "Load external subtitle  (.srt .vtt .ass .ssa .idx)",
                20f, 587f, 480f, 30f, ShowSubtitlePicker, RowFill, 14.5f);
        }

        // ------------------------------------------------------- auto subtitles
        [Serializable]
        private sealed class AutoSubsReply
        {
            public bool ok;
            public string error = "";
            public string jobId = "";
            public string state = "";
            public int progress;
            public long bytes;
            public long total;
            public string message = "";
            public string missingModels = "";
            public string sourceLang = "";
            public string targetLang = "";
            public string originalSrt = "";
            public string translatedSrt = "";
            public string cuesJson = "";
            public int cueCount;
        }

        [Serializable]
        private sealed class TranslateStatusReply
        {
            public bool ok;
            public string error = "";
            public string from = "";
            public string to = "";
            public bool installed;
            public long sizeBytes;
        }

        private static readonly string[] AutoSubsTargetCodes = { "", "ru", "en", "es", "fr", "it", "pt", "ja" };
        private static readonly string[] AutoSubsTargetNames =
            { "Original only", "Русский", "English", "Español", "Français", "Italiano", "Português", "日本語" };
        private const string AutoSubsTargetKey = "kuruplayer.autosubtarget";

        private int _autoSubsTargetIndex;
        [Serializable]
        private sealed class SubtitleLanguageState
        {
            public bool ok;
            public string error = "";
            public string model = "";
            public string language = "";
        }

        [Serializable]
        private sealed class LanguageDetectReply
        {
            public bool ok;
            public string error = "";
            public string language = "";
        }

        private TextMeshProUGUI _autoSubsGenerateLabel;
        private TextMeshProUGUI _autoSubsLiveLabel;
        private double _autoSubsLiveLastTime;
        private bool _autoSubsLiveClockValid;
        private TextMeshProUGUI _autoSubsSearchLabel;
        private TextMeshProUGUI _autoSubsTargetLabel;
        private TextMeshProUGUI _autoSubsActionLabel;
        private TextMeshProUGUI _autoSubsStatusLabel;
        private string _autoSubsSearchModel = "";
        private string _autoSubsSearchLanguage = "auto";
        private int _autoSubsLiveCount;
        private int _autoSubsLiveTranslatedCount;
        private bool _autoSubsLiveTrackShown;

        private bool _autoSubsJobRunning;
        private string _autoSubsJobId = "";
        private string _autoSubsJobKind = "";
        private float _autoSubsPollTimer;
        private int _autoSubsProgress;
        private string _autoSubsMessage = "";
        private string _autoSubsVideoKey = "";
        private string _autoSubsSourceLang = "";
        private string _autoSubsCuesJson = "";
        private string _autoSubsOriginalSrt = "";
        private string _autoSubsTranslatedSrt = "";
        private string _autoSubsTranslateCuesJson = "";
        private string _autoSubsTranslateSourceLang = "";
        private string _autoSubsTranslateLabel = "";
        private bool _autoSubsTranslateIsEmbedded;
        private readonly List<string[]> _autoSubsPendingPairs = new List<string[]>();

        private void BuildAutoSubsControls(RectTransform panel)
        {
            _autoSubsTargetIndex = Mathf.Clamp(PlayerPrefs.GetInt(AutoSubsTargetKey, 1), 0,
                AutoSubsTargetCodes.Length - 1);
            if (PlayerPrefs.GetInt(AutoSubsTargetKey, -1) < 0)
                _autoSubsTargetIndex = 1; // default: Русский (the headset is usually Russian)

            var header = CreateText(panel, "AutoSubsHeader", "AUTO SUBTITLES (TinyASR)", 15,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(header.rectTransform, 20f, 620f, 400f, 20f);

            // Two columns: language/cadence controls must not require opening
            // the keyboard; these settings are independent from Mic settings.
            var search = CreateButton(panel, "AutoSubsSearchLang", "Search: Auto",
                20f, 642f, 236f, 26f, CycleAutoSubsSearchLanguage, RowFill, 12.5f);
            StyleRow(search, TextAlignmentOptions.Center);
            _autoSubsSearchLabel = search.GetComponentInChildren<TextMeshProUGUI>();

            var generate = CreateButton(panel, "AutoSubsGenerate", "Generate subtitles",
                264f, 642f, 236f, 26f, OnAutoSubsGeneratePressed, RowFill, 13f);
            _autoSubsGenerateLabel = generate.GetComponentInChildren<TextMeshProUGUI>();

            var target = CreateButton(panel, "AutoSubsTarget", "Translate to: Русский",
                20f, 672f, 236f, 26f, CycleAutoSubsTarget, RowFill, 13f);
            _autoSubsTargetLabel = target.GetComponentInChildren<TextMeshProUGUI>();

            var action = CreateButton(panel, "AutoSubsAction", "Translate",
                264f, 672f, 236f, 26f, OnAutoSubsActionPressed, RowFill, 13f);
            _autoSubsActionLabel = action.GetComponentInChildren<TextMeshProUGUI>();

            var install = CreateButton(panel, "AutoSubsInstallModel", "Install translation model from device",
                20f, 702f, 296f, 26f, ShowTranslationModelPicker, RowFill, 12.5f);

            // Live captions: transcribe the audio as it plays (works for AC-3 /
            // DTS too, because the player's own Media3/FFmpeg pipeline is the
            // audio source). Shares the row with the model-install button so
            // the status text and the TRACKS hints below it never get covered.
            var live = CreateButton(panel, "AutoSubsLive", "Live subtitles (AC-3/DTS)",
                324f, 702f, 176f, 26f, OnAutoSubsLivePressed, RowFill, 12f);
            _autoSubsLiveLabel = live.GetComponentInChildren<TextMeshProUGUI>();

            _autoSubsStatusLabel = CreateText(panel, "AutoSubsStatus", "", 12.5f,
                TextAlignmentOptions.TopLeft, TextDim);
            _autoSubsStatusLabel.textWrappingMode = TextWrappingModes.Normal;
            _autoSubsStatusLabel.overflowMode = TextOverflowModes.Ellipsis;
            PlaceTopLeft(_autoSubsStatusLabel.rectTransform, 20f, 732f, 480f, 48f);

            RefreshAutoSubsSearchState();
            RefreshAutoSubsLabels();
        }

        private void RefreshAutoSubsSearchState()
        {
            var json = AutoSubsBridge.GetSubtitleLanguageState();
            SubtitleLanguageState state = null;
            try { state = JsonUtility.FromJson<SubtitleLanguageState>(json); } catch { }
            if (state != null && state.ok)
            {
                _autoSubsSearchModel = state.model ?? "";
                _autoSubsSearchLanguage = string.IsNullOrEmpty(state.language) ? "auto" : state.language;
            }
        }

        private void CycleAutoSubsSearchLanguage()
        {
            if (_autoSubsJobRunning) return;
            var json = AutoSubsBridge.CycleSubtitleLanguage();
            SubtitleLanguageState state = null;
            try { state = JsonUtility.FromJson<SubtitleLanguageState>(json); } catch { }
            if (state == null || !state.ok)
            {
                _autoSubsMessage = "Cannot change subtitle language: " +
                    (state != null && !string.IsNullOrEmpty(state.error) ? state.error : "bad reply");
                RefreshAutoSubsLabels();
                return;
            }
            _autoSubsSearchModel = state.model ?? "";
            _autoSubsSearchLanguage = string.IsNullOrEmpty(state.language) ? "auto" : state.language;
            _autoSubsMessage = "Subtitle search language: " + AutoSubsLanguageName(_autoSubsSearchLanguage);
            RefreshAutoSubsLabels();
        }

        private void ShowTranslationModelPicker()
        {
            if (_autoSubsJobRunning)
            {
                _autoSubsMessage = "Wait for the current auto-subtitles task to finish.";
                RefreshAutoSubsLabels();
                return;
            }
            ShowVoiceModelPickerForTranslation();
        }

        private void InstallTranslationModelFromFolder(string folder)
        {
            var json = AutoSubsBridge.StartTranslateModelImport(folder);
            AutoSubsReply reply = null;
            try { reply = JsonUtility.FromJson<AutoSubsReply>(json); } catch { }
            if (reply == null || !reply.ok || string.IsNullOrEmpty(reply.jobId))
            {
                _autoSubsMessage = "Cannot install translation model: " +
                    (reply != null && !string.IsNullOrEmpty(reply.error) ? reply.error : "bad reply");
                RefreshAutoSubsLabels();
                return;
            }
            _autoSubsJobRunning = true;
            _autoSubsJobId = reply.jobId;
            _autoSubsJobKind = "import";
            _autoSubsProgress = 0;
            _autoSubsPollTimer = 0f;
            _autoSubsMessage = "Installing translation model from device...";
            RefreshAutoSubsLabels();
        }

        private void UpdateAutoSubsLiveTrack(AutoSubsReply reply)
        {
            if (_video == null || string.IsNullOrEmpty(reply.originalSrt)) return;
            if (reply.cueCount <= _autoSubsLiveCount) return;
            if (!string.IsNullOrEmpty(reply.sourceLang)) _autoSubsSourceLang = reply.sourceLang;
            if (!File.Exists(reply.originalSrt)) return;
            List<SubtitleCue> cues = null;
            try { cues = SubtitleParser.ParseFile(reply.originalSrt); } catch { }
            if (cues == null || cues.Count == 0) return;
            _autoSubsLiveCount = cues.Count;
            _video.ShowGeneratedSubtitleTrack("Auto (" + _autoSubsSourceLang + ")", cues,
                !_autoSubsLiveTrackShown);
            _autoSubsLiveTrackShown = true;
            _autoSubsMessage = "Transcribing (" + _autoSubsSourceLang + ")... " + cues.Count + " cues ready";
        }

        private void UpdateAutoSubsLiveTranslated(AutoSubsReply reply)
        {
            if (_video == null || string.IsNullOrEmpty(reply.translatedSrt)) return;
            if (!File.Exists(reply.translatedSrt)) return;
            List<SubtitleCue> cues = null;
            try { cues = SubtitleParser.ParseFile(reply.translatedSrt); } catch { }
            if (cues == null || cues.Count == 0) return;
            if (cues.Count <= _autoSubsLiveTranslatedCount && _autoSubsLiveTrackShown) return;
            if (!_autoSubsTranslateIsEmbedded && !string.IsNullOrEmpty(reply.sourceLang))
                _autoSubsSourceLang = reply.sourceLang;
            var source = _autoSubsTranslateIsEmbedded
                ? _autoSubsTranslateSourceLang
                : _autoSubsSourceLang;
            var target = string.IsNullOrEmpty(reply.targetLang) ? AutoSubsTargetCode : reply.targetLang;
            _autoSubsLiveTranslatedCount = cues.Count;
            _autoSubsTranslatedSrt = reply.translatedSrt;
            var trackName = _autoSubsTranslateIsEmbedded
                ? _autoSubsTranslateLabel + " → " + AutoSubsLanguageName(target)
                : "Auto " + AutoSubsLanguageName(source) + "→" + AutoSubsLanguageName(target);
            _video.ShowGeneratedSubtitleTrack(trackName, cues, !_autoSubsLiveTrackShown);
            _autoSubsLiveTrackShown = true;
            _autoSubsMessage = (_autoSubsJobKind == "translate"
                ? "Translating subtitles... " : "Transcribing + translating... ") +
                cues.Count + " cues ready";
        }

        /// <summary>Resolves the source language of existing subtitle text.</summary>
        private string DetectSubtitleTextLanguage(List<SubtitleCue> cues, string trackLanguage)
        {
            if (cues == null || cues.Count == 0) return "";
            var sample = new StringBuilder();
            for (var i = 0; i < cues.Count && sample.Length < 4000; i++)
            {
                if (!string.IsNullOrEmpty(cues[i].Text))
                {
                    sample.Append(cues[i].Text).Append(' ');
                }
            }
            if (sample.Length == 0) return "";
            var json = AutoSubsBridge.DetectSubtitleLanguage(sample.ToString());
            LanguageDetectReply reply = null;
            try { reply = JsonUtility.FromJson<LanguageDetectReply>(json); } catch { }
            var detected = reply != null && reply.ok ? AutoSubsNormalizeLang(reply.language) : "";
            if (!string.IsNullOrEmpty(detected)) return detected;
            return NormalizeSubtitleLanguageCode(trackLanguage);
        }

        private static string NormalizeSubtitleLanguageCode(string code)
        {
            var low = AutoSubsNormalizeLang(code);
            switch (low)
            {
                case "rus": return "ru";
                case "eng": return "en";
                case "spa": return "es";
                case "fra": case "fre": return "fr";
                case "ita": return "it";
                case "por": return "pt";
                case "jpn": return "ja";
                case "ukr": return "uk";
                case "deu": case "ger": return "de";
                default: return low;
            }
        }

        /// <summary>Writes the active subtitle cues as cues.json for AmbientAutoSubs.</summary>
        private static string WriteEmbeddedCuesJson(List<SubtitleCue> cues)
        {
            var sb = new StringBuilder(cues.Count * 80);
            sb.Append('[');
            ulong hash = 14695981039346656037UL;
            for (var i = 0; i < cues.Count; i++)
            {
                var c = cues[i];
                var text = c.Text ?? "";
                if (i > 0) sb.Append(',');
                sb.Append("{\"start\":").Append(c.Start.ToString("0.###", CultureInfo.InvariantCulture))
                    .Append(",\"end\":").Append(c.End.ToString("0.###", CultureInfo.InvariantCulture))
                    .Append(",\"text\":");
                AppendJsonString(sb, text);
                sb.Append('}');
                var stamp = c.Start.ToString("0.###", CultureInfo.InvariantCulture) + "|" +
                            c.End.ToString("0.###", CultureInfo.InvariantCulture) + "|" + text + "\n";
                for (var k = 0; k < stamp.Length; k++)
                {
                    hash ^= stamp[k];
                    hash *= 1099511628211UL;
                }
            }
            sb.Append(']');
            var dir = Path.Combine(Application.persistentDataPath, "embedded_subs");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "cues_" + hash.ToString("x16") + ".json");
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
            return path;
        }

        private static void AppendJsonString(StringBuilder sb, string text)
        {
            sb.Append('"');
            if (!string.IsNullOrEmpty(text))
            {
                for (var i = 0; i < text.Length; i++)
                {
                    var ch = text[i];
                    switch (ch)
                    {
                        case '"': sb.Append("\\\""); break;
                        case '\\': sb.Append("\\\\"); break;
                        case '\b': sb.Append("\\b"); break;
                        case '\f': sb.Append("\\f"); break;
                        case '\n': sb.Append("\\n"); break;
                        case '\r': sb.Append("\\r"); break;
                        case '\t': sb.Append("\\t"); break;
                        default:
                            if (ch < 0x20)
                                sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                            else
                                sb.Append(ch);
                            break;
                    }
                }
            }
            sb.Append('"');
        }

        private string AutoSubsTargetCode =>
            AutoSubsTargetCodes[Mathf.Clamp(_autoSubsTargetIndex, 0, AutoSubsTargetCodes.Length - 1)];

        private string AutoSubsTargetName =>
            AutoSubsTargetNames[Mathf.Clamp(_autoSubsTargetIndex, 0, AutoSubsTargetNames.Length - 1)];

        private void CycleAutoSubsTarget()
        {
            if (_autoSubsJobRunning) return;
            _autoSubsTargetIndex = (_autoSubsTargetIndex + 1) % AutoSubsTargetCodes.Length;
            PlayerPrefs.SetInt(AutoSubsTargetKey, _autoSubsTargetIndex);
            PlayerPrefs.Save();
            RefreshAutoSubsLabels();
        }

        private static string AutoSubsLanguageName(string code)
        {
            switch ((code ?? "").ToLowerInvariant())
            {
                case "ru": return "Русский";
                case "en": return "English";
                case "es": return "Español";
                case "fr": return "Français";
                case "it": return "Italiano";
                case "pt": return "Português";
                case "ja": return "日本語";
                default: return string.IsNullOrEmpty(code) ? "?" : code.ToUpperInvariant();
            }
        }

        private static bool AutoSubsTranslatable(string code)
        {
            switch ((code ?? "").ToLowerInvariant())
            {
                case "ru": case "en": case "es": case "fr":
                case "it": case "pt": case "ja": return true;
                default: return false;
            }
        }

        /// <summary>
        /// Playable source for auto subtitles: a local file, the loopback
        /// proxy URL of a network share (SMB/NFS/WebDAV/media server) or a
        /// direct HTTP(S) URL (HTTP / TorrServe). cacheKey is the original
        /// media path without the random proxy token.
        /// </summary>
        private string CurrentAutoSubsSource(out string cacheKey)
        {
            cacheKey = "";
            if (_video == null) return null;
            var path = _video.CurrentPath ?? "";
            if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                var original = ResolveSourcePath(path);
                cacheKey = string.IsNullOrEmpty(original) ? path : original;
                return path;
            }
            var resolved = ResolveSourcePath(path);
            if (string.IsNullOrEmpty(resolved) || resolved.IndexOf("://", StringComparison.Ordinal) >= 0)
                return null;
            try
            {
                var full = Path.GetFullPath(resolved);
                if (!File.Exists(full)) return null;
                cacheKey = full;
                return full;
            }
            catch { return null; }
        }

        private void RefreshAutoSubsLabels()
        {
            if (_autoSubsSearchLabel != null)
            {
                var lang = string.IsNullOrEmpty(_autoSubsSearchLanguage) ? "auto" : _autoSubsSearchLanguage;
                var text = lang == "auto"
                    ? "Search: Auto"
                    : "Search: " + AutoSubsLanguageName(lang);
                _autoSubsSearchLabel.text = text;
            }
            if (_autoSubsTargetLabel != null)
                _autoSubsTargetLabel.text = "Translate to: " + AutoSubsTargetName;
            if (_autoSubsGenerateLabel != null)
                _autoSubsGenerateLabel.text = _autoSubsJobRunning && _autoSubsJobKind == "generate"
                    ? "Cancel generating..."
                    : "Generate subtitles";
            if (_autoSubsLiveLabel != null)
            {
                var liveOn = _autoSubsJobRunning && _autoSubsJobKind == "live";
                _autoSubsLiveLabel.text = liveOn ? "Stop live subtitles" : "Live subtitles (AC-3/DTS)";
                _autoSubsLiveLabel.fontSize = liveOn ? 13f : 12f;
                SetToggleState(_autoSubsLiveLabel, liveOn);
            }
            if (_autoSubsActionLabel != null)
            {
                var label = "Translate";
                if (!string.IsNullOrEmpty(_autoSubsSourceLang) && !string.IsNullOrEmpty(AutoSubsTargetCode) &&
                    (!string.IsNullOrEmpty(_autoSubsCuesJson) || _autoSubsTranslateIsEmbedded))
                    label = AutoSubsLanguageName(_autoSubsSourceLang) + " → " +
                            AutoSubsLanguageName(AutoSubsTargetCode);
                else if (_video != null && _video.HasActiveTextSubtitle &&
                         !string.IsNullOrEmpty(AutoSubsTargetCode))
                    label = "Translate active track";
                if (_autoSubsJobRunning && (_autoSubsJobKind == "translate" || _autoSubsJobKind == "download"
                    || _autoSubsJobKind == "import"))
                    label = "Cancel task";
                _autoSubsActionLabel.text = label;
            }
            if (_autoSubsStatusLabel != null)
            {
                var text = _autoSubsMessage ?? "";
                if (_autoSubsJobRunning && _autoSubsProgress > 0)
                    text = (string.IsNullOrEmpty(text) ? "Working..." : text) + "   " +
                           Mathf.Clamp(_autoSubsProgress, 0, 100) + "%";
                _autoSubsStatusLabel.text = text;
            }
        }

        private void OnAutoSubsGeneratePressed()
        {
            if (_autoSubsJobRunning)
            {
                if (_autoSubsJobKind == "generate" && !string.IsNullOrEmpty(_autoSubsJobId))
                {
                    AutoSubsBridge.Cancel(_autoSubsJobId);
                    _autoSubsMessage = "Cancelling...";
                }
                else if (_autoSubsJobKind == "live")
                {
                    _autoSubsMessage = "Stop live subtitles first.";
                }
                else
                {
                    _autoSubsMessage = "Another subtitle task is running. Cancel it first.";
                }
                RefreshAutoSubsLabels();
                return;
            }
            var path = CurrentAutoSubsSource(out var cacheKey);
            if (string.IsNullOrEmpty(path))
            {
                _autoSubsMessage = "Open a local or network video first.";
                RefreshAutoSubsLabels();
                return;
            }
            if (!AutoSubsBridge.IsSupported)
            {
                _autoSubsMessage = "Auto subtitles are available on Android only.";
                RefreshAutoSubsLabels();
                return;
            }

            var json = AutoSubsBridge.StartGenerate(path, AutoSubsTargetCode, cacheKey,
                _video != null ? _video.SelectedAudioOrdinal : -1);
            AutoSubsReply reply = null;
            try { reply = JsonUtility.FromJson<AutoSubsReply>(json); } catch { }
            if (reply == null || !reply.ok || string.IsNullOrEmpty(reply.jobId))
            {
                _autoSubsMessage = "Cannot start: " + (reply != null && !string.IsNullOrEmpty(reply.error)
                    ? reply.error : "bad reply");
                RefreshAutoSubsLabels();
                return;
            }
            _autoSubsJobRunning = true;
            _autoSubsJobId = reply.jobId;
            _autoSubsJobKind = "generate";
            _autoSubsProgress = 0;
            _autoSubsPollTimer = 0f;
            _autoSubsLiveCount = 0;
            _autoSubsLiveTranslatedCount = 0;
            _autoSubsLiveTrackShown = false;
            _autoSubsSourceLang = "";
            _autoSubsCuesJson = "";
            _autoSubsOriginalSrt = "";
            _autoSubsTranslatedSrt = "";
            _autoSubsTranslateCuesJson = "";
            _autoSubsTranslateSourceLang = "";
            _autoSubsTranslateLabel = "";
            _autoSubsTranslateIsEmbedded = false;
            _autoSubsMessage = "Starting auto subtitles...";
            RefreshAutoSubsLabels();
        }

        /// <summary>
        /// Live captions from the playing audio (Media3/FFmpeg pipeline, so
        /// AC-3 / DTS / TrueHD work). Tapping again stops them. Seeking while
        /// live is on restarts capture at the new position.
        /// </summary>
        private void OnAutoSubsLivePressed()
        {
            if (_autoSubsJobRunning)
            {
                if (_autoSubsJobKind == "live" && !string.IsNullOrEmpty(_autoSubsJobId))
                {
                    AutoSubsBridge.Cancel(_autoSubsJobId);
                    _autoSubsMessage = "Stopping live subtitles...";
                }
                else
                {
                    _autoSubsMessage = "Another subtitle task is running. Cancel it first.";
                }
                RefreshAutoSubsLabels();
                return;
            }
            if (!AutoSubsBridge.IsSupported)
            {
                _autoSubsMessage = "Auto subtitles are available on Android only.";
                RefreshAutoSubsLabels();
                return;
            }
            if (_video == null || string.IsNullOrEmpty(_video.CurrentPath))
            {
                _autoSubsMessage = "Open a video or audio file first.";
                RefreshAutoSubsLabels();
                return;
            }

            var key = _video.CurrentPath ?? "";
            var source = CurrentAutoSubsSource(out var cacheKey);
            if (!string.IsNullOrEmpty(cacheKey)) key = cacheKey;
            else if (!string.IsNullOrEmpty(source)) key = source;
            _autoSubsVideoKey = _video.CurrentPath ?? "";
            StartAutoSubsLive(key, _video.CurrentTime);
        }

        private void StartAutoSubsLive(string cacheKey, double startOffset)
        {
            if (_video == null) return;
            var json = AutoSubsBridge.StartLive(AutoSubsTargetCode, cacheKey ?? "",
                startOffset, _video.SelectedAudioOrdinal);
            AutoSubsReply reply = null;
            try { reply = JsonUtility.FromJson<AutoSubsReply>(json); } catch { }
            if (reply == null || !reply.ok || string.IsNullOrEmpty(reply.jobId))
            {
                _autoSubsMessage = "Cannot start live subtitles: " +
                    (reply != null && !string.IsNullOrEmpty(reply.error) ? reply.error : "bad reply");
                RefreshAutoSubsLabels();
                return;
            }
            _autoSubsJobRunning = true;
            _autoSubsJobId = reply.jobId;
            _autoSubsJobKind = "live";
            _autoSubsProgress = 0;
            _autoSubsPollTimer = 0f;
            _autoSubsLiveCount = 0;
            _autoSubsLiveTranslatedCount = 0;
            _autoSubsLiveTrackShown = false;
            _autoSubsSourceLang = "";
            _autoSubsCuesJson = "";
            _autoSubsOriginalSrt = "";
            _autoSubsTranslatedSrt = "";
            _autoSubsTranslateCuesJson = "";
            _autoSubsTranslateSourceLang = "";
            _autoSubsTranslateLabel = "";
            _autoSubsTranslateIsEmbedded = false;
            _autoSubsLiveLastTime = startOffset;
            _autoSubsLiveClockValid = true;
            _autoSubsMessage = "Live subtitles: listening...";
            RefreshAutoSubsLabels();
        }

        private void OnAutoSubsActionPressed()
        {
            if (_autoSubsJobRunning)
            {
                if (_autoSubsJobKind == "translate" && !string.IsNullOrEmpty(_autoSubsJobId))
                {
                    AutoSubsBridge.Cancel(_autoSubsJobId);
                    _autoSubsMessage = "Cancelling...";
                }
                else if ((_autoSubsJobKind == "download" || _autoSubsJobKind == "import")
                         && !string.IsNullOrEmpty(_autoSubsJobId))
                {
                    AutoSubsBridge.CancelTranslateDownload(_autoSubsJobId);
                    _autoSubsMessage = "Cancelling...";
                }
                else
                {
                    _autoSubsMessage = "Subtitles are still being generated. Cancel generating first.";
                }
                RefreshAutoSubsLabels();
                return;
            }

            var target = AutoSubsTargetCode;
            if (string.IsNullOrEmpty(target))
            {
                _autoSubsMessage = "Pick a translation language first (Translate to).";
                RefreshAutoSubsLabels();
                return;
            }

            // Translate whatever is on screen: the auto-generated track, or an
            // existing embedded / sidecar / external text subtitle track.
            string cuesJson = "";
            string sourceLang = "";
            string sourceLabel = "";
            var embedded = false;
            var hasAutoCues = !string.IsNullOrEmpty(_autoSubsCuesJson) &&
                              File.Exists(_autoSubsCuesJson) &&
                              !string.IsNullOrEmpty(_autoSubsSourceLang);
            List<SubtitleCue> activeCues = null;
            var activeName = "";
            var trackLanguage = "";
            var activeGenerated = false;
            var hasActive = _video != null &&
                            _video.TryGetActiveSubtitleText(out activeCues, out activeName,
                                out trackLanguage, out activeGenerated);
            if (hasActive && activeGenerated && hasAutoCues)
            {
                cuesJson = _autoSubsCuesJson;
                sourceLang = AutoSubsNormalizeLang(_autoSubsSourceLang);
                sourceLabel = "Auto (" + _autoSubsSourceLang + ")";
            }
            else if (hasActive)
            {
                sourceLang = DetectSubtitleTextLanguage(activeCues, trackLanguage);
                if (string.IsNullOrEmpty(sourceLang))
                {
                    _autoSubsMessage = "Could not detect the subtitle language. Generate auto subtitles first.";
                    RefreshAutoSubsLabels();
                    return;
                }
                if (!AutoSubsTranslatable(sourceLang))
                {
                    _autoSubsMessage = "Translation does not support source language: " + sourceLang;
                    RefreshAutoSubsLabels();
                    return;
                }
                if (sourceLang == target)
                {
                    _autoSubsMessage = "Subtitles are already in " + AutoSubsLanguageName(target) + ".";
                    RefreshAutoSubsLabels();
                    return;
                }
                try
                {
                    cuesJson = WriteEmbeddedCuesJson(activeCues);
                }
                catch (Exception ex)
                {
                    _autoSubsMessage = "Cannot prepare subtitle cues: " + ex.Message;
                    RefreshAutoSubsLabels();
                    return;
                }
                sourceLabel = string.IsNullOrEmpty(activeName) ? "Subtitle" : activeName;
                embedded = true;
            }
            else if (hasAutoCues)
            {
                cuesJson = _autoSubsCuesJson;
                sourceLang = AutoSubsNormalizeLang(_autoSubsSourceLang);
                sourceLabel = "Auto (" + _autoSubsSourceLang + ")";
            }
            else
            {
                _autoSubsMessage = "Generate auto subtitles or select a text subtitle track first.";
                RefreshAutoSubsLabels();
                return;
            }

            if (!AutoSubsTranslatable(sourceLang))
            {
                _autoSubsMessage = "Translation does not support source language: " + sourceLang;
                RefreshAutoSubsLabels();
                return;
            }
            if (sourceLang == target)
            {
                _autoSubsMessage = "Subtitles are already in " + AutoSubsLanguageName(target) + ".";
                RefreshAutoSubsLabels();
                return;
            }
            _autoSubsTranslateCuesJson = cuesJson;
            _autoSubsTranslateSourceLang = sourceLang;
            _autoSubsTranslateLabel = sourceLabel;
            _autoSubsTranslateIsEmbedded = embedded;

            var missing = new List<string[]>();
            long missingBytes = 0;
            foreach (var hop in AutoSubsHops(sourceLang, target))
            {
                var statusJson = AutoSubsBridge.TranslateStatus(hop[0], hop[1]);
                TranslateStatusReply st = null;
                try { st = JsonUtility.FromJson<TranslateStatusReply>(statusJson); } catch { }
                if (st == null || !st.ok)
                {
                    _autoSubsMessage = "Translation pair " + hop[0] + "→" + hop[1] + " is unavailable.";
                    RefreshAutoSubsLabels();
                    return;
                }
                if (!st.installed)
                {
                    missing.Add(hop);
                    missingBytes += st.sizeBytes;
                }
            }

            if (missing.Count > 0)
            {
                var names = "";
                for (var i = 0; i < missing.Count; i++)
                    names += (i > 0 ? ", " : "") + missing[i][0] + "→" + missing[i][1];
                var msg = "Translation model(s) for " + names + " are not installed.\n" +
                          "Download now? Size: " + FormatVoiceSize(missingBytes) +
                          " (" + missingBytes.ToString("N0") + " bytes).\n\n" +
                          "The model file will be downloaded from the Internet.";
                ShowOrangeConfirm("Download translation model?", msg, () =>
                {
                    _autoSubsPendingPairs.Clear();
                    for (var i = 0; i < missing.Count; i++) _autoSubsPendingPairs.Add(missing[i]);
                    StartNextAutoSubsDownload();
                });
                return;
            }

            StartAutoSubsTranslateJob();
        }

        private static string AutoSubsNormalizeLang(string code)
        {
            if (string.IsNullOrEmpty(code)) return "";
            var low = code.Trim().ToLowerInvariant();
            var dash = low.IndexOf('-');
            return dash > 0 ? low.Substring(0, dash) : low;
        }

        private static List<string[]> AutoSubsHops(string fromLang, string toLang)
        {
            var from = AutoSubsNormalizeLang(fromLang);
            var to = AutoSubsNormalizeLang(toLang);
            var hops = new List<string[]>();
            if (from == to) return hops;
            if (from == "en") hops.Add(new[] { "en", to });
            else if (to == "en") hops.Add(new[] { from, "en" });
            else
            {
                hops.Add(new[] { from, "en" });
                hops.Add(new[] { "en", to });
            }
            return hops;
        }

        private void StartNextAutoSubsDownload()
        {
            if (_autoSubsPendingPairs.Count == 0)
            {
                _autoSubsMessage = "Translation model installed. Starting translation...";
                RefreshAutoSubsLabels();
                StartAutoSubsTranslateJob();
                return;
            }
            var pair = _autoSubsPendingPairs[0];
            _autoSubsPendingPairs.RemoveAt(0);
            var json = AutoSubsBridge.StartTranslateDownload(pair[0], pair[1]);
            AutoSubsReply reply = null;
            try { reply = JsonUtility.FromJson<AutoSubsReply>(json); } catch { }
            if (reply == null || !reply.ok || string.IsNullOrEmpty(reply.jobId))
            {
                _autoSubsMessage = "Cannot start model download: " +
                    (reply != null && !string.IsNullOrEmpty(reply.error) ? reply.error : "bad reply");
                RefreshAutoSubsLabels();
                return;
            }
            _autoSubsJobRunning = true;
            _autoSubsJobId = reply.jobId;
            _autoSubsJobKind = "download";
            _autoSubsProgress = 0;
            _autoSubsPollTimer = 0f;
            _autoSubsMessage = "Downloading translation model " + pair[0] + "→" + pair[1] + "...";
            RefreshAutoSubsLabels();
        }

        private void StartAutoSubsTranslateJob()
        {
            var cuesJson = _autoSubsTranslateCuesJson;
            if (string.IsNullOrEmpty(cuesJson) || !File.Exists(cuesJson))
            {
                _autoSubsMessage = "Subtitle cues are missing; select or generate subtitles again.";
                RefreshAutoSubsLabels();
                return;
            }
            var target = AutoSubsTargetCode;
            var dir = Path.GetDirectoryName(cuesJson) ?? "";
            var outPath = Path.Combine(dir, "translated_" + target + ".srt");
            var json = AutoSubsBridge.StartTranslate(cuesJson, outPath,
                _autoSubsTranslateSourceLang, target);
            AutoSubsReply reply = null;
            try { reply = JsonUtility.FromJson<AutoSubsReply>(json); } catch { }
            if (reply == null || !reply.ok || string.IsNullOrEmpty(reply.jobId))
            {
                _autoSubsMessage = "Cannot start translation: " +
                    (reply != null && !string.IsNullOrEmpty(reply.error) ? reply.error : "bad reply");
                RefreshAutoSubsLabels();
                return;
            }
            _autoSubsJobRunning = true;
            _autoSubsJobId = reply.jobId;
            _autoSubsJobKind = "translate";
            _autoSubsProgress = 0;
            _autoSubsPollTimer = 0f;
            _autoSubsLiveTranslatedCount = 0;
            _autoSubsLiveTrackShown = false;
            _autoSubsMessage = "Translating subtitles...";
            RefreshAutoSubsLabels();
        }

        private void ShowAutoSubsSrt(string srtPath, string trackName, bool select = true)
        {
            if (_video == null || string.IsNullOrEmpty(srtPath) || !File.Exists(srtPath)) return;
            List<SubtitleCue> cues = null;
            try { cues = SubtitleParser.ParseFile(srtPath); }
            catch (Exception ex) { Debug.LogWarning("[KuruPlayer] auto subtitles parse failed: " + ex.Message); }
            if (cues == null || cues.Count == 0) return;
            _video.ShowGeneratedSubtitleTrack(trackName, cues, select);
        }

        /// <summary>Called every frame from AppUI.Update.</summary>
        private void TickAutoSubs()
        {
            // Reset generated state when the played file changes.
            if (!_autoSubsJobRunning)
            {
                var currentKey = _video != null ? (_video.CurrentPath ?? "") : "";
                if (!string.Equals(currentKey, _autoSubsVideoKey, StringComparison.Ordinal))
                {
                    _autoSubsVideoKey = currentKey;
                    _autoSubsSourceLang = "";
                    _autoSubsCuesJson = "";
                    _autoSubsOriginalSrt = "";
                    _autoSubsTranslatedSrt = "";
                    _autoSubsMessage = "";
                    _autoSubsProgress = 0;
                    _autoSubsLiveCount = 0;
                    _autoSubsLiveTranslatedCount = 0;
                    _autoSubsLiveTrackShown = false;
                    _autoSubsTranslateCuesJson = "";
                    _autoSubsTranslateSourceLang = "";
                    _autoSubsTranslateLabel = "";
                    _autoSubsTranslateIsEmbedded = false;
                    RefreshAutoSubsLabels();
                }
                return;
            }

            _autoSubsPollTimer -= Time.unscaledDeltaTime;
            if (_autoSubsPollTimer > 0f) return;
            _autoSubsPollTimer = 0.12f;

            // Live captions belong to the playing item; a new file or a seek
            // restarts capture at the new playback position.
            if (_autoSubsJobKind == "live" && _video != null)
            {
                var livePath = _video.CurrentPath ?? "";
                if (!string.Equals(livePath, _autoSubsVideoKey, StringComparison.Ordinal))
                {
                    if (!string.IsNullOrEmpty(_autoSubsJobId))
                        AutoSubsBridge.Cancel(_autoSubsJobId);
                    _autoSubsJobRunning = false;
                    _autoSubsJobId = "";
                    _autoSubsJobKind = "";
                    _autoSubsLiveClockValid = false;
                    _autoSubsMessage = "Live subtitles stopped: file changed";
                    RefreshAutoSubsLabels();
                    return;
                }
                var liveNow = _video.CurrentTime;
                if (_autoSubsLiveClockValid &&
                    Mathf.Abs((float)(liveNow - _autoSubsLiveLastTime)) > 2.0f)
                {
                    if (!string.IsNullOrEmpty(_autoSubsJobId))
                        AutoSubsBridge.Cancel(_autoSubsJobId);
                    _autoSubsJobRunning = false;
                    _autoSubsJobId = "";
                    _autoSubsJobKind = "";
                    _autoSubsLiveClockValid = false;
                    StartAutoSubsLive(_autoSubsVideoKey, liveNow);
                    return;
                }
                _autoSubsLiveLastTime = liveNow;
                _autoSubsLiveClockValid = true;
            }

            var isDownload = _autoSubsJobKind == "download" || _autoSubsJobKind == "import";
            var json = isDownload
                ? AutoSubsBridge.PollTranslateDownload(_autoSubsJobId)
                : AutoSubsBridge.Poll(_autoSubsJobId);
            if (string.IsNullOrEmpty(json)) return;
            AutoSubsReply reply = null;
            try { reply = JsonUtility.FromJson<AutoSubsReply>(json); } catch { }
            if (reply == null) return;

            if (!reply.ok)
            {
                _autoSubsJobRunning = false;
                _autoSubsJobId = "";
                _autoSubsMessage = "Auto subtitles task: " +
                    (string.IsNullOrEmpty(reply.error) ? "lost" : reply.error);
                RefreshAutoSubsLabels();
                return;
            }

            _autoSubsProgress = Mathf.Clamp(reply.progress, 0, 100);
            if (!string.IsNullOrEmpty(reply.message)) _autoSubsMessage = reply.message;

            if (reply.state == "running" || string.IsNullOrEmpty(reply.state))
            {
                // Progressive subtitles/translation: show cues as soon as the
                // first sentences have been transcribed/translated, without
                // waiting for the whole file. If streaming translation is
                // active, prefer its track over the untranslated one.
                if (_autoSubsJobKind == "generate" || _autoSubsJobKind == "live")
                {
                    if (!string.IsNullOrEmpty(reply.translatedSrt))
                        UpdateAutoSubsLiveTranslated(reply);
                    else if (reply.cueCount > _autoSubsLiveCount)
                        UpdateAutoSubsLiveTrack(reply);
                }
                else if (_autoSubsJobKind == "translate")
                {
                    UpdateAutoSubsLiveTranslated(reply);
                }
                RefreshAutoSubsLabels();
                return;
            }

            var kind = _autoSubsJobKind;
            _autoSubsJobRunning = false;
            _autoSubsJobId = "";
            _autoSubsJobKind = "";

            if (reply.state == "done")
            {
                if (kind == "generate" || kind == "live")
                {
                    _autoSubsSourceLang = reply.sourceLang ?? "";
                    _autoSubsCuesJson = reply.cuesJson ?? "";
                    _autoSubsOriginalSrt = reply.originalSrt ?? "";
                    _autoSubsTranslatedSrt = reply.translatedSrt ?? "";
                    if (!string.IsNullOrEmpty(_autoSubsTranslatedSrt))
                    {
                        ShowAutoSubsSrt(_autoSubsTranslatedSrt,
                            "Auto " + AutoSubsLanguageName(_autoSubsSourceLang) + "→" +
                            AutoSubsLanguageName(reply.targetLang), true);
                        _autoSubsMessage = "Auto subtitles + translation ready: " + reply.cueCount + " cues";
                    }
                    else
                    {
                        ShowAutoSubsSrt(_autoSubsOriginalSrt, "Auto (" + _autoSubsSourceLang + ")",
                            !_autoSubsLiveTrackShown);
                        if (!string.IsNullOrEmpty(reply.missingModels) &&
                            !reply.missingModels.StartsWith("unsupported:", StringComparison.Ordinal))
                        {
                            _autoSubsMessage = "Subtitles ready (" + reply.cueCount + " cues, " +
                                AutoSubsLanguageName(_autoSubsSourceLang) +
                                "). Translation model needed: " + reply.missingModels;
                        }
                        else if (!string.IsNullOrEmpty(reply.missingModels))
                        {
                            _autoSubsMessage = "Subtitles ready (" + reply.cueCount + " cues, " +
                                AutoSubsLanguageName(_autoSubsSourceLang) +
                                "). Translation is not supported for this language.";
                        }
                        else
                        {
                            _autoSubsMessage = "Auto subtitles ready: " + reply.cueCount + " cues (" +
                                AutoSubsLanguageName(_autoSubsSourceLang) + ")";
                        }
                    }
                    if (kind == "live")
                        _autoSubsMessage = "Live subtitles stopped: " + reply.cueCount + " cues";
                    _autoSubsLiveClockValid = false;
                }
                else if (kind == "translate")
                {
                    _autoSubsTranslatedSrt = reply.translatedSrt ?? _autoSubsTranslatedSrt;
                    var translatedSource = !string.IsNullOrEmpty(reply.sourceLang)
                        ? reply.sourceLang
                        : _autoSubsTranslateSourceLang;
                    var translatedTarget = string.IsNullOrEmpty(reply.targetLang)
                        ? AutoSubsTargetCode
                        : reply.targetLang;
                    if (!_autoSubsTranslateIsEmbedded && !string.IsNullOrEmpty(translatedSource))
                        _autoSubsSourceLang = translatedSource;
                    var translatedName = _autoSubsTranslateIsEmbedded
                        ? _autoSubsTranslateLabel + " → " + AutoSubsLanguageName(translatedTarget)
                        : "Auto " + AutoSubsLanguageName(translatedSource) + "→" +
                          AutoSubsLanguageName(translatedTarget);
                    ShowAutoSubsSrt(_autoSubsTranslatedSrt, translatedName, true);
                    _autoSubsMessage = "Translated subtitles ready: " + reply.cueCount + " cues";
                }
                else if (kind == "download")
                {
                    _autoSubsMessage = "Translation model installed.";
                    StartNextAutoSubsDownload();
                }
                else if (kind == "import")
                {
                    _autoSubsMessage = "Translation model installed from device.";
                }
            }
            else if (reply.state == "cancelled")
            {
                _autoSubsPendingPairs.Clear();
                _autoSubsMessage = kind == "live"
                    ? "Live subtitles stopped."
                    : "Auto subtitles task cancelled.";
                _autoSubsLiveClockValid = false;
            }
            else
            {
                var err = string.IsNullOrEmpty(reply.error) ? "unknown error" : reply.error;
                _autoSubsMessage = "Auto subtitles failed: " + err;
                if (kind == "download") _autoSubsPendingPairs.Clear();
            }
            RefreshAutoSubsLabels();
            RaiseOverlays();
        }

        private static string FormatSubtitleDelay(float seconds)
        {
            var sign = seconds > 0.0001f ? "+" : seconds < -0.0001f ? "-" : string.Empty;
            return sign + Mathf.Abs(seconds).ToString("0.00", CultureInfo.InvariantCulture) + " s";
        }

        private void RefreshSubtitleControls()
        {
            if (_subtitleDelayLabel != null)
                _subtitleDelayLabel.text = "Subtitle delay: " + FormatSubtitleDelay(AppState.SubtitleDelay);

            if (_audioDelayLabel != null)
                _audioDelayLabel.text = "Audio delay: " + FormatSubtitleDelay(AppState.AudioDelay);

            if (_subtitleScaleFader != null)
                _subtitleScaleFader.Set(AppState.SubtitleScale);

            if (_subtitleColorSwatches.Count == AppState.SubtitleColorCount &&
                _subtitleColorLabels.Count == AppState.SubtitleColorCount)
            {
                var selected = AppState.SubtitleColorIndex;

                for (var i = 0; i < AppState.SubtitleColorCount; i++)
                {
                    var tint = AppState.SubtitleTintAt(i);
                    var active = i == selected;

                    if (_subtitleColorSwatches[i] != null)
                    {
                        _subtitleColorSwatches[i].color = active
                            ? tint
                            : new Color(tint.r * 0.48f, tint.g * 0.48f, tint.b * 0.48f, 1f);
                    }

                    var label = _subtitleColorLabels[i];
                    if (label == null)
                        continue;

                    var luminance = 0.299f * tint.r + 0.587f * tint.g + 0.114f * tint.b;
                    label.text = active ? AppState.SubtitleColorNames[i] + " *" : AppState.SubtitleColorNames[i];
                    label.fontStyle = active ? FontStyles.Bold : FontStyles.Normal;
                    label.color = active
                        ? (luminance > 0.55f ? new Color(0.05f, 0.04f, 0.08f, 1f) : Color.white)
                        : new Color(1f, 1f, 1f, 0.92f);
                }
            }
        }

        // --------------------------------------------------- external subtitles

        private void BuildSubtitlePickerPanel(RectTransform root)
        {
            const float w = SubtitlePickerWidth;
            const float h = SubtitlePickerHeight;

            var panelImage = CreatePanel(root, "SubtitlePickerPanel",
                (CanvasWidth - w) * 0.5f, (CanvasHeight - h) * 0.5f, w, h,
                PanelFill, 18f, true);
            var panel = (RectTransform)panelImage.transform;
            var rim = panelImage.transform.Find("Rim").GetComponent<Image>();
            if (rim != null) rim.color = new Color(1f, 0.58f, 0.05f, 1f);
            _subtitlePickerPanel = panelImage.gameObject;

            var title = CreateText(panel, "SubtitlePickerTitle", "External subtitle", 24,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(title.rectTransform, 18f, 12f, 300f, 32f);

            CreateButton(panel, "SubtitlePickerClose", "Close", w - 110f, 12f, 90f, 32f,
                HideSubtitlePicker, RowFill, 15f);

            _subtitlePickerPath = CreateText(panel, "SubtitlePickerPath", "", 14,
                TextAlignmentOptions.Left, Dim);
            _subtitlePickerPath.textWrappingMode = TextWrappingModes.NoWrap;
            PlaceTopLeft(_subtitlePickerPath.rectTransform, 18f, 52f, w - 36f, 24f);

            CreateButton(panel, "SubtitlePickerUp", "Up", 18f, 82f, 80f, 32f,
                NavigateSubtitlePickerParent, RowFill, 14f);
            CreateButton(panel, "SubtitlePickerVideoFolder", "Video folder", 106f, 82f, 140f, 32f,
                OpenSubtitlePickerVideoFolder, RowFill, 14f);
            CreateButton(panel, "SubtitlePickerDownloads", "Downloads", 254f, 82f, 120f, 32f,
                OpenSubtitlePickerDownloads, RowFill, 14f);
            CreateButton(panel, "SubtitlePickerStorage", "Storage", 382f, 82f, 100f, 32f,
                OpenSubtitlePickerStorage, RowFill, 14f);
            CreateButton(panel, "SubtitlePickerUsb", "USB/SD", 490f, 82f, 100f, 32f,
                OpenSubtitlePickerUsb, RowFill, 14f);

            var listGo = new GameObject("SubtitlePickerList", typeof(RectTransform));
            listGo.transform.SetParent(panel, false);
            _subtitlePickerList = (RectTransform)listGo.transform;
            PlaceTopLeft(_subtitlePickerList, 18f, 128f, SubtitlePickerListWidth,
                SubtitlePickerPageSize * SubtitlePickerRowStep);

            // Wider draggable scrollbar in the right gutter of the list.
            _subtitlePickerScrollBar = CreateScrollBar(panel, "SubtitlePickerScrollBar",
                SubtitlePickerWidth - 18f - ScrollBarWidth, 128f, ScrollBarWidth,
                SubtitlePickerPageSize * SubtitlePickerRowStep - 2f);

            _subtitlePickerPageLabel = CreateText(panel, "SubtitlePickerPage", "1/1", 13.5f,
                TextAlignmentOptions.Right, Dim);
            PlaceTopLeft(_subtitlePickerPageLabel.rectTransform, SubtitlePickerWidth - 286f, 504f, 268f, 30f);

            _subtitlePickerStatus = CreateText(panel, "SubtitlePickerStatus", "", 14,
                TextAlignmentOptions.TopLeft, Dim);
            _subtitlePickerStatus.textWrappingMode = TextWrappingModes.Normal;
            PlaceTopLeft(_subtitlePickerStatus.rectTransform, 18f, 538f, w - 36f, 40f);

            var hint = CreateText(panel, "SubtitlePickerHint",
                "Supported formats: .srt  .vtt  .ass  .ssa  .idx (VobSub with .sub).  The file is read in place, not copied. " +
                "Subtitle delay, scale and colour are on the Audio & Subtitles wing.",
                13f, TextAlignmentOptions.Left, Dim);
            hint.textWrappingMode = TextWrappingModes.Normal;
            PlaceTopLeft(hint.rectTransform, 18f, 580f, w - 36f, 28f);

            _subtitlePickerPanel.SetActive(false);
        }

        private void ShowSubtitlePicker()
        {
            if (_subtitlePickerPanel == null)
                return;

            if (_video == null || string.IsNullOrEmpty(_video.CurrentPath))
            {
                ShowToast("Open a video first, then load subtitles.", 2.5f);
                return;
            }

            var start = string.Empty;

            try
            {
                var dir = Path.GetDirectoryName(_video.CurrentPath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && MediaLibrary.IsInsideStorage(dir))
                    start = dir;
            }
            catch
            {
                // Remote / virtual path: use the last browsed local folder.
            }

            if (string.IsNullOrEmpty(start) &&
                !string.IsNullOrEmpty(_subtitlePickerFolder) &&
                Directory.Exists(_subtitlePickerFolder))
                start = _subtitlePickerFolder;

            if (string.IsNullOrEmpty(start))
                start = MediaLibrary.RootPath;

            if (_subtitlePickerStatus != null)
                _subtitlePickerStatus.text = string.Empty;

            _subtitlePickerPanel.SetActive(true);
            NavigateSubtitlePicker(start);
            RaiseOverlays();
        }

        private void HideSubtitlePicker()
        {
            if (_subtitlePickerPanel != null)
                _subtitlePickerPanel.SetActive(false);
        }

        private void NavigateSubtitlePicker(string path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
            {
                if (_subtitlePickerStatus != null)
                    _subtitlePickerStatus.text = "Folder not found or not readable.";
                return;
            }

            _subtitlePickerFolder = path;
            _subtitlePickerPage = 0;
            _subtitlePickerPaths.Clear();
            _subtitlePickerIsDir.Clear();
            _subtitlePickerNames.Clear();

            if (_subtitlePickerStatus != null)
                _subtitlePickerStatus.text = string.Empty;

            var folders = new List<string>();
            var files = new List<string>();

            try
            {
                foreach (var dir in Directory.GetDirectories(path))
                {
                    var name = Path.GetFileName(dir);
                    if (string.IsNullOrEmpty(name) || name.StartsWith(".", StringComparison.Ordinal))
                        continue;
                    folders.Add(dir);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] subtitle browser cannot list folders: " + ex.Message);
            }

            try
            {
                foreach (var file in Directory.GetFiles(path))
                {
                    if (!SubtitleParser.IsSupportedPath(file))
                        continue;

                    var name = Path.GetFileName(file);
                    if (string.IsNullOrEmpty(name) || name.StartsWith(".", StringComparison.Ordinal))
                        continue;

                    files.Add(file);
                }
            }
            catch (Exception ex)
            {
                if (_subtitlePickerStatus != null)
                    _subtitlePickerStatus.text = "Cannot read this folder: " + ex.Message;
                Debug.LogWarning("[KuruPlayer] subtitle browser cannot list files: " + ex.Message);
            }

            folders.Sort(StringComparer.OrdinalIgnoreCase);
            files.Sort(StringComparer.OrdinalIgnoreCase);

            foreach (var dir in folders)
            {
                _subtitlePickerPaths.Add(dir);
                _subtitlePickerIsDir.Add(true);
                _subtitlePickerNames.Add(EncodingDetector.FixGarbledName(Path.GetFileName(dir)));
            }

            foreach (var file in files)
            {
                _subtitlePickerPaths.Add(file);
                _subtitlePickerIsDir.Add(false);
                _subtitlePickerNames.Add(EncodingDetector.FixGarbledName(Path.GetFileName(file)));
            }

            if (_subtitlePickerPath != null)
                _subtitlePickerPath.text = ShortPath(path);

            if (_subtitlePickerStatus != null && string.IsNullOrEmpty(_subtitlePickerStatus.text) &&
                _subtitlePickerPaths.Count > 0)
                _subtitlePickerStatus.text = "Pick a subtitle file, or open a folder.";

            RebuildSubtitlePicker();
        }

        private void RebuildSubtitlePicker()
        {
            foreach (var row in _subtitlePickerRows)
            {
                if (row != null)
                    Destroy(row);
            }

            _subtitlePickerRows.Clear();

            var count = _subtitlePickerPaths.Count;
            var pages = Mathf.Max(1, Mathf.CeilToInt(count / (float)SubtitlePickerPageSize));
            _subtitlePickerPage = Mathf.Clamp(_subtitlePickerPage, 0, pages - 1);

            if (_subtitlePickerPageLabel != null)
                _subtitlePickerPageLabel.text = $"{_subtitlePickerPage + 1}/{pages}" +
                                                (count > 0 ? $"  ({count})" : string.Empty);

            if (count == 0)
            {
                UpdateScrollBar(_subtitlePickerScrollBar, 0, 1);
                if (_subtitlePickerStatus != null)
                    _subtitlePickerStatus.text =
                        "No folders or .srt/.vtt/.ass/.ssa files here. Try another folder or Up.";
                return;
            }

            var start = _subtitlePickerPage * SubtitlePickerPageSize;
            var end = Mathf.Min(count, start + SubtitlePickerPageSize);
            var rowWidth = SubtitlePickerListWidth - ScrollBarRowInset;

            for (var i = start; i < end; i++)
            {
                var index = i;
                var display = _subtitlePickerIsDir[i]
                    ? _subtitlePickerNames[i] + "/"
                    : _subtitlePickerNames[i];

                var button = CreateButton(_subtitlePickerList, "SubtitlePickerRow_" + (i - start),
                    display, 0f, (i - start) * SubtitlePickerRowStep,
                    rowWidth, 32f,
                    () => ActivateSubtitlePickerRow(index),
                    _subtitlePickerIsDir[i]
                        ? new Color(0.16f, 0.15f, 0.30f, 0.95f)
                        : RowFill,
                    14.5f);
                StyleRow(button, TextAlignmentOptions.Left);
                _subtitlePickerRows.Add(button.gameObject);
            }

            UpdateScrollBar(_subtitlePickerScrollBar, _subtitlePickerPage, pages);
        }

        private void SubtitlePickerSetPage(int page)
        {
            var count = _subtitlePickerPaths.Count;
            var pages = Mathf.Max(1, Mathf.CeilToInt(count / (float)SubtitlePickerPageSize));
            var next = Mathf.Clamp(page, 0, pages - 1);

            if (next == _subtitlePickerPage)
                return;

            _subtitlePickerPage = next;
            RebuildSubtitlePicker();
        }

        private void ChangeSubtitlePickerPage(int delta)
        {
            SubtitlePickerSetPage(_subtitlePickerPage + delta);
        }

        private bool TryBeginSubtitleScrollDrag()
        {
            if (_subtitlePickerPanel == null || !_subtitlePickerPanel.activeSelf ||
                _subtitlePickerScrollBar == null)
                return false;

            var pages = Mathf.Max(1,
                Mathf.CeilToInt(_subtitlePickerPaths.Count / (float)SubtitlePickerPageSize));
            return BeginPagedScrollDrag(_subtitlePickerScrollBar, _subtitlePickerPage, pages,
                SubtitlePickerSetPage);
        }

        private void ActivateSubtitlePickerRow(int index)
        {
            if (index < 0 || index >= _subtitlePickerPaths.Count)
                return;

            var path = _subtitlePickerPaths[index];

            if (_subtitlePickerIsDir[index])
            {
                NavigateSubtitlePicker(path);
                return;
            }

            if (_video == null)
                return;

            if (!_video.LoadExternalSubtitle(path, out var error))
            {
                if (_subtitlePickerStatus != null)
                    _subtitlePickerStatus.text = error;

                ShowToast(error, 3f);
                return;
            }

            HideSubtitlePicker();
            ShowToast("Subtitles: " + Path.GetFileName(path), 2.2f);
        }

        private void NavigateSubtitlePickerParent()
        {
            if (string.IsNullOrEmpty(_subtitlePickerFolder))
                return;

            var parent = MediaLibrary.ParentOf(_subtitlePickerFolder);

            if (string.Equals(parent, _subtitlePickerFolder, StringComparison.OrdinalIgnoreCase) ||
                !MediaLibrary.IsInsideStorage(parent))
            {
                if (_subtitlePickerStatus != null)
                    _subtitlePickerStatus.text = "Already at the top of shared storage.";
                return;
            }

            if (_subtitlePickerStatus != null)
                _subtitlePickerStatus.text = string.Empty;

            NavigateSubtitlePicker(parent);
        }

        private void OpenSubtitlePickerVideoFolder()
        {
            if (_video == null || string.IsNullOrEmpty(_video.CurrentPath))
            {
                if (_subtitlePickerStatus != null)
                    _subtitlePickerStatus.text = "No video is open.";
                return;
            }

            string dir = string.Empty;

            try
            {
                dir = Path.GetDirectoryName(_video.CurrentPath);
            }
            catch
            {
                // Remote / virtual path.
            }

            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                if (_subtitlePickerStatus != null)
                    _subtitlePickerStatus.text =
                        "The current video is a remote stream. Browse to the local subtitle file.";
                return;
            }

            if (_subtitlePickerStatus != null)
                _subtitlePickerStatus.text = string.Empty;

            NavigateSubtitlePicker(dir);
        }

        private void OpenSubtitlePickerDownloads()
        {
            var root = MediaLibrary.RootPath;
            var candidates = new[]
            {
                Path.Combine(root, "Download"),
                Path.Combine(root, "Downloads"),
                "/sdcard/Download"
            };

            foreach (var candidate in candidates)
            {
                if (!Directory.Exists(candidate))
                    continue;

                if (_subtitlePickerStatus != null)
                    _subtitlePickerStatus.text = string.Empty;

                NavigateSubtitlePicker(candidate);
                return;
            }

            if (_subtitlePickerStatus != null)
                _subtitlePickerStatus.text = "No Download folder found in shared storage.";
        }

        private void OpenSubtitlePickerStorage()
        {
            if (!Directory.Exists(MediaLibrary.RootPath))
            {
                if (_subtitlePickerStatus != null)
                    _subtitlePickerStatus.text = "Shared storage is not available.";
                return;
            }

            if (_subtitlePickerStatus != null)
                _subtitlePickerStatus.text = string.Empty;

            NavigateSubtitlePicker(MediaLibrary.RootPath);
        }

        private void OpenSubtitlePickerUsb()
        {
            var roots = MediaLibrary.ExternalStorageRoots();
            if (roots.Count == 0)
            {
                if (_subtitlePickerStatus != null)
                    _subtitlePickerStatus.text = "No removable USB/SD storage found.";
                return;
            }

            if (_subtitlePickerStatus != null)
                _subtitlePickerStatus.text = string.Empty;

            NavigateSubtitlePicker(roots[0]);
        }
    }
}
