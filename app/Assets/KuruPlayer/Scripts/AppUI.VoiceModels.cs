using System;
using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KuruPlayer
{
    /// <summary>
    /// Speech input language window: lists the built-in Russian Vosk model
    /// and models installed in files/vosk, lets the user pick the current
    /// one, scan/download lightweight Vosk models, and import a model archive
    /// or unpacked model folder from user storage (moved into the app folder).
    /// </summary>
    public sealed partial class AppUI
    {
        private const int VoiceModelsPerPage = 4;
        private const int VoicePickerRowsPerPage = 7;

        [Serializable]
        private sealed class VoiceModelJson
        {
            public string id = "";
            public string name = "";
            public string language = "";
            public bool builtIn;
            public bool current;
            public bool valid;
            public long sizeBytes;
            public string source = "";
        }

        [Serializable]
        private sealed class VoiceModelsReply
        {
            public bool ok;
            public string error = "";
            public string current = "";
            public string baseDir = "";
            public List<VoiceModelJson> models = new List<VoiceModelJson>();
        }

        [Serializable]
        private sealed class VoiceCatalogItemJson
        {
            public string id = "";
            public string name = "";
            public string language = "";
            public string url = "";
            public long sizeBytes;
            public bool installed;
            public bool current;
        }

        [Serializable]
        private sealed class VoiceCatalogReply
        {
            public bool ok;
            public string error = "";
            public List<VoiceCatalogItemJson> models = new List<VoiceCatalogItemJson>();
        }

        [Serializable]
        private sealed class VoiceActionReply
        {
            public bool ok;
            public string error = "";
            public string current = "";
        }

        [Serializable]
        private sealed class VoiceJobReply
        {
            public bool ok;
            public string error = "";
            public string jobId = "";
            public string state = "";
            public int progress;
            public long bytes;
            public long total;
            public string modelId = "";
            public string message = "";
        }

        private GameObject _voiceLangPanel;
        private RectTransform _voiceInstalledList;
        private RectTransform _voiceCatalogList;
        private TextMeshProUGUI _voiceCurrentLabel;
        private TextMeshProUGUI _voiceLangStatus;
        private TextMeshProUGUI _voiceInstalledPageLabel;
        private TextMeshProUGUI _voiceCatalogPageLabel;
        private Button _voiceCancelJobButton;

        private readonly List<VoiceModelJson> _voiceModels = new List<VoiceModelJson>();
        private readonly List<VoiceCatalogItemJson> _voiceCatalogItems = new List<VoiceCatalogItemJson>();
        private const string VoiceEngineVosk = "vosk";
        private const string VoiceEngineTiny = "tinyasr";
        private string _voiceEngine = VoiceEngineTiny;
        private TextMeshProUGUI _voiceEngineVoskLabel;
        private TextMeshProUGUI _voiceEngineTinyLabel;
        private Button _voiceLanguageButton;
        private TextMeshProUGUI _voiceLanguageLabel;
        private TextMeshProUGUI _voiceKeyboardLayoutLabel;
        private string _voiceSpeechLanguage = "auto";
        private GameObject _voiceConfirmPanel;
        private TextMeshProUGUI _voiceConfirmTitle;
        private TextMeshProUGUI _voiceConfirmText;
        private VoiceCatalogItemJson _voiceConfirmItem;
        private Action _voiceConfirmCustomAction;

        private string _voiceModelsCurrent = "";
        private string _voiceCurrentShort = "AUTO";
        private int _voiceInstalledPage;
        private int _voiceCatalogPage;
        private bool _voiceCatalogScanned;

        private string _voiceJobId = "";
        private bool _voiceJobRunning;
        private string _voiceJobModelId = "";
        private float _voiceJobPollTimer;
        private int _voiceJobProgress;
        private long _voiceJobBytes;
        private long _voiceJobTotal;
        private string _voiceJobMessage = "";

        private GameObject _voicePickerPanel;
        private Button _voicePickerUseFolderButton;
        private bool _voicePickerForTranslation;
        private RectTransform _voicePickerList;
        private TextMeshProUGUI _voicePickerPathLabel;
        private TextMeshProUGUI _voicePickerStatus;
        private TextMeshProUGUI _voicePickerPageLabel;
        private string _voicePickerPath = "";
        private int _voicePickerPage;

        private sealed class VoicePickerRow
        {
            public string Path = "";
            public string Name = "";
            public bool IsDirectory;
            public bool IsModel;
        }

        // ------------------------------------------------------- language window
        private void BuildVoiceLanguagePanel(RectTransform root)
        {
            const float w = 860f;
            const float h = 660f;

            var panelImage = CreatePanel(root, "VoiceLangPanel", (CanvasWidth - w) * 0.5f,
                (CanvasHeight - h) * 0.5f, w, h, PanelFill, 18f, true);
            var rim = panelImage.transform.Find("Rim").GetComponent<Image>();
            if (rim != null) rim.color = new Color(1f, 0.58f, 0.05f, 1f);
            _voiceLangPanel = panelImage.gameObject;
            var panel = (RectTransform)panelImage.transform;

            var title = CreateText(panel, "VoiceLangTitle", "Speech input language", 24,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(title.rectTransform, 20f, 14f, 440f, 32f);

            // Engine switch: Vosk keeps its model manager, TinyASR is the
            // default engine with the built-in en-ru-uk pack.
            var engineVosk = CreateButton(panel, "VoiceEngineVosk", "Vosk", 500f, 12f, 92f, 34f,
                () => SwitchVoiceEngine(VoiceEngineVosk), RowFill, 14.5f);
            _voiceEngineVoskLabel = engineVosk.GetComponentInChildren<TextMeshProUGUI>();
            var engineTiny = CreateButton(panel, "VoiceEngineTiny", "TinyASR", 600f, 12f, 118f, 34f,
                () => SwitchVoiceEngine(VoiceEngineTiny), RowFill, 14.5f);
            _voiceEngineTinyLabel = engineTiny.GetComponentInChildren<TextMeshProUGUI>();
            RefreshVoiceEngineButtons();

            _voiceCurrentLabel = CreateText(panel, "VoiceLangCurrent", "", 15,
                TextAlignmentOptions.Left, AccentCyan);
            _voiceCurrentLabel.textWrappingMode = TextWrappingModes.NoWrap;
            _voiceCurrentLabel.overflowMode = TextOverflowModes.Ellipsis;
            PlaceTopLeft(_voiceCurrentLabel.rectTransform, 20f, 48f, 650f, 24f);

            CreateButton(panel, "VoiceLangClose", "Close", w - 112f, 14f, 92f, 36f,
                HideVoiceLanguagePanel, RowFill, 16f);

            var installedHeader = CreateText(panel, "VoiceInstalledHeader", "INSTALLED LANGUAGES", 16,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(installedHeader.rectTransform, 20f, 88f, 260f, 24f);

            _voiceInstalledPageLabel = CreateText(panel, "VoiceInstalledPage", "", 13,
                TextAlignmentOptions.Right, TextDim);
            PlaceTopLeft(_voiceInstalledPageLabel.rectTransform, 290f, 90f, 122f, 22f);

            var catalogHeader = CreateText(panel, "VoiceCatalogHeader", "DOWNLOAD MODELS", 16,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(catalogHeader.rectTransform, 440f, 88f, 260f, 24f);

            _voiceCatalogPageLabel = CreateText(panel, "VoiceCatalogPage", "", 13,
                TextAlignmentOptions.Right, TextDim);
            PlaceTopLeft(_voiceCatalogPageLabel.rectTransform, 690f, 90f, 150f, 22f);

            _voiceInstalledList = CreateVoiceListRoot(panel, "VoiceInstalledList", 20f, 116f, 392f, 290f);
            _voiceCatalogList = CreateVoiceListRoot(panel, "VoiceCatalogList", 440f, 116f, 400f, 290f);

            CreateButton(panel, "VoiceInstalledPrev", "<", 20f, 406f, 38f, 28f,
                () => ChangeVoiceInstalledPage(-1), RowFill, 18f);
            CreateButton(panel, "VoiceInstalledNext", ">", 230f, 406f, 38f, 28f,
                () => ChangeVoiceInstalledPage(1), RowFill, 18f);

            CreateButton(panel, "VoiceCatalogPrev", "<", 440f, 406f, 38f, 28f,
                () => ChangeVoiceCatalogPage(-1), RowFill, 18f);
            CreateButton(panel, "VoiceCatalogNext", ">", 650f, 406f, 38f, 28f,
                () => ChangeVoiceCatalogPage(1), RowFill, 18f);

            _voiceLangStatus = CreateText(panel, "VoiceLangStatus", "", 15,
                TextAlignmentOptions.TopLeft, TextDim);
            _voiceLangStatus.textWrappingMode = TextWrappingModes.Normal;
            _voiceLangStatus.overflowMode = TextOverflowModes.Ellipsis;
            PlaceTopLeft(_voiceLangStatus.rectTransform, 20f, 444f, w - 40f, 62f);

            // Speech language of the selected model (TinyASR packs can hold
            // several languages) and the on-screen/HID keyboard layout.
            _voiceLanguageButton = CreateButton(panel, "VoiceLanguageBtn", "", 20f, 512f, 400f, 34f,
                CycleSpeechLanguage, RowFill, 14.5f);
            _voiceLanguageLabel = _voiceLanguageButton.GetComponentInChildren<TextMeshProUGUI>();
            StyleRow(_voiceLanguageButton, TextAlignmentOptions.Left);

            var layoutButton = CreateButton(panel, "VoiceKeyboardLayoutBtn", "Keyboard layout: Auto", 440f, 512f,
                400f, 34f, CycleKeyboardLayoutPreference, RowFill, 14.5f);
            _voiceKeyboardLayoutLabel = layoutButton.GetComponentInChildren<TextMeshProUGUI>();
            StyleRow(layoutButton, TextAlignmentOptions.Left);

            CreateButton(panel, "VoiceScan", "Scan", 20f, h - 62f, 112f, 44f,
                ScanVoiceCatalog, RowFill, 17f);
            CreateButton(panel, "VoiceInstallDevice", "Install from device", 142f, h - 62f,
                220f, 44f, ShowVoiceModelPicker, RowFill, 16f);

            _voiceCancelJobButton = CreateButton(panel, "VoiceCancelJob", "Cancel job",
                372f, h - 62f, 132f, 44f, CancelVoiceJob, DangerFill, 15.5f);
            _voiceCancelJobButton.gameObject.SetActive(false);

            CreateButton(panel, "VoiceLangCloseBottom", "Close", w - 140f, h - 62f,
                120f, 44f, HideVoiceLanguagePanel, RowFill, 17f);

            _voiceLangPanel.SetActive(false);

            // Resolve the saved/current model once so the Lang key on the
            // keyboard already shows the right language tag.
            RefreshVoiceModels();
        }

        private static RectTransform CreateVoiceListRoot(Transform parent, string name,
            float x, float y, float width, float height)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(width, height);
            return rect;
        }

        private void RefreshVoiceEngineButtons()
        {
            if (_voiceEngineVoskLabel != null)
                SetToggleState(_voiceEngineVoskLabel, _voiceEngine == VoiceEngineVosk);
            if (_voiceEngineTinyLabel != null)
                SetToggleState(_voiceEngineTinyLabel, _voiceEngine == VoiceEngineTiny);
        }

        private void SwitchVoiceEngine(string engine)
        {
            if (string.Equals(_voiceEngine, engine, StringComparison.Ordinal))
                return;
            if (_voiceJobRunning)
            {
                SetVoiceLangStatus("Wait for the current model task to finish before switching engines.", true);
                RefreshVoiceEngineButtons();
                return;
            }
            if (_voiceActive) CancelVoiceInput();

            var json = VoiceInputBridge.SetEngine(engine);
            VoiceActionReply reply = null;
            try { reply = JsonUtility.FromJson<VoiceActionReply>(json); }
            catch { }
            if (reply == null || !reply.ok)
            {
                SetVoiceLangStatus("Cannot switch engine: " + (reply != null && !string.IsNullOrEmpty(reply.error)
                    ? reply.error : "bad reply"), true);
                RefreshVoiceEngineButtons();
                return;
            }

            _voiceEngine = engine;
            _voiceCatalogScanned = false;
            _voiceCatalogItems.Clear();
            _voiceInstalledPage = 0;
            _voiceCatalogPage = 0;
            RefreshVoiceEngineButtons();
            RefreshVoiceModels();
            SetVoiceLangStatus(engine == VoiceEngineTiny
                ? "Engine: TinyASR. Built-in pack: English / Russian / Ukrainian with automatic language detection."
                : "Engine: Vosk. No built-in model: install a Vosk model from the download list or from device.");
        }

        public void ShowVoiceLanguagePanel()
        {
            if (_voiceLangPanel == null) return;
            if (_voiceActive) CancelVoiceInput();
            if (_voicePickerPanel != null) _voicePickerPanel.SetActive(false);
            HideVoiceDownloadConfirm();
            _voiceEngine = VoiceInputBridge.GetEngine();
            if (!string.Equals(_voiceEngine, VoiceEngineTiny, StringComparison.Ordinal))
                _voiceEngine = VoiceEngineVosk;
            RefreshVoiceEngineButtons();
            _voiceLangPanel.SetActive(true);
            var loaded = RefreshVoiceModels();
            if (_voiceJobRunning)
                UpdateVoiceJobStatusLabel();
            else if (loaded)
                SetVoiceLangStatus("Current model is used by Mic. Pick an installed language, Scan for downloads, or install from device.");
            RaiseOverlays();
        }

        public void HideVoiceLanguagePanel()
        {
            HideVoiceDownloadConfirm();
            if (_voicePickerPanel != null) _voicePickerPanel.SetActive(false);
            if (_voiceLangPanel != null) _voiceLangPanel.SetActive(false);
        }

        private void SetVoiceLangStatus(string message, bool error = false)
        {
            if (_voiceLangStatus == null) return;
            _voiceLangStatus.text = message ?? "";
            _voiceLangStatus.color = error ? new Color(1f, 0.55f, 0.48f) : TextDim;
        }

        private void UpdateVoiceKeyboardTag()
        {
            if (_keyboardKeys != null && _keyboardPanel != null && _keyboardPanel.activeSelf)
                RebuildKeyboardKeys();
        }

        private bool RefreshVoiceModels()
        {
            var json = VoiceInputBridge.ListModels();
            if (string.IsNullOrEmpty(json))
            {
                SetVoiceLangStatus("Voice model manager is unavailable.", true);
                return false;
            }

            VoiceModelsReply reply = null;
            try { reply = JsonUtility.FromJson<VoiceModelsReply>(json); }
            catch { }
            if (reply == null || !reply.ok)
            {
                SetVoiceLangStatus("Voice models: " + (reply != null && !string.IsNullOrEmpty(reply.error)
                    ? reply.error : "bad reply"), true);
                return false;
            }

            _voiceModels.Clear();
            if (reply.models != null)
            {
                for (var i = 0; i < reply.models.Count; i++)
                {
                    if (reply.models[i] != null)
                        _voiceModels.Add(reply.models[i]);
                }
            }
            _voiceModelsCurrent = string.IsNullOrEmpty(reply.current) ? "" : reply.current;
            var language = VoiceInputBridge.GetSpeechLanguage();
            _voiceSpeechLanguage = string.IsNullOrEmpty(language) ? "auto" : language.ToLowerInvariant();

            var newShort = VoiceShortTag(_voiceModelsCurrent, _voiceEngine, _voiceSpeechLanguage);
            var shortChanged = !string.Equals(newShort, _voiceCurrentShort, StringComparison.Ordinal);
            _voiceCurrentShort = newShort;
            HidKeyboardBridge.RefreshLayoutFromPreference();
            RefreshVoiceCurrentLabel();
            RefreshVoiceSettingLabels();
            RebuildVoiceLanguageLists();
            if (shortChanged || _voiceKeyboardLayoutLabel != null) UpdateVoiceKeyboardTag();
            return true;
        }

        private void RefreshVoiceCurrentLabel()
        {
            if (_voiceCurrentLabel == null) return;
            if (string.IsNullOrEmpty(_voiceModelsCurrent))
            {
                _voiceCurrentLabel.text = "Current (" + (_voiceEngine == VoiceEngineTiny ? "TinyASR" : "Vosk")
                    + "): no model installed - scan for downloads or install from device";
                return;
            }
            var name = VoiceModelDisplay(_voiceModelsCurrent);
            var note = _voiceEngine == VoiceEngineTiny
                ? "   speech: " + SpeechLanguageDisplay(_voiceSpeechLanguage) : "";
            _voiceCurrentLabel.text = "Current (" + (_voiceEngine == VoiceEngineTiny ? "TinyASR" : "Vosk")
                + "): " + name + "   (" + _voiceModelsCurrent + ")" + note;
        }

        private string VoiceModelDisplay(string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            for (var i = 0; i < _voiceModels.Count; i++)
            {
                if (string.Equals(_voiceModels[i].id, id, StringComparison.OrdinalIgnoreCase))
                    return string.IsNullOrEmpty(_voiceModels[i].name) ? id : _voiceModels[i].name;
            }
            for (var i = 0; i < _voiceCatalogItems.Count; i++)
            {
                if (string.Equals(_voiceCatalogItems[i].id, id, StringComparison.OrdinalIgnoreCase))
                    return string.IsNullOrEmpty(_voiceCatalogItems[i].name) ? id : _voiceCatalogItems[i].name;
            }
            return id;
        }

        private static string[] TinyAsrModelLanguages(string id)
        {
            if (string.IsNullOrEmpty(id)) return new string[0];
            var raw = id.ToLowerInvariant().Split('-');
            var list = new List<string>();
            for (var i = 0; i < raw.Length; i++)
            {
                var code = raw[i].Trim();
                if (code.Length > 0 && !list.Contains(code)) list.Add(code);
            }
            return list.ToArray();
        }

        private static string SpeechLanguageDisplay(string code)
        {
            switch ((code ?? "").ToLowerInvariant())
            {
                case "": case "auto": return "Auto (detect)";
                case "ru": return "Русский";
                case "uk": return "Українська";
                case "en": return "English";
                case "tt": return "Татарча";
                case "ba": return "Башҡортса";
                case "de": return "Deutsch";
                case "fr": return "Français";
                case "es": return "Español";
                case "it": return "Italiano";
                case "pt": return "Português";
                case "pl": return "Polski";
                case "tr": return "Türkçe";
                case "ja": return "日本語";
                case "ko": return "한국어";
                case "zh": return "中文";
                case "ar": return "العربية";
                case "hi": return "हिन्दी";
                default: return code.ToUpperInvariant();
            }
        }

        private void RefreshVoiceSettingLabels()
        {
            if (_voiceLanguageButton != null && _voiceLanguageLabel != null)
            {
                var show = _voiceEngine == VoiceEngineTiny;
                _voiceLanguageButton.gameObject.SetActive(show);
                if (show)
                {
                    var langs = TinyAsrModelLanguages(_voiceModelsCurrent);
                    var list = string.Join("/", langs);
                    _voiceLanguageLabel.text = "Speech language: " + SpeechLanguageDisplay(_voiceSpeechLanguage) +
                        (list.Length > 0 ? "   [" + list + "]" : "");
                }
            }

            if (_voiceKeyboardLayoutLabel != null)
            {
                _voiceKeyboardLayoutLabel.text = "Keyboard layout: " + HidKeyboardBridge.PreferenceLabel() +
                    " (now " + HidKeyboardBridge.LayoutLabel() + ")";
            }
        }

        private void CycleSpeechLanguage()
        {
            if (_voiceEngine != VoiceEngineTiny) return;
            var langs = TinyAsrModelLanguages(_voiceModelsCurrent);
            var options = new List<string> { "auto" };
            for (var i = 0; i < langs.Length; i++) options.Add(langs[i]);
            var index = options.IndexOf(string.IsNullOrEmpty(_voiceSpeechLanguage) ? "auto" : _voiceSpeechLanguage);
            var next = options[(index + 1 + options.Count) % options.Count];

            var json = VoiceInputBridge.SetSpeechLanguage(next);
            VoiceActionReply reply = null;
            try { reply = JsonUtility.FromJson<VoiceActionReply>(json); }
            catch { }
            if (reply == null || !reply.ok)
            {
                SetVoiceLangStatus("Cannot change speech language: " +
                    (reply != null && !string.IsNullOrEmpty(reply.error) ? reply.error : "bad reply"), true);
                return;
            }

            _voiceSpeechLanguage = next;
            RefreshVoiceCurrentLabel();
            RefreshVoiceSettingLabels();
            _voiceCurrentShort = VoiceShortTag(_voiceModelsCurrent, _voiceEngine, _voiceSpeechLanguage);
            HidKeyboardBridge.RefreshLayoutFromPreference();
            RefreshVoiceSettingLabels();
            UpdateVoiceKeyboardTag();
            SetVoiceLangStatus("Speech language: " + SpeechLanguageDisplay(next));
        }

        private void CycleKeyboardLayoutPreference()
        {
            HidKeyboardBridge.CycleLayoutPreference();
            RefreshVoiceSettingLabels();
            UpdateVoiceKeyboardTag();
            SetVoiceLangStatus("Keyboard layout: " + HidKeyboardBridge.PreferenceLabel() +
                " (now " + HidKeyboardBridge.LayoutLabel() + ")");
        }

        private static string VoiceShortTag(string id, string engine, string speechLanguage)
        {
            if (string.IsNullOrEmpty(id))
                return "Lang";
            if (engine == VoiceEngineTiny)
            {
                var mode = (speechLanguage ?? "").ToLowerInvariant();
                if (mode == "ru") return "RU";
                if (mode == "uk") return "UK";
                if (mode == "en") return "EN";
                if (mode == "tt" || mode == "ba") return "TT";
                if (mode.Length == 2) return mode.ToUpperInvariant();
                return "AUTO";
            }
            var low = id.ToLowerInvariant();
            if (low.Contains("small-ru")) return "RU";
            if (low.Contains("small-en")) return "EN";
            if (low.Contains("small-de")) return "DE";
            if (low.Contains("small-fr")) return "FR";
            if (low.Contains("small-es")) return "ES";
            if (low.Contains("small-it")) return "IT";
            if (low.Contains("small-pt")) return "PT";
            if (low.Contains("small-nl")) return "NL";
            if (low.Contains("small-pl")) return "PL";
            if (low.Contains("small-tr")) return "TR";
            if (low.Contains("small-cs")) return "CS";
            if (low.Contains("small-uk")) return "UK";
            if (low.Contains("small-cn") || low.Contains("small-zh")) return "CN";
            if (low.Contains("small-ja")) return "JA";
            if (low.Contains("small-ko")) return "KO";
            if (low.Contains("small-vn") || low.Contains("small-vi")) return "VI";
            if (low.Contains("small-hi")) return "HI";
            if (low.Contains("small-ca")) return "CA";
            return "Lang";
        }

        private static string FormatVoiceSize(long bytes)
        {
            if (bytes <= 0) return "";
            if (bytes < 1024L * 1024L) return Mathf.Max(1, (int)(bytes / 1024L)) + " KB";
            if (bytes < 1024L * 1024L * 1024L) return (bytes / (1024.0 * 1024.0)).ToString("0") + " MB";
            return (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("0.0") + " GB";
        }

        private void ClearVoiceList(RectTransform list)
        {
            if (list == null) return;
            for (var i = list.childCount - 1; i >= 0; i--)
                Destroy(list.GetChild(i).gameObject);
        }

        private void RebuildVoiceLanguageLists()
        {
            if (_voiceInstalledList == null)
                return;
            RebuildVoiceInstalledList();
            RebuildVoiceCatalogList();
            if (_voiceCancelJobButton != null)
                _voiceCancelJobButton.gameObject.SetActive(_voiceJobRunning);
        }

        private void RebuildVoiceInstalledList()
        {
            ClearVoiceList(_voiceInstalledList);
            var pages = Mathf.Max(1, Mathf.CeilToInt(_voiceModels.Count / (float)VoiceModelsPerPage));
            _voiceInstalledPage = Mathf.Clamp(_voiceInstalledPage, 0, pages - 1);
            if (_voiceInstalledPageLabel != null)
                _voiceInstalledPageLabel.text = (_voiceInstalledPage + 1) + "/" + pages;

            var start = _voiceInstalledPage * VoiceModelsPerPage;
            for (var i = 0; i < VoiceModelsPerPage; i++)
            {
                var index = start + i;
                if (index >= _voiceModels.Count) break;
                var model = _voiceModels[index];
                var label = (string.IsNullOrEmpty(model.name) ? model.id : model.name);
                var size = FormatVoiceSize(model.sizeBytes);
                if (!string.IsNullOrEmpty(size)) label += "   " + size;
                if (model.current) label += "   [current]";
                var id = model.id;
                var rowY = i * 68f;
                var select = CreateButton(_voiceInstalledList, "VoiceModelSelect_" + i, label,
                    0f, rowY, 288f, 58f, () => ChooseVoiceModel(id),
                    model.current ? ActiveFill : RowFill, 15f);
                StyleRow(select, TextAlignmentOptions.Left);

                if (model.builtIn)
                {
                    var built = CreateButton(_voiceInstalledList, "VoiceModelBuiltin_" + i, "Built-in",
                        294f, rowY, 98f, 58f, () => { }, RowFill, 12.5f);
                    StyleRow(built, TextAlignmentOptions.Center);
                    built.interactable = false;
                }
                else
                {
                    var del = CreateButton(_voiceInstalledList, "VoiceModelDelete_" + i, "Delete",
                        294f, rowY, 98f, 58f, () => DeleteVoiceModel(id), DangerFill, 13f);
                    StyleRow(del, TextAlignmentOptions.Center);
                }
            }
        }

        private void RebuildVoiceCatalogList()
        {
            ClearVoiceList(_voiceCatalogList);
            if (!_voiceCatalogScanned)
            {
                if (_voiceCatalogPageLabel != null) _voiceCatalogPageLabel.text = "";
                var hintText = _voiceEngine == VoiceEngineTiny
                    ? "Press Scan to load TinyASR language packs available for download (about 30-38 MB each)."
                    : "Press Scan to load lightweight Vosk models available for download.";
                var hint = CreateText(_voiceCatalogList, "VoiceCatalogHint",
                    hintText,
                    15f, TextAlignmentOptions.Center, TextDim);
                hint.textWrappingMode = TextWrappingModes.Normal;
                PlaceTopLeft(hint.rectTransform, 0f, 24f, 400f, 90f);
                return;
            }

            var available = new List<VoiceCatalogItemJson>();
            for (var i = 0; i < _voiceCatalogItems.Count; i++)
            {
                var item = _voiceCatalogItems[i];
                if (item != null && !item.installed)
                    available.Add(item);
            }

            var pages = Mathf.Max(1, Mathf.CeilToInt(available.Count / (float)VoiceModelsPerPage));
            _voiceCatalogPage = Mathf.Clamp(_voiceCatalogPage, 0, pages - 1);
            if (_voiceCatalogPageLabel != null)
                _voiceCatalogPageLabel.text = available.Count == 0 ? "0/0" : (_voiceCatalogPage + 1) + "/" + pages;

            if (available.Count == 0)
            {
                var none = CreateText(_voiceCatalogList, "VoiceCatalogNone",
                    "All listed models are installed. Press Scan again to refresh the list.",
                    15f, TextAlignmentOptions.Center, TextDim);
                none.textWrappingMode = TextWrappingModes.Normal;
                PlaceTopLeft(none.rectTransform, 0f, 24f, 400f, 90f);
                return;
            }

            var start = _voiceCatalogPage * VoiceModelsPerPage;
            for (var i = 0; i < VoiceModelsPerPage; i++)
            {
                var index = start + i;
                if (index >= available.Count) break;
                var item = available[index];
                var label = (string.IsNullOrEmpty(item.name) ? item.id : item.name);
                var size = FormatVoiceSize(item.sizeBytes);
                if (!string.IsNullOrEmpty(size)) label += "   " + size;
                var id = item.id;
                var capturedItem = item;
                var button = CreateButton(_voiceCatalogList, "VoiceCatalogItem_" + i, label,
                    0f, i * 68f, 400f, 58f, () => RequestVoiceDownload(capturedItem), RowFill, 15f);
                StyleRow(button, TextAlignmentOptions.Left);
            }
        }

        private void ChangeVoiceInstalledPage(int delta)
        {
            var pages = Mathf.Max(1, Mathf.CeilToInt(_voiceModels.Count / (float)VoiceModelsPerPage));
            _voiceInstalledPage = Mathf.Clamp(_voiceInstalledPage + delta, 0, pages - 1);
            RebuildVoiceInstalledList();
        }

        private void ChangeVoiceCatalogPage(int delta)
        {
            var count = 0;
            for (var i = 0; i < _voiceCatalogItems.Count; i++)
            {
                var item = _voiceCatalogItems[i];
                if (item != null && !item.installed) count++;
            }
            var pages = Mathf.Max(1, Mathf.CeilToInt(count / (float)VoiceModelsPerPage));
            _voiceCatalogPage = Mathf.Clamp(_voiceCatalogPage + delta, 0, pages - 1);
            RebuildVoiceCatalogList();
        }

        private void ChooseVoiceModel(string id)
        {
            var json = VoiceInputBridge.SelectModel(id);
            VoiceActionReply reply = null;
            try { reply = JsonUtility.FromJson<VoiceActionReply>(json); }
            catch { }
            if (reply == null || !reply.ok)
            {
                var error = reply != null && !string.IsNullOrEmpty(reply.error) ? reply.error : "bad reply";
                SetVoiceLangStatus("Cannot select model: " + error, true);
                return;
            }

            RefreshVoiceModels();
            if (_voiceCatalogScanned) RefreshVoiceCatalog(false);
            SetVoiceLangStatus("Current voice language: " + VoiceModelDisplay(id));
            ShowToast("Voice language: " + VoiceModelDisplay(id), 1.8f);
        }

        private void DeleteVoiceModel(string id)
        {
            var json = VoiceInputBridge.DeleteModel(id);
            VoiceActionReply reply = null;
            try { reply = JsonUtility.FromJson<VoiceActionReply>(json); }
            catch { }
            if (reply == null || !reply.ok)
            {
                var error = reply != null && !string.IsNullOrEmpty(reply.error) ? reply.error : "bad reply";
                SetVoiceLangStatus("Cannot delete model: " + error, true);
                return;
            }

            RefreshVoiceModels();
            if (_voiceCatalogScanned) RefreshVoiceCatalog(false);
            SetVoiceLangStatus("Deleted. Current voice language: " + VoiceModelDisplay(_voiceModelsCurrent));
            ShowToast("Voice model deleted", 1.8f);
        }

        private void ScanVoiceCatalog()
        {
            RefreshVoiceCatalog(true);
        }

        private void RefreshVoiceCatalog(bool announce)
        {
            var json = VoiceInputBridge.ScanCatalog();
            VoiceCatalogReply reply = null;
            try { reply = JsonUtility.FromJson<VoiceCatalogReply>(json); }
            catch { }
            if (reply == null || !reply.ok)
            {
                var error = reply != null && !string.IsNullOrEmpty(reply.error) ? reply.error : "bad reply";
                SetVoiceLangStatus("Scan failed: " + error, true);
                return;
            }

            _voiceCatalogItems.Clear();
            if (reply.models != null)
            {
                for (var i = 0; i < reply.models.Count; i++)
                {
                    if (reply.models[i] != null)
                        _voiceCatalogItems.Add(reply.models[i]);
                }
            }
            _voiceCatalogScanned = true;
            RebuildVoiceLanguageLists();
            if (announce)
            {
                var count = 0;
                for (var i = 0; i < _voiceCatalogItems.Count; i++)
                {
                    var item = _voiceCatalogItems[i];
                    if (item != null && !item.installed) count++;
                }
                SetVoiceLangStatus(count == 0
                    ? "All listed models are already installed."
                    : count + " lightweight model(s) available. Pick a language to download and install it.");
            }
        }

        // ------------------------------------------------- download confirmation
        private void BuildVoiceDownloadConfirm(RectTransform root)
        {
            const float w = 600f;
            const float h = 300f;

            var panelImage = CreatePanel(root, "VoiceDownloadConfirm", (CanvasWidth - w) * 0.5f,
                (CanvasHeight - h) * 0.5f, w, h, PanelFill, 18f, true);
            var rim = panelImage.transform.Find("Rim") != null
                ? panelImage.transform.Find("Rim").GetComponent<Image>()
                : null;
            if (rim != null) rim.color = new Color(1f, 0.58f, 0.05f, 1f);
            _voiceConfirmPanel = panelImage.gameObject;
            var panel = (RectTransform)panelImage.transform;

            var title = CreateText(panel, "VoiceConfirmTitle", "Download voice model?", 26,
                TextAlignmentOptions.Center, TextMain);
            _voiceConfirmTitle = title;
            PlaceTopLeft(title.rectTransform, 24f, 20f, w - 48f, 36f);

            _voiceConfirmText = CreateText(panel, "VoiceConfirmText", "", 17,
                TextAlignmentOptions.Top, TextDim);
            _voiceConfirmText.textWrappingMode = TextWrappingModes.Normal;
            _voiceConfirmText.overflowMode = TextOverflowModes.Ellipsis;
            PlaceTopLeft(_voiceConfirmText.rectTransform, 28f, 66f, w - 56f, 142f);

            CreateButton(panel, "VoiceConfirmOk", "Ok", 74f, h - 68f, 190f, 46f,
                ConfirmVoiceDownload, ActiveFill, 19f);
            CreateButton(panel, "VoiceConfirmCancel", "Cancel", w - 264f, h - 68f, 190f, 46f,
                HideVoiceDownloadConfirm, RowFill, 19f);

            _voiceConfirmPanel.SetActive(false);
        }

        private void RequestVoiceDownload(VoiceCatalogItemJson item)
        {
            if (item == null) return;
            if (_voiceJobRunning)
            {
                SetVoiceLangStatus("Another voice model task is already running.", true);
                return;
            }
            _voiceConfirmItem = item;
            _voiceConfirmCustomAction = null;
            if (_voiceConfirmTitle != null) _voiceConfirmTitle.text = "Download voice model?";

            var name = string.IsNullOrEmpty(item.name) ? item.id : item.name;
            var size = FormatVoiceSize(item.sizeBytes);
            var weight = size;
            if (item.sizeBytes > 0)
                weight = (string.IsNullOrEmpty(size) ? "" : size + " ") + "(" + item.sizeBytes.ToString("N0") + " bytes)";

            if (_voiceConfirmText != null)
            {
                _voiceConfirmText.text =
                    name + "  [" + item.id + "]\n" +
                    "Model file size: " + weight + "\n\n" +
                    "The model file will now be downloaded from the Internet. Continue?";
            }

            if (_voiceConfirmPanel != null)
            {
                if (_voiceLangPanel != null) _voiceLangPanel.SetActive(true);
                _voiceConfirmPanel.SetActive(true);
                RaiseOverlays();
            }
            else
            {
                ConfirmVoiceDownload();
            }
        }

        /// <summary>Shows the orange-rimmed confirmation modal with a custom action.</summary>
        private void ShowOrangeConfirm(string title, string message, Action onOk)
        {
            if (_voiceConfirmPanel == null)
            {
                onOk?.Invoke();
                return;
            }
            _voiceConfirmItem = null;
            _voiceConfirmCustomAction = onOk;
            if (_voiceConfirmTitle != null) _voiceConfirmTitle.text = title ?? "Confirm";
            if (_voiceConfirmText != null) _voiceConfirmText.text = message ?? "";
            _voiceConfirmPanel.SetActive(true);
            RaiseOverlays();
        }

        private void ConfirmVoiceDownload()
        {
            var item = _voiceConfirmItem;
            var custom = _voiceConfirmCustomAction;
            HideVoiceDownloadConfirm();
            if (custom != null)
            {
                custom();
                return;
            }
            if (item != null)
                DownloadVoiceModel(item.id);
        }

        private void HideVoiceDownloadConfirm()
        {
            if (_voiceConfirmPanel != null) _voiceConfirmPanel.SetActive(false);
            _voiceConfirmItem = null;
            _voiceConfirmCustomAction = null;
        }

        // ---------------------------------------------------------- model jobs
        private void DownloadVoiceModel(string id)
        {
            if (_voiceJobRunning)
            {
                SetVoiceLangStatus("Another voice model task is already running.", true);
                return;
            }
            var json = VoiceInputBridge.StartDownload(id);
            if (BeginVoiceJob(json, id))
                SetVoiceLangStatus("Starting download: " + VoiceModelDisplay(id));
        }

        private bool BeginVoiceJob(string json, string modelId)
        {
            VoiceJobReply reply = null;
            try { reply = JsonUtility.FromJson<VoiceJobReply>(json); }
            catch { }
            if (reply == null || !reply.ok || string.IsNullOrEmpty(reply.jobId))
            {
                var error = reply != null && !string.IsNullOrEmpty(reply.error) ? reply.error : "bad reply";
                SetVoiceLangStatus("Cannot start: " + error, true);
                return false;
            }

            _voiceJobId = reply.jobId;
            _voiceJobRunning = true;
            _voiceJobModelId = modelId ?? "";
            _voiceJobProgress = 0;
            _voiceJobBytes = 0;
            _voiceJobTotal = 0;
            _voiceJobMessage = "Starting...";
            _voiceJobPollTimer = 0f;
            RebuildVoiceLanguageLists();
            return true;
        }

        private void CancelVoiceJob()
        {
            if (!_voiceJobRunning || string.IsNullOrEmpty(_voiceJobId)) return;
            VoiceInputBridge.CancelJob(_voiceJobId);
            SetVoiceLangStatus("Cancelling voice model task...");
        }

        private void UpdateVoiceJobStatusLabel()
        {
            var name = VoiceModelDisplay(_voiceJobModelId);
            var msg = string.IsNullOrEmpty(_voiceJobMessage) ? "Working..." : _voiceJobMessage;
            var line = msg + "   " + Mathf.Clamp(_voiceJobProgress, 0, 100) + "%";
            if (_voiceJobTotal > 0 && _voiceJobBytes > 0)
                line += "   (" + FormatVoiceSize(_voiceJobBytes) + " / " + FormatVoiceSize(_voiceJobTotal) + ")";
            SetVoiceLangStatus(line);
        }

        /// <summary>Called every frame from AppUI.Update; polls the Java install job.</summary>
        private void TickVoiceModels()
        {
            if (!_voiceJobRunning || string.IsNullOrEmpty(_voiceJobId)) return;
            _voiceJobPollTimer -= Time.unscaledDeltaTime;
            if (_voiceJobPollTimer > 0f) return;
            _voiceJobPollTimer = 0.12f;

            var json = VoiceInputBridge.PollJob(_voiceJobId);
            if (string.IsNullOrEmpty(json)) return;
            VoiceJobReply reply = null;
            try { reply = JsonUtility.FromJson<VoiceJobReply>(json); }
            catch { }
            if (reply == null) return;

            if (!reply.ok)
            {
                _voiceJobRunning = false;
                _voiceJobId = "";
                SetVoiceLangStatus("Voice model task: " + (string.IsNullOrEmpty(reply.error) ? "lost" : reply.error), true);
                RebuildVoiceLanguageLists();
                return;
            }

            _voiceJobProgress = Mathf.Clamp(reply.progress, 0, 100);
            _voiceJobBytes = reply.bytes;
            _voiceJobTotal = reply.total;
            if (!string.IsNullOrEmpty(reply.message)) _voiceJobMessage = reply.message;

            if (reply.state == "running" || string.IsNullOrEmpty(reply.state))
            {
                UpdateVoiceJobStatusLabel();
                return;
            }

            _voiceJobRunning = false;
            _voiceJobId = "";
            var wasOpen = _voiceLangPanel != null && _voiceLangPanel.activeSelf;
            if (reply.state == "done")
            {
                var installedId = string.IsNullOrEmpty(reply.modelId) ? _voiceJobModelId : reply.modelId;
                _voiceJobModelId = installedId;
                if (_voiceCatalogScanned) RefreshVoiceCatalog(false);
                RefreshVoiceModels();
                var text = "Installed: " + VoiceModelDisplay(installedId);
                if (wasOpen) SetVoiceLangStatus(text);
                ShowToast(text, 2.2f);
            }
            else if (reply.state == "cancelled")
            {
                if (wasOpen) SetVoiceLangStatus("Voice model task cancelled.");
                ShowToast("Voice model task cancelled", 1.8f);
            }
            else
            {
                var error = string.IsNullOrEmpty(reply.error) ? "unknown error" : reply.error;
                if (wasOpen) SetVoiceLangStatus("Install failed: " + error, true);
                ShowToast("Voice model failed: " + Truncate(error, 52), 3.5f);
            }
            RebuildVoiceLanguageLists();
            RaiseOverlays();
        }

        // ---------------------------------------------------- device model picker
        private void BuildVoicePickerPanel(RectTransform root)
        {
            const float w = 760f;
            const float h = 560f;

            var panelImage = CreatePanel(root, "VoicePickerPanel", (CanvasWidth - w) * 0.5f,
                (CanvasHeight - h) * 0.5f, w, h, PanelFill, 18f, true);
            var rim = panelImage.transform.Find("Rim").GetComponent<Image>();
            if (rim != null) rim.color = new Color(1f, 0.58f, 0.05f, 1f);
            _voicePickerPanel = panelImage.gameObject;
            var panel = (RectTransform)panelImage.transform;

            var title = CreateText(panel, "VoicePickerTitle", "Install voice model from device", 22,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(title.rectTransform, 20f, 14f, 520f, 32f);

            CreateButton(panel, "VoicePickerClose", "Back", w - 112f, 14f, 92f, 34f,
                HideVoiceModelPicker, RowFill, 15f);

            _voicePickerPathLabel = CreateText(panel, "VoicePickerPath", "", 14,
                TextAlignmentOptions.Left, AccentCyan);
            _voicePickerPathLabel.textWrappingMode = TextWrappingModes.NoWrap;
            _voicePickerPathLabel.overflowMode = TextOverflowModes.Ellipsis;
            PlaceTopLeft(_voicePickerPathLabel.rectTransform, 20f, 48f, w - 40f, 24f);

            var hint = CreateText(panel, "VoicePickerHint",
                "Vosk: .zip or folder (am/final.mdl, conf/model.conf, graph/HCLr.fst). TinyASR: .tzf or .tzf.gz pack file.",
                13.5f, TextAlignmentOptions.Left, TextDim);
            hint.textWrappingMode = TextWrappingModes.NoWrap;
            hint.overflowMode = TextOverflowModes.Ellipsis;
            PlaceTopLeft(hint.rectTransform, 20f, 74f, w - 40f, 22f);

            _voicePickerList = CreateVoiceListRoot(panel, "VoicePickerList", 20f, 104f, w - 40f, 350f);

            CreateButton(panel, "VoicePickerPrev", "<", 20f, 462f, 38f, 30f,
                () => ChangeVoicePickerPage(-1), RowFill, 18f);
            _voicePickerPageLabel = CreateText(panel, "VoicePickerPage", "", 13,
                TextAlignmentOptions.Center, TextDim);
            PlaceTopLeft(_voicePickerPageLabel.rectTransform, 64f, 464f, 130f, 26f);
            CreateButton(panel, "VoicePickerNext", ">", 200f, 462f, 38f, 30f,
                () => ChangeVoicePickerPage(1), RowFill, 18f);
            CreateButton(panel, "VoicePickerUp", "Up", 250f, 462f, 72f, 30f,
                VoicePickerGoUp, RowFill, 14.5f);
            CreateButton(panel, "VoicePickerStorage", "Storage", 332f, 462f, 96f, 30f,
                VoicePickerGoStorage, RowFill, 14.5f);
            CreateButton(panel, "VoicePickerAllowFiles", "Allow files", 446f, 462f, 122f, 30f,
                RequestExternalUsbPermissions, RowFill, 13.5f);

            _voicePickerUseFolderButton = CreateButton(panel, "VoicePickerUseFolder", "Use this folder",
                580f, 462f, 150f, 30f, UseVoicePickerFolder, ActiveFill, 13.5f);
            _voicePickerUseFolderButton.gameObject.SetActive(false);

            _voicePickerStatus = CreateText(panel, "VoicePickerStatus", "", 14,
                TextAlignmentOptions.Left, TextDim);
            _voicePickerStatus.textWrappingMode = TextWrappingModes.Normal;
            _voicePickerStatus.overflowMode = TextOverflowModes.Ellipsis;
            PlaceTopLeft(_voicePickerStatus.rectTransform, 20f, 500f, w - 40f, 48f);

            _voicePickerPanel.SetActive(false);
        }

        private static string DefaultVoicePickerPath()
        {
            var download = Path.Combine(MediaLibrary.RootPath, "Download");
            return Directory.Exists(download) ? download : MediaLibrary.RootPath;
        }

        private void ShowVoiceModelPicker()
        {
            if (_voicePickerPanel == null) return;
            _voicePickerForTranslation = false;
            if (string.IsNullOrEmpty(_voicePickerPath) || !Directory.Exists(_voicePickerPath))
                _voicePickerPath = DefaultVoicePickerPath();
            _voicePickerPage = 0;
            _voicePickerPanel.SetActive(true);
            RefreshVoicePicker();
            RaiseOverlays();
        }

        private void ShowVoiceModelPickerForTranslation()
        {
            if (_voicePickerPanel == null) return;
            _voicePickerForTranslation = true;
            if (string.IsNullOrEmpty(_voicePickerPath) || !Directory.Exists(_voicePickerPath))
                _voicePickerPath = DefaultVoicePickerPath();
            _voicePickerPage = 0;
            _voicePickerPanel.SetActive(true);
            RefreshVoicePicker();
            RaiseOverlays();
        }

        private void HideVoiceModelPicker()
        {
            if (_voicePickerPanel != null) _voicePickerPanel.SetActive(false);
            if (_voicePickerUseFolderButton != null) _voicePickerUseFolderButton.gameObject.SetActive(false);
            _voicePickerForTranslation = false;
        }

        private void UseVoicePickerFolder()
        {
            if (!_voicePickerForTranslation) return;
            var folder = _voicePickerPath;
            HideVoiceModelPicker();
            InstallTranslationModelFromFolder(folder);
            if (_voiceLangPanel != null) _voiceLangPanel.SetActive(false);
            RaiseOverlays();
        }

        private void VoicePickerGoUp()
        {
            if (string.IsNullOrEmpty(_voicePickerPath)) return;
            var trimmed = _voicePickerPath.TrimEnd('/', '\\');
            var parent = Path.GetDirectoryName(trimmed);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, trimmed, StringComparison.OrdinalIgnoreCase))
                return;
            if (!MediaLibrary.IsInsideStorage(parent)) return;
            _voicePickerPath = parent;
            _voicePickerPage = 0;
            RefreshVoicePicker();
        }

        private void VoicePickerGoStorage()
        {
            _voicePickerPath = MediaLibrary.RootPath;
            _voicePickerPage = 0;
            RefreshVoicePicker();
        }

        private static bool IsVoiceModelFolder(string path)
        {
            try
            {
                return Directory.Exists(path)
                       && File.Exists(Path.Combine(path, "am", "final.mdl"))
                       && File.Exists(Path.Combine(path, "conf", "model.conf"))
                       && File.Exists(Path.Combine(path, "graph", "HCLr.fst"));
            }
            catch { return false; }
        }

        private static bool IsTinyAsrModelFile(string path)
        {
            var name = (Path.GetFileName(path) ?? "").ToLowerInvariant();
            return name.EndsWith(".tzf") || name.EndsWith(".tzf.gz") || name.EndsWith(".gz");
        }

        private List<VoicePickerRow> CollectVoicePickerRows(out string error)
        {
            var rows = new List<VoicePickerRow>();
            error = "";
            var tiny = _voiceEngine == VoiceEngineTiny;
            try
            {
                if (!Directory.Exists(_voicePickerPath))
                {
                    error = "Folder is not available: " + _voicePickerPath;
                    return rows;
                }

                var dirs = new List<VoicePickerRow>();
                foreach (var dir in Directory.GetDirectories(_voicePickerPath))
                {
                    var name = Path.GetFileName(dir.TrimEnd('/', '\\'));
                    if (string.IsNullOrEmpty(name) || name.StartsWith(".")) continue;
                    var isModel = !_voicePickerForTranslation && !tiny && IsVoiceModelFolder(dir);
                    dirs.Add(new VoicePickerRow
                    {
                        Path = dir,
                        Name = name,
                        IsDirectory = true,
                        IsModel = isModel
                    });
                }
                dirs.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                rows.AddRange(dirs);

                // Translation-model import selects a folder, never a single file.
                if (_voicePickerForTranslation) return rows;

                var files = new List<VoicePickerRow>();
                foreach (var file in Directory.GetFiles(_voicePickerPath))
                {
                    var name = Path.GetFileName(file);
                    if (string.IsNullOrEmpty(name) || name.StartsWith(".")) continue;
                    var lower = name.ToLowerInvariant();
                    var accept = tiny ? IsTinyAsrModelFile(file) : lower.EndsWith(".zip");
                    if (!accept) continue;
                    files.Add(new VoicePickerRow
                    {
                        Path = file,
                        Name = name,
                        IsDirectory = false,
                        IsModel = false
                    });
                }
                files.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                rows.AddRange(files);
            }
            catch (Exception ex)
            {
                error = "Cannot read folder: " + ex.Message;
            }
            return rows;
        }

        private void RefreshVoicePicker()
        {
            ClearVoiceList(_voicePickerList);
            if (_voicePickerPathLabel != null) _voicePickerPathLabel.text = _voicePickerPath;
            var rows = CollectVoicePickerRows(out var error);
            var tiny = _voiceEngine == VoiceEngineTiny;
            if (_voicePickerUseFolderButton != null)
                _voicePickerUseFolderButton.gameObject.SetActive(_voicePickerForTranslation);

            var pages = Mathf.Max(1, Mathf.CeilToInt(rows.Count / (float)VoicePickerRowsPerPage));
            _voicePickerPage = Mathf.Clamp(_voicePickerPage, 0, pages - 1);
            if (_voicePickerPageLabel != null)
                _voicePickerPageLabel.text = (_voicePickerPage + 1) + "/" + pages;

            if (_voicePickerStatus != null)
            {
                if (!string.IsNullOrEmpty(error))
                    _voicePickerStatus.text = error;
                else if (rows.Count == 0)
                    _voicePickerStatus.text = _voicePickerForTranslation
                        ? "No subfolders here. Open the folder with model/lex/vocab files, then press Use this folder."
                        : tiny
                            ? "No subfolders or .tzf / .tzf.gz model files here. Use Up or Storage to find a TinyASR model."
                            : "No subfolders or .zip archives here. Use Up or Storage to find a model.";
                else
                    _voicePickerStatus.text = _voicePickerForTranslation
                        ? "Open the folder that contains model.xxyy.intgemm.alphas.bin, lex...bin and vocab...spm, then press Use this folder."
                        : tiny
                            ? "Install copies a .tzf or .tzf.gz TinyASR model into the app model folder."
                            : (IsAllFilesAccess()
                                ? "Install moves a .zip or model folder into the app model folder."
                                : "Install moves the model into the app folder. For non-media .zip files, press Allow files if needed.");
            }

            if (!string.IsNullOrEmpty(error)) return;
            var start = _voicePickerPage * VoicePickerRowsPerPage;
            for (var i = 0; i < VoicePickerRowsPerPage; i++)
            {
                var index = start + i;
                if (index >= rows.Count) break;
                var row = rows[index];
                string label;
                if (!row.IsDirectory)
                    label = "Install model: " + row.Name;
                else if (row.IsModel)
                    label = "Install model: " + row.Name;
                else
                    label = "Open folder: " + row.Name + "/";
                var captured = row;
                var button = CreateButton(_voicePickerList, "VoicePickerRow_" + i, label,
                    0f, i * 50f, 720f, 44f,
                    () => OnVoicePickerRow(captured),
                    row.IsModel || !row.IsDirectory ? RowFillAlt : RowFill, 15.5f);
                StyleRow(button, TextAlignmentOptions.Left);
            }
        }

        private void ChangeVoicePickerPage(int delta)
        {
            var rows = CollectVoicePickerRows(out _);
            var pages = Mathf.Max(1, Mathf.CeilToInt(rows.Count / (float)VoicePickerRowsPerPage));
            _voicePickerPage = Mathf.Clamp(_voicePickerPage + delta, 0, pages - 1);
            RefreshVoicePicker();
        }

        private void OnVoicePickerRow(VoicePickerRow row)
        {
            if (row == null) return;
            if (row.IsDirectory && !row.IsModel)
            {
                _voicePickerPath = row.Path;
                _voicePickerPage = 0;
                RefreshVoicePicker();
                return;
            }
            InstallVoiceModelFromDevice(row.Path);
        }

        private void InstallVoiceModelFromDevice(string path)
        {
            if (_voiceJobRunning)
            {
                SetVoiceLangStatus("Another voice model task is already running.", true);
                return;
            }
            var json = VoiceInputBridge.StartInstallFromPath(path);
            var name = FileOps.NameOf(path);
            if (BeginVoiceJob(json, name))
            {
                if (_voicePickerPanel != null) _voicePickerPanel.SetActive(false);
                if (_voiceLangPanel != null && !_voiceLangPanel.activeSelf)
                    _voiceLangPanel.SetActive(true);
                SetVoiceLangStatus("Starting import: " + name);
                RaiseOverlays();
            }
        }
    }
}
