using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KuruPlayer
{
    public sealed partial class AppUI
    {
        // Reset settings window (opened from About). Each row is a toggle,
        // all four are selected every time the window opens; Clear selected
        // wipes only the chosen categories and never touches user files.
        private const int ResetOptionCount = 4;
        private static readonly string[] ResetOptionTitles =
        {
            "All player settings",
            "All logins & passwords",
            "Visit history",
            "Resume positions"
        };
        private static readonly string[] ResetOptionDescriptions =
        {
            "video, audio, 3D, visuals, filters, controls, panel layout",
            "SSH keys & passwords, media servers, SMB / WebDAV / URL logins",
            "recent folders, files, network locations, SSH command history",
            "saved playback positions and the Continue watching entry"
        };

        private GameObject _resetPanel;
        private readonly TextMeshProUGUI[] _resetOptionLabels = new TextMeshProUGUI[ResetOptionCount];
        private readonly bool[] _resetSelected = new bool[ResetOptionCount];
        private TextMeshProUGUI _resetStatus;

        private void BuildResetPanel(RectTransform root)
        {
            const float w = 560f;
            const float h = 520f;

            var go = new GameObject("ResetPanel", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(root, false);
            var panel = (RectTransform)go.transform;
            PlaceTopLeft(panel, (CanvasWidth - w) * 0.5f, (CanvasHeight - h) * 0.5f, w, h);
            StylePanel(go, PanelFill, 16f);
            var rim = go.transform.Find("Rim") != null
                ? go.transform.Find("Rim").GetComponent<Image>()
                : null;
            if (rim != null)
                rim.color = new Color(1f, 0.58f, 0.05f, 1f);

            var title = CreateText(panel, "ResetTitle", "RESET SETTINGS", 24,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(title.rectTransform, 20f, 14f, 360f, 34f);

            CreateButton(panel, "ResetClose", "Close", 440f, 14f, 100f, 30f,
                () => SetResetPanel(false), RowFill, 14f);

            CreateGradientBar(panel, "ResetGlow", 20f, 50f, 520f, 2f);

            var hint = CreateText(panel, "ResetHint",
                "Choose what to clear. All items are selected by default.", 14.5f,
                TextAlignmentOptions.Left, TextDim);
            PlaceTopLeft(hint.rectTransform, 20f, 62f, 520f, 24f);

            for (var i = 0; i < ResetOptionCount; i++)
            {
                var index = i;
                var button = CreateButton(panel, "ResetOption" + i, "", 20f, 94f + i * 62f,
                    520f, 54f, () => ToggleResetOption(index), RowFill, 14.5f);
                var label = button.GetComponentInChildren<TextMeshProUGUI>();
                if (label != null)
                {
                    label.alignment = TextAlignmentOptions.Left;
                    label.margin = new Vector4(14f, 0f, 10f, 0f);
                    label.textWrappingMode = TextWrappingModes.Normal;
                    label.overflowMode = TextOverflowModes.Ellipsis;
                }
                _resetOptionLabels[i] = label;
            }

            var note = CreateText(panel, "ResetNote",
                "Clearing is immediate and cannot be undone. Your files on the headset and in the vault are not touched.",
                13f, TextAlignmentOptions.TopLeft, Dim);
            note.textWrappingMode = TextWrappingModes.Normal;
            PlaceTopLeft(note.rectTransform, 20f, 356f, 520f, 38f);

            _resetStatus = CreateText(panel, "ResetStatus", "", 13.5f,
                TextAlignmentOptions.TopLeft, TextMain);
            _resetStatus.textWrappingMode = TextWrappingModes.Normal;
            PlaceTopLeft(_resetStatus.rectTransform, 20f, 400f, 520f, 24f);

            CreateButton(panel, "ResetClearBtn", "Clear selected", 20f, 448f, 250f, 44f,
                ClearSelectedReset, ActiveFill, 16f);
            CreateButton(panel, "ResetCancelBtn", "Cancel", 290f, 448f, 250f, 44f,
                () => SetResetPanel(false), RowFill, 16f);

            _resetPanel = go;
            go.SetActive(false);
        }

        private void OpenResetPanel()
        {
            if (_resetPanel == null)
                return;

            for (var i = 0; i < ResetOptionCount; i++)
                _resetSelected[i] = true;
            if (_resetStatus != null)
                _resetStatus.text = "";
            RefreshResetLabels();
            _resetPanel.SetActive(true);
            _resetPanel.transform.SetAsLastSibling();
        }

        private void SetResetPanel(bool open)
        {
            if (_resetPanel == null)
                return;
            if (!open && _resetPanel.activeSelf && _resetStatus != null)
                _resetStatus.text = "";
            _resetPanel.SetActive(open);
        }

        private void ToggleResetOption(int index)
        {
            if (index < 0 || index >= ResetOptionCount)
                return;
            _resetSelected[index] = !_resetSelected[index];
            RefreshResetLabels();
        }

        private void RefreshResetLabels()
        {
            for (var i = 0; i < ResetOptionCount; i++)
            {
                var label = _resetOptionLabels[i];
                if (label == null)
                    continue;
                var on = _resetSelected[i];
                label.text = (on ? "[x] " : "[ ] ") + ResetOptionTitles[i] + "\n" +
                             ResetOptionDescriptions[i];
                SetToggleState(label, on);
            }
        }

        private void ClearSelectedReset()
        {
            var doSettings = _resetSelected[0];
            var doCredentials = _resetSelected[1];
            var doHistory = _resetSelected[2];
            var doResume = _resetSelected[3];

            if (!doSettings && !doCredentials && !doHistory && !doResume)
            {
                if (_resetStatus != null)
                    _resetStatus.text = "Select at least one item to clear.";
                return;
            }

            // History first so credential clearing only strips logins from
            // whatever recent entries remain.
            if (doHistory)
                ClearVisitHistoryData();
            if (doCredentials)
                ClearAllCredentialsData();
            if (doSettings)
                ClearAllPlayerSettingsData();
            if (doResume)
            {
                AppState.ClearAllResumePositions();
                HideResumePrompt();
            }

            PlayerPrefs.Save();
            SetResetPanel(false);
            ShowToast("Selected data cleared.", 3f);
            RefreshLabels();
        }

        private void ClearAllPlayerSettingsData()
        {
            AppState.ResetSettingsToDefaults();

            DepthTuning.Reset();
            for (var slot = 0; slot < 3; slot++)
                PlayerPrefs.DeleteKey("kuruplayer.depthpreset." + slot);

            PlayerPrefs.DeleteKey(FileSortKey);
            PlayerPrefs.DeleteKey(FileSortDirKey);
            _fileSortMode = 0;
            _fileSortDir = 0;
            RefreshFileSortLabels();
            if (ContentRoot != null)
                BuildFileList(ContentRoot);

            PlayerPrefs.DeleteKey(KeyboardPreferSystemKey);
            _keyboardPreferSystem = false;
            _keyboardPreferSystemLoaded = false;

            PlayerPrefs.DeleteKey(AutoSubsTargetKey);
            _autoSubsTargetIndex = 1;
            RefreshAutoSubsLabels();
            PlayerPrefs.DeleteKey(TextViewerAutoSaveKey);

            PlayerPrefs.DeleteKey(UPnPReceiver.ReceiverEnabledKey);
            PlayerPrefs.DeleteKey("kuruplayer.upnp.rendererudn");
            HidKeyboardBridge.ResetPreference();

            // Put the docked panel back to its default place; the pref key was
            // removed above so the next launch also starts from the default.
            transform.localPosition = new Vector3(0f, -0.47f, 1.65f);
            PlayerPrefs.Save();
        }

        private void ClearAllCredentialsData()
        {
            // SMB (session fields and remembered logins; addresses stay in recents).
            SmbFs.User = "";
            SmbFs.Password = "";
            SmbFs.Domain = "";
            foreach (var recent in _smbRecent)
            {
                recent.User = "";
                recent.Password = "";
                recent.Domain = "";
            }
            SaveSmbRecent();
            RefreshSmbFields();
            RebuildSmbList();

            // WebDAV (current fields and remembered logins/tokens).
            WebDavFs.User = "";
            WebDavFs.Password = "";
            WebDavFs.Token = "";
            WebDavFs.UseBearer = false;
            foreach (var recent in _webDavRecent)
            {
                recent.User = "";
                recent.Password = "";
                recent.Token = "";
                recent.UseBearer = false;
            }
            WebDavFs.SaveRecent(_webDavRecent);
            RefreshWebDavFields();
            RebuildWebDavList();

            // Direct HTTP(S) URLs.
            _urlUser = "";
            _urlPassword = "";
            foreach (var recent in _urlRecent)
            {
                recent.User = "";
                recent.Password = "";
            }
            HttpFs.SaveRecent(_urlRecent);
            RefreshUrlFields();
            RebuildUrlList();

            // Media servers store server tokens/accounts in their saved list.
            _msServers.Clear();
            MediaServer.SaveServers(_msServers);
            MsClearFields();
            SetMsStatus("Saved servers cleared.");
            RebuildMsList();

            // SSH: keep profiles and custom buttons, drop every stored secret
            // from the Android Keystore vault.
            foreach (var profile in SshFs.Profiles)
            {
                if (profile == null) continue;
                SshFs.ClearSecrets(profile);
            }
            SshFs.SaveProfiles();
        }

        private void ClearVisitHistoryData()
        {
            AppState.ClearVisitHistory();

            PlayerPrefs.DeleteKey(SmbRecentKey);
            _smbRecent.Clear();
            SaveSmbRecent();
            RebuildSmbList();

            PlayerPrefs.DeleteKey(NfsRecentKey);
            _nfsRecent.Clear();
            SaveNfsRecent();
            RebuildNfsList();

            _webDavRecent.Clear();
            WebDavFs.SaveRecent(_webDavRecent);
            RebuildWebDavList();

            _urlRecent.Clear();
            HttpFs.SaveRecent(_urlRecent);
            RebuildUrlList();

            foreach (var profile in SshFs.Profiles)
            {
                if (profile == null) continue;
                SshFs.ClearHistory(profile);
            }

            PlayerPrefs.DeleteKey(UPnPPrefServer);
            PlayerPrefs.DeleteKey(UPnPPrefServerName);
            PlayerPrefs.DeleteKey(UPnPPrefObject);
            PlayerPrefs.DeleteKey(UPnPPrefStack);
            PlayerPrefs.DeleteKey(UPnPPrefLocal);
            PlayerPrefs.DeleteKey(UPnPPrefLocalPath);
            PlayerPrefs.DeleteKey(UPnPPrefTarget);
            PlayerPrefs.DeleteKey(UPnPPrefTargetName);

            PlayerPrefs.Save();
            RefreshRecentFolderButtons();
            RefreshRecentTextButtons();
        }
    }
}
