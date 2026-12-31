using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KuruPlayer
{
    /// <summary>
    /// SSH / SFTP windows: profile manager, profile editor (secrets go straight
    /// to the Android Keystore vault), per-profile command buttons, private key
    /// file picker, host-key trust prompt and command confirmation.
    ///
    /// Palette (console window uses the same set): neon magenta frame and
    /// buttons #FF007F, output cyan #05D9E8, active elements the timer orange,
    /// successful operations acid green #39FF14. Headings use Orbitron, code
    /// and output use Fira Code (dynamic TMP fonts bundled in Resources).
    /// </summary>
    public sealed partial class AppUI
    {
        // ---- SSH palette ----
        private static readonly Color SshMagenta = new Color(1f, 0f, 0.498f, 1f);          // #FF007F
        private static readonly Color SshMagentaSoft = new Color(1f, 0f, 0.498f, 0.42f);
        private static readonly Color SshButtonFill = new Color(0.58f, 0f, 0.29f, 0.97f);
        private static readonly Color SshCyan = new Color(0.0196f, 0.851f, 0.910f, 1f);   // #05D9E8
        private static readonly Color SshGreen = new Color(0.2235f, 1f, 0.0784f, 1f);     // #39FF14
        private static readonly Color SshError = new Color(1f, 0.38f, 0.48f, 1f);
        private static readonly Color SshRowActiveFill = new Color(0.44f, 0.22f, 0.04f, 0.98f);
        private static readonly Color SshRowActiveText = new Color(1f, 0.86f, 0.58f, 1f);
        private const string SshOrangeHex = "FFA32E";
        private const string SshGreenHex = "39FF14";
        private const string SshCyanHex = "05D9E8";
        private const string SshMagentaHex = "FF007F";

        private static TMP_FontAsset _sshCodeFont;
        private static TMP_FontAsset _sshTitleFont;
        private static bool _sshFontsTried;

        // ---- task results from worker threads ----
        private const string SshTaskTest = "test";
        private const string SshTaskFiles = "files";
        private const string SshTaskConsole = "console";
        private const string SshTaskExec = "exec";
        private const string SshTaskList = "list";

        private sealed class SshTask
        {
            public string Kind = "";
            public string ProfileId = "";
            public string Path = "";
            public string Command = "";
            public string Label = "";
            public bool Shutdown;
            public int Gen;
            public long ElapsedMs;
            public SshProfile Profile;
            public SshConnectReply Connect;
            public SshExecReply Exec;
            public SshListReply List;
            public SshStreamReply Stream;
            public string Error = "";
        }

        private readonly ConcurrentQueue<SshTask> _sshTaskResults = new ConcurrentQueue<SshTask>();
        private int _sshOpenGen;       // test / files / console-open generation
        private string _sshTestSource = "panel";   // panel | edit

        // ---- manager panel ----
        private GameObject _sshPanel;
        private TextMeshProUGUI _sshStatus;
        private GameObject _sshListRoot;
        private TextMeshProUGUI _sshPageLabel;
        private Button _sshPrevBtn;
        private Button _sshNextBtn;
        private const int SshRowsPerPage = 9;
        private string _sshSelectedId = "";
        private int _sshPage;

        // ---- editor panel ----
        private GameObject _sshEditPanel;
        private TextMeshProUGUI _sshEditTitle;
        private TextMeshProUGUI _sshEditStatus;
        private TextMeshProUGUI _sshEditNameLabel;
        private TextMeshProUGUI _sshEditHostLabel;
        private TextMeshProUGUI _sshEditPortLabel;
        private TextMeshProUGUI _sshEditUserLabel;
        private TextMeshProUGUI _sshEditAuthLabel;
        private TextMeshProUGUI _sshEditOsLabel;
        private TextMeshProUGUI _sshEditShellLabel;
        private TextMeshProUGUI _sshEditPasswordLabel;
        private TextMeshProUGUI _sshEditKeyLabel;
        private TextMeshProUGUI _sshEditPhraseLabel;
        private TextMeshProUGUI _sshEditFingerprint;
        private Button _sshEditPasswordBtn;
        private Button _sshEditKeyBtn;
        private Button _sshEditPhraseBtn;
        private Button _sshEditShellBtn;
        private Button _sshEditForgetBtn;
        private SshProfile _sshDraft;
        private bool _sshDraftNew;
        private string _sshDraftPassword;   // null = unchanged, "" = clear, else new value
        private string _sshDraftKey;
        private string _sshDraftPhrase;
        private string _sshDraftPublicKey;  // cached line from the last Generate key (informational)

        // ---- trust prompt ----
        private GameObject _sshTrustPanel;
        private TextMeshProUGUI _sshTrustTitle;
        private TextMeshProUGUI _sshTrustBody;
        private TextMeshProUGUI _sshTrustFp;
        private TextMeshProUGUI _sshTrustOldFp;
        private TextMeshProUGUI _sshTrustAcceptLabel;
        private string _sshTrustCont = "";
        private string _sshTrustProfileId = "";
        private string _sshTrustFpValue = "";
        private bool _sshTrustChanged;

        // ---- run confirmation ----
        private GameObject _sshConfirmPanel;
        private TextMeshProUGUI _sshConfirmHeader;
        private TextMeshProUGUI _sshConfirmCommand;
        private TextMeshProUGUI _sshConfirmNote;
        private Action _sshConfirmAction;

        // ---- buttons editor ----
        private GameObject _sshButtonsPanel;
        private TextMeshProUGUI _sshButtonsTitle;
        private TextMeshProUGUI _sshButtonsStatus;
        private GameObject _sshButtonsListRoot;
        private TextMeshProUGUI _sshButtonsPageLabel;
        private Button _sshButtonsPrevBtn;
        private Button _sshButtonsNextBtn;
        private string _sshButtonsProfileId = "";
        private int _sshButtonsPage;
        private int _sshButtonsSelected = -1;

        // ---- single button editor ----
        private GameObject _sshButtonEditPanel;
        private TextMeshProUGUI _sshButtonEditTitle;
        private TextMeshProUGUI _sshButtonEditStatus;
        private TextMeshProUGUI _sshButtonLabelLabel;
        private TextMeshProUGUI _sshButtonCommandLabel;
        private TextMeshProUGUI _sshButtonConfirmLabel;
        private SshButtonDef _sshButtonDraft;
        private bool _sshButtonDraftNew;
        private int _sshButtonDraftIndex = -1;
        private string _sshButtonDraftProfileId = "";

        // ---- local key file picker ----
        private const long SshKeyMaxBytes = 262144;
        private const int SshKeyRowsPerPage = 9;
        private GameObject _sshKeyPickerPanel;
        private TextMeshProUGUI _sshKeyPickerPath;
        private GameObject _sshKeyPickerListRoot;
        private TextMeshProUGUI _sshKeyPickerPageLabel;
        private string _sshKeyDir = "";
        private int _sshKeyPage;
        private readonly List<string> _sshKeyEntries = new List<string>();

        // ---- public key window + "save public key" targets (device / SMB) ----
        private const int SshPubRowsPerPage = 8;
        private GameObject _sshPubPanel;
        private TextMeshProUGUI _sshPubSubtitle;
        private TextMeshProUGUI _sshPubKeyText;
        private TextMeshProUGUI _sshPubStatus;
        private string _sshPubKeyValue = "";
        private string _sshPubFileName = "id_ed25519.pub";

        private GameObject _sshPubSavePanel;
        private TextMeshProUGUI _sshPubSaveStatus;
        private GameObject _sshPubSaveListRoot;

        private GameObject _sshPubLocalPanel;
        private TextMeshProUGUI _sshPubLocalPathLabel;
        private TextMeshProUGUI _sshPubLocalStatus;
        private GameObject _sshPubLocalListRoot;
        private TextMeshProUGUI _sshPubLocalPageLabel;
        private Button _sshPubLocalPrevBtn;
        private Button _sshPubLocalNextBtn;
        private string _sshPubLocalDir = "";
        private int _sshPubLocalPage;
        private readonly List<string> _sshPubLocalDirs = new List<string>();

        private GameObject _sshPubSmbPanel;
        private TextMeshProUGUI _sshPubSmbPathLabel;
        private TextMeshProUGUI _sshPubSmbStatus;
        private GameObject _sshPubSmbListRoot;
        private TextMeshProUGUI _sshPubSmbPageLabel;
        private Button _sshPubSmbPrevBtn;
        private Button _sshPubSmbNextBtn;
        private string _sshPubSmbPath = "";
        private int _sshPubSmbPage;
        private readonly List<string> _sshPubSmbDirs = new List<string>();

        // ============================================================ fonts + helpers

        private static void EnsureSshFonts()
        {
            if (_sshFontsTried) return;
            _sshFontsTried = true;
            try
            {
                var code = Resources.Load<Font>("FiraCode-Regular");
                if (code != null)
                {
                    _sshCodeFont = TMP_FontAsset.CreateFontAsset(code);
                    if (_sshCodeFont != null)
                    {
                        _sshCodeFont.name = "FiraCode-Regular (dynamic)";
                        if (TMP_Settings.defaultFontAsset != null)
                            _sshCodeFont.fallbackFontAssetTable = new List<TMP_FontAsset> { TMP_Settings.defaultFontAsset };
                    }
                }
                var title = Resources.Load<Font>("Orbitron-Bold");
                if (title != null)
                {
                    _sshTitleFont = TMP_FontAsset.CreateFontAsset(title);
                    if (_sshTitleFont != null)
                    {
                        _sshTitleFont.name = "Orbitron-Bold (dynamic)";
                        if (TMP_Settings.defaultFontAsset != null)
                            _sshTitleFont.fallbackFontAssetTable = new List<TMP_FontAsset> { TMP_Settings.defaultFontAsset };
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] SSH font setup failed: " + ex.Message);
            }
            Debug.Log("[KuruPlayer] SSH fonts: FiraCode=" + (_sshCodeFont != null) +
                      " Orbitron=" + (_sshTitleFont != null));
        }

        private static Color SshKindColor(string kind)
        {
            if (kind == "ok") return SshGreen;
            if (kind == "busy") return TimerAccent;
            if (kind == "error") return SshError;
            return TextDim;
        }

        private static void SetRim(Button button, Color color)
        {
            if (button == null) return;
            var rim = button.transform.Find("Rim");
            if (rim == null) return;
            var image = rim.GetComponent<Image>();
            if (image != null) image.color = color;
        }

        private static RectTransform SshMakePanel(RectTransform root, string name, float w, float h, out GameObject go)
        {
            var image = CreatePanel(root, name, (CanvasWidth - w) * 0.5f, (CanvasHeight - h) * 0.5f,
                w, h, PanelFill, 18f, true);
            var rim = image.transform.Find("Rim");
            if (rim != null)
            {
                var rimImage = rim.GetComponent<Image>();
                if (rimImage != null) rimImage.color = SshMagenta;
            }
            go = image.gameObject;
            return (RectTransform)image.transform;
        }

        private TextMeshProUGUI SshTitle(Transform panel, string name, string text, float x, float y, float w,
            float size = 24f, bool orange = false)
        {
            var t = CreateText(panel, name, text, size, TextAlignmentOptions.Left, orange ? TimerAccent : SshMagenta);
            if (_sshTitleFont != null) t.font = _sshTitleFont;
            t.overflowMode = TextOverflowModes.Ellipsis;
            PlaceTopLeft(t.rectTransform, x, y, w, size + 10f);
            return t;
        }

        private TextMeshProUGUI SshCodeText(Transform panel, string name, string text, float x, float y, float w,
            float h, float size, Color color, bool wrap = false)
        {
            var t = CreateText(panel, name, text, size, TextAlignmentOptions.TopLeft, color);
            if (_sshCodeFont != null) t.font = _sshCodeFont;
            t.overflowMode = TextOverflowModes.Overflow;
            if (wrap) t.textWrappingMode = TextWrappingModes.Normal;
            else t.textWrappingMode = TextWrappingModes.NoWrap;
            PlaceTopLeft(t.rectTransform, x, y, w, h);
            return t;
        }

        private Button SshBtn(Transform parent, string name, string text, float x, float y, float width,
            float height, Action onClick, bool primary = false, float fontSize = 14f)
        {
            var button = CreateButton(parent, name, text, x, y, width, height, onClick,
                primary ? SshRowActiveFill : SshButtonFill, fontSize);
            SetRim(button, primary ? TimerAccent : SshMagenta);
            var label = button.GetComponentInChildren<TextMeshProUGUI>();
            if (label != null)
            {
                if (_sshTitleFont != null) label.font = _sshTitleFont;
                label.color = primary ? SshRowActiveText : Color.white;
            }
            return button;
        }

        private Button SshFieldBtn(Transform parent, string name, float x, float y, float width, float height,
            Action onClick)
        {
            var button = CreateButton(parent, name, "", x, y, width, height, onClick, SshButtonFill, 14f);
            SetRim(button, SshMagenta);
            var label = button.GetComponentInChildren<TextMeshProUGUI>();
            if (label != null)
            {
                label.alignment = TextAlignmentOptions.Left;
                label.margin = new Vector4(12f, 0f, 10f, 0f);
                label.color = Color.white;
            }
            return button;
        }

        private Button SshSmallBtn(Transform parent, string name, string text, float x, float y, float width,
            float height, Action onClick, bool primary = false)
        {
            var button = CreateButton(parent, name, text, x, y, width, height, onClick,
                primary ? SshRowActiveFill : SshButtonFill, 12f);
            SetRim(button, primary ? TimerAccent : SshMagenta);
            var label = button.GetComponentInChildren<TextMeshProUGUI>();
            if (label != null)
            {
                if (_sshTitleFont != null) label.font = _sshTitleFont;
                label.color = primary ? SshRowActiveText : Color.white;
            }
            return button;
        }

        private Button SshRowBtn(Transform parent, string name, string text, float x, float y, float width,
            float height, Action onClick, bool selected, bool code = false, float fontSize = 15f)
        {
            var button = CreateButton(parent, name, text, x, y, width, height, onClick,
                selected ? SshRowActiveFill : RowFill, fontSize);
            SetRim(button, selected ? TimerAccent : SshMagentaSoft);
            var label = button.GetComponentInChildren<TextMeshProUGUI>();
            if (label != null)
            {
                label.alignment = TextAlignmentOptions.Left;
                label.margin = new Vector4(14f, 0f, 10f, 0f);
                if (code && _sshCodeFont != null) label.font = _sshCodeFont;
                label.color = selected ? SshRowActiveText : (code ? SshCyan : TextMain);
            }
            return button;
        }

        private static TextMeshProUGUI SshChildLabel(Button button)
        {
            return button != null ? button.GetComponentInChildren<TextMeshProUGUI>() : null;
        }

        private static string SshFirstLine(string text, int max = 120)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var s = text.Replace("\r", "").Trim();
            var nl = s.IndexOf('\n');
            if (nl >= 0) s = s.Substring(0, nl);
            if (s.Length > max) s = s.Substring(0, max - 1) + "\u2026";
            return s;
        }

        private static string SshShortFp(string fp)
        {
            if (string.IsNullOrEmpty(fp)) return "(none)";
            return fp;
        }

        // ============================================================ build panels

        private void BuildSshPanels(RectTransform root)
        {
            EnsureSshFonts();
            BuildSshManagerPanel(root);
            BuildSshEditPanel(root);
            BuildSshButtonsPanel(root);
            BuildSshButtonEditPanel(root);
            BuildSshKeyPickerPanel(root);
            BuildSshPubPanel(root);
            BuildSshPubSavePanel(root);
            BuildSshPubLocalPanel(root);
            BuildSshPubSmbPanel(root);
            BuildSshTrustPanel(root);
            BuildSshConfirmPanel(root);
            BuildSshConsolePanel(root);
            BuildSshHistoryPanel(root);
            BuildSshRunButtonsPanel(root);
        }

        private void BuildSshManagerPanel(RectTransform root)
        {
            const float w = 1000f, h = 660f;
            var panel = SshMakePanel(root, "SshPanel", w, h, out var go);
            _sshPanel = go;

            SshTitle(panel, "SshTitle", "SSH / SFTP", 24f, 12f, 380f, 26f);

            _sshPrevBtn = SshSmallBtn(panel, "SshPrev", "<", w - 250f, 14f, 40f, 30f, () => SshChangePage(-1));
            _sshPageLabel = CreateText(panel, "SshPage", "", 13f, TextAlignmentOptions.Center, TextDim);
            PlaceTopLeft(_sshPageLabel.rectTransform, w - 208f, 16f, 56f, 26f);
            _sshNextBtn = SshSmallBtn(panel, "SshNext", ">", w - 148f, 14f, 40f, 30f, () => SshChangePage(1));
            SshSmallBtn(panel, "SshClose", "Close", w - 98f, 14f, 74f, 30f, HideSshPanel);

            _sshStatus = CreateText(panel, "SshStatus", "", 14f, TextAlignmentOptions.Left, TextDim);
            _sshStatus.overflowMode = TextOverflowModes.Ellipsis;
            _sshStatus.textWrappingMode = TextWrappingModes.NoWrap;
            PlaceTopLeft(_sshStatus.rectTransform, 24f, 52f, w - 48f, 24f);

            var listRoot = new GameObject("SshListRoot", typeof(RectTransform));
            listRoot.transform.SetParent(panel, false);
            var listRect = (RectTransform)listRoot.transform;
            listRect.anchorMin = listRect.anchorMax = new Vector2(0f, 1f);
            listRect.pivot = new Vector2(0f, 1f);
            listRect.anchoredPosition = new Vector2(18f, -84f);
            listRect.sizeDelta = new Vector2(w - 36f, 486f);
            _sshListRoot = listRoot;

            const float by = h - 66f, bh = 46f;
            SshBtn(panel, "SshFiles", "Files", 24f, by, 140f, bh, OnSshFilesClicked);
            SshBtn(panel, "SshConsoleBtn", "Console", 172f, by, 140f, bh, OnSshConsoleClicked);
            SshBtn(panel, "SshButtonsBtn", "Buttons", 320f, by, 130f, bh, OnSshButtonsClicked);
            SshBtn(panel, "SshEditBtn", "Edit", 458f, by, 110f, bh, OnSshEditClicked);
            SshBtn(panel, "SshTestBtn", "Test", 576f, by, 110f, bh, OnSshTestClicked);
            SshBtn(panel, "SshDeleteBtn", "Delete", 694f, by, 110f, bh, OnSshDeleteClicked);
            SshBtn(panel, "SshAddBtn", "+ Add", 812f, by, 140f, bh, () => OpenSshEdit(null), true);

            _sshPanel.SetActive(false);
        }

        private void BuildSshEditPanel(RectTransform root)
        {
            const float w = 980f, h = 490f;
            var panel = SshMakePanel(root, "SshEditPanel", w, h, out var go);
            _sshEditPanel = go;

            _sshEditTitle = SshTitle(panel, "SshEditTitle", "SSH profile", 24f, 12f, 600f, 24f);

            var nameBtn = SshFieldBtn(panel, "SshEditName", 24f, 62f, 440f, 40f, () => EditSshField("Profile name", _sshDraft?.Name, v => { if (_sshDraft != null) { _sshDraft.Name = v; RefreshSshEditFields(); } }));
            _sshEditNameLabel = SshChildLabel(nameBtn);
            var hostBtn = SshFieldBtn(panel, "SshEditHost", 472f, 62f, 290f, 40f, () => EditSshField("SSH host (IP or name)", _sshDraft?.Host, v => { if (_sshDraft != null) { _sshDraft.Host = v.Trim(); RefreshSshEditFields(); } }));
            _sshEditHostLabel = SshChildLabel(hostBtn);
            var portBtn = SshFieldBtn(panel, "SshEditPort", 770f, 62f, 186f, 40f, () => EditSshField("SSH port (default 22)", _sshDraft != null ? _sshDraft.Port.ToString() : "22", v =>
            {
                if (_sshDraft == null) return;
                if (int.TryParse((v ?? "").Trim(), out var port) && port > 0 && port <= 65535) _sshDraft.Port = port;
                RefreshSshEditFields();
            }));
            _sshEditPortLabel = SshChildLabel(portBtn);

            var userBtn = SshFieldBtn(panel, "SshEditUser", 24f, 110f, 440f, 40f, () => EditSshField("SSH user", _sshDraft?.User, v => { if (_sshDraft != null) { _sshDraft.User = v.Trim(); RefreshSshEditFields(); } }));
            _sshEditUserLabel = SshChildLabel(userBtn);
            var authBtn = SshFieldBtn(panel, "SshEditAuth", 472f, 110f, 228f, 40f, ToggleSshAuth);
            _sshEditAuthLabel = SshChildLabel(authBtn);
            var osBtn = SshFieldBtn(panel, "SshEditOs", 708f, 110f, 248f, 40f, ToggleSshOs);
            _sshEditOsLabel = SshChildLabel(osBtn);

            _sshEditPasswordBtn = SshFieldBtn(panel, "SshEditPassword", 24f, 158f, 440f, 40f, EditSshPassword);
            _sshEditPasswordLabel = SshChildLabel(_sshEditPasswordBtn);
            SshBtn(panel, "SshEditPasswordClear", "Clear", 472f, 158f, 100f, 40f, () => { _sshDraftPassword = ""; RefreshSshEditFields(); }, false, 13f);
            _sshEditShellBtn = SshFieldBtn(panel, "SshEditShell", 590f, 158f, 366f, 40f, ToggleSshShell);
            _sshEditShellLabel = SshChildLabel(_sshEditShellBtn);

            _sshEditKeyBtn = SshFieldBtn(panel, "SshEditKey", 24f, 206f, 440f, 40f, ShowSshKeyPicker);
            _sshEditKeyLabel = SshChildLabel(_sshEditKeyBtn);
            SshBtn(panel, "SshEditKeyClear", "Clear", 472f, 206f, 100f, 40f, () => { _sshDraftKey = ""; RefreshSshEditFields(); }, false, 13f);
            _sshEditFingerprint = SshCodeText(panel, "SshEditFingerprint", "", 590f, 202f, 366f, 44f, 11.5f, SshCyan, true);
            _sshEditForgetBtn = SshSmallBtn(panel, "SshEditForgetKey", "Forget host key", 590f, 254f, 180f, 34f, ForgetSshHostKey);

            _sshEditPhraseBtn = SshFieldBtn(panel, "SshEditPhrase", 24f, 254f, 440f, 40f, EditSshPhrase);
            _sshEditPhraseLabel = SshChildLabel(_sshEditPhraseBtn);
            SshBtn(panel, "SshEditPhraseClear", "Clear", 472f, 254f, 100f, 40f, () => { _sshDraftPhrase = ""; RefreshSshEditFields(); }, false, 13f);

            // Key pair: create a new Ed25519 key on the headset and show/copy/save its public half.
            SshBtn(panel, "SshEditGenerateKey", "Generate key", 24f, 304f, 170f, 38f, OnSshGenerateKey, true, 13.5f);
            SshBtn(panel, "SshEditShowPub", "Public key...", 202f, 304f, 170f, 38f, OnSshShowPublicKey, false, 13.5f);

            _sshEditStatus = CreateText(panel, "SshEditStatus", "", 14f, TextAlignmentOptions.Left, TextDim);
            _sshEditStatus.overflowMode = TextOverflowModes.Ellipsis;
            _sshEditStatus.textWrappingMode = TextWrappingModes.NoWrap;
            PlaceTopLeft(_sshEditStatus.rectTransform, 24f, 350f, w - 48f, 24f);

            var note = CreateText(panel, "SshEditNote",
                "Secrets are stored in Android Keystore (AES-256-GCM), never in PlayerPrefs or logs. " +
                "Generate key makes an Ed25519 pair (encrypted with the passphrase above if one is set); the public key can be copied or saved to this device or an SMB share.",
                12.5f, TextAlignmentOptions.TopLeft, TextDim);
            note.textWrappingMode = TextWrappingModes.Normal;
            note.overflowMode = TextOverflowModes.Overflow;
            PlaceTopLeft(note.rectTransform, 24f, 376f, w - 48f, 44f);

            const float by = h - 62f;
            SshBtn(panel, "SshEditSave", "Save", 24f, by, 170f, 46f, OnSshEditSave, true);
            SshBtn(panel, "SshEditTest", "Save & test", 202f, by, 190f, 46f, OnSshEditTest);
            SshBtn(panel, "SshEditCancel", "Cancel", w - 194f, by, 170f, 46f, CloseSshEdit);

            _sshEditPanel.SetActive(false);
        }

        private void BuildSshButtonsPanel(RectTransform root)
        {
            const float w = 900f, h = 600f;
            var panel = SshMakePanel(root, "SshButtonsPanel", w, h, out var go);
            _sshButtonsPanel = go;

            _sshButtonsTitle = SshTitle(panel, "SshButtonsTitle", "Buttons", 24f, 12f, 520f, 24f);
            _sshButtonsPrevBtn = SshSmallBtn(panel, "SshButtonsPrev", "<", w - 250f, 14f, 40f, 30f, () => SshButtonsChangePage(-1));
            _sshButtonsPageLabel = CreateText(panel, "SshButtonsPage", "", 13f, TextAlignmentOptions.Center, TextDim);
            PlaceTopLeft(_sshButtonsPageLabel.rectTransform, w - 208f, 16f, 56f, 26f);
            _sshButtonsNextBtn = SshSmallBtn(panel, "SshButtonsNext", ">", w - 148f, 14f, 40f, 30f, () => SshButtonsChangePage(1));
            SshSmallBtn(panel, "SshButtonsClose", "Close", w - 98f, 14f, 74f, 30f, HideSshButtons);

            _sshButtonsStatus = CreateText(panel, "SshButtonsStatus", "", 13f, TextAlignmentOptions.Left, TextDim);
            _sshButtonsStatus.overflowMode = TextOverflowModes.Ellipsis;
            _sshButtonsStatus.textWrappingMode = TextWrappingModes.NoWrap;
            PlaceTopLeft(_sshButtonsStatus.rectTransform, 24f, 52f, w - 48f, 22f);

            var listRoot = new GameObject("SshButtonsListRoot", typeof(RectTransform));
            listRoot.transform.SetParent(panel, false);
            var listRect = (RectTransform)listRoot.transform;
            listRect.anchorMin = listRect.anchorMax = new Vector2(0f, 1f);
            listRect.pivot = new Vector2(0f, 1f);
            listRect.anchoredPosition = new Vector2(18f, -80f);
            listRect.sizeDelta = new Vector2(w - 36f, 444f);
            _sshButtonsListRoot = listRoot;

            const float by = h - 62f;
            SshBtn(panel, "SshButtonsAdd", "+ Add", 24f, by, 150f, 44f, OnSshButtonAdd, true);
            SshBtn(panel, "SshButtonsEdit", "Edit", 182f, by, 120f, 44f, OnSshButtonEdit);
            SshBtn(panel, "SshButtonsDelete", "Delete", 310f, by, 120f, 44f, OnSshButtonDelete);
            SshBtn(panel, "SshButtonsUp", "Up", 438f, by, 80f, 44f, () => MoveSshButton(-1));
            SshBtn(panel, "SshButtonsDown", "Down", 526f, by, 90f, 44f, () => MoveSshButton(1));

            _sshButtonsPanel.SetActive(false);
        }

        private void BuildSshButtonEditPanel(RectTransform root)
        {
            const float w = 760f, h = 480f;
            var panel = SshMakePanel(root, "SshButtonEditPanel", w, h, out var go);
            _sshButtonEditPanel = go;

            _sshButtonEditTitle = SshTitle(panel, "SshButtonEditTitle", "Button", 24f, 12f, 500f, 24f);
            SshSmallBtn(panel, "SshButtonEditClose", "Cancel", w - 114f, 12f, 90f, 32f, HideSshButtonEdit);

            var labelBtn = SshFieldBtn(panel, "SshButtonLabel", 24f, 64f, w - 48f, 42f, () => EditSshField("Button label (shown in the console)", _sshButtonDraft?.Label, v => { if (_sshButtonDraft != null) { _sshButtonDraft.Label = v; RefreshSshButtonEditFields(); } }));
            _sshButtonLabelLabel = SshChildLabel(labelBtn);
            var cmdBtn = SshFieldBtn(panel, "SshButtonCommand", 24f, 114f, w - 48f, 42f, () => EditSshField("Command to run over SSH", _sshButtonDraft?.Command, v => { if (_sshButtonDraft != null) { _sshButtonDraft.Command = v; RefreshSshButtonEditFields(); } }));
            _sshButtonCommandLabel = SshChildLabel(cmdBtn);
            _sshButtonConfirmLabel = SshChildLabel(SshFieldBtn(panel, "SshButtonConfirm", 24f, 164f, 360f, 42f, ToggleSshButtonConfirm));

            var note = CreateText(panel, "SshButtonTemplatesNote", "Templates for this profile's OS:", 13f, TextAlignmentOptions.Left, TextDim);
            PlaceTopLeft(note.rectTransform, 24f, 216f, w - 48f, 20f);

            // Template chips fill Label + Command with the current OS defaults.
            BuildSshTemplateChip(panel, 24f, 240f, w, 0);
            _sshButtonEditStatus = CreateText(panel, "SshButtonEditStatus", "", 13f, TextAlignmentOptions.Left, TextDim);
            _sshButtonEditStatus.overflowMode = TextOverflowModes.Ellipsis;
            PlaceTopLeft(_sshButtonEditStatus.rectTransform, 24f, h - 92f, w - 48f, 22f);

            SshBtn(panel, "SshButtonSave", "Save", 24f, h - 62f, 170f, 44f, OnSshButtonSave, true);
            SshBtn(panel, "SshButtonDelete", "Delete", 202f, h - 62f, 120f, 44f, OnSshButtonDeleteFromEdit);
            SshBtn(panel, "SshButtonCancel", "Cancel", w - 194f, h - 62f, 170f, 44f, HideSshButtonEdit);

            _sshButtonEditPanel.SetActive(false);
        }

        private Button BuildSshTemplateChip(Transform panel, float x, float y, float w, int index)
        {
            var templates = SshFs.TemplateButtons(_sshButtonDraftProfileId != "" ? SshFs.Find(_sshButtonDraftProfileId) : null);
            if (index >= templates.Count) return null;
            var tpl = templates[index];
            var b = SshBtn(panel, "SshButtonTpl" + index, tpl.Label, x + index * ((w - 48f + 8f) / 4f), y, (w - 48f - 24f) / 4f, 38f,
                () =>
                {
                    if (_sshButtonDraft == null) return;
                    _sshButtonDraft.Label = tpl.Label;
                    _sshButtonDraft.Command = tpl.Command;
                    _sshButtonDraft.Shutdown = tpl.Shutdown;
                    _sshButtonDraft.Confirm = true;
                    RefreshSshButtonEditFields();
                }, false, 12.5f);
            return b;
        }

        private void BuildSshKeyPickerPanel(RectTransform root)
        {
            const float w = 900f, h = 600f;
            var panel = SshMakePanel(root, "SshKeyPickerPanel", w, h, out var go);
            _sshKeyPickerPanel = go;

            SshTitle(panel, "SshKeyPickerTitle", "Pick private key file", 24f, 12f, 520f, 24f);
            SshSmallBtn(panel, "SshKeyPickerClose", "Close", w - 114f, 12f, 90f, 32f, HideSshKeyPicker);

            _sshKeyPickerPath = SshCodeText(panel, "SshKeyPickerPath", "", 24f, 52f, w - 48f, 22f, 13f, SshCyan);

            var listRoot = new GameObject("SshKeyPickerListRoot", typeof(RectTransform));
            listRoot.transform.SetParent(panel, false);
            var listRect = (RectTransform)listRoot.transform;
            listRect.anchorMin = listRect.anchorMax = new Vector2(0f, 1f);
            listRect.pivot = new Vector2(0f, 1f);
            listRect.anchoredPosition = new Vector2(18f, -84f);
            listRect.sizeDelta = new Vector2(w - 36f, 444f);
            _sshKeyPickerListRoot = listRoot;

            const float by = h - 62f, bh = 44f;
            SshBtn(panel, "SshKeyPickerUp", "Up", 24f, by, 100f, bh, SshKeyPickerUp);
            SshBtn(panel, "SshKeyPickerStorage", "Storage", 132f, by, 120f, bh, () => SshKeyPickerGo(SshSshStorageRoot()));
            SshBtn(panel, "SshKeyPickerPrev", "Prev", 260f, by, 80f, bh, () => SshKeyPickerChangePage(-1));
            _sshKeyPickerPageLabel = CreateText(panel, "SshKeyPickerPage", "", 13f, TextAlignmentOptions.Center, TextDim);
            PlaceTopLeft(_sshKeyPickerPageLabel.rectTransform, 340f, by + 10f, 80f, 24f);
            SshBtn(panel, "SshKeyPickerNext", "Next", 428f, by, 80f, bh, () => SshKeyPickerChangePage(1));
            SshBtn(panel, "SshKeyPickerGrant", "Allow files", w - 220f, by, 130f, bh, () => { RequestExternalUsbPermissions(); });

            _sshKeyPickerPanel.SetActive(false);
        }

        private void BuildSshTrustPanel(RectTransform root)
        {
            const float w = 860f, h = 430f;
            var panel = SshMakePanel(root, "SshTrustPanel", w, h, out var go);
            _sshTrustPanel = go;

            _sshTrustTitle = SshTitle(panel, "SshTrustTitle", "NEW HOST KEY", 24f, 12f, w - 48f, 26f);
            _sshTrustBody = CreateText(panel, "SshTrustBody", "", 15f, TextAlignmentOptions.TopLeft, TextMain);
            _sshTrustBody.textWrappingMode = TextWrappingModes.Normal;
            _sshTrustBody.overflowMode = TextOverflowModes.Overflow;
            PlaceTopLeft(_sshTrustBody.rectTransform, 24f, 58f, w - 48f, 112f);

            var fpCaption = CreateText(panel, "SshTrustFpCaption", "Host key fingerprint (SHA-256):", 13f, TextAlignmentOptions.Left, TextDim);
            PlaceTopLeft(fpCaption.rectTransform, 24f, 178f, w - 48f, 20f);
            var fpBg = CreateImage(panel, "SshTrustFpBg", PanelFillSoft, 24f, 202f, w - 48f, 54f);
            fpBg.raycastTarget = false;
            var fpRim = CreateImage(fpBg.transform, "Rim", SshMagenta, -1f, -1f, w - 46f, 56f);
            fpRim.raycastTarget = false;
            var fpRimSprite = OutlineSprite(10);
            fpRim.sprite = fpRimSprite;
            fpRim.type = Image.Type.Sliced;
            fpBg.sprite = RoundedSprite(9);
            fpBg.type = Image.Type.Sliced;
            _sshTrustFp = SshCodeText(panel, "SshTrustFp", "", 36f, 216f, w - 72f, 28f, 17f, SshCyan, false);
            _sshTrustFp.alignment = TextAlignmentOptions.Center;

            _sshTrustOldFp = SshCodeText(panel, "SshTrustOldFp", "", 24f, 266f, w - 48f, 24f, 14f, SshError, false);

            const float by = h - 66f;
            var accept = SshBtn(panel, "SshTrustAccept", "Trust & connect", 24f, by, 250f, 46f, OnSshTrustAccept, true);
            _sshTrustAcceptLabel = SshChildLabel(accept);
            SshBtn(panel, "SshTrustReject", "Reject", 284f, by, 160f, 46f, OnSshTrustReject);

            _sshTrustPanel.SetActive(false);
        }

        private void BuildSshConfirmPanel(RectTransform root)
        {
            const float w = 760f, h = 330f;
            var panel = SshMakePanel(root, "SshConfirmPanel", w, h, out var go);
            _sshConfirmPanel = go;

            SshTitle(panel, "SshConfirmTitle", "Confirm command", 24f, 12f, w - 48f, 24f);
            _sshConfirmHeader = CreateText(panel, "SshConfirmHeader", "", 15f, TextAlignmentOptions.TopLeft, TextMain);
            _sshConfirmHeader.textWrappingMode = TextWrappingModes.Normal;
            _sshConfirmHeader.overflowMode = TextOverflowModes.Overflow;
            PlaceTopLeft(_sshConfirmHeader.rectTransform, 24f, 56f, w - 48f, 48f);

            var cmdBg = CreateImage(panel, "SshConfirmCmdBg", PanelFillSoft, 24f, 112f, w - 48f, 96f);
            cmdBg.raycastTarget = false;
            cmdBg.sprite = RoundedSprite(10);
            cmdBg.type = Image.Type.Sliced;
            var cmdRim = CreateImage(cmdBg.transform, "Rim", SshMagenta, -1f, -1f, w - 46f, 98f);
            cmdRim.raycastTarget = false;
            cmdRim.sprite = OutlineSprite(11);
            cmdRim.type = Image.Type.Sliced;
            _sshConfirmCommand = SshCodeText(panel, "SshConfirmCommand", "", 38f, 124f, w - 76f, 72f, 16f, SshCyan, true);
            _sshConfirmCommand.alignment = TextAlignmentOptions.Left;

            _sshConfirmNote = CreateText(panel, "SshConfirmNote", "", 13f, TextAlignmentOptions.Left, TextDim);
            _sshConfirmNote.textWrappingMode = TextWrappingModes.Normal;
            _sshConfirmNote.overflowMode = TextOverflowModes.Overflow;
            PlaceTopLeft(_sshConfirmNote.rectTransform, 24f, 218f, w - 48f, 36f);

            const float by = h - 62f;
            SshBtn(panel, "SshConfirmRun", "Run", 24f, by, 180f, 46f, OnSshConfirmRun, true);
            SshBtn(panel, "SshConfirmCancel", "Cancel", w - 194f, by, 170f, 46f, HideSshConfirm);

            _sshConfirmPanel.SetActive(false);
        }

        // ============================================================ task plumbing

        private void StartSshTask(SshTask task, Action<SshTask> work)
        {
            var thread = new Thread(() =>
            {
                var started = Environment.TickCount;
                try { work(task); }
                catch (Exception ex) { task.Error = ex.Message; }
                task.ElapsedMs = Environment.TickCount - started;
                _sshTaskResults.Enqueue(task);
            })
            { IsBackground = true, Name = "KuruSsh-" + task.Kind };
            thread.Start();
        }

        private void TickSsh()
        {
            while (_sshTaskResults.TryDequeue(out var task))
                HandleSshTask(task);
            TickSshConsole();
        }

        private void HandleSshTask(SshTask task)
        {
            if (task == null) return;
            switch (task.Kind)
            {
                case SshTaskTest: HandleSshTestResult(task); break;
                case SshTaskFiles: HandleSshFilesResult(task); break;
                case SshTaskConsole: HandleSshConsoleResult(task); break;
                case SshTaskExec: HandleSshExecResult(task); break;
                case SshTaskList: HandleSshListResult(task); break;
            }
        }

        private bool SshShowTrustIfNeeded(SshTask task, string continuation)
        {
            var cr = task.Connect;
            if (cr == null || !cr.needTrust) return false;
            var p = SshFs.Find(task.ProfileId) ?? task.Profile;
            var changed = cr.changed;
            _sshTrustCont = continuation;
            _sshTrustProfileId = task.ProfileId;
            _sshTrustFpValue = cr.fingerprint ?? "";
            _sshTrustChanged = changed;
            _sshTrustTitle.text = changed ? "HOST KEY CHANGED" : "NEW HOST KEY";
            _sshTrustTitle.color = changed ? TimerAccent : SshMagenta;
            var host = p != null ? p.Host + ":" + p.Port : task.ProfileId;
            _sshTrustBody.text = changed
                ? "The host key of " + host + " differs from the trusted one. Connection was blocked before any password or key was sent. Only replace the key if you know the server was reinstalled or its keys were rotated."
                : "First connection to " + host + ". Compare this fingerprint with the server before trusting it. Nothing was sent to the server yet.";
            _sshTrustFp.text = _sshTrustFpValue.Length == 0 ? "(no fingerprint)" : _sshTrustFpValue;
            _sshTrustOldFp.gameObject.SetActive(changed);
            _sshTrustOldFp.text = changed ? "Old fingerprint: " + SshShortFp(cr.knownFingerprint) : "";
            if (_sshTrustAcceptLabel != null)
                _sshTrustAcceptLabel.text = changed ? "Replace key & connect" : "Trust & connect";
            HideProcessing();
            _sshTrustPanel.SetActive(true);
            RaiseOverlays();
            return true;
        }

        private void OnSshTrustAccept()
        {
            var p = SshFs.Find(_sshTrustProfileId);
            var cont = _sshTrustCont;
            var fp = _sshTrustFpValue;
            HideSshTrust();
            if (p == null) return;
            // Only an explicit tap stores the new fingerprint.
            p.KnownFingerprint = fp;
            SshFs.SaveProfiles();
            SshFs.Disconnect(p.Id);
            if (cont == "files") StartSshFilesOpen(p);
            else if (cont == "console") StartSshConsoleOpen(p);
            else StartSshTest(p, (_sshEditPanel != null && _sshEditPanel.activeSelf) ? "edit" : "panel");
        }

        private void OnSshTrustReject()
        {
            var p = SshFs.Find(_sshTrustProfileId);
            HideSshTrust();
            var cont = _sshTrustCont;
            var detail = _sshTrustChanged
                ? "Host key was changed. Connection rejected; update the profile or the server."
                : "Host key was not trusted. Connection cancelled.";
            if (cont == "console") SetSshConsoleStatus(detail, "error");
            else if (cont == "test" && _sshEditPanel != null && _sshEditPanel.activeSelf) SetSshEditStatus(detail, "error");
            else
            {
                if (_sshPanel == null || !_sshPanel.activeSelf) ShowSshPanel();
                SetSshStatus(detail, "error");
            }
            if (p != null) SshFs.Disconnect(p.Id);
        }

        private void HideSshTrust()
        {
            _sshTrustCont = "";
            if (_sshTrustPanel != null) _sshTrustPanel.SetActive(false);
        }

        // ============================================================ manager panel logic

        private void ShowSshPanel()
        {
            if (_sshPanel == null) return;
            SshFs.Prepare();
            var profiles = SshFs.Profiles;
            if (SshFs.Find(_sshSelectedId) == null)
            {
                _sshSelectedId = profiles.Count > 0 ? profiles[0].Id : "";
                _sshPage = 0;
            }
            SetSshStatus(profiles.Count == 0
                ? "No profiles yet. Press + Add to create an SSH profile."
                : "Select a profile, then Files (SFTP browser), Console, Buttons, Edit or Test.", "info");
            _sshPanel.SetActive(true);
            RebuildSshList();
            RaiseOverlays();
        }

        private void HideSshPanel()
        {
            if (_sshPanel != null) _sshPanel.SetActive(false);
        }

        private void SetSshStatus(string text, string kind)
        {
            if (_sshStatus == null) return;
            _sshStatus.text = text ?? "";
            _sshStatus.color = SshKindColor(kind);
        }

        private SshProfile SelectedSshProfile() => SshFs.Find(_sshSelectedId);

        private void SshChangePage(int delta)
        {
            var count = SshFs.Profiles.Count;
            var pages = Mathf.Max(1, Mathf.CeilToInt(count / (float)SshRowsPerPage));
            _sshPage = Mathf.Clamp(_sshPage + delta, 0, pages - 1);
            RebuildSshList();
        }

        private void RebuildSshList()
        {
            if (_sshListRoot == null) return;
            var root = _sshListRoot.transform;
            for (var i = root.childCount - 1; i >= 0; i--)
                Destroy(root.GetChild(i).gameObject);

            var profiles = SshFs.Profiles;
            var pages = Mathf.Max(1, Mathf.CeilToInt(profiles.Count / (float)SshRowsPerPage));
            _sshPage = Mathf.Clamp(_sshPage, 0, pages - 1);
            _sshPrevBtn.gameObject.SetActive(pages > 1);
            _sshNextBtn.gameObject.SetActive(pages > 1);
            _sshPageLabel.text = pages > 1 ? (_sshPage + 1) + "/" + pages : "";

            if (profiles.Count == 0)
            {
                var none = CreateText(root, "SshNone",
                    "No SSH profiles yet.\nPress  + Add  to create one: host, port, user, password or private key.\nSecrets are stored in Android Keystore, not in PlayerPrefs.",
                    17f, TextAlignmentOptions.Center, TextDim);
                none.textWrappingMode = TextWrappingModes.Normal;
                none.overflowMode = TextOverflowModes.Overflow;
                PlaceTopLeft(none.rectTransform, 0f, 150f, 964f, 90f);
                RaiseOverlays();
                return;
            }

            var start = _sshPage * SshRowsPerPage;
            for (var i = 0; i < SshRowsPerPage; i++)
            {
                var index = start + i;
                if (index >= profiles.Count) break;
                var p = profiles[index];
                var selected = string.Equals(p.Id, _sshSelectedId, StringComparison.Ordinal);
                var host = p.Host + (p.Port == 22 ? "" : ":" + p.Port);
                var auth = p.Auth == "key" ? "key" : "password";
                var info = SshFs.DisplayName(p) + "    " + p.User + "@" + host + "    [" + auth + "]    " +
                           (p.Buttons != null ? p.Buttons.Count : 0) + " btn";
                var captured = p;
                var row = SshRowBtn(root, "SshRow" + i, info, 0f, i * 54f, 964f, 48f, () =>
                {
                    _sshSelectedId = captured.Id;
                    RebuildSshList();
                    SetSshStatus(SshFs.DisplayName(captured) + " — " + captured.User + "@" + captured.Host + ":" + captured.Port +
                                " · host key: " + (string.IsNullOrEmpty(captured.KnownFingerprint) ? "not trusted yet" : "trusted") +
                                " · buttons: " + (captured.Buttons != null ? captured.Buttons.Count : 0), "info");
                }, selected);
            }
            RaiseOverlays();
        }

        private void OnSshFilesClicked()
        {
            var p = SelectedSshProfile();
            if (p == null) { SetSshStatus("Select a profile first", "error"); return; }
            StartSshFilesOpen(p);
        }

        private void OnSshConsoleClicked()
        {
            var p = SelectedSshProfile();
            if (p == null) { SetSshStatus("Select a profile first", "error"); return; }
            OpenSshConsole(p, true);
        }

        /// <summary>Directory → SSH console: opens the selected or most recent profile.</summary>
        private void OpenSshConsoleLast()
        {
            SshFs.Prepare();
            var p = SshFs.Find(_sshSelectedId) ?? SshFs.First;
            if (p == null)
            {
                ShowSshPanel();
                SetSshStatus("No SSH profiles yet. Press + Add to create one.", "info");
                return;
            }
            _sshSelectedId = p.Id;
            OpenSshConsole(p, true);
        }

        private void OnSshButtonsClicked()
        {
            var p = SelectedSshProfile();
            if (p == null) { SetSshStatus("Select a profile first", "error"); return; }
            ShowSshButtons(p);
        }

        private void OnSshEditClicked()
        {
            var p = SelectedSshProfile();
            if (p == null) { SetSshStatus("Select a profile first", "error"); return; }
            OpenSshEdit(p);
        }

        private void OnSshTestClicked()
        {
            var p = SelectedSshProfile();
            if (p == null) { SetSshStatus("Select a profile first", "error"); return; }
            StartSshTest(p, "panel");
        }

        private void OnSshDeleteClicked()
        {
            var p = SelectedSshProfile();
            if (p == null) { SetSshStatus("Select a profile first", "error"); return; }
            _sshConfirmAction = () =>
            {
                var name = SshFs.DisplayName(p);
                SshFs.RemoveProfile(p);
                if (_sshSelectedId == p.Id) _sshSelectedId = SshFs.Profiles.Count > 0 ? SshFs.Profiles[0].Id : "";
                RebuildSshList();
                SetSshStatus("Deleted " + name + " (profile, secrets and history)", "ok");
            };
            ShowSshConfirm("Delete SSH profile", SshFs.DisplayName(p) + "  (" + p.User + "@" + p.Host + ")",
                "The profile, its stored password / private key / history and its buttons will be removed.", "Delete", true);
        }

        // ============================================================ connect flows

        private void StartSshTest(SshProfile p, string source)
        {
            if (p == null) return;
            if (!SshFs.Supported) { SetSshStatus("SSH is supported on the Quest / Android only", "error"); return; }
            _sshTestSource = source;
            var gen = ++_sshOpenGen;
            var task = new SshTask { Kind = SshTaskTest, ProfileId = p.Id, Gen = gen, Profile = SshFs.Clone(p) };
            if (source == "panel") SetSshStatus("Testing " + p.User + "@" + p.Host + ":" + p.Port + "\u2026", "busy");
            else SetSshEditStatus("Testing " + p.User + "@" + p.Host + ":" + p.Port + "\u2026", "busy");
            StartSshTask(task, t => { t.Connect = SshFs.Connect(t.Profile, 4000); });
        }

        private void HandleSshTestResult(SshTask task)
        {
            if (task.Gen != _sshOpenGen) return;
            var cr = task.Connect;
            var editMode = _sshTestSource == "edit";
            if (cr != null && cr.needTrust)
            {
                SshShowTrustIfNeeded(task, "test");
                return;
            }
            var name = task.Profile != null ? SshFs.DisplayName(task.Profile) : "";
            if (cr != null && cr.ok)
            {
                var text = "Connection OK: " + name + " (" + task.ElapsedMs + " ms), home " + (cr.home ?? "/");
                if (editMode) SetSshEditStatus(text, "ok");
                else { SetSshStatus(text, "ok"); }
                SshFs.Disconnect(task.ProfileId);
            }
            else
            {
                var text = "Connection failed: " + (cr != null && !string.IsNullOrEmpty(cr.error) ? cr.error : "unknown error");
                if (editMode) SetSshEditStatus(text, "error");
                else SetSshStatus(text, "error");
            }
        }

        private void StartSshFilesOpen(SshProfile p)
        {
            if (p == null) return;
            if (!SshFs.Supported) { SetSshStatus("SSH is supported on the Quest / Android only", "error"); return; }
            var gen = ++_sshOpenGen;
            ShowProcessing("Connecting to " + p.Host + "\u2026");
            var task = new SshTask { Kind = SshTaskFiles, ProfileId = p.Id, Gen = gen, Profile = SshFs.Clone(p) };
            StartSshTask(task, t => { t.Connect = SshFs.Connect(t.Profile, 4000); });
        }

        private void HandleSshFilesResult(SshTask task)
        {
            if (task.Gen != _sshOpenGen) return;
            HideProcessing();
            var cr = task.Connect;
            if (cr != null && cr.needTrust)
            {
                SshShowTrustIfNeeded(task, "files");
                return;
            }
            if (cr == null || !cr.ok)
            {
                var msg = cr != null && !string.IsNullOrEmpty(cr.error) ? cr.error : (string.IsNullOrEmpty(task.Error) ? "Connection failed" : task.Error);
                ShowToast("SSH: " + SshFirstLine(msg), 4f);
                if (_sshPanel != null && !_sshPanel.activeSelf) ShowSshPanel();
                SetSshStatus("Connection failed: " + SshFirstLine(msg), "error");
                return;
            }
            var p = SshFs.Find(task.ProfileId);
            var home = SshFs.NormalizeRemote(string.IsNullOrEmpty(cr.home) ? "/" : cr.home);
            if (p != null)
            {
                p.Home = home;
                p.KnownFingerprint = string.IsNullOrEmpty(cr.fingerprint) ? p.KnownFingerprint : cr.fingerprint;
                SshFs.SaveProfiles();
            }
            HideSshPanel();
            HideSshEditPanel();
            HideSshKeyPicker();
            var target = SshFs.Build(task.ProfileId, home);
            NavigateSftp(target);
        }

        // ============================================================ editor panel logic

        private void OpenSshEdit(SshProfile existing)
        {
            _sshDraft = existing == null ? SshFs.NewProfile() : SshFs.Clone(existing);
            _sshDraftNew = existing == null;
            _sshDraftPassword = null;
            _sshDraftKey = null;
            _sshDraftPhrase = null;
            _sshDraftPublicKey = null;
            HideSshPubPanels();
            _sshEditTitle.text = _sshDraftNew ? "New SSH profile" : "Edit SSH profile";
            RefreshSshEditFields();
            SetSshEditStatus("", "info");
            HideSshPanel();
            _sshEditPanel.SetActive(true);
            RaiseOverlays();
            Debug.Log("[KuruPlayer] SSH edit open: " + (_sshDraftNew ? "new" : _sshDraft.Id));
        }

        private void HideSshEditPanel()
        {
            HideSshPubPanels();
            if (_sshEditPanel != null) _sshEditPanel.SetActive(false);
            _sshDraft = null;
            _sshDraftPassword = null;
            _sshDraftKey = null;
            _sshDraftPhrase = null;
            _sshDraftPublicKey = null;
        }

        private void CloseSshEdit()
        {
            HideSshEditPanel();
            ShowSshPanel();
        }

        private void SetSshEditStatus(string text, string kind)
        {
            if (_sshEditStatus == null) return;
            _sshEditStatus.text = text ?? "";
            _sshEditStatus.color = SshKindColor(kind);
        }

        private void EditSshField(string title, string initial, Action<string> onChanged)
        {
            ShowKeyboardField(title, initial ?? "", v => { onChanged(v ?? ""); });
        }

        private void RefreshSshEditFields()
        {
            var d = _sshDraft;
            if (d == null) return;
            if (_sshEditNameLabel != null) _sshEditNameLabel.text = "Name   " + (string.IsNullOrEmpty(d.Name) ? "(optional)" : d.Name);
            if (_sshEditHostLabel != null) _sshEditHostLabel.text = "Host   " + (string.IsNullOrEmpty(d.Host) ? "(IP or name)" : d.Host);
            if (_sshEditPortLabel != null) _sshEditPortLabel.text = "Port   " + d.Port;
            if (_sshEditUserLabel != null) _sshEditUserLabel.text = "User   " + (string.IsNullOrEmpty(d.User) ? "(login)" : d.User);
            if (_sshEditAuthLabel != null) _sshEditAuthLabel.text = "Auth   " + (d.Auth == "key" ? "Private key" : "Password");
            var linux = string.Equals(d.Os, "linux", StringComparison.OrdinalIgnoreCase);
            if (_sshEditOsLabel != null) _sshEditOsLabel.text = "OS   " + (linux ? "Linux" : "Windows 10/11");
            if (_sshEditShellLabel != null)
            {
                var shell = linux ? "posix (login shell)" : (d.Shell == "powershell" ? "powershell" : (d.Shell == "posix" ? "posix (default)" : "cmd"));
                _sshEditShellLabel.text = "Commands run in   " + shell;
                _sshEditShellBtn.interactable = !linux;
            }

            var pwState = _sshDraftPassword == null ? (d.HasPassword ? "\u2022\u2022\u2022\u2022\u2022\u2022\u2022\u2022  (saved)" : "(not set)") :
                (_sshDraftPassword.Length == 0 ? "(will be cleared on Save)" : "\u2022\u2022\u2022\u2022\u2022\u2022\u2022\u2022  (will be saved)");
            if (_sshEditPasswordLabel != null)
            {
                _sshEditPasswordLabel.text = "Password   " + pwState;
                _sshEditPasswordLabel.color = d.Auth == "password" ? Color.white : new Color(1f, 1f, 1f, 0.55f);
            }

            var keyState = _sshDraftKey == null ? (d.HasKey ? "saved in Keystore" : "(none)") :
                (_sshDraftKey.Length == 0 ? "(will be cleared on Save)" : "loaded, " + _sshDraftKey.Length + " chars (will be saved)");
            if (_sshEditKeyLabel != null)
            {
                _sshEditKeyLabel.text = "Private key   " + keyState + (_sshDraftKey == null && !d.HasKey ? "   \u2014 tap to pick a file" : "");
                _sshEditKeyLabel.color = d.Auth == "key" ? Color.white : new Color(1f, 1f, 1f, 0.55f);
            }

            var phState = _sshDraftPhrase == null ? (d.HasPassphrase ? "(saved)" : "(optional)") :
                (_sshDraftPhrase.Length == 0 ? "(will be cleared on Save)" : "\u2022\u2022\u2022\u2022\u2022\u2022\u2022\u2022  (will be saved)");
            if (_sshEditPhraseLabel != null) _sshEditPhraseLabel.text = "Key passphrase   " + phState;

            if (_sshEditFingerprint != null)
            {
                _sshEditFingerprint.text = string.IsNullOrEmpty(d.KnownFingerprint)
                    ? "Host key: not trusted yet\n(first connection will ask to verify the fingerprint)"
                    : "Host key (SHA-256):\n" + d.KnownFingerprint;
                _sshEditFingerprint.color = string.IsNullOrEmpty(d.KnownFingerprint) ? SshCyan : SshGreen;
            }
            if (_sshEditForgetBtn != null) _sshEditForgetBtn.interactable = !string.IsNullOrEmpty(d.KnownFingerprint);
        }

        private void ToggleSshAuth()
        {
            if (_sshDraft == null) return;
            _sshDraft.Auth = _sshDraft.Auth == "key" ? "password" : "key";
            RefreshSshEditFields();
        }

        private void ToggleSshOs()
        {
            if (_sshDraft == null) return;
            var linux = string.Equals(_sshDraft.Os, "linux", StringComparison.OrdinalIgnoreCase);
            _sshDraft.Os = linux ? "windows" : "linux";
            if (_sshDraft.Os == "linux") _sshDraft.Shell = "posix";
            else if (_sshDraft.Shell == "posix") _sshDraft.Shell = "cmd";
            SshSyncDefaultButtonOs(_sshDraft);
            RefreshSshEditFields();
        }

        /// <summary>Swaps the factory shutdown/reboot buttons when the profile OS changes.</summary>
        private static void SshSyncDefaultButtonOs(SshProfile p)
        {
            if (p == null || p.Buttons == null) return;
            var linux = string.Equals(p.Os, "linux", StringComparison.OrdinalIgnoreCase);
            foreach (var b in p.Buttons)
            {
                if (b == null) continue;
                var cmd = (b.Command ?? "").Trim();
                if (string.Equals(cmd, "shutdown /s /t 0", StringComparison.OrdinalIgnoreCase))
                {
                    if (linux) { b.Label = "Power off"; b.Command = "sudo -n systemctl poweroff"; b.Shutdown = true; }
                }
                else if (string.Equals(cmd, "sudo -n systemctl poweroff", StringComparison.OrdinalIgnoreCase))
                {
                    if (!linux) { b.Label = "Shutdown PC"; b.Command = "shutdown /s /t 0"; b.Shutdown = true; }
                }
                else if (string.Equals(cmd, "shutdown /r /t 0", StringComparison.OrdinalIgnoreCase))
                {
                    if (linux) { b.Label = "Reboot"; b.Command = "sudo -n systemctl reboot"; b.Shutdown = true; }
                }
                else if (string.Equals(cmd, "sudo -n systemctl reboot", StringComparison.OrdinalIgnoreCase))
                {
                    if (!linux) { b.Label = "Restart PC"; b.Command = "shutdown /r /t 0"; b.Shutdown = true; }
                }
            }
        }

        private void ToggleSshShell()
        {
            if (_sshDraft == null) return;
            if (string.Equals(_sshDraft.Os, "linux", StringComparison.OrdinalIgnoreCase)) return;
            _sshDraft.Shell = _sshDraft.Shell == "powershell" ? "cmd" : "powershell";
            RefreshSshEditFields();
        }

        private void EditSshPassword()
        {
            ShowKeyboardField("SSH password (stored in Android Keystore)", "", v =>
            {
                if (!string.IsNullOrEmpty(v)) _sshDraftPassword = v;
                RefreshSshEditFields();
            });
        }

        private void EditSshPhrase()
        {
            ShowKeyboardField("Key passphrase (optional, stored in Android Keystore)", "", v =>
            {
                if (!string.IsNullOrEmpty(v)) _sshDraftPhrase = v;
                RefreshSshEditFields();
            });
        }

        private void ForgetSshHostKey()
        {
            if (_sshDraft == null) return;
            _sshDraft.KnownFingerprint = "";
            RefreshSshEditFields();
            SetSshEditStatus("Host key will be forgotten on Save (next connection asks again).", "info");
        }

        private void OnSshEditSave()
        {
            if (!SshSaveDraft()) return;
            var name = SshFs.DisplayName(_sshDraft);
            HideSshEditPanel();
            if (_sshPanel != null) _sshPanel.SetActive(true);
            RebuildSshList();
            SetSshStatus("Saved " + name + " — secrets are in Android Keystore", "ok");
            RaiseOverlays();
        }

        private void OnSshEditTest()
        {
            if (!SshSaveDraft()) return;
            var saved = SshFs.Find(_sshDraft.Id);
            if (saved == null) return;
            StartSshTest(saved, "edit");
        }

        private bool SshSaveDraft()
        {
            var d = _sshDraft;
            if (d == null) return false;
            d.Name = (d.Name ?? "").Trim();
            d.Host = (d.Host ?? "").Trim();
            d.User = (d.User ?? "").Trim();
            if (d.Host.Length == 0) { SetSshEditStatus("Host is required", "error"); return false; }
            if (d.User.Length == 0) { SetSshEditStatus("User is required", "error"); return false; }
            if (d.Port <= 0 || d.Port > 65535) { SetSshEditStatus("Port must be 1..65535", "error"); return false; }
            if (d.Os == "linux") d.Shell = "posix";
            if (d.Auth == "key" && !d.HasKey && string.IsNullOrEmpty(_sshDraftKey))
            {
                SetSshEditStatus("Auth is set to private key, but no key is saved. Pick a key file or switch Auth to Password.", "error");
                return false;
            }
            // Store staged secrets first; refuse to save if the Keystore is unavailable.
            if (_sshDraftPassword != null)
            {
                if (!SshFs.StorePassword(d, _sshDraftPassword)) { SetSshEditStatus("Android Keystore is unavailable: password was not saved", "error"); return false; }
            }
            if (_sshDraftKey != null)
            {
                if (!SshFs.StorePrivateKey(d, _sshDraftKey)) { SetSshEditStatus("Android Keystore is unavailable: private key was not saved", "error"); return false; }
            }
            if (_sshDraftPhrase != null)
            {
                if (!SshFs.StorePassphrase(d, _sshDraftPhrase)) { SetSshEditStatus("Android Keystore is unavailable: passphrase was not saved", "error"); return false; }
            }
            _sshDraftPassword = null;
            _sshDraftKey = null;
            _sshDraftPhrase = null;
            SshFs.Disconnect(d.Id);
            if (_sshDraftNew)
            {
                SshFs.AddProfile(d);
                _sshDraftNew = false;
            }
            else
            {
                var stored = SshFs.Find(d.Id);
                if (stored != null)
                {
                    var index = SshFs.Profiles.IndexOf(stored);
                    if (index >= 0) SshFs.Profiles[index] = d;
                }
                else
                {
                    SshFs.AddProfile(d);
                }
                SshFs.SaveProfiles();
            }
            _sshSelectedId = d.Id;
            RefreshSshEditFields();
            Debug.Log("[KuruPlayer] SSH profile saved: " + d.Id + " host=" + d.Host + ":" + d.Port + " auth=" + d.Auth);
            return true;
        }

        // ============================================================ key file picker

        private static string SshSshStorageRoot()
        {
            var root = MediaLibrary.RootPath;
            return string.IsNullOrEmpty(root) ? "/storage/emulated/0" : root;
        }

        private void ShowSshKeyPicker()
        {
            if (_sshKeyPickerPanel == null) return;
            if (string.IsNullOrEmpty(_sshKeyDir) || !Directory.Exists(_sshKeyDir))
            {
                var root = SshSshStorageRoot();
                var download = Path.Combine(root, "Download");
                _sshKeyDir = Directory.Exists(download) ? download : root;
            }
            _sshKeyPage = 0;
            _sshKeyPickerPanel.SetActive(true);
            RebuildSshKeyPicker();
            RaiseOverlays();
        }

        private void HideSshKeyPicker()
        {
            if (_sshKeyPickerPanel != null) _sshKeyPickerPanel.SetActive(false);
        }

        private void SshKeyPickerGo(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            _sshKeyDir = dir;
            _sshKeyPage = 0;
            RebuildSshKeyPicker();
        }

        private void SshKeyPickerUp()
        {
            try
            {
                var parent = Directory.GetParent(_sshKeyDir);
                if (parent != null) SshKeyPickerGo(parent.FullName);
            }
            catch { }
        }

        private void SshKeyPickerChangePage(int delta)
        {
            var pages = Mathf.Max(1, Mathf.CeilToInt(_sshKeyEntries.Count / (float)SshKeyRowsPerPage));
            _sshKeyPage = Mathf.Clamp(_sshKeyPage + delta, 0, pages - 1);
            RebuildSshKeyPicker();
        }

        private void RebuildSshKeyPicker()
        {
            if (_sshKeyPickerListRoot == null) return;
            var root = _sshKeyPickerListRoot.transform;
            for (var i = root.childCount - 1; i >= 0; i--)
                Destroy(root.GetChild(i).gameObject);
            _sshKeyEntries.Clear();
            if (_sshKeyPickerPath != null) _sshKeyPickerPath.text = _sshKeyDir ?? "";

            string error = null;
            try
            {
                if (!Directory.Exists(_sshKeyDir)) Directory.CreateDirectory(_sshKeyDir);
                var dirs = new List<string>(Directory.GetDirectories(_sshKeyDir));
                var files = new List<string>(Directory.GetFiles(_sshKeyDir));
                dirs.Sort(StringComparer.OrdinalIgnoreCase);
                files.Sort(StringComparer.OrdinalIgnoreCase);
                _sshKeyEntries.AddRange(dirs);
                _sshKeyEntries.AddRange(files);
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            var pages = Mathf.Max(1, Mathf.CeilToInt(_sshKeyEntries.Count / (float)SshKeyRowsPerPage));
            _sshKeyPage = Mathf.Clamp(_sshKeyPage, 0, pages - 1);
            if (_sshKeyPickerPageLabel != null) _sshKeyPickerPageLabel.text = pages > 1 ? (_sshKeyPage + 1) + "/" + pages : "";

            if (error != null || _sshKeyEntries.Count == 0)
            {
                var msg = error != null
                    ? "Cannot read this folder (" + SshFirstLine(error) + ").\nGrant All files access with [Allow files] or put the key into Download and open it there."
                    : "Folder is empty. Put the key file (for example id_ed25519) into Download on the headset or pick another folder.";
                var none = CreateText(root, "SshKeyPickerNone", msg, 15f, TextAlignmentOptions.Center, error != null ? SshError : TextDim);
                none.textWrappingMode = TextWrappingModes.Normal;
                none.overflowMode = TextOverflowModes.Overflow;
                PlaceTopLeft(none.rectTransform, 0f, 120f, 864f, 90f);
                return;
            }

            var startIndex = _sshKeyPage * SshKeyRowsPerPage;
            for (var i = 0; i < SshKeyRowsPerPage; i++)
            {
                var index = startIndex + i;
                if (index >= _sshKeyEntries.Count) break;
                var full = _sshKeyEntries[index];
                var isDir = Directory.Exists(full);
                string label;
                if (isDir) label = "[DIR]   " + Path.GetFileName(full);
                else
                {
                    long size = 0;
                    try { size = new FileInfo(full).Length; } catch { }
                    label = Path.GetFileName(full) + "    " + size + " bytes";
                }
                var captured = full;
                SshRowBtn(root, "SshKeyRow" + i, label, 0f, i * 48f, 864f, 44f, () =>
                {
                    if (Directory.Exists(captured)) SshKeyPickerGo(captured);
                    else SshKeyPickerPickFile(captured);
                }, false, false, 15f);
            }
        }

        private void SshKeyPickerPickFile(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Length > SshKeyMaxBytes)
                {
                    HideSshKeyPicker();
                    SetSshEditStatus("Key file is too large (limit " + (SshKeyMaxBytes / 1024) + " KB)", "error");
                    return;
                }
                var text = File.ReadAllText(path);
                if (text.IndexOf("PRIVATE KEY", StringComparison.Ordinal) < 0)
                {
                    HideSshKeyPicker();
                    SetSshEditStatus("That file does not look like a private key (no PRIVATE KEY header): " + info.Name, "error");
                    return;
                }
                _sshDraftKey = text;
                _sshDraftPhrase = null;
                HideSshKeyPicker();
                RefreshSshEditFields();
                SetSshEditStatus("Private key loaded from " + info.Name + ". Press Save to store it in Android Keystore.", "ok");
            }
            catch (Exception ex)
            {
                HideSshKeyPicker();
                SetSshEditStatus("Cannot read key file: " + SshFirstLine(ex.Message), "error");
            }
        }

        // ============================================================ key generation + public key

        /// <summary>authorized_keys comment: the login name plus @kuruplayer, printable ASCII only.</summary>
        private static string SshKeyComment(SshProfile d)
        {
            var source = (d != null ? d.User : null) ?? "";
            var sb = new StringBuilder();
            foreach (var ch in source.Trim())
            {
                if (ch > 32 && ch < 127 && ch != '"' && ch != '\\') sb.Append(ch);
                if (sb.Length >= 24) break;
            }
            var u = sb.ToString();
            return u.Length == 0 ? "kuruplayer" : u + "@kuruplayer";
        }

        /// <summary>Passphrase the draft key is (or would be) encrypted with: staged, stored or none.</summary>
        private string SshDraftPassphrase(SshProfile d)
        {
            if (_sshDraftPhrase != null) return _sshDraftPhrase;
            if (d != null && d.HasPassphrase) return SshFs.ReadStoredSecret(d.Id, "phrase") ?? "";
            return "";
        }

        private void OnSshGenerateKey()
        {
            if (_sshDraft == null) return;
            var d = _sshDraft;
            var phrase = SshDraftPassphrase(d);
            var reply = SshFs.GenerateKey(phrase, SshKeyComment(d));
            if (reply == null || !reply.ok || string.IsNullOrEmpty(reply.privateKey))
            {
                var err = reply != null && !string.IsNullOrEmpty(reply.error) ? reply.error : "SSH bridge error";
                SetSshEditStatus("Key generation failed: " + SshFirstLine(err), "error");
                return;
            }
            // Staged like an imported key: the private key reaches Keystore only on Save.
            _sshDraftKey = reply.privateKey;
            _sshDraftPublicKey = reply.publicKey;
            RefreshSshEditFields();
            SetSshEditStatus("Generated " + reply.type + " key pair. Press Save to store the private key in Android Keystore.", "ok");
            Debug.Log("[KuruPlayer] SSH key pair generated: " + reply.type + (phrase.Length > 0 ? " (encrypted)" : ""));
            OpenSshPubPanel(reply.publicKey, reply.type, d);
        }

        private void OnSshShowPublicKey()
        {
            if (_sshDraft == null) return;
            var pk = ResolveDraftPublicKey(_sshDraft, out var error);
            if (pk == null)
            {
                SetSshEditStatus(error, "error");
                return;
            }
            OpenSshPubPanel(pk.publicKey, pk.type, _sshDraft);
        }

        /// <summary>Public key for the editor draft: staged key text when present, else the vault key.</summary>
        private SshKeyReply ResolveDraftPublicKey(SshProfile d, out string error)
        {
            error = "";
            var comment = SshKeyComment(d);
            if (_sshDraftKey != null)
            {
                if (_sshDraftKey.Length == 0)
                {
                    error = "No private key: press Generate key or pick a key file first.";
                    return null;
                }
                var phrase = _sshDraftPhrase != null
                    ? _sshDraftPhrase
                    : (d.HasPassphrase ? (SshFs.ReadStoredSecret(d.Id, "phrase") ?? "") : "");
                var staged = SshFs.PublicKeyOf(_sshDraftKey, phrase, comment);
                if (staged == null || !staged.ok || string.IsNullOrEmpty(staged.publicKey))
                {
                    error = "Public key: " + SshFirstLine(staged != null && !string.IsNullOrEmpty(staged.error) ? staged.error : "SSH bridge error");
                    return null;
                }
                return staged;
            }
            if (!d.HasKey)
            {
                error = "No private key yet: press Generate key or pick a key file first.";
                return null;
            }
            var stored = SshFs.ProfilePublicKey(d.Id, comment);
            if (stored == null || !stored.ok || string.IsNullOrEmpty(stored.publicKey))
            {
                error = "Public key: " + SshFirstLine(stored != null && !string.IsNullOrEmpty(stored.error) ? stored.error : "SSH bridge error");
                return null;
            }
            return stored;
        }

        // ---- public key window

        private void BuildSshPubPanel(RectTransform root)
        {
            const float w = 900f, h = 470f;
            var panel = SshMakePanel(root, "SshPubPanel", w, h, out var go);
            _sshPubPanel = go;

            SshTitle(panel, "SshPubTitle", "Public key", 24f, 12f, 420f, 26f);
            SshSmallBtn(panel, "SshPubClose", "Close", w - 114f, 12f, 90f, 32f, HideSshPubPanel);

            _sshPubSubtitle = CreateText(panel, "SshPubSubtitle", "", 14f, TextAlignmentOptions.Left, TextDim);
            _sshPubSubtitle.overflowMode = TextOverflowModes.Ellipsis;
            _sshPubSubtitle.textWrappingMode = TextWrappingModes.NoWrap;
            PlaceTopLeft(_sshPubSubtitle.rectTransform, 24f, 52f, w - 48f, 22f);

            var box = CreateImage(panel, "SshPubBox", PanelFillSoft, 24f, 84f, w - 48f, 112f);
            box.sprite = RoundedSprite(10);
            box.type = Image.Type.Sliced;
            var boxRim = CreateImage(box.transform, "Rim", SshMagenta, -1f, -1f, w - 46f, 114f);
            boxRim.sprite = OutlineSprite(11);
            boxRim.type = Image.Type.Sliced;

            _sshPubKeyText = CreateText(panel, "SshPubKeyText", "", 15f, TextAlignmentOptions.Left, SshCyan);
            if (_sshCodeFont != null) _sshPubKeyText.font = _sshCodeFont;
            _sshPubKeyText.textWrappingMode = TextWrappingModes.Normal;
            _sshPubKeyText.overflowMode = TextOverflowModes.Overflow;
            _sshPubKeyText.richText = false;
            PlaceTopLeft(_sshPubKeyText.rectTransform, 38f, 98f, w - 76f, 86f);

            var hint = CreateText(panel, "SshPubHint",
                "Add this line on the PC so it accepts the key:\n" +
                "Windows OpenSSH: C:\\Users\\<user>\\.ssh\\authorized_keys  (admin account: C:\\ProgramData\\ssh\\administrators_authorized_keys)\n" +
                "Linux: ~/.ssh/authorized_keys  (chmod 600).  The private key never leaves Android Keystore; only this public line is shared.",
                13f, TextAlignmentOptions.TopLeft, TextDim);
            hint.textWrappingMode = TextWrappingModes.Normal;
            hint.overflowMode = TextOverflowModes.Overflow;
            PlaceTopLeft(hint.rectTransform, 24f, 210f, w - 48f, 82f);

            _sshPubStatus = CreateText(panel, "SshPubStatus", "", 13.5f, TextAlignmentOptions.Left, TextDim);
            _sshPubStatus.overflowMode = TextOverflowModes.Ellipsis;
            _sshPubStatus.textWrappingMode = TextWrappingModes.NoWrap;
            PlaceTopLeft(_sshPubStatus.rectTransform, 24f, 304f, w - 48f, 24f);

            const float by = h - 64f, bh = 46f;
            SshBtn(panel, "SshPubCopy", "Copy", 24f, by, 170f, bh, OnSshPubCopy, true, 14f);
            SshBtn(panel, "SshPubSave", "Save...", 202f, by, 170f, bh, OnSshPubSave, true, 14f);
            SshBtn(panel, "SshPubBack", "Close", w - 194f, by, 170f, bh, HideSshPubPanel, false, 14f);

            _sshPubPanel.SetActive(false);
        }

        private void OpenSshPubPanel(string publicKey, string type, SshProfile d)
        {
            if (_sshPubPanel == null) return;
            _sshPubKeyValue = publicKey ?? "";
            _sshPubFileName = _sshPubKeyValue.StartsWith("ssh-rsa ", StringComparison.Ordinal) ? "id_rsa.pub"
                : (_sshPubKeyValue.StartsWith("ecdsa-", StringComparison.Ordinal) ? "id_ecdsa.pub" : "id_ed25519.pub");
            var typeLabel = string.IsNullOrEmpty(type) ? "SSH" : type;
            if (typeLabel == "ssh-ed25519") typeLabel = "Ed25519";
            else if (typeLabel == "ssh-rsa") typeLabel = "RSA";
            var who = d != null ? SshFs.DisplayName(d) : "";
            var host = d != null && !string.IsNullOrEmpty(d.Host) ? (d.User ?? "") + "@" + d.Host : "";
            _sshPubSubtitle.text = typeLabel + " public key" +
                                   (who.Length > 0 ? "   \u00b7   " + who : "") +
                                   (host.Length > 0 ? "   \u00b7   " + host : "");
            _sshPubKeyText.text = _sshPubKeyValue;
            SetSshPubStatus("", "info");
            _sshPubPanel.SetActive(true);
            RaiseOverlays();
        }

        private void HideSshPubPanel()
        {
            if (_sshPubPanel != null) _sshPubPanel.SetActive(false);
        }

        private void HideSshPubPanels()
        {
            HideSshPubPanel();
            HideSshPubSavePanel();
            HideSshPubLocalPanel();
            HideSshPubSmbPanel();
        }

        private void SetSshPubStatus(string text, string kind)
        {
            if (_sshPubStatus == null) return;
            _sshPubStatus.text = text ?? "";
            _sshPubStatus.color = SshKindColor(kind);
        }

        private void OnSshPubCopy()
        {
            if (string.IsNullOrEmpty(_sshPubKeyValue)) return;
            ClipboardBridge.SetText(_sshPubKeyValue);
            SetSshPubStatus("Copied to the clipboard. Paste it into authorized_keys on the PC.", "ok");
            ShowToast("Public key copied", 2f);
        }

        private void OnSshPubSave()
        {
            if (string.IsNullOrEmpty(_sshPubKeyValue))
            {
                SetSshPubStatus("Nothing to save: generate or load a key first.", "error");
                return;
            }
            ShowSshPubSavePanel();
        }

        // ---- save targets: this device or an SMB share

        private void BuildSshPubSavePanel(RectTransform root)
        {
            const float w = 780f, h = 470f;
            var panel = SshMakePanel(root, "SshPubSavePanel", w, h, out var go);
            _sshPubSavePanel = go;

            SshTitle(panel, "SshPubSaveTitle", "Save public key", 24f, 12f, 420f, 24f);
            SshSmallBtn(panel, "SshPubSaveClose", "Close", w - 114f, 12f, 90f, 32f, HideSshPubSavePanel);

            _sshPubSaveStatus = CreateText(panel, "SshPubSaveStatus", "", 13.5f, TextAlignmentOptions.Left, TextDim);
            _sshPubSaveStatus.textWrappingMode = TextWrappingModes.Normal;
            _sshPubSaveStatus.overflowMode = TextOverflowModes.Overflow;
            PlaceTopLeft(_sshPubSaveStatus.rectTransform, 24f, 52f, w - 48f, 40f);

            var listRoot = new GameObject("SshPubSaveListRoot", typeof(RectTransform));
            listRoot.transform.SetParent(panel, false);
            var listRect = (RectTransform)listRoot.transform;
            listRect.anchorMin = listRect.anchorMax = new Vector2(0f, 1f);
            listRect.pivot = new Vector2(0f, 1f);
            listRect.anchoredPosition = new Vector2(18f, -100f);
            listRect.sizeDelta = new Vector2(w - 36f, 304f);
            _sshPubSaveListRoot = listRoot;

            const float by = h - 60f;
            SshBtn(panel, "SshPubSaveBack", "Back", w - 150f, by, 126f, 44f, HideSshPubSavePanel, false, 14f);

            _sshPubSavePanel.SetActive(false);
        }

        private void ShowSshPubSavePanel()
        {
            if (_sshPubSavePanel == null) return;
            LoadSmbRecent();
            SetSshPubSaveStatus("Where should  " + _sshPubFileName + "  be saved?  Tap a location:", "info");
            RebuildSshPubSaveList();
            HideSshPubLocalPanel();
            HideSshPubSmbPanel();
            _sshPubSavePanel.SetActive(true);
            RaiseOverlays();
        }

        private void HideSshPubSavePanel()
        {
            if (_sshPubSavePanel != null) _sshPubSavePanel.SetActive(false);
        }

        private void SetSshPubSaveStatus(string text, string kind)
        {
            if (_sshPubSaveStatus == null) return;
            _sshPubSaveStatus.text = text ?? "";
            _sshPubSaveStatus.color = SshKindColor(kind);
        }

        private List<SmbRecentLocation> SshPubSmbTargets()
        {
            var list = new List<SmbRecentLocation>();
            try
            {
                foreach (var r in _smbRecent)
                {
                    if (r == null || !SmbFs.IsSmb(r.Address ?? "")) continue;
                    list.Add(r);
                }
            }
            catch { }
            // The SMB panel's current address also counts, even before it was used once.
            try
            {
                var addr = SmbFs.NormalizeDir(_smbAddress ?? "");
                var usable = SmbFs.TryParseHost(addr + "/", out _) || SmbFs.TryParse(addr, out _, out _, out _, out _);
                if (usable)
                {
                    var dup = false;
                    foreach (var r in list)
                    {
                        if (string.Equals(SmbFs.NormalizeDir(r.Address ?? ""), addr, StringComparison.OrdinalIgnoreCase))
                        { dup = true; break; }
                    }
                    if (!dup)
                        list.Add(new SmbRecentLocation { Address = addr, User = SmbFs.User ?? "", Password = SmbFs.Password ?? "", Domain = SmbFs.Domain ?? "" });
                }
            }
            catch { }
            return list;
        }

        private static string SshPubSmbLabel(SmbRecentLocation r)
        {
            var addr = SmbFs.NormalizeDir(r != null ? r.Address : "");
            var user = r != null ? (r.User ?? "").Trim() : "";
            return addr + (user.Length > 0 ? "    [" + user + "]" : "");
        }

        private void RebuildSshPubSaveList()
        {
            if (_sshPubSaveListRoot == null) return;
            var root = _sshPubSaveListRoot.transform;
            for (var i = root.childCount - 1; i >= 0; i--)
                Destroy(root.GetChild(i).gameObject);

            const float rowH = 46f, rowStep = 52f, rowW = 744f;
            var y = 0f;
            SshRowBtn(root, "SshPubTargetLocal", "This device    \u2014    folder on the headset (Download or another folder)",
                0f, y, rowW, rowH, OnSshPubLocalFromSave, false, false, 14.5f);
            y += rowStep;

            var targets = SshPubSmbTargets();
            for (var i = 0; i < targets.Count; i++)
            {
                var captured = targets[i];
                var label = "SMB    \u2014    " + SshPubSmbLabel(captured);
                SshRowBtn(root, "SshPubTargetSmb" + i, label, 0f, y, rowW, rowH, () => OpenSshPubSmb(captured), false, false, 14.5f);
                y += rowStep;
            }
            if (targets.Count == 0)
            {
                var none = CreateText(root, "SshPubSmbNone",
                    "No SMB locations yet. Connect once in Directory \u2192 SMB (the server is remembered here), then save the public key straight to the PC.",
                    13.5f, TextAlignmentOptions.TopLeft, TextDim);
                none.textWrappingMode = TextWrappingModes.Normal;
                none.overflowMode = TextOverflowModes.Overflow;
                PlaceTopLeft(none.rectTransform, 8f, y + 4f, rowW - 16f, 48f);
            }
            RaiseOverlays();
        }

        // ---- save to this device (local folder picker)

        private void BuildSshPubLocalPanel(RectTransform root)
        {
            const float w = 900f, h = 600f;
            var panel = SshMakePanel(root, "SshPubLocalPanel", w, h, out var go);
            _sshPubLocalPanel = go;

            SshTitle(panel, "SshPubLocalTitle", "Save to this device", 24f, 12f, 440f, 24f);
            _sshPubLocalPrevBtn = SshSmallBtn(panel, "SshPubLocalPrev", "<", w - 300f, 14f, 40f, 30f, () => SshPubLocalChangePage(-1));
            _sshPubLocalPageLabel = CreateText(panel, "SshPubLocalPage", "", 13f, TextAlignmentOptions.Center, TextDim);
            PlaceTopLeft(_sshPubLocalPageLabel.rectTransform, w - 256f, 16f, 52f, 26f);
            _sshPubLocalNextBtn = SshSmallBtn(panel, "SshPubLocalNext", ">", w - 196f, 14f, 40f, 30f, () => SshPubLocalChangePage(1));
            SshSmallBtn(panel, "SshPubLocalClose", "Close", w - 114f, 12f, 90f, 32f, HideSshPubLocalPanel);

            _sshPubLocalPathLabel = SshCodeText(panel, "SshPubLocalPath", "", 24f, 52f, w - 48f, 22f, 13f, SshCyan);
            _sshPubLocalStatus = CreateText(panel, "SshPubLocalStatus", "", 13f, TextAlignmentOptions.Left, TextDim);
            _sshPubLocalStatus.overflowMode = TextOverflowModes.Ellipsis;
            _sshPubLocalStatus.textWrappingMode = TextWrappingModes.NoWrap;
            PlaceTopLeft(_sshPubLocalStatus.rectTransform, 24f, 78f, w - 48f, 20f);

            var listRoot = new GameObject("SshPubLocalListRoot", typeof(RectTransform));
            listRoot.transform.SetParent(panel, false);
            var listRect = (RectTransform)listRoot.transform;
            listRect.anchorMin = listRect.anchorMax = new Vector2(0f, 1f);
            listRect.pivot = new Vector2(0f, 1f);
            listRect.anchoredPosition = new Vector2(18f, -104f);
            listRect.sizeDelta = new Vector2(w - 36f, 424f);
            _sshPubLocalListRoot = listRoot;

            const float by = h - 62f, bh = 44f;
            SshBtn(panel, "SshPubLocalSave", "Save here", 24f, by, 170f, bh, SshPubLocalSaveHere, true, 14f);
            SshBtn(panel, "SshPubLocalUp", "Up", 202f, by, 100f, bh, SshPubLocalUp, false, 14f);
            SshBtn(panel, "SshPubLocalStorage", "Storage", 310f, by, 120f, bh, () => SshPubLocalGo(SshSshStorageRoot()), false, 14f);
            SshBtn(panel, "SshPubLocalGrant", "Allow files", 438f, by, 130f, bh, () => { RequestExternalUsbPermissions(); }, false, 14f);

            _sshPubLocalPanel.SetActive(false);
        }

        private void OnSshPubLocalFromSave()
        {
            HideSshPubSavePanel();
            OpenSshPubLocal();
        }

        private void OpenSshPubLocal()
        {
            if (_sshPubLocalPanel == null) return;
            if (string.IsNullOrEmpty(_sshPubLocalDir) || !Directory.Exists(_sshPubLocalDir))
            {
                var root = SshSshStorageRoot();
                var download = Path.Combine(root, "Download");
                _sshPubLocalDir = Directory.Exists(download) ? download : root;
            }
            _sshPubLocalPage = 0;
            SetSshPubLocalStatus("Pick a folder, then press Save here.", "info");
            _sshPubLocalPanel.SetActive(true);
            RebuildSshPubLocalList();
            RaiseOverlays();
        }

        private void HideSshPubLocalPanel()
        {
            if (_sshPubLocalPanel != null) _sshPubLocalPanel.SetActive(false);
        }

        private void SetSshPubLocalStatus(string text, string kind)
        {
            if (_sshPubLocalStatus == null) return;
            _sshPubLocalStatus.text = text ?? "";
            _sshPubLocalStatus.color = SshKindColor(kind);
        }

        private void SshPubLocalGo(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            _sshPubLocalDir = dir;
            _sshPubLocalPage = 0;
            RebuildSshPubLocalList();
        }

        private void SshPubLocalUp()
        {
            try
            {
                var parent = Directory.GetParent(_sshPubLocalDir);
                if (parent != null) SshPubLocalGo(parent.FullName);
            }
            catch { }
        }

        private void SshPubLocalChangePage(int delta)
        {
            var pages = Mathf.Max(1, Mathf.CeilToInt(_sshPubLocalDirs.Count / (float)SshPubRowsPerPage));
            _sshPubLocalPage = Mathf.Clamp(_sshPubLocalPage + delta, 0, pages - 1);
            RebuildSshPubLocalList();
        }

        private void RebuildSshPubLocalList()
        {
            if (_sshPubLocalListRoot == null) return;
            var root = _sshPubLocalListRoot.transform;
            for (var i = root.childCount - 1; i >= 0; i--)
                Destroy(root.GetChild(i).gameObject);
            _sshPubLocalDirs.Clear();
            if (_sshPubLocalPathLabel != null) _sshPubLocalPathLabel.text = _sshPubLocalDir ?? "";

            string error = null;
            try
            {
                if (!Directory.Exists(_sshPubLocalDir)) Directory.CreateDirectory(_sshPubLocalDir);
                foreach (var d in Directory.GetDirectories(_sshPubLocalDir))
                    _sshPubLocalDirs.Add(d);
                _sshPubLocalDirs.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            var pages = Mathf.Max(1, Mathf.CeilToInt(_sshPubLocalDirs.Count / (float)SshPubRowsPerPage));
            _sshPubLocalPage = Mathf.Clamp(_sshPubLocalPage, 0, pages - 1);
            if (_sshPubLocalPageLabel != null) _sshPubLocalPageLabel.text = pages > 1 ? (_sshPubLocalPage + 1) + "/" + pages : "";
            if (_sshPubLocalPrevBtn != null) _sshPubLocalPrevBtn.gameObject.SetActive(pages > 1);
            if (_sshPubLocalNextBtn != null) _sshPubLocalNextBtn.gameObject.SetActive(pages > 1);

            if (error != null)
            {
                var msg = CreateText(root, "SshPubLocalErr",
                    "Cannot read this folder (" + SshFirstLine(error) + ").\nPress [Allow files] to grant All files access, or press [Storage] and choose another folder.",
                    15f, TextAlignmentOptions.Center, SshError);
                msg.textWrappingMode = TextWrappingModes.Normal;
                msg.overflowMode = TextOverflowModes.Overflow;
                PlaceTopLeft(msg.rectTransform, 0f, 110f, 864f, 80f);
                return;
            }

            if (_sshPubLocalDirs.Count == 0)
            {
                var none = CreateText(root, "SshPubLocalNone",
                    "No sub-folders here.\nPress [Save here] to save " + _sshPubFileName + " into this folder, or [Up] to pick another one.",
                    15f, TextAlignmentOptions.Center, TextDim);
                none.textWrappingMode = TextWrappingModes.Normal;
                none.overflowMode = TextOverflowModes.Overflow;
                PlaceTopLeft(none.rectTransform, 0f, 130f, 864f, 70f);
                return;
            }

            var start = _sshPubLocalPage * SshPubRowsPerPage;
            for (var i = 0; i < SshPubRowsPerPage; i++)
            {
                var index = start + i;
                if (index >= _sshPubLocalDirs.Count) break;
                var full = _sshPubLocalDirs[index];
                var captured = full;
                SshRowBtn(root, "SshPubLocalRow" + i, "[DIR]    " + Path.GetFileName(full), 0f, i * 52f, 864f, 46f,
                    () => SshPubLocalGo(captured), false, false, 15f);
            }
        }

        private void SshPubLocalSaveHere()
        {
            if (string.IsNullOrEmpty(_sshPubLocalDir)) return;
            try
            {
                var target = Path.Combine(_sshPubLocalDir, _sshPubFileName);
                File.WriteAllText(target, (_sshPubKeyValue ?? "") + "\n", new UTF8Encoding(false));
                Debug.Log("[KuruPlayer] SSH public key saved: " + target);
                SetSshPubStatus("Saved to " + target, "ok");
                SetSshPubLocalStatus("Saved to " + target, "ok");
                ShowToast("Public key saved: " + target, 3f);
                HideSshPubLocalPanel();
                RaiseOverlays();
            }
            catch (Exception ex)
            {
                var msg = SshFirstLine(ex.Message);
                SetSshPubLocalStatus("Save failed: " + msg + ". Press [Allow files] or pick another folder.", "error");
                ShowToast("Cannot save here: " + msg, 4f);
            }
        }

        // ---- save to SMB (folder browser on a remembered server)

        private void BuildSshPubSmbPanel(RectTransform root)
        {
            const float w = 900f, h = 600f;
            var panel = SshMakePanel(root, "SshPubSmbPanel", w, h, out var go);
            _sshPubSmbPanel = go;

            SshTitle(panel, "SshPubSmbTitle", "Save to SMB", 24f, 12f, 440f, 24f);
            _sshPubSmbPrevBtn = SshSmallBtn(panel, "SshPubSmbPrev", "<", w - 300f, 14f, 40f, 30f, () => SshPubSmbChangePage(-1));
            _sshPubSmbPageLabel = CreateText(panel, "SshPubSmbPage", "", 13f, TextAlignmentOptions.Center, TextDim);
            PlaceTopLeft(_sshPubSmbPageLabel.rectTransform, w - 256f, 16f, 52f, 26f);
            _sshPubSmbNextBtn = SshSmallBtn(panel, "SshPubSmbNext", ">", w - 196f, 14f, 40f, 30f, () => SshPubSmbChangePage(1));
            SshSmallBtn(panel, "SshPubSmbClose", "Close", w - 114f, 12f, 90f, 32f, HideSshPubSmbPanel);

            _sshPubSmbPathLabel = SshCodeText(panel, "SshPubSmbPath", "", 24f, 52f, w - 48f, 22f, 13f, SshCyan);
            _sshPubSmbStatus = CreateText(panel, "SshPubSmbStatus", "", 13f, TextAlignmentOptions.Left, TextDim);
            _sshPubSmbStatus.overflowMode = TextOverflowModes.Ellipsis;
            _sshPubSmbStatus.textWrappingMode = TextWrappingModes.NoWrap;
            PlaceTopLeft(_sshPubSmbStatus.rectTransform, 24f, 78f, w - 48f, 20f);

            var listRoot = new GameObject("SshPubSmbListRoot", typeof(RectTransform));
            listRoot.transform.SetParent(panel, false);
            var listRect = (RectTransform)listRoot.transform;
            listRect.anchorMin = listRect.anchorMax = new Vector2(0f, 1f);
            listRect.pivot = new Vector2(0f, 1f);
            listRect.anchoredPosition = new Vector2(18f, -104f);
            listRect.sizeDelta = new Vector2(w - 36f, 424f);
            _sshPubSmbListRoot = listRoot;

            const float by = h - 62f, bh = 44f;
            SshBtn(panel, "SshPubSmbSave", "Save here", 24f, by, 170f, bh, SshPubSmbSaveHere, true, 14f);
            SshBtn(panel, "SshPubSmbUp", "Up", 202f, by, 100f, bh, SshPubSmbUp, false, 14f);
            SshBtn(panel, "SshPubSmbRoot", "Shares", 310f, by, 110f, bh, SshPubSmbGoShares, false, 14f);

            _sshPubSmbPanel.SetActive(false);
        }

        private void SetSshPubSmbStatus(string text, string kind)
        {
            if (_sshPubSmbStatus == null) return;
            _sshPubSmbStatus.text = text ?? "";
            _sshPubSmbStatus.color = SshKindColor(kind);
        }

        private void OpenSshPubSmb(SmbRecentLocation recent)
        {
            if (recent == null || _sshPubSmbPanel == null) return;
            if (!SmbFs.Supported)
            {
                SetSshPubSaveStatus("SMB is supported on Android only.", "error");
                return;
            }
            SmbFs.User = recent.User ?? "";
            SmbFs.Password = recent.Password ?? "";
            SmbFs.Domain = recent.Domain ?? "";
            try { SmbFs.Prepare(); } catch { }
            // Remember the chosen login for the SMB panel too, like picking a recent there.
            _smbAddress = SmbFs.NormalizeDir(recent.Address ?? "");
            _sshPubSmbPath = SmbFs.NormalizeDir(_smbAddress);
            _sshPubSmbPage = 0;
            HideSshPubSavePanel();
            SetSshPubSmbStatus("Pick a folder on the server, then press Save here.", "info");
            _sshPubSmbPanel.SetActive(true);
            RebuildSshPubSmbList();
            RaiseOverlays();
        }

        private void HideSshPubSmbPanel()
        {
            if (_sshPubSmbPanel != null) _sshPubSmbPanel.SetActive(false);
        }

        private void SshPubSmbGo(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            _sshPubSmbPath = SmbFs.NormalizeDir(dir);
            _sshPubSmbPage = 0;
            RebuildSshPubSmbList();
        }

        private void SshPubSmbGoShares()
        {
            // smb://host/ - the virtual host root that lists shares.
            try
            {
                if (SmbFs.TryParse(_sshPubSmbPath, out var server, out _, out _, out _) && !string.IsNullOrEmpty(server))
                    SshPubSmbGo(SmbFs.BuildHostRoot(server));
                else if (SmbFs.TryParseHost(_sshPubSmbPath + "/", out var host))
                    SshPubSmbGo(SmbFs.BuildHostRoot(host));
            }
            catch { }
        }

        private void SshPubSmbUp()
        {
            if (string.IsNullOrEmpty(_sshPubSmbPath)) return;
            if (SmbFs.IsHostRoot(_sshPubSmbPath)) return;
            var parent = SmbFs.ParentOf(_sshPubSmbPath);
            if (string.IsNullOrEmpty(parent)) return;
            parent = SmbFs.NormalizeDir(parent);
            if (string.Equals(parent, SmbFs.NormalizeDir(_sshPubSmbPath), StringComparison.OrdinalIgnoreCase)) return;
            SshPubSmbGo(parent);
        }

        private void SshPubSmbChangePage(int delta)
        {
            var pages = Mathf.Max(1, Mathf.CeilToInt(_sshPubSmbDirs.Count / (float)SshPubRowsPerPage));
            _sshPubSmbPage = Mathf.Clamp(_sshPubSmbPage + delta, 0, pages - 1);
            RebuildSshPubSmbList();
        }

        private void RebuildSshPubSmbList()
        {
            if (_sshPubSmbListRoot == null) return;
            var root = _sshPubSmbListRoot.transform;
            for (var i = root.childCount - 1; i >= 0; i--)
                Destroy(root.GetChild(i).gameObject);
            _sshPubSmbDirs.Clear();
            if (_sshPubSmbPathLabel != null) _sshPubSmbPathLabel.text = _sshPubSmbPath ?? "";
            SetSshPubSmbStatus("Reading folder\u2026", "busy");

            string error = null;
            try
            {
                var dirs = SmbFs.ListDirectories(_sshPubSmbPath);
                if (dirs != null) _sshPubSmbDirs.AddRange(dirs);
                if (_sshPubSmbDirs.Count == 0 && !string.IsNullOrEmpty(SmbFs.LastError))
                    error = SmbFs.LastError;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            var pages = Mathf.Max(1, Mathf.CeilToInt(_sshPubSmbDirs.Count / (float)SshPubRowsPerPage));
            _sshPubSmbPage = Mathf.Clamp(_sshPubSmbPage, 0, pages - 1);
            if (_sshPubSmbPageLabel != null) _sshPubSmbPageLabel.text = pages > 1 ? (_sshPubSmbPage + 1) + "/" + pages : "";
            if (_sshPubSmbPrevBtn != null) _sshPubSmbPrevBtn.gameObject.SetActive(pages > 1);
            if (_sshPubSmbNextBtn != null) _sshPubSmbNextBtn.gameObject.SetActive(pages > 1);

            if (error != null)
            {
                SetSshPubSmbStatus("Cannot list this folder: " + SshFirstLine(error), "error");
                var msg = CreateText(root, "SshPubSmbErr",
                    "Cannot read this SMB location:\n" + SshFirstLine(error, 160) +
                    (SmbFs.IsHostRoot(_sshPubSmbPath) ? "" : "\nPress [Shares] to open a share, or [Up] to go back."),
                    14.5f, TextAlignmentOptions.Center, SshError);
                msg.textWrappingMode = TextWrappingModes.Normal;
                msg.overflowMode = TextOverflowModes.Overflow;
                PlaceTopLeft(msg.rectTransform, 0f, 100f, 864f, 100f);
                return;
            }

            if (_sshPubSmbDirs.Count == 0)
            {
                SetSshPubSmbStatus(SmbFs.IsHostRoot(_sshPubSmbPath)
                    ? "No shared folders found on " + _sshPubSmbPath
                    : "Folder is empty. Press [Save here] to save " + _sshPubFileName + " here.", SmbFs.IsHostRoot(_sshPubSmbPath) ? "error" : "ok");
                var none = CreateText(root, "SshPubSmbNone",
                    SmbFs.IsHostRoot(_sshPubSmbPath)
                        ? "No shared folders found on this server (" + _sshPubSmbPath + ").\nCheck that File and printer sharing is enabled and the login has access."
                        : "No sub-folders here.\nPress [Save here] to upload " + _sshPubFileName + " into this folder, or [Up] to pick another one.",
                    15f, TextAlignmentOptions.Center, TextDim);
                none.textWrappingMode = TextWrappingModes.Normal;
                none.overflowMode = TextOverflowModes.Overflow;
                PlaceTopLeft(none.rectTransform, 0f, 120f, 864f, 80f);
                return;
            }

            SetSshPubSmbStatus(_sshPubSmbDirs.Count + " folder(s) \u2014 pick one or press Save here.", "info");
            var start = _sshPubSmbPage * SshPubRowsPerPage;
            for (var i = 0; i < SshPubRowsPerPage; i++)
            {
                var index = start + i;
                if (index >= _sshPubSmbDirs.Count) break;
                var full = _sshPubSmbDirs[index];
                var captured = full;
                SshRowBtn(root, "SshPubSmbRow" + i, "[DIR]    " + FileOps.NameOf(full), 0f, i * 52f, 864f, 46f,
                    () => SshPubSmbGo(captured), false, false, 15f);
            }
        }

        private string SshPubTempFile()
        {
            var dir = Path.Combine(Application.temporaryCachePath, "sshpub");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, _sshPubFileName);
            File.WriteAllText(path, (_sshPubKeyValue ?? "") + "\n", new UTF8Encoding(false));
            return path;
        }

        private void SshPubSmbSaveHere()
        {
            if (string.IsNullOrEmpty(_sshPubSmbPath)) return;
            if (SmbFs.IsHostRoot(_sshPubSmbPath))
            {
                SetSshPubSmbStatus("Open a share first (tap a share in the list), then press Save here.", "error");
                return;
            }
            if (!SmbFs.TryParse(_sshPubSmbPath, out _, out _, out _, out _))
            {
                SetSshPubSmbStatus("Choose a shared folder first, then press Save here.", "error");
                return;
            }
            var target = FileOps.Combine(_sshPubSmbPath, _sshPubFileName);
            try
            {
                var tmp = SshPubTempFile();
                SmbFs.UploadFromLocal(tmp, target);
                Debug.Log("[KuruPlayer] SSH public key uploaded to SMB: " + target);
                SetSshPubSmbStatus("Saved: " + target, "ok");
                SetSshPubStatus("Saved to " + target, "ok");
                ShowToast("Public key saved to SMB", 2.5f);
                try { File.Delete(tmp); } catch { }
            }
            catch (Exception ex)
            {
                var msg = SshFirstLine(ex.Message);
                SetSshPubSmbStatus("Upload failed: " + msg, "error");
                ShowToast("SMB upload failed: " + msg, 3.5f);
            }
        }

        // ============================================================ buttons editor

        private void ShowSshButtons(SshProfile p)
        {
            if (p == null || _sshButtonsPanel == null) return;
            _sshButtonsProfileId = p.Id;
            _sshButtonsPage = 0;
            _sshButtonsSelected = -1;
            _sshButtonsTitle.text = "Buttons \u2014 " + Truncate(SshFs.DisplayName(p), 28);
            SetSshButtonsStatus("Tap a button to select it. + Add creates one; Edit changes label or command.", "info");
            HideSshPanel();
            _sshButtonsPanel.SetActive(true);
            RebuildSshButtonsList();
            RaiseOverlays();
        }

        private void HideSshButtons()
        {
            if (_sshButtonsPanel != null) _sshButtonsPanel.SetActive(false);
            _sshButtonsProfileId = "";
            if (_sshPanel != null && !_sshPanel.activeSelf) ShowSshPanel();
        }

        private void SetSshButtonsStatus(string text, string kind)
        {
            if (_sshButtonsStatus == null) return;
            _sshButtonsStatus.text = text ?? "";
            _sshButtonsStatus.color = SshKindColor(kind);
        }

        private void SshButtonsChangePage(int delta)
        {
            _sshButtonsPage = Mathf.Max(0, _sshButtonsPage + delta);
            RebuildSshButtonsList();
        }

        private void RebuildSshButtonsList()
        {
            if (_sshButtonsListRoot == null) return;
            var root = _sshButtonsListRoot.transform;
            for (var i = root.childCount - 1; i >= 0; i--)
                Destroy(root.GetChild(i).gameObject);
            var p = SshFs.Find(_sshButtonsProfileId);
            var buttons = p != null ? p.Buttons : null;
            var count = buttons != null ? buttons.Count : 0;
            const int perPage = 9;
            var pages = Mathf.Max(1, Mathf.CeilToInt(count / (float)perPage));
            _sshButtonsPage = Mathf.Clamp(_sshButtonsPage, 0, pages - 1);
            if (_sshButtonsPageLabel != null) _sshButtonsPageLabel.text = pages > 1 ? (_sshButtonsPage + 1) + "/" + pages : "";
            if (_sshButtonsPrevBtn != null) _sshButtonsPrevBtn.gameObject.SetActive(pages > 1);
            if (_sshButtonsNextBtn != null) _sshButtonsNextBtn.gameObject.SetActive(pages > 1);
            _sshButtonsSelected = Mathf.Clamp(_sshButtonsSelected, -1, count - 1);

            if (count == 0)
            {
                var none = CreateText(root, "SshButtonsNone",
                    "No buttons yet.\nPress + Add: for Windows a [Shutdown PC] button (shutdown /s /t 0) is suggested by templates.",
                    16f, TextAlignmentOptions.Center, TextDim);
                none.textWrappingMode = TextWrappingModes.Normal;
                none.overflowMode = TextOverflowModes.Overflow;
                PlaceTopLeft(none.rectTransform, 0f, 140f, 864f, 80f);
                RaiseOverlays();
                return;
            }

            var start = _sshButtonsPage * perPage;
            for (var i = 0; i < perPage; i++)
            {
                var index = start + i;
                if (index >= count) break;
                var b = buttons[index];
                var label = (string.IsNullOrWhiteSpace(b.Label) ? "(no label)" : b.Label) + "    \u2192    " + Truncate(b.Command ?? "", 64);
                var capturedIndex = index;
                SshRowBtn(root, "SshButtonRow" + i, label, 0f, i * 48f, 864f, 44f, () =>
                {
                    _sshButtonsSelected = capturedIndex;
                    RebuildSshButtonsList();
                }, index == _sshButtonsSelected, false, 14.5f);
            }
            RaiseOverlays();
        }

        private void OnSshButtonAdd()
        {
            var p = SshFs.Find(_sshButtonsProfileId);
            if (p == null) return;
            if (p.Buttons != null && p.Buttons.Count >= SshFs.MaxButtons)
            {
                SetSshButtonsStatus("Limit reached: " + SshFs.MaxButtons + " buttons per profile", "error");
                return;
            }
            OpenSshButtonEdit(p, null, -1);
        }

        private void OnSshButtonEdit()
        {
            var p = SshFs.Find(_sshButtonsProfileId);
            if (p == null || p.Buttons == null || _sshButtonsSelected < 0 || _sshButtonsSelected >= p.Buttons.Count)
            {
                SetSshButtonsStatus("Select a button first", "error");
                return;
            }
            OpenSshButtonEdit(p, p.Buttons[_sshButtonsSelected], _sshButtonsSelected);
        }

        private void OnSshButtonDelete()
        {
            var p = SshFs.Find(_sshButtonsProfileId);
            if (p == null || p.Buttons == null || _sshButtonsSelected < 0 || _sshButtonsSelected >= p.Buttons.Count)
            {
                SetSshButtonsStatus("Select a button first", "error");
                return;
            }
            var removed = p.Buttons[_sshButtonsSelected];
            p.Buttons.RemoveAt(_sshButtonsSelected);
            _sshButtonsSelected = Mathf.Clamp(_sshButtonsSelected, -1, p.Buttons.Count - 1);
            SshFs.SaveProfiles();
            RebuildSshButtonsList();
            SetSshButtonsStatus("Deleted button " + (string.IsNullOrEmpty(removed.Label) ? "(no label)" : removed.Label), "ok");
        }

        private void MoveSshButton(int delta)
        {
            var p = SshFs.Find(_sshButtonsProfileId);
            if (p == null || p.Buttons == null || _sshButtonsSelected < 0 || _sshButtonsSelected >= p.Buttons.Count) return;
            var target = _sshButtonsSelected + delta;
            if (target < 0 || target >= p.Buttons.Count) return;
            var item = p.Buttons[_sshButtonsSelected];
            p.Buttons.RemoveAt(_sshButtonsSelected);
            p.Buttons.Insert(target, item);
            _sshButtonsSelected = target;
            SshFs.SaveProfiles();
            RebuildSshButtonsList();
        }

        private void OpenSshButtonEdit(SshProfile p, SshButtonDef existing, int index)
        {
            if (p == null || _sshButtonEditPanel == null) return;
            _sshButtonDraftProfileId = p.Id;
            _sshButtonDraftNew = existing == null;
            _sshButtonDraftIndex = index;
            _sshButtonDraft = existing == null
                ? new SshButtonDef { Id = SshFs.NewId(), Label = "", Command = "", Confirm = true }
                : new SshButtonDef { Id = existing.Id, Label = existing.Label, Command = existing.Command, Confirm = existing.Confirm, Shutdown = existing.Shutdown };
            _sshButtonEditTitle.text = _sshButtonDraftNew ? "New button" : "Edit button";
            // Refresh template chips for the profile OS: rebuild the four chips.
            RebuildSshButtonTemplateChips();
            RefreshSshButtonEditFields();
            SetSshButtonEditStatus("", "info");
            _sshButtonEditPanel.SetActive(true);
            RaiseOverlays();
        }

        private void RebuildSshButtonTemplateChips()
        {
            if (_sshButtonEditPanel == null) return;
            var names = new[] { "SshButtonTpl0", "SshButtonTpl1", "SshButtonTpl2", "SshButtonTpl3" };
            foreach (var n in names)
            {
                var old = _sshButtonEditPanel.transform.Find(n);
                if (old != null) Destroy(old.gameObject);
            }
            for (var i = 0; i < 4; i++)
                BuildSshTemplateChip(_sshButtonEditPanel.transform, 24f, 240f, 760f, i);
        }

        private void HideSshButtonEdit()
        {
            if (_sshButtonEditPanel != null) _sshButtonEditPanel.SetActive(false);
            _sshButtonDraft = null;
            _sshButtonDraftProfileId = "";
            _sshButtonDraftIndex = -1;
        }

        private void SetSshButtonEditStatus(string text, string kind)
        {
            if (_sshButtonEditStatus == null) return;
            _sshButtonEditStatus.text = text ?? "";
            _sshButtonEditStatus.color = SshKindColor(kind);
        }

        private void RefreshSshButtonEditFields()
        {
            var b = _sshButtonDraft;
            if (b == null) return;
            if (_sshButtonLabelLabel != null) _sshButtonLabelLabel.text = "Label   " + (string.IsNullOrEmpty(b.Label) ? "(shown in the console)" : b.Label);
            if (_sshButtonCommandLabel != null) _sshButtonCommandLabel.text = "Command   " + (string.IsNullOrEmpty(b.Command) ? "(shell command)" : b.Command);
            if (_sshButtonConfirmLabel != null) _sshButtonConfirmLabel.text = "Ask before running   " + (b.Confirm ? "On" : "Off");
        }

        private void ToggleSshButtonConfirm()
        {
            if (_sshButtonDraft == null) return;
            _sshButtonDraft.Confirm = !_sshButtonDraft.Confirm;
            RefreshSshButtonEditFields();
        }

        private void OnSshButtonSave()
        {
            var d = _sshButtonDraft;
            var p = SshFs.Find(_sshButtonDraftProfileId);
            if (d == null || p == null) { HideSshButtonEdit(); return; }
            d.Label = (d.Label ?? "").Trim();
            d.Command = (d.Command ?? "").Trim();
            if (d.Label.Length == 0) { SetSshButtonEditStatus("Label is required", "error"); return; }
            if (d.Command.Length == 0) { SetSshButtonEditStatus("Command is required", "error"); return; }
            d.Shutdown = SshFs.IsShutdownCommand(d.Command);
            if (p.Buttons == null) p.Buttons = new List<SshButtonDef>();
            if (_sshButtonDraftNew)
            {
                if (p.Buttons.Count >= SshFs.MaxButtons) { SetSshButtonEditStatus("Limit reached: " + SshFs.MaxButtons + " buttons", "error"); return; }
                p.Buttons.Add(d);
                _sshButtonsSelected = p.Buttons.Count - 1;
            }
            else if (_sshButtonDraftIndex >= 0 && _sshButtonDraftIndex < p.Buttons.Count)
            {
                p.Buttons[_sshButtonDraftIndex] = d;
                _sshButtonsSelected = _sshButtonDraftIndex;
            }
            else
            {
                p.Buttons.Add(d);
                _sshButtonsSelected = p.Buttons.Count - 1;
            }
            _sshButtonsSelected = Mathf.Clamp(_sshButtonsSelected, 0, p.Buttons.Count - 1);
            _sshButtonsPage = _sshButtonsSelected / 9;
            SshFs.SaveProfiles();
            Debug.Log("[KuruPlayer] SSH button saved on " + p.Id + ": " + d.Label + " shutdown=" + d.Shutdown);
            HideSshButtonEdit();
            RebuildSshButtonsList();
            SetSshButtonsStatus("Saved button " + d.Label + (d.Shutdown ? " (connection drop counts as sent)" : ""), "ok");
        }

        private void OnSshButtonDeleteFromEdit()
        {
            if (_sshButtonDraftNew)
            {
                HideSshButtonEdit();
                return;
            }
            var p = SshFs.Find(_sshButtonDraftProfileId);
            if (p == null || p.Buttons == null) { HideSshButtonEdit(); return; }
            if (_sshButtonDraftIndex >= 0 && _sshButtonDraftIndex < p.Buttons.Count)
                p.Buttons.RemoveAt(_sshButtonDraftIndex);
            _sshButtonsSelected = Mathf.Clamp(_sshButtonDraftIndex - 1, -1, p.Buttons.Count - 1);
            SshFs.SaveProfiles();
            HideSshButtonEdit();
            RebuildSshButtonsList();
            SetSshButtonsStatus("Button deleted", "ok");
        }

        // ============================================================ run confirmation

        private void ShowSshConfirm(string header, string command, string note, string runLabel = "Run", bool danger = false)
        {
            if (_sshConfirmPanel == null) return;
            _sshConfirmHeader.text = header ?? "";
            _sshConfirmCommand.text = command ?? "";
            _sshConfirmNote.text = note ?? "";
            _sshConfirmNote.color = danger ? TimerAccent : TextDim;
            var run = _sshConfirmPanel.transform.Find("SshConfirmRun");
            if (run != null)
            {
                var label = run.GetComponentInChildren<TextMeshProUGUI>();
                if (label != null) label.text = string.IsNullOrEmpty(runLabel) ? "Run" : runLabel;
            }
            _sshConfirmPanel.SetActive(true);
            RaiseOverlays();
        }

        private void HideSshConfirm()
        {
            _sshConfirmAction = null;
            if (_sshConfirmPanel != null) _sshConfirmPanel.SetActive(false);
        }

        private void OnSshConfirmRun()
        {
            var action = _sshConfirmAction;
            HideSshConfirm();
            action?.Invoke();
        }
    }
}
