using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace KuruPlayer
{
    /// <summary>
    /// Long-press file menu (Cut / Paste / Copy / Rename / Delete), delete
    /// confirmation, a small on-screen keyboard, and SMB share navigation.
    /// </summary>
    public sealed partial class AppUI : MonoBehaviour
    {
        private TextMeshProUGUI _deleteTitle;
        private TextMeshProUGUI _deleteName;
        private Button _fileMenuCut;
        private Button _fileMenuCopy;
        private Button _fileMenuRename;
        private Button _fileMenuDelete;
        private Button _fileMenuNewText;
        private Button _fileMenuNewMd;
        private GameObject _fileMenuSeparatorGo;

        // lighter blue-neon context menu, clearly different from the panel
        private static readonly Color FileMenuFill = new Color(0.07f, 0.22f, 0.34f, 1f);

        // ------------------------------------------------------- multi-select
        private bool _fileSelectMode;
        private string _fileSelectFolder;
        private readonly List<string> _selectedFilePaths = new List<string>();
        private Button _fileSelectToggle;
        private TextMeshProUGUI _fileSelectToggleLabel;
        private TextMeshProUGUI _fileSortNameLabel;
        private TextMeshProUGUI _fileSortDateLabel;
        private int _fileSortMode;
        private int _fileSortDir;
        private readonly Dictionary<string, DateTime> _fileDateCache =
            new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private const string FileSortKey = "kuruplayer.filesort";
        private const string FileSortDirKey = "kuruplayer.filesortdir";
        private Button _selectCopyButton;
        private TextMeshProUGUI _selectCopyLabel;
        private Button _selectCutButton;
        private TextMeshProUGUI _selectCutLabel;
        private Button _selectDeleteButton;
        private TextMeshProUGUI _selectDeleteLabel;
        private Button _selectCancelButton;
        private static readonly Color FileSelectFill = new Color(0.10f, 0.43f, 0.36f, 0.96f);
        private static readonly Color FileSelectDeleteFill = new Color(0.42f, 0.09f, 0.22f, 0.96f);

        private void BuildFileSelectUi(RectTransform root)
        {
            _fileSortMode = Mathf.Clamp(PlayerPrefs.GetInt(FileSortKey, 0), 0, 1);
            _fileSortDir = Mathf.Clamp(PlayerPrefs.GetInt(FileSortDirKey, _fileSortMode == 0 ? 0 : 1), 0, 1);

            _fileSelectToggle = CreateButton(root, "FileSelectToggle", "Select",
                520f, 160f, 64f, 30f, ToggleFileSelectMode, RowFill, 13.5f);
            _fileSelectToggleLabel = _fileSelectToggle.GetComponentInChildren<TextMeshProUGUI>();

            // Two square sort toggles next to Select: A = alphabetical (Latin
            // ordinal order), D = modification date. Pressing the active button
            // again reverses the order; the first press of a button selects its
            // natural order (A..Z / newest first). Remembered in PlayerPrefs.
            var sortName = CreateButton(root, "FileSortNameBtn", "A↓",
                586f, 160f, 34f, 30f, () => ToggleFileSortMode(0), RowFill, 12.5f);
            _fileSortNameLabel = sortName.GetComponentInChildren<TextMeshProUGUI>();
            var sortDate = CreateButton(root, "FileSortDateBtn", "D↓",
                624f, 160f, 34f, 30f, () => ToggleFileSortMode(1), RowFill, 12.5f);
            _fileSortDateLabel = sortDate.GetComponentInChildren<TextMeshProUGUI>();
            RefreshFileSortLabels();

            const float buttonW = 106f;
            const float buttonH = 34f;
            const float gap = 6f;
            const float rightEdge = FileX + FileWidth + 4f + BrowserScrollBarWidth;   // 818
            const float top = 662f;

            _selectCopyButton = CreateButton(root, "SelectCopyBtn", "Copy",
                rightEdge - 4f * buttonW - 3f * gap, top, buttonW, buttonH, CopySelectedFiles, RowFill, 12.5f);
            _selectCopyLabel = _selectCopyButton.GetComponentInChildren<TextMeshProUGUI>();

            _selectCutButton = CreateButton(root, "SelectCutBtn", "Cut",
                rightEdge - 3f * buttonW - 2f * gap, top, buttonW, buttonH, CutSelectedFiles, RowFill, 12.5f);
            _selectCutLabel = _selectCutButton.GetComponentInChildren<TextMeshProUGUI>();

            _selectDeleteButton = CreateButton(root, "SelectDeleteBtn", "Delete",
                rightEdge - 2f * buttonW - gap, top, buttonW, buttonH, DeleteSelectedFiles,
                FileSelectDeleteFill, 12.5f);
            _selectDeleteLabel = _selectDeleteButton.GetComponentInChildren<TextMeshProUGUI>();

            _selectCancelButton = CreateButton(root, "SelectCancelBtn", "Cancel",
                rightEdge - buttonW, top, buttonW, buttonH, CancelFileSelectMode, RowFill, 12.5f);

            _selectCopyButton.gameObject.SetActive(false);
            _selectCutButton.gameObject.SetActive(false);
            _selectDeleteButton.gameObject.SetActive(false);
            _selectCancelButton.gameObject.SetActive(false);
        }

        private void ToggleFileSortMode(int mode)
        {
            mode = Mathf.Clamp(mode, 0, 1);
            if (_fileSortMode == mode)
            {
                _fileSortDir = _fileSortDir == 0 ? 1 : 0;
            }
            else
            {
                _fileSortMode = mode;
                // Natural order on first press: A..Z for names, newest first for dates.
                _fileSortDir = mode == 0 ? 0 : 1;
            }

            PlayerPrefs.SetInt(FileSortKey, _fileSortMode);
            PlayerPrefs.SetInt(FileSortDirKey, _fileSortDir);
            PlayerPrefs.Save();
            RefreshFileSortLabels();
            if (ContentRoot != null)
                BuildFileList(ContentRoot);
        }

        private void RefreshFileSortLabels()
        {
            if (_fileSortNameLabel != null)
            {
                _fileSortNameLabel.text = _fileSortMode == 0 && _fileSortDir == 1 ? "A↓" : "A↑";
                SetToggleState(_fileSortNameLabel, _fileSortMode == 0);
            }
            if (_fileSortDateLabel != null)
            {
                _fileSortDateLabel.text = _fileSortMode == 1 && _fileSortDir == 0 ? "D↑" : "D↓";
                SetToggleState(_fileSortDateLabel, _fileSortMode == 1);
            }
        }

        private void SortFileItems(List<MediaItem> items)
        {
            if (items == null || items.Count < 2)
                return;

            if (_fileSortMode == 0)
            {
                var reverse = _fileSortDir != 0;
                items.Sort((a, b) =>
                {
                    var an = a == null ? "" : (a.DisplayName ?? a.Path ?? "");
                    var bn = b == null ? "" : (b.DisplayName ?? b.Path ?? "");
                    var cmp = StringComparer.OrdinalIgnoreCase.Compare(an, bn);
                    if (cmp == 0) cmp = StringComparer.Ordinal.Compare(an, bn);
                    return reverse ? -cmp : cmp;
                });
                return;
            }

            // Modification date: newest first. Remote / virtual entries have no
            // local timestamp; they fall back to MinValue and are ordered by name.
            var dates = new Dictionary<string, DateTime>();
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var path = item == null ? null : item.Path;
                if (string.IsNullOrEmpty(path)) continue;
                if (dates.ContainsKey(path)) continue;
                if (!_fileDateCache.TryGetValue(path, out var stamp))
                {
                    try
                    {
                        stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
                    }
                    catch
                    {
                        stamp = DateTime.MinValue;
                    }
                    _fileDateCache[path] = stamp;
                }
                dates[path] = stamp;
            }
            items.Sort((a, b) =>
            {
                var ap = a == null ? "" : (a.Path ?? "");
                var bp = b == null ? "" : (b.Path ?? "");
                dates.TryGetValue(ap, out var ad);
                dates.TryGetValue(bp, out var bd);
                // dir 1 = newest first, dir 0 = oldest first.
                var cmp = _fileSortDir == 1 ? bd.CompareTo(ad) : ad.CompareTo(bd);
                if (cmp != 0) return cmp;
                var an = a == null ? "" : (a.DisplayName ?? ap);
                var bn = b == null ? "" : (b.DisplayName ?? bp);
                return StringComparer.OrdinalIgnoreCase.Compare(an, bn);
            });
        }

        private bool IsFileSelected(string path)
        {
            if (!_fileSelectMode || string.IsNullOrEmpty(path))
                return false;

            for (var i = 0; i < _selectedFilePaths.Count; i++)
            {
                if (string.Equals(_selectedFilePaths[i], path, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private bool CanMultiSelectFolder()
        {
            return !MediaServer.IsVirtual(_folderPath) && !HttpFs.IsHttp(_folderPath);
        }

        private void ToggleFileSelectMode()
        {
            if (_fileSelectMode)
                CancelFileSelectMode();
            else
                EnterFileSelectMode();
        }

        private void EnterFileSelectMode()
        {
            if (!CanMultiSelectFolder())
                return;

            _fileSelectMode = true;
            _fileSelectFolder = _folderPath;
            _selectedFilePaths.Clear();
            UpdateFileSelectUi();
            if (ContentRoot != null && !_hidden)
                BuildFileList(ContentRoot);
        }

        private void CancelFileSelectMode()
        {
            var wasActive = _fileSelectMode;
            _fileSelectMode = false;
            _fileSelectFolder = null;
            _selectedFilePaths.Clear();
            UpdateFileSelectUi();
            if (wasActive && ContentRoot != null && !_hidden)
                BuildFileList(ContentRoot);
        }

        /// <summary>Leaves selection mode when the browser enters another folder.</summary>
        private void CancelFileSelectOnFolderChange()
        {
            if (!_fileSelectMode)
                return;
            if (string.Equals(_fileSelectFolder, _folderPath, StringComparison.OrdinalIgnoreCase))
                return;

            _fileSelectMode = false;
            _fileSelectFolder = null;
            _selectedFilePaths.Clear();
        }

        private void ToggleFileSelection(string path)
        {
            if (string.IsNullOrEmpty(path))
                return;

            var removed = false;
            for (var i = _selectedFilePaths.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_selectedFilePaths[i], path, StringComparison.OrdinalIgnoreCase))
                {
                    _selectedFilePaths.RemoveAt(i);
                    removed = true;
                }
            }
            if (!removed)
                _selectedFilePaths.Add(path);

            UpdateFileSelectUi();
            if (ContentRoot != null && !_hidden)
                BuildFileList(ContentRoot);
        }

        private void OnFileRowClicked(MediaItem item)
        {
            if (item == null)
                return;

            if (_fileSelectMode)
            {
                ToggleFileSelection(item.Path);
                return;
            }

            Play(item);
        }

        private void CopySelectedFiles() => PutSelectedFilesOnClipboard(FileClipMode.Copy);

        private void CutSelectedFiles() => PutSelectedFilesOnClipboard(FileClipMode.Cut);

        private void DeleteSelectedFiles()
        {
            if (_selectedFilePaths.Count == 0)
                return;
            ShowDeleteConfirm(new List<string>(_selectedFilePaths));
        }

        private void PutSelectedFilesOnClipboard(FileClipMode mode)
        {
            if (_selectedFilePaths.Count == 0)
                return;

            var count = _selectedFilePaths.Count;
            FileOps.SetClipboard(new List<string>(_selectedFilePaths), mode);
            ShowToast((mode == FileClipMode.Cut ? "Cut " : "Copied ") + count + " file(s)", 1.8f);

            _fileSelectMode = false;
            _fileSelectFolder = null;
            _selectedFilePaths.Clear();
            UpdateFileSelectUi();
            if (ContentRoot != null && !_hidden)
                BuildFileList(ContentRoot);
        }

        private void UpdateFileSelectUi()
        {
            var count = _selectedFilePaths.Count;

            if (_fileSelectToggleLabel != null)
                _fileSelectToggleLabel.text = _fileSelectMode ? "Done" : "Select";

            var showActions = _fileSelectMode;
            if (_selectCopyButton != null)
                _selectCopyButton.gameObject.SetActive(showActions);
            if (_selectCutButton != null)
                _selectCutButton.gameObject.SetActive(showActions);
            if (_selectDeleteButton != null)
                _selectDeleteButton.gameObject.SetActive(showActions);
            if (_selectCancelButton != null)
                _selectCancelButton.gameObject.SetActive(showActions);

            if (showActions)
            {
                if (_selectCopyLabel != null)
                    _selectCopyLabel.text = count > 0 ? "Copy (" + count + ")" : "Copy";
                if (_selectCopyButton != null)
                    _selectCopyButton.interactable = count > 0;

                if (_selectCutLabel != null)
                    _selectCutLabel.text = count > 0 ? "Cut (" + count + ")" : "Cut";
                if (_selectCutButton != null)
                    _selectCutButton.interactable = count > 0;

                if (_selectDeleteLabel != null)
                    _selectDeleteLabel.text = count > 0 ? "Delete (" + count + ")" : "Delete";
                if (_selectDeleteButton != null)
                    _selectDeleteButton.interactable = count > 0;
            }

            RefreshRecentTextButtons();
        }

        // ---------------------------------------------------- UPnP control point
        private GameObject _UPnPPanel;
        private RectTransform _UPnPListRoot;
        private TextMeshProUGUI _UPnPStatus;
        private TextMeshProUGUI _UPnPPathLabel;
        private TextMeshProUGUI _UPnPTargetLabel;
        private TextMeshProUGUI _UPnPReceiverLabel;
        private bool _UPnPOpen;
        private int _UPnPBrowseToken;
        private int _UPnPPage;
        private int _UPnPServerPage;
        private UiScrollBar _UPnPScrollBar;
        private string _UPnPServerUdn = "";
        private string _UPnPServerName = "";
        private string _UPnPObjectId = "0";
        private string _UPnPTargetUdn = "";
        private string _UPnPTargetName = "This device";
        private float _UPnPRefreshTimer;
        private float _UPnPSearchTimer;
        private UPnPDeviceList _UPnPDevices;
        private readonly List<string> _UPnPObjectStack = new List<string>();
        private readonly List<UPnPBrowseEntry> _UPnPItems = new List<UPnPBrowseEntry>();
        private const int UPnPRowsPerPage = 7;

        // Remote transport controls in the UPnP window: play / pause /
        // stop, volume steppers and a progress bar (click to seek).
        private TextMeshProUGUI _UPnPPlayLabel;
        private TextMeshProUGUI _UPnPPauseLabel;
        private TextMeshProUGUI _UPnPStopLabel;
        private RectTransform _UPnPProgressRect;
        private Image _UPnPProgressFill;
        private TextMeshProUGUI _UPnPProgressTime;
        private TextMeshProUGUI _UPnPVolValue;
        private string _UPnPVolText = "50%";
        private UPnPTransportSnapshot _UPnPRemoteTransport;
        private float _UPnPRemoteTransportTimer;
        private float _UPnPLastRemoteSeekAt = -10f;

        // The same window can browse the headset's own catalog, so a file
        // can be picked there too. Local mode replaces the server list with
        // folders/files from MediaLibrary.
        private bool _UPnPLocalMode;
        private string _UPnPLocalPath = "";
        private string _UPnPLocalCastUrl = "";
        private readonly Dictionary<string, MediaItem> _UPnPLocalFiles =
            new Dictionary<string, MediaItem>(StringComparer.OrdinalIgnoreCase);

        // Last browsed state, so reopening the window lands in the folder
        // it was closed on.
        private const string UPnPPrefServer = "kuruplayer.upnp.server";
        private const string UPnPPrefServerName = "kuruplayer.upnp.servername";
        private const string UPnPPrefObject = "kuruplayer.upnp.object";
        private const string UPnPPrefStack = "kuruplayer.upnp.stack";
        private const string UPnPPrefLocal = "kuruplayer.upnp.local";
        private const string UPnPPrefLocalPath = "kuruplayer.upnp.localpath";
        private const string UPnPPrefTarget = "kuruplayer.upnp.target";
        private const string UPnPPrefTargetName = "kuruplayer.upnp.targetname";

        // ---------------------------------------------------------- file menu
        /// <summary>
        /// Long-press + short-click routing for file rows. AppUI replays
        /// press/release/click in one frame normally; file rows are held back
        /// and replayed on release once we know short vs. long press.
        /// </summary>
        private bool UpdateFileRowPress(bool pressEdge)
        {
            var held = _triggerHeld;

            // A modal overlay owns the pointer. Drop a half-finished row hold
            // so a press inside the panel can never replay a click on a file
            // row hidden behind it (the same press used to open the item when
            // the SMB/UPnP/USB card was open).
            if (_fileHoldActive && IsOverlayOpen())
            {
                _fileHoldActive = false;
                _fileHoldTarget = null;
                _fileHoldTrigger = null;
                _fileHoldTime = 0f;
                _fileHoldFired = false;
                return false;
            }

            if (_fileHoldActive)
            {
                if (_fileHoldTarget == null)
                {
                    _fileHoldActive = false;
                    _fileHoldTrigger = null;
                    _fileHoldTime = 0f;
                    _fileHoldFired = false;
                    return true;
                }

                if (held)
                {
                    _fileHoldTime += Time.deltaTime;
                    var holdTime = _fileHoldTrigger != null ? _fileHoldTrigger.HoldTime : 0.75f;
                    if (!_fileHoldFired && _fileHoldTime >= holdTime)
                    {
                        _fileHoldFired = true;
                        var action = _fileHoldTrigger != null ? _fileHoldTrigger.OnLongPress : null;
                        action?.Invoke();
                    }
                }
                else
                {
                    var releasedTarget = _fileHoldTarget;
                    var fired = _fileHoldFired;
                    _fileHoldActive = false;
                    _fileHoldTarget = null;
                    _fileHoldTrigger = null;
                    _fileHoldTime = 0f;
                    _fileHoldFired = false;

                    if (!fired)
                        SendSyntheticClick(releasedTarget);
                }

                return true;
            }

            if (!pressEdge || _hover == null || IsOverlayOpen())
                return false;

            var triggerComponent = _hover.GetComponent<LongPressTrigger>();
            if (triggerComponent == null)
                return false;

            _fileHoldActive = true;
            _fileHoldTarget = _hover;
            _fileHoldTrigger = triggerComponent;
            _fileHoldTime = 0f;
            _fileHoldFired = false;
            return true;
        }

        /// <summary>
        /// The topmost open overlay window, or null when the browser is the
        /// only thing on screen. Order matters: the last raised panel wins.
        /// Keep this list in the exact reverse of RaiseOverlays() so the
        /// pointer scope, modal hit filter and scrollbar routing always agree
        /// with what is drawn on top. Text viewer windows and the Help window
        /// are deliberately not listed here: they are handled separately and
        /// stay usable next to non-exclusive modals.
        /// </summary>
        private GameObject ModalOverlay()
        {
            if (_timerAlertPanel != null && _timerAlertPanel.activeSelf) return _timerAlertPanel;
            if (_processingPanel != null && _processingPanel.activeSelf) return _processingPanel;
            if (_vaultPanel != null && _vaultPanel.activeSelf) return _vaultPanel;
            if (_titlePickerPanel != null && _titlePickerPanel.activeSelf) return _titlePickerPanel;
            if (_subtitlePickerPanel != null && _subtitlePickerPanel.activeSelf) return _subtitlePickerPanel;
            if (_textViewerSaveConfirm != null && _textViewerSaveConfirm.activeSelf) return _textViewerSaveConfirm;
            if (_deleteConfirm != null && _deleteConfirm.activeSelf) return _deleteConfirm;
            if (_voiceConfirmPanel != null && _voiceConfirmPanel.activeSelf) return _voiceConfirmPanel;
            if (_voicePickerPanel != null && _voicePickerPanel.activeSelf) return _voicePickerPanel;
            if (_voiceLangPanel != null && _voiceLangPanel.activeSelf) return _voiceLangPanel;
            if (_keyboardPanel != null && _keyboardPanel.activeSelf) return _keyboardPanel;
            if (_scalePanel != null && _scalePanel.activeSelf) return _scalePanel;
            if (_visualizerPanel != null && _visualizerPanel.activeSelf) return _visualizerPanel;
            if (_resetPanel != null && _resetPanel.activeSelf) return _resetPanel;
            if (_aboutPanel != null && _aboutPanel.activeSelf) return _aboutPanel;
            if (_sshConfirmPanel != null && _sshConfirmPanel.activeSelf) return _sshConfirmPanel;
            if (_sshTrustPanel != null && _sshTrustPanel.activeSelf) return _sshTrustPanel;
            if (_sshRunButtonsPanel != null && _sshRunButtonsPanel.activeSelf) return _sshRunButtonsPanel;
            if (_sshHistoryPanel != null && _sshHistoryPanel.activeSelf) return _sshHistoryPanel;
            if (_sshPubSmbPanel != null && _sshPubSmbPanel.activeSelf) return _sshPubSmbPanel;
            if (_sshPubLocalPanel != null && _sshPubLocalPanel.activeSelf) return _sshPubLocalPanel;
            if (_sshPubSavePanel != null && _sshPubSavePanel.activeSelf) return _sshPubSavePanel;
            if (_sshPubPanel != null && _sshPubPanel.activeSelf) return _sshPubPanel;
            if (_sshKeyPickerPanel != null && _sshKeyPickerPanel.activeSelf) return _sshKeyPickerPanel;
            if (_sshButtonEditPanel != null && _sshButtonEditPanel.activeSelf) return _sshButtonEditPanel;
            if (_sshButtonsPanel != null && _sshButtonsPanel.activeSelf) return _sshButtonsPanel;
            if (_sshEditPanel != null && _sshEditPanel.activeSelf) return _sshEditPanel;
            if (_sshConsolePanel != null && _sshConsolePanel.activeSelf) return _sshConsolePanel;
            if (_sshPanel != null && _sshPanel.activeSelf) return _sshPanel;
            if (_UPnPPanel != null && _UPnPPanel.activeSelf) return _UPnPPanel;
            if (_mediaServerPanel != null && _mediaServerPanel.activeSelf) return _mediaServerPanel;
            if (_urlPanel != null && _urlPanel.activeSelf) return _urlPanel;
            if (_webDavPanel != null && _webDavPanel.activeSelf) return _webDavPanel;
            if (_nfsPanel != null && _nfsPanel.activeSelf) return _nfsPanel;
            if (_smbPanel != null && _smbPanel.activeSelf) return _smbPanel;
            if (_usbPanel != null && _usbPanel.activeSelf) return _usbPanel;
            if (_rootPanel != null && _rootPanel.activeSelf) return _rootPanel;
            if (_fileMenu != null && _fileMenu.activeSelf) return _fileMenu;
            return null;
        }

        /// <summary>True while any modal overlay owns the pointer.</summary>
        private bool IsOverlayOpen()
        {
            return ModalOverlay() != null;
        }

        /// <summary>
        /// Overlay windows are modal: only hits inside the topmost panel are
        /// allowed, so a panel fill cannot be clicked through to a browser
        /// row that is a sibling behind it. The context menu's full-canvas
        /// backdrop is exempt because it is its click-outside-close target.
        /// </summary>
        private bool HitInsideModal(Transform candidate)
        {
            var root = ModalOverlay();
            if (root == null) return true;
            if (candidate == null) return false;
            if (candidate.IsChildOf(root.transform)) return true;

            if (_fileMenuBackdrop != null && _fileMenuBackdrop.activeSelf &&
                candidate.IsChildOf(_fileMenuBackdrop.transform))
                return true;

            // Free text editor windows stay usable next to connection
            // windows (SMB / WebDAV / URL) and the keyboard, so text can be
            // copied from a document and pasted into an address field.
            // Destructive / transient modals keep exclusive ownership.
            var exclusive = root == _processingPanel || root == _deleteConfirm ||
                             root == _textViewerSaveConfirm || root == _fileMenu ||
                             root == _aboutPanel || root == _resetPanel || root == _visualizerPanel ||
                             root == _scalePanel ||
                             root == _voiceLangPanel || root == _voicePickerPanel ||
                             root == _voiceConfirmPanel || root == _timerAlertPanel ||
                             (root != null && root.name.StartsWith("Ssh", StringComparison.Ordinal));
            if (!exclusive && IsInsideOpenTextViewer(candidate))
                return true;

            return false;
        }

        /// <summary>
        /// Re-order overlays last so nothing re-added to ContentRoot (browser
        /// rows, folder rows, refreshes) can render or hit-test on top.
        /// </summary>
        public void RaiseOverlays()
        {
            // Non-modal timer popup sits above the browser/wings but below
            // every modal overlay and the orange finished-timer notice.
            if (_timerPanel != null && _timerPanel.activeSelf)
                _timerPanel.transform.SetAsLastSibling();
            if (_fileMenuBackdrop != null && _fileMenuBackdrop.activeSelf)
                _fileMenuBackdrop.transform.SetAsLastSibling();
            if (_fileMenu != null && _fileMenu.activeSelf)
                _fileMenu.transform.SetAsLastSibling();
            if (_rootPanel != null && _rootPanel.activeSelf)
                _rootPanel.transform.SetAsLastSibling();
            if (_usbPanel != null && _usbPanel.activeSelf)
                _usbPanel.transform.SetAsLastSibling();
            if (_smbPanel != null && _smbPanel.activeSelf)
                _smbPanel.transform.SetAsLastSibling();
            if (_nfsPanel != null && _nfsPanel.activeSelf)
                _nfsPanel.transform.SetAsLastSibling();
            if (_webDavPanel != null && _webDavPanel.activeSelf)
                _webDavPanel.transform.SetAsLastSibling();
            if (_urlPanel != null && _urlPanel.activeSelf)
                _urlPanel.transform.SetAsLastSibling();
            if (_mediaServerPanel != null && _mediaServerPanel.activeSelf)
                _mediaServerPanel.transform.SetAsLastSibling();
            if (_UPnPPanel != null && _UPnPPanel.activeSelf)
                _UPnPPanel.transform.SetAsLastSibling();
            if (_sshPanel != null && _sshPanel.activeSelf)
                _sshPanel.transform.SetAsLastSibling();
            if (_sshConsolePanel != null && _sshConsolePanel.activeSelf)
                _sshConsolePanel.transform.SetAsLastSibling();
            if (_sshEditPanel != null && _sshEditPanel.activeSelf)
                _sshEditPanel.transform.SetAsLastSibling();
            if (_sshButtonsPanel != null && _sshButtonsPanel.activeSelf)
                _sshButtonsPanel.transform.SetAsLastSibling();
            if (_sshButtonEditPanel != null && _sshButtonEditPanel.activeSelf)
                _sshButtonEditPanel.transform.SetAsLastSibling();
            if (_sshKeyPickerPanel != null && _sshKeyPickerPanel.activeSelf)
                _sshKeyPickerPanel.transform.SetAsLastSibling();
            if (_sshPubPanel != null && _sshPubPanel.activeSelf)
                _sshPubPanel.transform.SetAsLastSibling();
            if (_sshPubSavePanel != null && _sshPubSavePanel.activeSelf)
                _sshPubSavePanel.transform.SetAsLastSibling();
            if (_sshPubLocalPanel != null && _sshPubLocalPanel.activeSelf)
                _sshPubLocalPanel.transform.SetAsLastSibling();
            if (_sshPubSmbPanel != null && _sshPubSmbPanel.activeSelf)
                _sshPubSmbPanel.transform.SetAsLastSibling();
            if (_sshHistoryPanel != null && _sshHistoryPanel.activeSelf)
                _sshHistoryPanel.transform.SetAsLastSibling();
            if (_sshRunButtonsPanel != null && _sshRunButtonsPanel.activeSelf)
                _sshRunButtonsPanel.transform.SetAsLastSibling();
            if (_sshTrustPanel != null && _sshTrustPanel.activeSelf)
                _sshTrustPanel.transform.SetAsLastSibling();
            if (_sshConfirmPanel != null && _sshConfirmPanel.activeSelf)
                _sshConfirmPanel.transform.SetAsLastSibling();
            for (var i = 0; i < _textViewerWindows.Count; i++)
            {
                var window = _textViewerWindows[i];
                if (window.IsOpen)
                    window.Panel.transform.SetAsLastSibling();
            }
            if (_textViewerActive != null && _textViewerActive.IsOpen)
                _textViewerActive.Panel.transform.SetAsLastSibling();
            if (_aboutPanel != null && _aboutPanel.activeSelf)
                _aboutPanel.transform.SetAsLastSibling();
            if (_resetPanel != null && _resetPanel.activeSelf)
                _resetPanel.transform.SetAsLastSibling();
            if (_visualizerPanel != null && _visualizerPanel.activeSelf)
                _visualizerPanel.transform.SetAsLastSibling();
            if (_scalePanel != null && _scalePanel.activeSelf)
                _scalePanel.transform.SetAsLastSibling();
            if (_keyboardPanel != null && _keyboardPanel.activeSelf)
                _keyboardPanel.transform.SetAsLastSibling();
            if (_voiceLangPanel != null && _voiceLangPanel.activeSelf)
                _voiceLangPanel.transform.SetAsLastSibling();
            if (_voicePickerPanel != null && _voicePickerPanel.activeSelf)
                _voicePickerPanel.transform.SetAsLastSibling();
            if (_voiceConfirmPanel != null && _voiceConfirmPanel.activeSelf)
                _voiceConfirmPanel.transform.SetAsLastSibling();
            if (_deleteConfirm != null && _deleteConfirm.activeSelf)
                _deleteConfirm.transform.SetAsLastSibling();
            if (_textViewerSaveConfirm != null && _textViewerSaveConfirm.activeSelf)
                _textViewerSaveConfirm.transform.SetAsLastSibling();
            if (_helpPanel != null && _helpPanel.activeSelf)
                _helpPanel.transform.SetAsLastSibling();
            if (_subtitlePickerPanel != null && _subtitlePickerPanel.activeSelf)
                _subtitlePickerPanel.transform.SetAsLastSibling();
            if (_titlePickerPanel != null && _titlePickerPanel.activeSelf)
                _titlePickerPanel.transform.SetAsLastSibling();
            if (_processingPanel != null && _processingPanel.activeSelf)
                _processingPanel.transform.SetAsLastSibling();   // always on top while working
            if (_timerAlertPanel != null && _timerAlertPanel.activeSelf)
                _timerAlertPanel.transform.SetAsLastSibling();   // finished-timer notice
        }
        private void SendSyntheticClick(GameObject target)
        {
            if (target == null) return;

            ExecuteEvents.Execute(target, _pointer, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.Execute(target, _pointer, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(target, _pointer, ExecuteEvents.pointerClickHandler);

            if (EventSystem.current != null)
                EventSystem.current.SetSelectedGameObject(target);
        }

        private const float FileMenuWidth = 236f;
        private const float FileMenuItemHeight = 46f;

        private void BuildFileMenu(RectTransform root)
        {
            const float w = FileMenuWidth;
            const float item = FileMenuItemHeight;
            const float pad = 8f;

            // Cut, Paste, Copy, Rename, separator, Delete, New .txt, New .md
            // (+ Paste-only mode on empty space shows New .txt, New .md, Paste)
            var height = pad * 2 + item * 7 + 10f;

            // click-outside-close backdrop, created first so the menu renders above it
            var backdrop = CreateImage(root, "FileMenuBackdrop", Color.clear, 0f, 0f, CanvasWidth, CanvasHeight);
            backdrop.raycastTarget = true;
            var backdropButton = backdrop.gameObject.AddComponent<Button>();
            backdropButton.transition = Selectable.Transition.None;
            backdropButton.onClick.AddListener(HideFileMenu);
            _fileMenuBackdrop = backdrop.gameObject;
            _fileMenuBackdrop.SetActive(false);

            var panelImage = CreatePanel(root, "FileMenu", 0f, 0f, w, height, FileMenuFill, 14f, true);
            var panel = (RectTransform)panelImage.transform;
            _fileMenu = panelImage.gameObject;
            _fileMenu.SetActive(false);

            // lighter blue-neon, clearly different from the panel background
            panelImage.color = FileMenuFill;
            var panelRim = panelImage.transform.Find("Rim").GetComponent<Image>();
            if (panelRim != null)
                panelRim.color = new Color(1f, 0.58f, 0.05f, 1f);   // orange neon frame

            var y = pad;
            _fileMenuCut = AddFileMenuItem(panel, "FileMenuCut", "Cut", w - pad * 2, y, FileMenuCut); y += item;
            _fileMenuPaste = AddFileMenuItem(panel, "FileMenuPaste", "Paste", w - pad * 2, y, FileMenuPaste); y += item;
            _fileMenuCopy = AddFileMenuItem(panel, "FileMenuCopy", "Copy", w - pad * 2, y, FileMenuCopy); y += item;
            _fileMenuRename = AddFileMenuItem(panel, "FileMenuRename", "Rename", w - pad * 2, y, FileMenuRename); y += item;

            // separator
            var sep = CreateImage(panel, "FileMenuSeparator", new Color(0.4f, 0.92f, 1f, 0.32f),
                pad, y + 4f, w - pad * 2, 1f);
            sep.raycastTarget = false;
            _fileMenuSeparatorGo = sep.gameObject;
            y += 10f;

            _fileMenuDelete = AddFileMenuItem(panel, "FileMenuDelete", "Delete", w - pad * 2, y, FileMenuDelete);
            var label = _fileMenuDelete.GetComponentInChildren<TextMeshProUGUI>();
            if (label != null) label.color = AccentMagenta;
            y += item;

            // Only shown in the empty-folder menu (paste-only mode), above Paste.
            _fileMenuNewText = AddFileMenuItem(panel, "FileMenuNewText", "New .txt", w - pad * 2, y,
                () => StartNewTextFile(false));
            y += item;
            _fileMenuNewMd = AddFileMenuItem(panel, "FileMenuNewMd", "New .md", w - pad * 2, y,
                () => StartNewTextFile(true));
        }
        private Button AddFileMenuItem(Transform parent, string name, string label, float width, float y, Action act)
        {
            var button = CreateButton(parent, name, label, 8f, y, width, FileMenuItemHeight - 4f,
                () =>
                {
                    HideFileMenu();
                    act?.Invoke();
                }, RowFill, 18f);
            StyleRow(button, TextAlignmentOptions.Center);
            return button;
        }

        public void ShowFileMenu(string target, float anchorX, float anchorY)
        {
            if (string.IsNullOrEmpty(target) || _fileMenu == null)
                return;
            ShowMenuCore(target, false, anchorX, anchorY);
        }

        /// <summary>Long-press on empty space: Paste into the current folder.</summary>
        public void ShowFolderMenu(float anchorX, float anchorY)
        {
            if (_fileMenu == null) return;
            ShowMenuCore("", true, anchorX, anchorY);
        }

        private void ShowMenuCore(string target, bool pasteOnly, float anchorX, float anchorY)
        {
            HideDeleteConfirm();
            _fileMenuTarget = target ?? "";

            SetMenuButton(_fileMenuCut, !pasteOnly);
            SetMenuButton(_fileMenuCopy, !pasteOnly);
            SetMenuButton(_fileMenuRename, !pasteOnly);
            SetMenuButton(_fileMenuDelete, !pasteOnly);
            SetMenuButton(_fileMenuNewText, pasteOnly);
            SetMenuButton(_fileMenuNewMd, pasteOnly);
            if (_fileMenuSeparatorGo != null) _fileMenuSeparatorGo.SetActive(!pasteOnly);

            // shrink the panel when only New .txt + New .md + Paste are shown
            var rect = (RectTransform)_fileMenu.transform;
            var menuW = rect.sizeDelta.x;
            var fullHeight = rect.sizeDelta.y;
            const float pad = 8f;
            const float item = FileMenuItemHeight;

            var menuH = pasteOnly ? pad * 2 + item * 3 : fullHeight;

            if (pasteOnly)
            {
                // Folder menu: New .txt, New .md, then Paste.
                if (_fileMenuNewText != null)
                {
                    var ntRect = (RectTransform)_fileMenuNewText.transform;
                    ntRect.anchoredPosition = new Vector2(ntRect.anchoredPosition.x, -pad);
                }
                if (_fileMenuNewMd != null)
                {
                    var mdRect = (RectTransform)_fileMenuNewMd.transform;
                    mdRect.anchoredPosition = new Vector2(mdRect.anchoredPosition.x, -(pad + item));
                }
                if (_fileMenuPaste != null)
                {
                    var pasteRect = (RectTransform)_fileMenuPaste.transform;
                    pasteRect.anchoredPosition = new Vector2(pasteRect.anchoredPosition.x, -(pad + item * 2));
                }
            }
            else
            {
                // Restore the full-menu row positions after a previous folder menu.
                if (_fileMenuPaste != null)
                {
                    var pasteRect = (RectTransform)_fileMenuPaste.transform;
                    pasteRect.anchoredPosition = new Vector2(pasteRect.anchoredPosition.x, -(pad + item));
                }
                if (_fileMenuNewText != null)
                {
                    var ntRect = (RectTransform)_fileMenuNewText.transform;
                    ntRect.anchoredPosition = new Vector2(ntRect.anchoredPosition.x, -(pad + item * 5f + 10f));
                }
                if (_fileMenuNewMd != null)
                {
                    var mdRect = (RectTransform)_fileMenuNewMd.transform;
                    mdRect.anchoredPosition = new Vector2(mdRect.anchoredPosition.x, -(pad + item * 6f + 10f));
                }
            }
            var x = anchorX + FileWidth + 10f;
            if (x + menuW > CanvasWidth - 8f)
                x = anchorX - menuW - 10f;
            x = Mathf.Clamp(x, 8f, CanvasWidth - menuW - 8f);
            var y = Mathf.Clamp(anchorY, 8f, CanvasHeight - menuH - 8f);

            rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(menuW, menuH);

            if (_fileMenuBackdrop != null) _fileMenuBackdrop.SetActive(true);
            _fileMenu.SetActive(true);
            RefreshFileMenuState();
            RaiseOverlays();
        }

        private static void SetMenuButton(Button button, bool visible)
        {
            if (button == null) return;
            button.gameObject.SetActive(visible);
        }
        private void HideFileMenu()
        {
            if (_fileMenu != null) _fileMenu.SetActive(false);
            if (_fileMenuBackdrop != null) _fileMenuBackdrop.SetActive(false);
        }

        private void RefreshFileMenuState()
        {
            if (_fileMenuPaste == null) return;
            _fileMenuPaste.interactable = FileOps.HasClipboard;
        }

        // ------------------------------------------------------------ new .txt
        /// <summary>
        /// Prompts for a file name via the on-screen keyboard and creates an
        /// empty .txt file in the current folder, then opens it in the viewer.
        /// </summary>
        private void StartNewTextFile(bool markdown = false)
        {
            HideFileMenu();

            // SMB shares are read-only from the player's perspective; refuse
            // early with a clear message instead of a cryptic IOException.
            if (SmbFs.IsSmb(_folderPath))
            {
                ShowToast("Cannot create files on SMB shares.", 2.5f);
                return;
            }

            if (NfsFs.IsNfs(_folderPath))
            {
                ShowToast("Cannot create files on NFS shares.", 2.5f);
                return;
            }

            if (SshFs.IsSftp(_folderPath))
            {
                ShowToast("Cannot create files on SFTP folders.", 2.5f);
                return;
            }

            // Writing to /sdcard outside the app's private folder requires
            // All-files access; the vault grant screen handles this.
            if (!VaultBridge.HasAllFilesAccess())
            {
                ShowToast("Grant All files access first (Encrypt button, then Allow storage access).", 3f);
                return;
            }

            ShowKeyboard(markdown ? "New Markdown file" : "New text file", "untitled", (name) =>
            {
                if (string.IsNullOrWhiteSpace(name))
                    return;

                // Trim, strip accidental path separators, force an extension.
                name = name.Trim().Replace('/', '_').Replace('\\', '_');
                if (name.Length == 0)
                    return;

                if (!name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) &&
                    !name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) &&
                    !name.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase))
                {
                    name += markdown ? ".md" : ".txt";
                }

                CreateTextFile(name);
            });
        }

        private void CreateTextFile(string name)
        {
            if (string.IsNullOrEmpty(_folderPath) || !System.IO.Directory.Exists(_folderPath))
            {
                ShowToast("Destination folder is unavailable.", 2.5f);
                return;
            }

            var path = System.IO.Path.Combine(_folderPath, name);

            if (System.IO.File.Exists(path))
            {
                ShowToast("File already exists: " + name, 2.5f);
                return;
            }

            try
            {
                System.IO.File.WriteAllText(path, string.Empty, System.Text.Encoding.UTF8);
                ShowToast("Created: " + name, 2f);
                // Refresh the browser so the new row appears, then open the
                // fresh file in the text viewer ready for typing.
                NavigateTo(_folderPath);
                ShowTextViewer(path);
            }
            catch (Exception ex)
            {
                ShowToast("Create failed: " + ex.Message, 3f);
                Debug.LogWarning("[KuruPlayer] CreateTextFile failed: " + ex);
            }
        }

        // ------------------------------------------------------------- actions
        private void FileMenuCut() => PutClipboard(FileClipMode.Cut);

        private void FileMenuCopy() => PutClipboard(FileClipMode.Copy);

        private void PutClipboard(FileClipMode mode)
        {
            if (string.IsNullOrEmpty(_fileMenuTarget)) return;
            FileOps.SetClipboard(new[] { _fileMenuTarget }, mode);
            ShowToast(mode == FileClipMode.Cut ? "Cut: " + FileOps.NameOf(_fileMenuTarget)
                : "Copy: " + FileOps.NameOf(_fileMenuTarget), 1.5f);
        }

        private void FileMenuPaste()
        {
            if (!FileOps.HasClipboard)
                return;

            var sources = new List<string>(FileOps.ClipboardSources);
            var destDir = _folderPath;
            var mode = FileOps.ClipboardMode;
            var moved = new List<string>();
            var ok = 0;
            var failed = 0;
            string lastError = null;

            foreach (var source in sources)
            {
                try
                {
                    if (mode == FileClipMode.Cut)
                    {
                        FileOps.Move(source, destDir);
                        moved.Add(source);
                    }
                    else
                    {
                        FileOps.Copy(source, destDir);
                    }
                    ok++;
                }
                catch (Exception ex)
                {
                    failed++;
                    lastError = ex.Message;
                    Debug.LogWarning("[KuruPlayer] Paste failed for '" + FileOps.NameOf(source) + "': " + ex);
                }
            }

            if (mode == FileClipMode.Cut)
            {
                foreach (var source in moved)
                    FileOps.RemoveClipboardSource(source);
            }

            if (failed == 0)
                ShowToast((mode == FileClipMode.Cut ? "Moved " : "Pasted ") + ok + " file(s)", 2f);
            else if (ok > 0)
                ShowToast("Pasted " + ok + ", failed " + failed + ": " + lastError, 3.5f);
            else
                ShowToast("Paste failed: " + lastError, 3f);

            RefreshBrowser();
        }

        private void FileMenuRename()
        {
            if (string.IsNullOrEmpty(_fileMenuTarget)) return;

            var target = _fileMenuTarget;
            var currentName = FileOps.NameOf(target);
            var extension = FileOps.ExtensionOf(currentName);
            var stem = currentName.Length > extension.Length
                ? currentName.Substring(0, currentName.Length - extension.Length)
                : currentName;

            var title = extension.Length > 0
                ? "Rename   extension " + extension + " stays"
                : "Rename";

            ShowKeyboard(title, stem, result =>
            {
                ConfirmRename(target, result);
            });
        }

        private void ConfirmRename(string target, string newName)
        {
            var name = (newName ?? "").Trim();

            if (name.Length == 0) return;

            try
            {
                var renamed = FileOps.Rename(target, name);
                ShowToast("Renamed: " + FileOps.NameOf(renamed), 2f);
            }
            catch (Exception ex)
            {
                ShowToast("Rename failed: " + ex.Message, 3f);
                Debug.LogWarning("[KuruPlayer] Rename failed: " + ex);
            }

            RefreshBrowser();
        }

        private void FileMenuDelete()
        {
            if (string.IsNullOrEmpty(_fileMenuTarget)) return;
            ShowDeleteConfirm(_fileMenuTarget);
        }

        private void RefreshBrowser()
        {
            if (WebDavFs.IsWebDav(_folderPath))
            {
                // The WebDAV listing lives on a worker thread; re-run it
                // instead of rebuilding rows from a stale cache.
                NavigateWebDav(_folderPath);
                return;
            }

            if (SshFs.IsSftp(_folderPath))
            {
                // SFTP listing is asynchronous too.
                NavigateSftp(_folderPath);
                return;
            }

            BuildBrowser(ContentRoot);
        }

        // ------------------------------------------------------- delete dialog
        private void BuildDeleteConfirm(RectTransform root)
        {
            const float w = 520f;
            const float h = 210f;

            var panelImage = CreatePanel(root, "DeleteConfirm", (CanvasWidth - w) * 0.5f, (CanvasHeight - h) * 0.5f,
                w, h, PanelFill, 18f, true);
            var panel = (RectTransform)panelImage.transform;
            var deleteRim = panelImage.transform.Find("Rim").GetComponent<Image>();
            if (deleteRim != null) deleteRim.color = new Color(1f, 0.58f, 0.05f, 1f);
            _deleteConfirm = panelImage.gameObject;
            _deleteConfirm.SetActive(false);

            var title = CreateText(panel, "DeleteTitle", "Delete file?", 30, TextAlignmentOptions.Center, TextMain);
            PlaceTopLeft(title.rectTransform, 20f, 18f, w - 40f, 40f);
            _deleteTitle = title;

            _deleteName = CreateText(panel, "DeleteName", "", 18, TextAlignmentOptions.Center, TextDim);
            _deleteName.textWrappingMode = TextWrappingModes.Normal;
            PlaceTopLeft(_deleteName.rectTransform, 20f, 62f, w - 40f, 46f);

            CreateButton(panel, "DeleteYes", "Yes", 60f, h - 74f, 180f, 48f, DoDelete,
                new Color(0.55f, 0.10f, 0.28f, 0.96f), 22f);
            CreateButton(panel, "DeleteNo", "No", w - 240f, h - 74f, 180f, 48f, HideDeleteConfirm, RowFill, 22f);
        }

        private void ShowDeleteConfirm(string target)
        {
            if (string.IsNullOrEmpty(target)) return;
            ShowDeleteConfirm(new List<string> { target });
        }

        private void ShowDeleteConfirm(IList<string> targets)
        {
            if (_deleteConfirm == null || targets == null) return;

            _deleteTargets.Clear();
            for (var i = 0; i < targets.Count; i++)
            {
                if (!string.IsNullOrEmpty(targets[i]))
                    _deleteTargets.Add(targets[i]);
            }
            var count = _deleteTargets.Count;
            if (count == 0) return;

            if (_deleteTitle != null)
                _deleteTitle.text = count == 1 ? "Delete file?" : "Delete " + count + " files?";

            if (_deleteName != null)
            {
                if (count == 1)
                {
                    _deleteName.text = Truncate(FileOps.NameOf(_deleteTargets[0]), 44);
                }
                else
                {
                    var first = Truncate(FileOps.NameOf(_deleteTargets[0]), 24);
                    var second = Truncate(FileOps.NameOf(_deleteTargets[1]), 24);
                    _deleteName.text = count == 2
                        ? first + ", " + second
                        : first + ", " + second + "  +" + (count - 2) + " more";
                }
            }

            _deleteConfirm.SetActive(true);
            RaiseOverlays();
        }

        private void HideDeleteConfirm()
        {
            if (_deleteConfirm != null) _deleteConfirm.SetActive(false);
            _deleteTargets.Clear();
        }

        private void DoDelete()
        {
            var targets = new List<string>(_deleteTargets);
            HideDeleteConfirm();
            if (targets.Count == 0) return;

            var deleted = 0;
            var firstError = "";
            for (var i = 0; i < targets.Count; i++)
            {
                try
                {
                    FileOps.Delete(targets[i]);
                    deleted++;
                }
                catch (Exception ex)
                {
                    if (firstError.Length == 0)
                        firstError = ex.Message;
                    Debug.LogWarning("[KuruPlayer] Delete failed for '" + FileOps.NameOf(targets[i]) +
                                     "': " + ex);
                }
            }

            if (_fileSelectMode)
            {
                _fileSelectMode = false;
                _fileSelectFolder = null;
                _selectedFilePaths.Clear();
                UpdateFileSelectUi();
            }

            var failed = targets.Count - deleted;
            if (failed == 0)
                ShowToast(targets.Count == 1 ? "Deleted" : "Deleted " + deleted + " file(s)", 1.8f);
            else if (deleted == 0)
                ShowToast("Delete failed: " + firstError, 3f);
            else
                ShowToast("Deleted " + deleted + ", failed " + failed + ": " + firstError, 3.5f);

            RefreshBrowser();
        }

        // ------------------------------------------------------------- keyboard
        private const float KbdWidth = 1090f;
        private const float KbdHeight = 306f;
        private static readonly Color VoiceActiveFill = new Color(0.46f, 0.10f, 0.18f, 0.98f);
        private const string MiniCaretColorTag = "<color=#FFD54A>|</color>";

        // Mini input field currently mirrored by the keyboard buffer. While
        // active the field label shows the buffer with a bright caret and a
        // horizontally windowed suffix so the caret always stays on screen.
        private TextMeshProUGUI _keyboardMiniLabel;
        private string _keyboardMiniCaption = "";
        private bool _keyboardMiniMasked;
        private bool _keyboardMiniActive;
        private Action _keyboardMiniRefresh;

        // Voice dictation (Vosk, Russian). The native session only exists
        // between pressing Mic and receiving the final text / cancelling.
        private const string MicPermission = "android.permission.RECORD_AUDIO";
        private bool _voiceActive;
        private VoiceInputBridge.State _voiceState = VoiceInputBridge.State.Idle;
        private string _voicePreview = "";
        private string _voiceStatusLine = "";
        private float _voicePollTimer;
        private TextMeshProUGUI _keyboardVoiceStatus;
        private bool _micPermissionPending;
        private float _micPermissionAskedAt;
        private UnityEngine.Android.PermissionCallbacks _micPermissionCallbacks;

        // True while the on-screen keyboard accepts physical HID input too.
        private bool _hidKeyboardActive;

        // Bksp auto-repeat: holding the trigger on the key keeps deleting,
        // first after a short delay, then at a fixed rate — the way a
        // physical keyboard repeats a held key. Beam off the key stops it.
        private Button _kbdBackspaceButton;
        private float _kbdBackspaceHold;
        private bool _kbdBackspaceRepeating;
        private const float KbdRepeatDelay = 0.45f;
        private const float KbdRepeatRate = 0.07f;

        // Quest system keyboard (TouchScreenKeyboard). It is opt-in via the
        // Sys/Ours key; the on-screen keyboard is the default because the
        // system keyboard does not appear on Quest (hand-tracking only).
        private TouchScreenKeyboard _systemKeyboard;
        private bool _systemKeyboardSeen;
        private bool _keyboardSystemMode;
        private bool _keyboardPreferSystem;
        private bool _keyboardPreferSystemLoaded;
        private const string KeyboardPreferSystemKey = "kuruplayer.kbd_system";
        private TextViewerWindow _keyboardTextViewer;
        private float _systemKeyboardOpenedAt;
        private const float SystemKeyboardOpenGrace = 3.0f;
        private bool _systemKeyboardCaretDirty;
        private bool _systemKeyboardSelectionWarningLogged;
        private bool _systemKeyboardSelectionSupported;
        private bool _systemKeyboardSelectionEchoPending;
        private float _systemKeyboardSelectionEchoAt;
        private int _systemKeyboardSelectionDesiredStart;
        private int _systemKeyboardSelectionDesiredEnd;

        private bool KeyboardPreferSystem
        {
            get
            {
                if (!_keyboardPreferSystemLoaded)
                {
                    _keyboardPreferSystemLoaded = true;
                    _keyboardPreferSystem = PlayerPrefs.GetInt(KeyboardPreferSystemKey, 0) != 0;
                }
                return _keyboardPreferSystem;
            }
            set
            {
                _keyboardPreferSystem = value;
                _keyboardPreferSystemLoaded = true;
                PlayerPrefs.SetInt(KeyboardPreferSystemKey, value ? 1 : 0);
                PlayerPrefs.Save();
            }
        }

        private static readonly string[] KbdDigits = { "1", "2", "3", "4", "5", "6", "7", "8", "9", "0" };

        private static readonly string[][] KbdRows =
        {
            new[] { "q", "w", "e", "r", "t", "y", "u", "i", "o", "p" },
            new[] { "a", "s", "d", "f", "g", "h", "j", "k", "l" },
            new[] { "z", "x", "c", "v", "b", "n", "m" },
            new[] { ".", "_", "-", ":", "/", "\\", "@", "!", "?" },
        };

        // Russian and Tatar letter rows (specials and digits are shared).
        // Tatar keys mirror HidKeyboardBridge.RuToTt so on-screen taps and
        // physical HID keys produce the same characters.
        private static readonly string[][] KbdRowsRu =
        {
            new[] { "й", "ц", "у", "к", "е", "н", "г", "ш", "щ", "з", "х", "ъ" },
            new[] { "ф", "ы", "в", "а", "п", "р", "о", "л", "д", "ж", "э" },
            new[] { "я", "ч", "с", "м", "и", "т", "ь", "б", "ю" },
        };

        private static readonly string[][] KbdRowsTt =
        {
            new[] { "й", "ц", "у", "к", "е", "ң", "г", "ш", "щ", "з", "һ", "ъ" },
            new[] { "ф", "ә", "в", "а", "п", "р", "о", "л", "д", "җ", "ө" },
            new[] { "я", "ч", "с", "м", "и", "т", "ь", "б", "ү" },
        };

        private void BuildKeyboard(RectTransform root)
        {
            var panelImage = CreatePanel(root, "ScreenKeyboard", (CanvasWidth - KbdWidth) * 0.5f,
                CanvasHeight - KbdHeight - 14f, KbdWidth, KbdHeight, PanelFill, 16f, true);
            // Keyboard is a global overlay: renders above text windows on its
            // own pass and is never clipped by the main/wing composite mesh.
            panelImage.color = new Color(PanelFill.r, PanelFill.g, PanelFill.b, 1f);
            MarkUiOverlay(panelImage.gameObject);

            // Orange-neon frame, matching the Directory / protected windows.
            var keyboardRim = panelImage.transform.Find("Rim").GetComponent<Image>();
            if (keyboardRim != null) keyboardRim.color = new Color(1f, 0.58f, 0.05f, 1f);

            var panel = (RectTransform)panelImage.transform;
            _keyboardPanel = panelImage.gameObject;
            _keyboardPanel.SetActive(false);

            _keyboardTitle = CreateText(panel, "KbdTitle", "", 20, TextAlignmentOptions.Center, HeaderColor);
            PlaceTopLeft(_keyboardTitle.rectTransform, 14f, 8f, KbdWidth - 28f, 24f);

            _keyboardVoiceStatus = CreateText(panel, "KbdVoiceStatus", "", 16,
                TextAlignmentOptions.Left, AccentCyan);
            _keyboardVoiceStatus.textWrappingMode = TextWrappingModes.NoWrap;
            PlaceTopLeft(_keyboardVoiceStatus.rectTransform, 14f, 36f, KbdWidth - 28f, 22f);

            // Close (Х) at the top-right of the keyboard window, identical to
            // the TextViewer close button: same glyph, magenta colour,
            // 56x56 at the window rim.
            var kbdClose = CreateButton(panel, "KbdCloseBtn", "\u0425",
                KbdWidth - 20f - 56f, 24f, 56f, 56f, KbdCancel, RowFill, 28f);
            var kbdCloseLabel = kbdClose.GetComponentInChildren<TextMeshProUGUI>();
            if (kbdCloseLabel != null) kbdCloseLabel.color = AccentMagenta;

            var keys = new GameObject("KbdKeys", typeof(RectTransform));
            keys.transform.SetParent(panel, false);
            var keysRect = (RectTransform)keys.transform;
            keysRect.anchorMin = keysRect.anchorMax = new Vector2(0f, 1f);
            keysRect.pivot = new Vector2(0f, 1f);
            keysRect.anchoredPosition = new Vector2(0f, -62f);
            keysRect.sizeDelta = new Vector2(KbdWidth, KbdHeight - 62f);
            _keyboardKeys = keys;

            HidKeyboardBridge.RefreshLayoutFromPreference();
            RebuildKeyboardKeys();
        }

        private void RebuildKeyboardKeys()
        {
            if (_keyboardKeys == null) return;

            for (var i = _keyboardKeys.transform.childCount - 1; i >= 0; i--)
                Destroy(_keyboardKeys.transform.GetChild(i).gameObject);

            const float keyW = 46f;
            const float keyH = 34f;
            const float gap = 4f;
            const float topPad = 4f;

            var shift = _keyboardShift;
            float rowW(int n) => n * keyW + (n - 1) * gap;

            Button Key(string label, float x, float y, float width, Action act, Color? fill = null)
            {
                var b = CreateButton(_keyboardKeys.transform, "Kbd_" + label + "_" + x + "_" + y, label,
                    x, y, width, keyH, act, fill ?? RowFill, 17f);
                StyleRow(b, TextAlignmentOptions.Center);
                return b;
            }

            void LetterRow(string[] letters, float y, bool upper)
            {
                var startX = (KbdWidth - rowW(letters.Length)) * 0.5f;
                for (var i = 0; i < letters.Length; i++)
                {
                    var ch = letters[i];
                    var s = upper ? ch.ToUpperInvariant() : ch;
                    var outChar = s;
                    Key(s, startX + i * (keyW + gap), y, keyW, () => KbdInsert(outChar));
                }
            }

            float y = topPad;

            HidKeyboardBridge.RefreshLayoutFromPreference();
            var layout = HidKeyboardBridge.CurrentLayout;
            var letterRows = layout == HidKeyboardBridge.Layout.English ? KbdRows
                : layout == HidKeyboardBridge.Layout.Russian ? KbdRowsRu : KbdRowsTt;

            LetterRow(KbdDigits, y, false); y += keyH + gap;
            LetterRow(letterRows[0], y, shift); y += keyH + gap;
            LetterRow(letterRows[1], y, shift); y += keyH + gap;
            LetterRow(letterRows[2], y, shift); y += keyH + gap;
            LetterRow(KbdRows[3], y, false); y += keyH + gap;

            // Special keys use explicit positions (top-left coordinates inside
            // KbdKeys): the arrows and Enter sit in the free left margin, the
            // rest share the bottom row.
            const float enterW = 92f, shiftW = 82f, layoutW = 64f, leftW = 64f, rightW = 64f,
                copyW = 72f, pasteW = 72f, spaceW = 140f, micW = 72f, backW = 72f, okW = 92f;
            const float bottomY = 194f;

            Key("←", 53f, 70f, leftW, KbdLeft);
            Key("→", 123f, 70f, rightW, KbdRight);
            Key("Enter", 72f, 116f, enterW, () => KbdInsert("\n"));
            // Square "- " new-line key right of Enter: finishes the current
            // line (caret to end) and starts a new bullet line.
            var bulletKey = Key("Item", 168f, 116f, 52f, KbdInsertBulletLine);
            var bulletLabel = bulletKey.GetComponentInChildren<TextMeshProUGUI>();
            if (bulletLabel != null) bulletLabel.fontSize = 12.5f;

            var voiceBusy = _voiceActive;
            Key(voiceBusy ? "Stop" : "Mic", 82f, bottomY, micW, KbdVoiceToggle,
                voiceBusy ? VoiceActiveFill : RowFill);
            // The keyboard layout is chosen inside the language window
            // (Auto / English / Russian / Tatar); this key always says "Lang".
            Key("Lang", 160f, bottomY, 82f, ShowVoiceLanguagePanel, RowFill);
            Key("Aa", 249f, bottomY, shiftW, KbdToggleShift);
            Key("Copy", 430f, bottomY, copyW, () =>
            {
                ClipboardBridge.SetText(_keyboardBuffer);
                ShowToast("Copied", 2f);
            });
            Key("Paste", 508f, bottomY, pasteW, () =>
            {
                var clipboard = ClipboardBridge.GetText();
                if (string.IsNullOrEmpty(clipboard))
                {
                    ShowToast("Clipboard is empty", 2f);
                    return;
                }
                KbdInsert(clipboard);
                ShowToast("Pasted", 2f);
            });
            Key("Space", 606f, bottomY, spaceW, () => KbdInsert(" "));
            _kbdBackspaceButton = Key("Bksp", 780f, bottomY, backW, KbdBackspace);
            Key("OK", 916f, bottomY, okW, KbdAccept);
        }

        private void KbdInsert(string s)
        {
            var caret = Mathf.Clamp(_keyboardCaret, 0, _keyboardBuffer.Length);
            _keyboardBuffer = _keyboardBuffer.Insert(caret, s);
            _keyboardCaret = caret + s.Length;
            UpdateKbdDisplay();
        }

        /// <summary>
        /// New-line "- " key: inserts after the end of the paragraph the caret
        /// is in (right before that paragraph's next newline), not at the end
        /// of the whole document. In the last paragraph that is the end of
        /// the text.
        /// </summary>
        private void KbdInsertBulletLine()
        {
            var text = _keyboardBuffer ?? "";
            var caret = Mathf.Clamp(_keyboardCaret, 0, text.Length);
            var nextBreak = text.IndexOf('\n', caret);
            _keyboardCaret = nextBreak >= 0 ? nextBreak : text.Length;
            KbdInsert("\n- ");
        }

        private void KbdBackspace()
        {
            var caret = Mathf.Clamp(_keyboardCaret, 0, _keyboardBuffer.Length);
            if (caret <= 0) return;
            _keyboardBuffer = _keyboardBuffer.Remove(caret - 1, 1);
            _keyboardCaret = caret - 1;
            UpdateKbdDisplay();
        }

        // Held-Bksp repeat. Called from Update() right after UpdatePointer so
        // _hover reflects this frame's beam: trigger held on the Bksp key
        // deletes continuously; releasing or moving off the key stops it.
        private void UpdateKbdBackspaceRepeat()
        {
            var held = _triggerHeld && _kbdBackspaceButton != null &&
                       _hover == _kbdBackspaceButton.gameObject &&
                       _keyboardPanel != null && _keyboardPanel.activeSelf;

            if (!held)
            {
                _kbdBackspaceHold = 0f;
                _kbdBackspaceRepeating = false;
                return;
            }

            _kbdBackspaceHold += Time.unscaledDeltaTime;

            if (!_kbdBackspaceRepeating)
            {
                if (_kbdBackspaceHold < KbdRepeatDelay) return;
                _kbdBackspaceRepeating = true;
                _kbdBackspaceHold = 0f;
            }
            else if (_kbdBackspaceHold < KbdRepeatRate)
            {
                return;
            }
            else
            {
                _kbdBackspaceHold -= KbdRepeatRate;
            }

            KbdBackspace();
        }

        private void KbdLeft()
        {
            if (_keyboardCaret > 0) _keyboardCaret--;
            UpdateKbdDisplay();
        }

        private void KbdRight()
        {
            if (_keyboardCaret < _keyboardBuffer.Length) _keyboardCaret++;
            UpdateKbdDisplay();
        }

        private void KbdToggleShift()
        {
            _keyboardShift = !_keyboardShift;
            RebuildKeyboardKeys();
        }

        private void UpdateKbdDisplay(bool notifyHost = true)
        {
            if (!_keyboardSystemMode)
            {
                _keyboardSelectionStart = _keyboardCaret;
                _keyboardSelectionEnd = _keyboardCaret;
            }

            if (_keyboardOnLive != null)
            {
                if (notifyHost)
                    _keyboardOnLive(_keyboardBuffer);
                return;
            }

            // Dialogs without a host field use the title line instead of a
            // separate text box inside the keyboard. Keep the caret visible
            // and window long names like the mini fields.
            if (_keyboardTitle != null)
                _keyboardTitle.text = BuildFieldWithCaret(_keyboardTitle, _keyboardTitleCaption,
                    _keyboardBuffer, _keyboardCaret);
        }

        private static string EscapeTmpFieldText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new System.Text.StringBuilder(text.Length + 8);
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c == '&') sb.Append("&amp;");
                else if (c == '<') sb.Append("&lt;");
                else if (c == '>') sb.Append("&gt;");
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private static float MiniFieldAvailableWidth(TextMeshProUGUI label)
        {
            if (label == null) return 600f;
            var width = label.rectTransform != null ? label.rectTransform.rect.width : 0f;
            if (width < 80f && label.transform != null)
            {
                var parent = label.transform.parent as RectTransform;
                if (parent != null) width = parent.rect.width;
            }
            width -= label.margin.x + label.margin.y + 8f;
            return width > 80f ? width : 600f;
        }

        private static float MeasureMiniFieldText(TextMeshProUGUI label, string rawText)
        {
            if (label == null || string.IsNullOrEmpty(rawText)) return 0f;
            // Escape first so literal '<' in a URL is measured as a character,
            // not mistaken for rich-text markup.
            return label.GetPreferredValues(EscapeTmpFieldText(rawText), 0f, 0f).x;
        }

        /// <summary>
        /// Builds "caption   value" with a coloured caret at <paramref name="caret"/>.
        /// When the whole string is too wide, the left side is trimmed (shown
        /// with an ellipsis) just enough to keep the caret inside the field,
        /// then as much text as fits is shown after it.
        /// </summary>
        private static string BuildFieldWithCaret(TextMeshProUGUI label, string caption,
            string value, int caret)
        {
            var text = (value ?? "").Replace('\r', ' ').Replace('\n', ' ');
            var cap = caption ?? "";
            var prefix = cap.Length > 0 ? cap + "   " : "";
            caret = Mathf.Clamp(caret, 0, text.Length);
            var available = MiniFieldAvailableWidth(label);
            var start = 0;
            var end = text.Length;

            var wholeFits = text.Length <= 512 &&
                            MeasureMiniFieldText(label, prefix + text + "|") <= available;
            if (!wholeFits)
            {
                // Smallest start <= caret that keeps the caret visible.
                var lo = 0;
                var hi = caret;
                while (lo < hi)
                {
                    var mid = (lo + hi) / 2;
                    var candidate = prefix + (mid > 0 ? "…" : "") +
                                    text.Substring(mid, caret - mid) + "|";
                    if (MeasureMiniFieldText(label, candidate) <= available) hi = mid;
                    else lo = mid + 1;
                }
                start = lo;

                // Fill the remaining space to the right of the caret.
                var baseText = prefix + (start > 0 ? "…" : "") +
                               text.Substring(start, caret - start) + "|";
                lo = caret;
                hi = text.Length;
                while (lo < hi)
                {
                    var mid = (lo + hi + 1) / 2;
                    var candidate = baseText + text.Substring(caret, mid - caret);
                    if (MeasureMiniFieldText(label, candidate) <= available) lo = mid;
                    else hi = mid - 1;
                }
                end = lo;
            }

            var sb = new System.Text.StringBuilder(prefix.Length + 32 + end - start);
            sb.Append(prefix);
            if (start > 0) sb.Append('…');
            sb.Append(EscapeTmpFieldText(text.Substring(start, caret - start)));
            sb.Append(MiniCaretColorTag);
            sb.Append(EscapeTmpFieldText(text.Substring(caret, end - caret)));
            return sb.ToString();
        }

        /// <summary>
        /// Formats one SMB/WebDAV/URL mini field. The field owned by the open
        /// keyboard renders the live buffer with a caret; every other field
        /// (and the active one after the keyboard closes) keeps the compact
        /// truncated summary.
        /// </summary>
        private string FormatMiniField(TextMeshProUGUI label, string caption, string displayValue,
            int maxChars, bool masked = false, string activeValue = null)
        {
            if (label == null) return "";
            if (_keyboardMiniActive && ReferenceEquals(label, _keyboardMiniLabel))
            {
                var raw = activeValue ?? displayValue ?? "";
                if (masked) raw = new string('*', raw.Length);
                return BuildFieldWithCaret(label, caption.Length > 0 ? caption : _keyboardMiniCaption,
                    raw, _keyboardCaret);
            }
            return caption + "   " + Truncate(displayValue, maxChars);
        }

        private void KbdAccept()
        {
            var cb = _keyboardOnAccept;
            var result = _keyboardBuffer;
            HideKeyboard();
            cb?.Invoke(result);
        }

        private void KbdCancel()
        {
            _keyboardBuffer = _keyboardInitialBuffer;
            _keyboardCaret = _keyboardInitialCaret;
            _keyboardSelectionStart = _keyboardCaret;
            _keyboardSelectionEnd = _keyboardCaret;

            if (_keyboardOnCancel != null)
                _keyboardOnCancel();
            else if (_keyboardOnLive != null)
                _keyboardOnLive(_keyboardBuffer);
            else
                UpdateKbdDisplay(false);

            HideKeyboard();
        }

        private void KbdCycleLayout()
        {
            HidKeyboardBridge.CycleLayout();
            RebuildKeyboardKeys();
        }

        // ------------------------------------------------------ voice dictation
        private void KbdVoiceToggle()
        {
            if (!_voiceActive)
            {
                StartVoiceInput();
                return;
            }

            if (_voiceState == VoiceInputBridge.State.Listening)
                VoiceInputBridge.Stop();
            else if (_voiceState == VoiceInputBridge.State.Preparing ||
                     _voiceState == VoiceInputBridge.State.Loading)
                VoiceInputBridge.Cancel();
        }

        private void StartVoiceInput()
        {
            if (!VoiceInputBridge.IsSupported)
            {
                ShowToast("Voice input is only available on Android", 2.5f);
                return;
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(MicPermission))
            {
                RequestMicPermission();
                return;
            }
#endif
            _micPermissionPending = false;
            BeginVoiceRecognition();
        }

        private void RequestMicPermission()
        {
            // Ignore repeated presses while the system dialog is still up.
            if (_micPermissionPending && Time.unscaledTime - _micPermissionAskedAt < 20f)
                return;

#if UNITY_ANDROID && !UNITY_EDITOR
            _micPermissionPending = true;
            _micPermissionAskedAt = Time.unscaledTime;
            if (_micPermissionCallbacks == null)
            {
                _micPermissionCallbacks = new UnityEngine.Android.PermissionCallbacks();
                _micPermissionCallbacks.PermissionGranted += OnMicPermissionGranted;
                _micPermissionCallbacks.PermissionDenied += OnMicPermissionDenied;
            }
            UnityEngine.Android.Permission.RequestUserPermission(MicPermission, _micPermissionCallbacks);
            ShowToast("Allow microphone access to dictate text", 2.5f);
#endif
        }

        private void OnMicPermissionGranted(string permission)
        {
            _micPermissionPending = false;
            if (permission != MicPermission) return;
            if (_keyboardPanel != null && _keyboardPanel.activeSelf && !_voiceActive)
                BeginVoiceRecognition();
        }

        private void OnMicPermissionDenied(string permission)
        {
            _micPermissionPending = false;
            if (permission != MicPermission) return;
            ShowToast("Microphone permission denied", 2.5f);
        }

        private void BeginVoiceRecognition()
        {
            if (_voiceActive) return;

            if (!VoiceInputBridge.Start())
            {
                ShowToast("Voice input is busy, try again", 2f);
                return;
            }

            _voiceActive = true;
            _voiceState = VoiceInputBridge.State.Preparing;
            _voicePreview = "";
            _voiceStatusLine = "Voice: preparing model...";
            _voicePollTimer = 0f;
            if (_keyboardVoiceStatus != null) _keyboardVoiceStatus.text = _voiceStatusLine;
            RebuildKeyboardKeys();
        }

        /// <summary>Polls the native Vosk session (only while one is active).</summary>
        private void UpdateVoiceInput()
        {
            if (!_voiceActive) return;

            var state = VoiceInputBridge.GetState();
            if (state == VoiceInputBridge.State.Idle)
            {
                _voiceActive = false;
                _voiceState = state;
                _voicePreview = "";
                _voiceStatusLine = "";
                if (_keyboardVoiceStatus != null) _keyboardVoiceStatus.text = "";
                RebuildKeyboardKeys();
                return;
            }

            if (state != _voiceState)
            {
                _voiceState = state;
                switch (state)
                {
                    case VoiceInputBridge.State.Preparing:
                        _voiceStatusLine = "Voice: preparing model...";
                        break;
                    case VoiceInputBridge.State.Loading:
                        _voiceStatusLine = "Voice: loading model...";
                        break;
                    case VoiceInputBridge.State.Listening:
                        _voicePreview = "";
                        _voiceStatusLine = "Listening... speak now";
                        _voicePollTimer = 0f;
                        break;
                    case VoiceInputBridge.State.Finishing:
                        _voiceStatusLine = "Voice: finishing...";
                        break;
                    case VoiceInputBridge.State.Done:
                        FinishVoiceInput();
                        return;
                    case VoiceInputBridge.State.Error:
                        FailVoiceInput(VoiceInputBridge.TakeError());
                        return;
                }
                if (_keyboardVoiceStatus != null) _keyboardVoiceStatus.text = _voiceStatusLine;
                RebuildKeyboardKeys();
            }

            if (state == VoiceInputBridge.State.Listening)
            {
                _voicePollTimer -= Time.unscaledDeltaTime;
                if (_voicePollTimer <= 0f)
                {
                    _voicePollTimer = 0.08f;
                    var preview = VoiceInputBridge.GetPartial() ?? "";
                    if (preview != _voicePreview)
                    {
                        _voicePreview = preview;
                        _voiceStatusLine = string.IsNullOrEmpty(preview)
                            ? "Listening... speak now"
                            : "Listening: " + preview;
                        if (_keyboardVoiceStatus != null) _keyboardVoiceStatus.text = _voiceStatusLine;
                    }
                }
            }
        }

        private void FinishVoiceInput()
        {
            var text = VoiceInputBridge.TakeResult();
            _voiceActive = false;
            _voiceState = VoiceInputBridge.State.Idle;
            _voicePreview = "";
            _voiceStatusLine = "";
            if (_keyboardVoiceStatus != null) _keyboardVoiceStatus.text = "";

            text = text == null ? "" : text.Trim();
            if (text.Length > 0)
            {
                KbdInsert(text);
                ShowToast("Voice: " + Truncate(text, 60), 2f);
            }
            else
            {
                ShowToast("Nothing recognized", 2f);
            }
            RebuildKeyboardKeys();
        }

        private void FailVoiceInput(string message)
        {
            _voiceActive = false;
            _voiceState = VoiceInputBridge.State.Idle;
            _voicePreview = "";
            _voiceStatusLine = "";
            if (_keyboardVoiceStatus != null) _keyboardVoiceStatus.text = "";
            RebuildKeyboardKeys();

            if (string.IsNullOrEmpty(message)) message = "unknown error";
            Debug.LogWarning("[KuruPlayer] Voice input failed: " + message);
            ShowToast("Voice input failed: " + message, 3.5f);
        }

        private void CancelVoiceInput()
        {
            if (_voiceActive)
            {
                try { VoiceInputBridge.Cancel(); }
                catch (Exception ex) { Debug.LogWarning("[KuruPlayer] Voice cancel failed: " + ex.Message); }
            }

            _voiceActive = false;
            _voiceState = VoiceInputBridge.State.Idle;
            _voicePreview = "";
            _voiceStatusLine = "";
            if (_keyboardVoiceStatus != null) _keyboardVoiceStatus.text = "";
            if (_keyboardKeys != null) RebuildKeyboardKeys();
        }

        // Physical HID keyboard feeds the same buffer as the on-screen keys.
        private void UpdateHidKeyboard()
        {
            // Ctrl+N — new text file in the current folder. Checked before the
            // keyboard-active early return so it works straight from the
            // browser; the root directory window must be open.
            if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))
            {
                if (Input.GetKeyDown(KeyCode.N) && _rootPanel != null && _rootPanel.activeSelf)
                {
                    StartNewTextFile();
                    return;
                }
            }

            if (!_hidKeyboardActive) return;
            if (_keyboardPanel == null || !_keyboardPanel.activeSelf) return;

            // Ctrl+C / Ctrl+V mirror the Copy / Paste buttons of the keyboard.
            if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))
            {
                if (Input.GetKeyDown(KeyCode.C))
                {
                    ClipboardBridge.SetText(_keyboardBuffer);
                    ShowToast("Copied", 2f);
                    return;
                }

                if (Input.GetKeyDown(KeyCode.V))
                {
                    var clipboard = ClipboardBridge.GetText();
                    if (!string.IsNullOrEmpty(clipboard))
                    {
                        KbdInsert(clipboard);
                        ShowToast("Pasted", 2f);
                    }
                    return;
                }
            }

            var inputs = HidKeyboardBridge.ReadPendingInput();
            foreach (var (c, special) in inputs)
            {
                switch (special)
                {
                    case "Enter":
                        KbdAccept();
                        return;   // keyboard closed, drop the rest of the frame
                    case "Escape":
                        KbdCancel();
                        return;
                    case "Backspace":
                        KbdBackspace();
                        break;
                    case "Tab":
                        KbdInsert(" ");
                        break;
                    case "Left":
                        KbdLeft();
                        break;
                    case "Right":
                        KbdRight();
                        break;
                    case "Home":
                        _keyboardCaret = 0;
                        UpdateKbdDisplay();
                        break;
                    case "End":
                        _keyboardCaret = _keyboardBuffer.Length;
                        UpdateKbdDisplay();
                        break;
                    case "Delete":
                        if (_keyboardCaret < _keyboardBuffer.Length)
                        {
                            _keyboardBuffer = _keyboardBuffer.Remove(_keyboardCaret, 1);
                            UpdateKbdDisplay();
                        }
                        break;
                    default:
                        if (c >= 32) KbdInsert(c.ToString());
                        break;
                }
            }
        }

        public void StartHidInput(string initialText, Action<string> onAccept)
        {
            ShowKeyboard("Input", initialText, onAccept);
            ShowToast("HID keyboard: " + HidKeyboardBridge.LayoutLabel(), 2f);
        }

        private void ShowKeyboardField(string title, string initial, Action<string> onChanged,
            TextMeshProUGUI miniLabel = null, string miniCaption = "", bool masked = false,
            Action onMiniRefresh = null)
        {
            ShowKeyboard(title, initial, onChanged, onLive: onChanged,
                miniLabel: miniLabel, miniCaption: miniCaption, miniMasked: masked,
                onMiniRefresh: onMiniRefresh);
        }

        public void ShowKeyboard(string title, string initial, Action<string> onAccept,
            TextViewerWindow textHost = null, Action<string> onLive = null,
            Action onCancel = null, int? initialCaret = null, bool? systemKeyboard = null,
            TextMeshProUGUI miniLabel = null, string miniCaption = "", bool miniMasked = false,
            Action onMiniRefresh = null)
        {
            if (_keyboardPanel == null) return;
            // If another keyboard is already open, commit its pending input
            // and close it before opening a new one.
            if (_keyboardPanel.activeSelf || _systemKeyboard != null)
                CommitKeyboard();
            _keyboardTextViewer = textHost;
            _keyboardTitleCaption = title ?? "";
            _keyboardTitle.text = _keyboardTitleCaption;
            _keyboardBuffer = initial ?? "";
            _keyboardCaret = initialCaret.HasValue
                ? Mathf.Clamp(initialCaret.Value, 0, _keyboardBuffer.Length)
                : _keyboardBuffer.Length;
            _keyboardSelectionStart = _keyboardCaret;
            _keyboardSelectionEnd = _keyboardCaret;
            _keyboardOnAccept = onAccept;
            _keyboardOnLive = onLive;
            _keyboardOnCancel = onCancel;
            _keyboardMiniLabel = miniLabel;
            _keyboardMiniCaption = miniCaption ?? "";
            _keyboardMiniMasked = miniMasked;
            _keyboardMiniRefresh = onMiniRefresh;
            _keyboardMiniActive = miniLabel != null;
            _keyboardInitialBuffer = _keyboardBuffer;
            _keyboardInitialCaret = _keyboardCaret;
            _keyboardShift = false;
            _systemKeyboardCaretDirty = false;
            _systemKeyboardSelectionWarningLogged = false;
            _systemKeyboardSelectionEchoPending = false;
            UpdateKbdDisplay(false);
            // A mini field mirrors the live buffer through its host refresh;
            // render the initial caret state even though no key was pressed yet.
            if (_keyboardMiniActive && _keyboardMiniRefresh != null)
                _keyboardMiniRefresh();
            RebuildKeyboardKeys();

            // An explicit mode from a text-editor button wins over the saved
            // default. Other dialogs keep using KeyboardPreferSystem.
            var preferSystem = systemKeyboard ?? KeyboardPreferSystem;
            if (preferSystem && TouchScreenKeyboard.isSupported)
            {
                if (_keyboardPanel != null) _keyboardPanel.SetActive(false);
                OpenSystemKeyboard(title ?? "");
                if (_systemKeyboard != null)
                    return;

                // Reported as supported but did not open: fall back to our
                // on-screen keyboard instead of leaving the user with no input.
                FallbackToOnScreenKeyboard("System keyboard unavailable, opening ours");
                return;
            }

            _keyboardSystemMode = false;
            _keyboardPanel.SetActive(true);
            _hidKeyboardActive = true;
            PositionKeyboardNearHost();
            RaiseOverlays();
        }

        /// <summary>Opens and configures the Quest system keyboard.</summary>
        private TouchScreenKeyboard OpenSystemKeyboard(string title)
        {
            ClosePendingSystemKeyboard();
            _keyboardSystemMode = true;
            _hidKeyboardActive = false;
            _systemKeyboardSeen = false;
            _systemKeyboardOpenedAt = Time.unscaledTime;
            _systemKeyboardCaretDirty = true;
            _systemKeyboardSelectionWarningLogged = false;
            _systemKeyboardSelectionEchoPending = false;
            if (_keyboardPanel != null) _keyboardPanel.SetActive(false);

            try
            {
                // Flags must be in place before the native dialog is opened.
                ApplySystemKeyboardOutsideSettings();
                _systemKeyboard = TouchScreenKeyboard.Open(
                    text: _keyboardBuffer ?? "",
                    keyboardType: TouchScreenKeyboardType.Default,
                    autocorrection: false, multiline: true, secure: false, alert: false,
                    textPlaceholder: title ?? "");
                if (_systemKeyboard != null)
                {
                    ConfigureSystemKeyboard(_systemKeyboard);
                    Debug.Log("[KuruPlayer] System keyboard open requested; selection support: " +
                              CanSetKeyboardSelection(_systemKeyboard));
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] System keyboard open failed: " + ex.Message);
                _systemKeyboard = null;
            }

            return _systemKeyboard;
        }

        private static bool CanSetKeyboardSelection(TouchScreenKeyboard keyboard)
        {
            if (keyboard == null) return false;
            try { return keyboard.canSetSelection; } catch { return false; }
        }

        private static bool CanGetKeyboardSelection(TouchScreenKeyboard keyboard)
        {
            if (keyboard == null) return false;
            try { return keyboard.canGetSelection; } catch { return false; }
        }

        /// <summary>
        /// Android-only flags that keep the system keyboard open when the
        /// trigger/ray lands on the document outside the keyboard panel.
        /// Must be set before TouchScreenKeyboard.Open(): the native dialog
        /// reads them when it is created.
        /// </summary>
        private static void ApplySystemKeyboardOutsideSettings()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
#pragma warning disable CS0618
                TouchScreenKeyboard.Android.closeKeyboardOnOutsideTap = false;
                TouchScreenKeyboard.Android.consumesOutsideTouches = false;
#pragma warning restore CS0618
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] System keyboard Android settings failed: " + ex.Message);
            }
#endif
        }

        private void ConfigureSystemKeyboard(TouchScreenKeyboard keyboard)
        {
            if (keyboard == null) return;

            ApplySystemKeyboardOutsideSettings();

            _systemKeyboardSelectionSupported = CanSetKeyboardSelection(keyboard);
            SetSystemKeyboardSelectionFromBuffer(keyboard);
        }

        /// <summary>Pushes our caret or selection into the native keyboard.</summary>
        private void SetSystemKeyboardSelectionFromBuffer(TouchScreenKeyboard keyboard)
        {
            if (keyboard == null || !_systemKeyboardCaretDirty) return;

            var text = _keyboardBuffer ?? "";
            var caret = Mathf.Clamp(_keyboardCaret, 0, text.Length);
            var selectionStart = _keyboardSelectionStart;
            var selectionEnd = _keyboardSelectionEnd;
            if (selectionStart < 0 || selectionEnd < 0)
            {
                selectionStart = caret;
                selectionEnd = caret;
            }
            selectionStart = Mathf.Clamp(selectionStart, 0, text.Length);
            selectionEnd = Mathf.Clamp(selectionEnd, 0, text.Length);
            var start = Mathf.Min(selectionStart, selectionEnd);
            var end = Mathf.Max(selectionStart, selectionEnd);
            _keyboardSelectionStart = start;
            _keyboardSelectionEnd = end;
            _keyboardCaret = end;

            if (!_systemKeyboardSelectionSupported)
            {
                _systemKeyboardCaretDirty = false;
                _systemKeyboardSelectionEchoPending = false;
                return;
            }

            try
            {
                keyboard.selection = new RangeInt(start, end - start);
                _systemKeyboardCaretDirty = false;
                _systemKeyboardSelectionDesiredStart = start;
                _systemKeyboardSelectionDesiredEnd = end;
                _systemKeyboardSelectionEchoAt = Time.unscaledTime;
                _systemKeyboardSelectionEchoPending = true;
            }
            catch (Exception ex)
            {
                // The native view may not be ready immediately after Open.
                // Keep the request dirty so the Visible branch can retry.
                if (!_systemKeyboardSelectionWarningLogged)
                {
                    _systemKeyboardSelectionWarningLogged = true;
                    Debug.LogWarning("[KuruPlayer] System keyboard selection failed: " + ex.Message);
                }
            }
        }

        /// <summary>Estimates a caret when the platform cannot report selection.</summary>
        private static int EstimateCaretAfterTextChange(string oldText, string newText, int oldCaret)
        {
            oldText = oldText ?? "";
            newText = newText ?? "";
            if (oldText == newText) return Mathf.Clamp(oldCaret, 0, newText.Length);

            var prefix = 0;
            var limit = Mathf.Min(oldText.Length, newText.Length);
            while (prefix < limit && oldText[prefix] == newText[prefix]) prefix++;

            var oldTail = oldText.Length - prefix;
            var newTail = newText.Length - prefix;
            var suffix = 0;
            while (suffix < oldTail && suffix < newTail &&
                   oldText[oldText.Length - 1 - suffix] == newText[newText.Length - 1 - suffix])
                suffix++;

            var oldChanged = oldTail - suffix;
            var newChanged = newTail - suffix;
            if (oldChanged == 0 && newChanged > 0)
                return Mathf.Clamp(prefix + newChanged, 0, newText.Length);
            if (newChanged == 0 && oldChanged > 0)
                return Mathf.Clamp(prefix, 0, newText.Length);

            return Mathf.Clamp(oldCaret + (newText.Length - oldText.Length), 0, newText.Length);
        }

        /// <summary>Mirrors native text and selection into the active editor.</summary>
        private void SyncSystemKeyboardFromNative(TouchScreenKeyboard keyboard)
        {
            if (keyboard == null) return;

            var selectionSupported = CanSetKeyboardSelection(keyboard);
            if (selectionSupported && !_systemKeyboardSelectionSupported)
            {
                _systemKeyboardSelectionSupported = true;
                _systemKeyboardCaretDirty = true;
            }
            else if (!selectionSupported)
            {
                _systemKeyboardSelectionSupported = false;
                _systemKeyboardSelectionEchoPending = false;
            }

            var oldText = _keyboardBuffer ?? "";
            var oldCaret = _keyboardCaret;
            var oldSelectionStart = _keyboardSelectionStart;
            var oldSelectionEnd = _keyboardSelectionEnd;
            var nativeText = oldText;
            try { nativeText = keyboard.text ?? oldText; } catch { }
            var textChanged = nativeText != oldText;
            if (textChanged) _keyboardBuffer = nativeText;

            // If our document just moved the caret, do not read the old native
            // selection back over it in the same frame.
            var selectionFromUs = _systemKeyboardCaretDirty;
            SetSystemKeyboardSelectionFromBuffer(keyboard);

            // Wait briefly for the native view to echo the caret we just set.
            // Otherwise its old value can overwrite the document click.
            if (_systemKeyboardSelectionEchoPending && !_systemKeyboardCaretDirty)
            {
                var echoReady = Time.unscaledTime - _systemKeyboardSelectionEchoAt >= 0.5f;
                if (CanGetKeyboardSelection(keyboard))
                {
                    try
                    {
                        var echo = keyboard.selection;
                        var echoStart = Mathf.Clamp(echo.start, 0, nativeText.Length);
                        var echoEnd = Mathf.Clamp(echo.start + echo.length, echoStart, nativeText.Length);
                        if (echoStart == _systemKeyboardSelectionDesiredStart &&
                            echoEnd == _systemKeyboardSelectionDesiredEnd)
                            echoReady = true;
                    }
                    catch { }
                }
                if (echoReady) _systemKeyboardSelectionEchoPending = false;
            }

            if (_systemKeyboardCaretDirty || _systemKeyboardSelectionEchoPending)
                selectionFromUs = true;

            var nativeSelectionRead = false;
            if (!selectionFromUs && _systemKeyboardSelectionSupported && CanGetKeyboardSelection(keyboard))
            {
                try
                {
                    var selection = keyboard.selection;
                    var start = Mathf.Clamp(selection.start, 0, nativeText.Length);
                    var end = Mathf.Clamp(selection.start + selection.length, start, nativeText.Length);
                    if (start != _keyboardSelectionStart || end != _keyboardSelectionEnd || end != _keyboardCaret)
                    {
                        _keyboardSelectionStart = start;
                        _keyboardSelectionEnd = end;
                        _keyboardCaret = end;
                    }
                    nativeSelectionRead = true;
                }
                catch (Exception ex)
                {
                    if (!_systemKeyboardSelectionWarningLogged)
                    {
                        _systemKeyboardSelectionWarningLogged = true;
                        Debug.LogWarning("[KuruPlayer] System keyboard selection read failed: " + ex.Message);
                    }
                }
            }

            if (textChanged && !selectionFromUs && !nativeSelectionRead)
            {
                _keyboardCaret = EstimateCaretAfterTextChange(oldText, nativeText, oldCaret);
                _keyboardSelectionStart = _keyboardCaret;
                _keyboardSelectionEnd = _keyboardCaret;
            }

            _keyboardCaret = Mathf.Clamp(_keyboardCaret, 0, nativeText.Length);
            _keyboardSelectionStart = Mathf.Clamp(
                _keyboardSelectionStart < 0 ? _keyboardCaret : _keyboardSelectionStart, 0, nativeText.Length);
            _keyboardSelectionEnd = Mathf.Clamp(
                _keyboardSelectionEnd < 0 ? _keyboardCaret : _keyboardSelectionEnd, 0, nativeText.Length);

            if (textChanged || oldCaret != _keyboardCaret ||
                oldSelectionStart != _keyboardSelectionStart || oldSelectionEnd != _keyboardSelectionEnd)
                UpdateKbdDisplay();
        }

        /// <summary>
        /// Drains the Quest system keyboard. Visible text is mirrored live;
        /// LostFocus is not Done, because tapping our document must not close it.
        /// </summary>
        private void UpdateSystemKeyboardInput()
        {
            if (_systemKeyboard == null)
                return;

            try
            {
                var kb = _systemKeyboard;
                var status = kb.status;
                var visible = status == TouchScreenKeyboard.Status.Visible ||
                    (status != TouchScreenKeyboard.Status.Done &&
                     status != TouchScreenKeyboard.Status.Canceled &&
                     status != TouchScreenKeyboard.Status.LostFocus &&
                     (TouchScreenKeyboard.visible || kb.active));

                if (visible)
                {
                    if (status == TouchScreenKeyboard.Status.Visible && !_systemKeyboardSeen)
                        Debug.Log("[KuruPlayer] System keyboard visible");
                    _systemKeyboardSeen = true;
                    SyncSystemKeyboardFromNative(kb);
                    return;
                }

                if (status == TouchScreenKeyboard.Status.LostFocus)
                {
                    SyncSystemKeyboardFromNative(kb);
                    // Keep the object alive. A document tap can refocus it;
                    // only an initial keyboard that never appeared falls back.
                    if (!_systemKeyboardSeen &&
                        Time.unscaledTime - _systemKeyboardOpenedAt >= SystemKeyboardOpenGrace)
                        FallbackToOnScreenKeyboard("System keyboard unavailable, opening ours");
                    return;
                }

                if (status == TouchScreenKeyboard.Status.Done)
                {
                    SyncSystemKeyboardFromNative(kb);
                    var cb = _keyboardOnAccept;
                    var result = _keyboardBuffer ?? "";
                    try { result = kb.text ?? result; } catch { }
                    HideKeyboard();
                    if (cb != null) cb.Invoke(result);
                    return;
                }

                if (status == TouchScreenKeyboard.Status.Canceled)
                {
                    if (!_systemKeyboardSeen)
                    {
                        FallbackToOnScreenKeyboard("System keyboard unavailable, opening ours");
                        return;
                    }

                    _keyboardBuffer = _keyboardInitialBuffer;
                    _keyboardCaret = _keyboardInitialCaret;
                    _keyboardSelectionStart = _keyboardCaret;
                    _keyboardSelectionEnd = _keyboardCaret;
                    var cancel = _keyboardOnCancel;
                    var live = _keyboardOnLive;
                    HideKeyboard();
                    if (cancel != null) cancel.Invoke();
                    else if (live != null) live.Invoke(_keyboardBuffer);
                    return;
                }

                // The keyboard was requested but has not appeared yet.
                if (Time.unscaledTime - _systemKeyboardOpenedAt < SystemKeyboardOpenGrace)
                    return;

                if (!_systemKeyboardSeen)
                    FallbackToOnScreenKeyboard("System keyboard unavailable, opening ours");
                // If it was seen and then lost its status without Done/Canceled,
                // keep it alive; a document tap may refocus it.
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] System keyboard failed: " + ex);
                FallbackToOnScreenKeyboard("System keyboard unavailable, opening ours");
            }
        }

        private void RefocusSystemKeyboard()
        {
            if (_systemKeyboard == null || !_keyboardSystemMode) return;
            try
            {
                if (_systemKeyboard.status != TouchScreenKeyboard.Status.LostFocus) return;
            }
            catch { return; }

            OpenSystemKeyboard(_keyboardTitleCaption);
            if (_systemKeyboard == null)
                FallbackToOnScreenKeyboard("System keyboard unavailable, opening ours");
        }

        private void FallbackToOnScreenKeyboard(string reason)
        {
            ClearSystemKeyboard();
            _keyboardSystemMode = false;
            if (_keyboardPanel != null)
            {
                _keyboardPanel.SetActive(true);
                _hidKeyboardActive = true;
                PositionKeyboardNearHost();
                RaiseOverlays();
            }
            // Switch back to the on-screen keyboard by default so the next
            // open does not pay the system-keyboard fallback delay again.
            KeyboardPreferSystem = false;
            _keyboardPreferSystemLoaded = false;
            RebuildKeyboardKeys();
            ShowToast(reason, 2.5f);
        }

        /// <summary>
        /// Discards a pending (not yet visible) system keyboard object so a
        /// new request does not leak it.
        /// </summary>
        private void ClosePendingSystemKeyboard()
        {
            if (_systemKeyboard != null)
            {
                try { _systemKeyboard.active = false; } catch { }
            }
            _systemKeyboard = null;
            _systemKeyboardSeen = false;
            _systemKeyboardCaretDirty = false;
            _systemKeyboardSelectionSupported = false;
            _systemKeyboardSelectionEchoPending = false;
            _keyboardSystemMode = false;
        }

        private void KbdToggleSystemKeyboard()
        {
            CancelVoiceInput();
            KeyboardPreferSystem = !KeyboardPreferSystem;
            ShowToast(KeyboardPreferSystem
                ? "Default keyboard: Quest system"
                : "Default keyboard: on-screen", 2f);
            RebuildKeyboardKeys();

            // Apply the new mode to the keyboard that is open right now
            // instead of waiting for the next ShowKeyboard call.
            if (_keyboardPanel != null && _keyboardPanel.activeSelf && KeyboardPreferSystem)
            {
                if (!TouchScreenKeyboard.isSupported)
                {
                    ShowToast("System keyboard unavailable, keeping ours", 2.5f);
                    return;
                }

                OpenSystemKeyboard(_keyboardTitleCaption);
                if (_systemKeyboard != null) return;
                FallbackToOnScreenKeyboard("System keyboard unavailable, keeping ours");
                return;
            }

            if (!KeyboardPreferSystem && _systemKeyboard != null)
            {
                SyncSystemKeyboardFromNative(_systemKeyboard);
                ClearSystemKeyboard();
                _keyboardSystemMode = false;
                if (_keyboardPanel != null)
                {
                    _keyboardPanel.SetActive(true);
                    _hidKeyboardActive = true;
                    PositionKeyboardNearHost();
                    RaiseOverlays();
                }
            }
        }

        /// <summary>Window that requested the current keyboard input, if any.</summary>
        private RectTransform KeyboardHost()
        {
            // The keyboard is attached to the text window that opened it.
            if (_keyboardTextViewer != null && _keyboardTextViewer.IsOpen)
                return _keyboardTextViewer.WindowRect;
            if (_helpPanel != null && _helpPanel.activeSelf) return _helpWindowRect;
            if (_sshConsolePanel != null && _sshConsolePanel.activeSelf) return (RectTransform)_sshConsolePanel.transform;
            if (_sshEditPanel != null && _sshEditPanel.activeSelf) return (RectTransform)_sshEditPanel.transform;
            if (_sshButtonEditPanel != null && _sshButtonEditPanel.activeSelf) return (RectTransform)_sshButtonEditPanel.transform;
            if (_sshButtonsPanel != null && _sshButtonsPanel.activeSelf) return (RectTransform)_sshButtonsPanel.transform;
            if (_smbPanel != null && _smbPanel.activeSelf) return (RectTransform)_smbPanel.transform;
            if (_nfsPanel != null && _nfsPanel.activeSelf) return (RectTransform)_nfsPanel.transform;
            if (_webDavPanel != null && _webDavPanel.activeSelf) return (RectTransform)_webDavPanel.transform;
            if (_urlPanel != null && _urlPanel.activeSelf) return (RectTransform)_urlPanel.transform;
            if (_usbPanel != null && _usbPanel.activeSelf) return (RectTransform)_usbPanel.transform;
            if (_rootPanel != null && _rootPanel.activeSelf) return (RectTransform)_rootPanel.transform;
            if (_vaultPanel != null && _vaultPanel.activeSelf) return (RectTransform)_vaultPanel.transform;
            return null;
        }

        /// <summary>
        /// Places the on-screen keyboard against the window that opened it:
        /// below the window, flipped above when that would leave the canvas,
        /// horizontally centred on the window. Without a host the keyboard
        /// keeps its default (build-time) position.
        /// </summary>
        private void PositionKeyboardNearHost()
        {
            if (_keyboardPanel == null)
                return;

            // The user dragged the keyboard to a comfortable spot: keep that
            // position while it is reopened for another field in this run.
            if (_keyboardManualPosition)
                return;

            var rect = (RectTransform)_keyboardPanel.transform;
            var host = KeyboardHost();
            if (host == null || rect.parent == null)
                return;

            var corners = new Vector3[4];
            host.GetWorldCorners(corners);
            var parent = rect.parent as RectTransform;
            if (parent == null)
                return;

            var bottom = parent.InverseTransformPoint(corners[0]);
            var top = parent.InverseTransformPoint(corners[3]);

            // Prefer under the window; flip above when it would leave the canvas.
            var y = bottom.y - KbdHeight - 10f;
            if (y < 8f)
                y = Mathf.Min(top.y + 10f, CanvasHeight - KbdHeight - 8f);

            var x = Mathf.Clamp((bottom.x + top.x - KbdWidth) * 0.5f, 8f, CanvasWidth - KbdWidth - 8f);

            // localPosition targets the pivot; convert the wanted lower-left
            // corner accordingly.
            var pos = rect.localPosition;
            rect.localPosition = new Vector3(
                x + rect.pivot.x * KbdWidth,
                y + rect.pivot.y * KbdHeight,
                pos.z);
        }

        // Keyboard drag gain and bounds. The keyboard panel is created with
        // top-left anchors (PlaceTopLeft), so anchoredPosition is relative to
        // the canvas top-left; clamping keeps the whole panel on the canvas.
        private const float KeyboardDragGain = 2.0f;

        private bool IsHandOverKeyboard(HandState hand)
        {
            if (_keyboardPanel == null || !_keyboardPanel.activeSelf || _camera == null || !hand.tracked)
                return false;

            var rect = (RectTransform)transform;
            var ray = new Ray(hand.position, hand.aim);
            var plane = new Plane(rect.forward, rect.position);
            if (!plane.Raycast(ray, out var enter) || enter <= 0f)
                return false;

            var world = ray.GetPoint(enter);
            var screen = RectTransformUtility.WorldToScreenPoint(_camera, world);
            return RectTransformUtility.RectangleContainsScreenPoint(
                (RectTransform)_keyboardPanel.transform, screen, _camera);
        }

        private void DragKeyboard(Vector3 handPosition)
        {
            if (_keyboardPanel == null)
                return;

            var rect = (RectTransform)_keyboardPanel.transform;
            var delta = handPosition - _keyboardDragStartHand;
            if (rect.parent != null)
                delta = rect.parent.InverseTransformVector(delta);

            var anchored = _keyboardDragStartPos + new Vector2(delta.x, delta.y) * KeyboardDragGain;
            anchored.x = Mathf.Clamp(anchored.x, 0f, Mathf.Max(0f, CanvasWidth - KbdWidth));
            anchored.y = Mathf.Clamp(anchored.y, -Mathf.Max(0f, CanvasHeight - KbdHeight), 0f);
            rect.anchoredPosition = anchored;
            _keyboardManualPosition = true;
        }

        private void HideKeyboard()
        {
            CancelVoiceInput();
            _keyboardDrag = false;
            _hidKeyboardActive = false;
            _keyboardSystemMode = false;
            _keyboardTextViewer = null;
            if (_keyboardPanel != null) _keyboardPanel.SetActive(false);
            _keyboardOnAccept = null;
            _keyboardOnLive = null;
            _keyboardOnCancel = null;
            _keyboardMiniActive = false;
            _keyboardMiniLabel = null;
            _keyboardMiniCaption = "";
            _keyboardMiniMasked = false;
            var miniRefresh = _keyboardMiniRefresh;
            _keyboardMiniRefresh = null;
            ClearSystemKeyboard();
            // Restore the compact plain-text summary of the mini field that
            // was showing the caret.
            miniRefresh?.Invoke();
        }

        private void ClearSystemKeyboard()
        {
            if (_systemKeyboard != null)
            {
                try { _systemKeyboard.active = false; } catch { }
            }
            _systemKeyboard = null;
            _systemKeyboardSeen = false;
            _systemKeyboardCaretDirty = false;
            _systemKeyboardSelectionSupported = false;
            _systemKeyboardSelectionEchoPending = false;
            _keyboardSystemMode = false;
        }

        /// <summary>
        /// Closes the currently open keyboard but, unlike a cancel, commits
        /// the typed input so switching windows does not lose it.
        /// </summary>
        private void CommitKeyboard()
        {
            if (_keyboardPanel != null && _keyboardPanel.activeSelf)
            {
                var cb = _keyboardOnAccept;
                var result = _keyboardBuffer;
                _keyboardOnAccept = null;
                HideKeyboard();
                if (cb != null) cb.Invoke(result);
                return;
            }

            if (_systemKeyboard != null)
            {
                var kb = _systemKeyboard;
                try { SyncSystemKeyboardFromNative(kb); }
                catch (Exception ex)
                {
                    Debug.LogWarning("[KuruPlayer] System keyboard commit sync failed: " + ex.Message);
                }

                var cb = _keyboardOnAccept;
                var result = _keyboardBuffer ?? "";
                try { result = kb.text ?? result; } catch { }
                HideKeyboard();
                if (cb != null) cb.Invoke(result);
            }
        }

        // ----------------------------------------------------------------- SMB
        private const int SmbRecentMax = 4;
        private const string SmbRecentKey = "kuruplayer_smb_recent_locations";
        private readonly List<SmbRecentLocation> _smbRecent = new List<SmbRecentLocation>();

        private void LoadSmbRecent()
        {
            _smbRecent.Clear();
            var saved = PlayerPrefs.GetString(SmbRecentKey, "");
            if (saved.Length == 0) return;

            foreach (var raw in saved.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;

                SmbRecentLocation entry = null;

                if (line.StartsWith("{", StringComparison.Ordinal))
                {
                    try { entry = JsonUtility.FromJson<SmbRecentLocation>(line); }
                    catch { entry = null; }
                }

                if (entry == null)
                {
                    // Build151 and older saved one plain address per line.
                    entry = new SmbRecentLocation { Address = line };
                }

                var address = SmbFs.NormalizeDir(entry.Address ?? "");
                if (!SmbFs.IsSmb(address))
                {
                    // A JSON record whose address field is empty should not be
                    // reparsed as an address line.
                    continue;
                }
                address = SmbFs.ConvertToSmb(address);
                address = SmbFs.NormalizeDir(address);
                if (address.Length == 0) continue;

                var duplicate = false;
                foreach (var existing in _smbRecent)
                {
                    if (string.Equals(existing.Address, address, StringComparison.OrdinalIgnoreCase))
                    { duplicate = true; break; }
                }
                if (duplicate) continue;

                _smbRecent.Add(new SmbRecentLocation
                {
                    Address = address,
                    User = entry.User ?? "",
                    // Obfuscated since this feature; plain-text entries saved
                    // by older builds pass through unchanged and re-save sealed.
                    Password = WebDavFs.Deobfuscate(entry.Password ?? ""),
                    Domain = entry.Domain ?? ""
                });
                if (_smbRecent.Count >= SmbRecentMax) break;
            }
        }

        private void SaveSmbRecent()
        {
            var lines = new List<string>();
            foreach (var entry in _smbRecent)
            {
                // The password is obfuscated the same way as the WebDAV
                // recents: the SharedPreferences file stays app-private, but
                // a backup or a rooted device should not hand over plain
                // credentials.
                lines.Add(JsonUtility.ToJson(new SmbRecentLocation
                {
                    Address = entry.Address,
                    User = entry.User ?? "",
                    Password = WebDavFs.Obfuscate(entry.Password ?? ""),
                    Domain = entry.Domain ?? ""
                }));   // one JSON object per line
            }
            PlayerPrefs.SetString(SmbRecentKey, string.Join("\n", lines.ToArray()));
            PlayerPrefs.Save();
        }

        private void AddSmbRecent(string address)
        {
            var normalized = SmbFs.ConvertToSmb(address ?? "");
            if (!SmbFs.IsSmb(normalized)) return;
            normalized = SmbFs.NormalizeDir(normalized);
            if (normalized.Length == 0) return;

            for (var i = _smbRecent.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_smbRecent[i].Address, normalized, StringComparison.OrdinalIgnoreCase))
                    _smbRecent.RemoveAt(i);
            }

            _smbRecent.Insert(0, new SmbRecentLocation
            {
                Address = normalized,
                User = SmbFs.User ?? "",
                Password = SmbFs.Password ?? "",
                Domain = SmbFs.Domain ?? ""
            });
            while (_smbRecent.Count > SmbRecentMax)
                _smbRecent.RemoveAt(_smbRecent.Count - 1);

            SaveSmbRecent();
            RebuildSmbList();
        }

        private void PickSmbRecent(SmbRecentLocation recent)
        {
            if (recent == null) return;

            _smbAddress = recent.Address ?? "";
            SmbFs.User = recent.User ?? "";
            SmbFs.Password = recent.Password ?? "";
            SmbFs.Domain = recent.Domain ?? "";

            RefreshSmbFields();
            SmbConnect();
        }

        /// <summary>Drop one address from the last-4 recents; keep everything else.</summary>
        private void RemoveSmbRecent(string address)
        {
            var match = SmbFs.NormalizeDir(address ?? "");
            for (var i = _smbRecent.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_smbRecent[i].Address, match, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(_smbRecent[i].Address, address, StringComparison.OrdinalIgnoreCase))
                    _smbRecent.RemoveAt(i);
            }
            SaveSmbRecent();
            RebuildSmbList();
        }
        // -------------------------------------------------- root directory
        private readonly Button[] _recentFolderButtons = new Button[3];
        private readonly TextMeshProUGUI[] _recentFolderLabels = new TextMeshProUGUI[3];
        private readonly string[] _recentFolderPaths = new string[3];

        private static string FolderHistoryName(string path)
        {
            var clean = (path ?? "").Trim();
            if (clean.Length == 0)
                return "Storage";
            if (string.Equals(clean.TrimEnd('/'), MediaLibrary.RootPath.TrimEnd('/'),
                    StringComparison.OrdinalIgnoreCase))
                return "Storage";
            var cut = clean.IndexOf('?');
            if (cut >= 0) clean = clean.Substring(0, cut);
            clean = clean.TrimEnd('/');
            var tail = clean;
            var scheme = clean.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0)
            {
                var rest = clean.Substring(scheme + 3);
                var slash = rest.IndexOf('/');
                tail = slash >= 0 ? rest.Substring(slash + 1) : rest;
                if (tail.Length == 0) tail = rest;
            }
            else
            {
                var slash = clean.LastIndexOf('/');
                if (slash >= 0) tail = clean.Substring(slash + 1);
            }
            if (tail.Length == 0) tail = clean;
            try { tail = Uri.UnescapeDataString(tail); } catch { }
            return tail.Length > 22 ? tail.Substring(0, 20) + ".." : tail;
        }

        private void RefreshRecentFolderButtons()
        {
            var recent = AppState.LoadRecentFolders();
            var slot = 0;
            for (var i = 0; i < recent.Count && slot < _recentFolderButtons.Length; i++)
            {
                var entry = recent[i];
                if (entry == null || string.IsNullOrEmpty(entry.Path))
                    continue;
                if (!string.IsNullOrEmpty(_folderPath) &&
                    string.Equals(entry.Path, _folderPath, StringComparison.OrdinalIgnoreCase))
                    continue;
                _recentFolderPaths[slot] = entry.Path;
                var name = string.IsNullOrEmpty(entry.Name) ? FolderHistoryName(entry.Path) : entry.Name;
                if (_recentFolderLabels[slot] != null)
                    _recentFolderLabels[slot].text = "Recent: " + name;
                if (_recentFolderButtons[slot] != null)
                {
                    _recentFolderButtons[slot].interactable = true;
                    _recentFolderLabels[slot].color = TextMain;
                }
                slot++;
            }
            for (var i = slot; i < _recentFolderButtons.Length; i++)
            {
                _recentFolderPaths[i] = null;
                if (_recentFolderLabels[i] != null)
                {
                    _recentFolderLabels[i].text = "Recent —";
                    _recentFolderLabels[i].color = Dim;
                }
                if (_recentFolderButtons[i] != null)
                    _recentFolderButtons[i].interactable = false;
            }
        }

        private void OpenRecentFolder(int slot)
        {
            if (slot < 0 || slot >= _recentFolderPaths.Length)
                return;
            var path = _recentFolderPaths[slot];
            if (string.IsNullOrEmpty(path))
                return;
            HideRootDirectory();
            NavigateTo(path);
        }

        private void BuildRootDirectoryPanel(RectTransform root)
        {
            const float w = 560f;
            const float h = 684f;
            const float pad = 18f;
            const float rowH = 50f;
            const float btnW = w - pad * 2f;

            var panelImage = CreatePanel(root, "RootDirectoryPanel",
                (CanvasWidth - w) * 0.5f, (CanvasHeight - h) * 0.5f, w, h,
                PanelFill, 18f, true);
            panelImage.color = PanelFill;
            _rootPanel = panelImage.gameObject;

            // Same orange-neon frame as the long-press context menu.
            var panelRim = panelImage.transform.Find("Rim").GetComponent<Image>();
            if (panelRim != null) panelRim.color = new Color(1f, 0.58f, 0.05f, 1f);

            var title = CreateText(panelImage.transform, "RootDirectoryTitle", "Directory", 24,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(title.rectTransform, pad, 12f, 300f, 32f);

            CreateButton(panelImage.transform, "RootClose", "Close", w - 110f, 12f, 90f, 32f,
                HideRootDirectory, RowFill, 15f);

            // Top row: three most recently visited folders (from any source).
            const float recentGap = 8f;
            var recentW = (btnW - recentGap * 2f) / 3f;
            for (var i = 0; i < 3; i++)
            {
                var index = i;
                var recentButton = CreateButton(panelImage.transform, "RootRecent" + i,
                    "Recent —", pad + i * (recentW + recentGap), 52f, recentW, 38f,
                    () => OpenRecentFolder(index), RowFill, 12.5f);
                StyleRow(recentButton, TextAlignmentOptions.Left);
                _recentFolderButtons[i] = recentButton;
                _recentFolderLabels[i] = recentButton.GetComponentInChildren<TextMeshProUGUI>();
            }

            var y = 100f;

            var current = CreateButton(panelImage.transform, "RootCurrent", "Current   (root folder)", pad, y, btnW, rowH,
                () => { HideRootDirectory(); NavigateTo(MediaLibrary.RootPath); }, RowFill, 18f);
            StyleRow(current, TextAlignmentOptions.Left); y += 58f;

            var smb = CreateButton(panelImage.transform, "RootSmb", "SMB", pad, y, btnW, rowH,
                () => { HideRootDirectory(); ShowSmbPanel(); }, RowFill, 18f);
            StyleRow(smb, TextAlignmentOptions.Left); y += 58f;

            var nfs = CreateButton(panelImage.transform, "RootNfs", "NFS network", pad, y, btnW, rowH,
                () => { HideRootDirectory(); ShowNfsPanel(); }, RowFill, 18f);
            StyleRow(nfs, TextAlignmentOptions.Left); y += 58f;

            var UPnP = CreateButton(panelImage.transform, "RootUPnP", "UPnP media browser   (DMC)", pad, y, btnW, rowH,
                () => { HideRootDirectory(); ShowUPnPPanel(); }, RowFill, 18f);
            StyleRow(UPnP, TextAlignmentOptions.Left); y += 58f;

            var usb = CreateButton(panelImage.transform, "RootUsb", "External USB device", pad, y, btnW, rowH,
                () => { HideRootDirectory(); ShowExternalUsb(); }, RowFill, 18f);
            StyleRow(usb, TextAlignmentOptions.Left); y += 58f;

            var webDav = CreateButton(panelImage.transform, "RootWebDav", "WebDAV", pad, y, btnW, rowH,
                () => { HideRootDirectory(); ShowWebDavPanel(); }, RowFill, 18f);
            StyleRow(webDav, TextAlignmentOptions.Left); y += 58f;

            var urlVideo = CreateButton(panelImage.transform, "RootUrlVideo", "URL-video", pad, y, btnW, rowH,
                () => { HideRootDirectory(); ShowUrlPanel(); }, RowFill, 18f);
            StyleRow(urlVideo, TextAlignmentOptions.Left); y += 58f;

            var mediaServers = CreateButton(panelImage.transform, "RootMediaServers",
                "Media servers   (Plex / Jellyfin / Emby)", pad, y, btnW, rowH,
                () => { HideRootDirectory(); ShowMediaServerPanel(); }, RowFill, 18f);
            StyleRow(mediaServers, TextAlignmentOptions.Left); y += 58f;

            var ssh = CreateButton(panelImage.transform, "RootSsh",
                "SSH / SFTP   (profiles, buttons, files)", pad, y, btnW, rowH,
                () => { HideRootDirectory(); ShowSshPanel(); }, RowFill, 18f);
            StyleRow(ssh, TextAlignmentOptions.Left); y += 58f;

            var sshConsole = CreateButton(panelImage.transform, "RootSshConsole",
                "SSH console   (last profile)", pad, y, btnW, rowH,
                () => { HideRootDirectory(); OpenSshConsoleLast(); }, RowFill, 18f);
            StyleRow(sshConsole, TextAlignmentOptions.Left);

            _rootPanel.SetActive(false);
        }

        public void ShowRootDirectory()
        {
            if (_rootPanel == null) return;
            RefreshRecentFolderButtons();
            _rootPanel.SetActive(true);
            RaiseOverlays();
        }

        public void HideRootDirectory()
        {
            if (_rootPanel != null) _rootPanel.SetActive(false);
        }

        /// <summary>UPnP receiver (MediaRenderer), not ContentDirectory source browsing.</summary>
        private void ShowHomeMediaServer()
        {
            if (UPnPReceiver.Instance == null)
            {
                ShowToast("UPnP receiver unavailable.", 3f);
                return;
            }

            UPnPReceiver.Instance.StartRenderer("Kürü");
            UPnPReceiver.ReceiverEnabled = true;
            ShowToast("UPnP receiver started. Look for \"Kürü\" on your controller.", 3f);
        }

        private void BuildExternalUsbPanel(RectTransform root)
        {
            const float w = 560f;
            const float h = 420f;
            const float pad = 18f;

            var panelImage = CreatePanel(root, "ExternalUsbPanel",
                (CanvasWidth - w) * 0.5f, (CanvasHeight - h) * 0.5f, w, h,
                PanelFill, 18f, true);
            panelImage.color = PanelFill;
            var usbRim = panelImage.transform.Find("Rim").GetComponent<Image>();
            if (usbRim != null) usbRim.color = new Color(1f, 0.58f, 0.05f, 1f);
            _usbPanel = panelImage.gameObject;

            var title = CreateText(panelImage.transform, "ExternalUsbTitle", "External USB device", 24,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(title.rectTransform, pad, 12f, 320f, 32f);

            CreateButton(panelImage.transform, "ExternalUsbRescan", "Rescan", w - 110f, 12f, 90f, 32f,
                PopulateExternalUsb, RowFill, 15f);
            // Close uses a separate x line above Rescan.
            CreateButton(panelImage.transform, "ExternalUsbClose", "Close", w - 110f, 52f, 90f, 28f,
                HideExternalUsb, RowFill, 14f);

            var listRoot = new GameObject("ExternalUsbListRoot", typeof(RectTransform));
            listRoot.transform.SetParent(panelImage.transform, false);
            _usbListRoot = listRoot;
            var listRect = (RectTransform)listRoot.transform;
            listRect.anchorMin = new Vector2(0f, 1f);
            listRect.anchorMax = new Vector2(0f, 1f);
            listRect.pivot = new Vector2(0f, 1f);
            listRect.anchoredPosition = new Vector2(pad, -96f);
            listRect.sizeDelta = new Vector2(w - pad * 2f, h - 116f);

            _usbPanel.SetActive(false);
        }

        private void ShowExternalUsb()
        {
            if (_usbPanel == null) return;
            _usbPanel.SetActive(true);
            RaiseOverlays();
            PopulateExternalUsb();
        }

        private void HideExternalUsb()
        {
            if (_usbPanel != null) _usbPanel.SetActive(false);
        }

        private void PopulateExternalUsb()
        {
            if (_usbListRoot == null) return;
            var listRoot = _usbListRoot.transform;
            for (var i = listRoot.childCount - 1; i >= 0; i--)
                Destroy(listRoot.GetChild(i).gameObject);

            var width = ((RectTransform)listRoot).sizeDelta.x;
            var roots = MediaLibrary.ExternalStorageRoots();
            var allFiles = IsAllFilesAccess();

            if (roots.Count == 0)
            {
                var empty = CreateText(listRoot, "ExternalUsbNone",
                    allFiles
                        ? "No external USB / disk mounted. Plug it in, then press Rescan."
                        : "No external USB / disk mounted. Plug it in, grant All files access, press Rescan.",
                    17, TextAlignmentOptions.Center, TextDim);
                empty.textWrappingMode = TextWrappingModes.Normal;
                PlaceTopLeft(empty.rectTransform, 0f, 6f, width, 46f);

                var grant = CreateButton(listRoot, "ExternalUsbGrant", "Grant All files access", 0f, 62f,
                    width, 44f, RequestExternalUsbPermissions, RowFill, 17f);
                StyleRow(grant, TextAlignmentOptions.Center);
                return;
            }

            var row = 0;

            // Media permissions already allow listing a removable volume and
            // opening the media files on it, so the drive rows below stay
            // clickable in both states. All files access is only needed for
            // non-media files and the vault; keep the grant action available
            // but do not let it stand in front of the drive.
            if (!allFiles)
            {
                var warning = CreateText(listRoot, "ExternalUsbAccessWarn",
                    "All files access is OFF. Media files still list and play; grant access only if a folder looks empty.",
                    15, TextAlignmentOptions.Center, new Color(1f, 0.78f, 0.35f));
                warning.textWrappingMode = TextWrappingModes.Normal;
                PlaceTopLeft(warning.rectTransform, 0f, 2f, width, 52f);

                var grant = CreateButton(listRoot, "ExternalUsbGrant", "Grant All files access",
                    0f, 60f, width, 44f, RequestExternalUsbPermissions, RowFill, 17f);
                StyleRow(grant, TextAlignmentOptions.Center);

                row = 2;
            }

            var shown = 0;
            foreach (var root in roots)
            {
                var path = root;
                var name = PathNameLeaf(path);
                var label = Truncate(string.IsNullOrEmpty(name) ? path : name, 24) + "   " + Truncate(path, 46);
                var button = CreateButton(listRoot, "ExternalUsbRoot_" + shown, label,
                    0f, row * 50f + 6f, width, 44f,
                    () =>
                    {
                        HideExternalUsb();
                        NavigateTo(path);
                    },
                    RowFill, 17f);
                StyleRow(button, TextAlignmentOptions.Left);
                shown++;
                row++;
                if (shown >= 5) break;
            }

            var hint = CreateText(listRoot, "ExternalUsbHint",
                roots.Count + " external disk(s); choose one. Supported video + image files are listed inside.",
                14, TextAlignmentOptions.Left, TextDim);
            hint.textWrappingMode = TextWrappingModes.Normal;
            PlaceTopLeft(hint.rectTransform, 0f, row * 50f + 8f, width, 40f);
        }

        private static string PathNameLeaf(string path)
        {
            var trimmed = (path ?? "").Replace('\\', '/').TrimEnd('/');
            var slash = trimmed.LastIndexOf('/');
            return slash < 0 ? trimmed : trimmed.Substring(slash + 1);
        }

        /// <summary>
        /// Android scoped storage hides non-media files (.txt, .md and the
        /// encrypted .a180/.a180h vault) from a local folder until All files
        /// access is granted. Ask once after a clean install by opening the
        /// system toggle, so those files do not silently vanish from the
        /// browser; later launches rely on the header button and empty-folder
        /// hint instead of nagging every start.
        /// </summary>
        private void MaybeRequestAllFilesAccess()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (Application.platform != RuntimePlatform.Android || IsAllFilesAccess())
                return;

            const string key = "kuruplayer.allfiles.prompted";

            if (PlayerPrefs.GetInt(key, 0) != 0)
                return;

            PlayerPrefs.SetInt(key, 1);
            PlayerPrefs.Save();
            StartCoroutine(RequestAllFilesAccessRoutine());
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private IEnumerator RequestAllFilesAccessRoutine()
        {
            ShowToast("Allow All files access to see text, markdown and encrypted files in the browser.", 3.5f);
            yield return new WaitForSecondsRealtime(2f);

            if (!IsAllFilesAccess())
                RequestExternalUsbPermissions();
        }
#endif

        private void RequestExternalUsbPermissions()
        {
#if UNITY_ANDROID
            var sdk = 0;

            try
            {
                using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
                    sdk = version.GetStatic<int>("SDK_INT");
            }
            catch { }

            if (sdk < 30)
            {
                ShowToast("All files access is not needed on this Android version.", 2.5f);
                return;
            }

            if (IsAllFilesAccess())
            {
                // The panel can be stale if access was granted in Settings
                // before the button was pressed; say so instead of silently
                // doing nothing.
                ShowToast("All files access is already granted.", 2.5f);
                PopulateExternalUsb();
                return;
            }

            // Primary route: the vault bridge uses the activity context and
            // a documented fallback chain (per-app page, then the general
            // list, then app details).
            var started = false;

            try
            {
                started = VaultBridge.RequestAccess();
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] USB permission bridge failed: " + ex.Message);
            }

            Debug.Log("[KuruPlayer] All files access request: " +
                      (started ? "settings screen opened" : "bridge unavailable, trying intents"));

            if (!started)
            {
                try
                {
                    using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                    using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                    {
                        if (activity != null)
                        {
                            var packageName = activity.Call<string>("getPackageName");

                            // Quest exposes the app-specific page; some builds
                            // only resolve the general list, and a locked-down
                            // build only the app details page.
                            var actions = new[]
                            {
                                "android.settings.MANAGE_APP_ALL_FILES_ACCESS_PERMISSION",
                                "android.settings.MANAGE_ALL_FILES_ACCESS_PERMISSION",
                                "android.settings.APPLICATION_DETAILS_SETTINGS"
                            };

                            foreach (var action in actions)
                            {
                                try
                                {
                                    using (var intent = new AndroidJavaObject("android.content.Intent", action))
                                    using (var uri = new AndroidJavaClass("android.net.Uri")
                                               .CallStatic<AndroidJavaObject>("parse", "package:" + packageName))
                                    {
                                        intent.Call("setData", uri);
                                        intent.Call("addFlags", 0x10000000);   // NEW_TASK
                                        activity.Call("startActivity", intent);
                                    }

                                    started = true;
                                    break;
                                }
                                catch (Exception ex)
                                {
                                    Debug.LogWarning("[KuruPlayer] USB permission screen '" + action +
                                                     "' unavailable: " + ex.Message);
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[KuruPlayer] USB permission request failed: " + ex.Message);
                }
            }

            _usbGrantPending = true;
            _usbGrantOpenedAt = Time.unscaledTime;
            ShowToast(started
                ? "Opening Android settings. Turn on All files access, then come back."
                : "Could not open Android settings.", 3.5f);
#endif
        }

        private static bool IsAllFilesAccess()
        {
#if UNITY_ANDROID
            try
            {
                var sdk = 0;
                using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
                    sdk = version.GetStatic<int>("SDK_INT");
                if (sdk < 30) return true;
                using (var environment = new AndroidJavaClass("android.os.Environment"))
                    return environment.CallStatic<bool>("isExternalStorageManager");
            }
            catch { return false; }
#else
            return true;
#endif
        }

        // ------------------------------------------------------- processing plaque
        private Image _processingBarBg;
        private Image _processingBarFill;
        private float _processingBarWidth = 380f;

        private void BuildProcessingPanel(RectTransform root)
        {
            const float w = 460f;
            const float h = 150f;

            var panelImage = CreatePanel(root, "ProcessingPanel",
                (CanvasWidth - w) * 0.5f, (CanvasHeight - h) * 0.5f, w, h,
                FileMenuFill, 18f, true);
            panelImage.color = FileMenuFill;
            _processingPanel = panelImage.gameObject;

            _processingText = CreateText(panelImage.transform, "ProcessingText", "Processing...", 30,
                TextAlignmentOptions.Center, new Color(1f, 0.86f, 0.35f, 1f));
            _processingText.textWrappingMode = TextWrappingModes.Normal;
            PlaceTopLeft(_processingText.rectTransform, 24f, 24f, w - 48f, h - 48f);

            // Thin buffer-progress bar near the bottom edge; hidden unless
            // ShowProcessingProgress drives it (remote image buffering).
            _processingBarWidth = w - 80f;
            var barBg = CreateImage(panelImage.transform, "ProcessingBarBg",
                new Color(1f, 1f, 1f, 0.10f), 40f, h - 40f, _processingBarWidth, 10f);
            _processingBarBg = barBg;
            var fill = CreateImage(panelImage.transform, "ProcessingBarFill", AccentPurple,
                40f, h - 40f, 0f, 10f);
            _processingBarFill = fill;
            _processingBarBg.gameObject.SetActive(false);
            _processingBarFill.gameObject.SetActive(false);

            _processingPanel.SetActive(false);
        }

        public void ShowProcessing(string message)
        {
            if (_processingPanel == null) return;
            if (_processingText != null)
                _processingText.text = string.IsNullOrEmpty(message) ? "Processing..." : message;
            if (_processingBarBg != null) _processingBarBg.gameObject.SetActive(false);
            if (_processingBarFill != null) _processingBarFill.gameObject.SetActive(false);
            _processingPanel.SetActive(true);
            RaiseOverlays();
        }

        /// <summary>
        /// Same plaque with a buffered-transfer progress bar; the text carries
        /// percent / MB / speed from RemoteTransferJob.Format.
        /// </summary>
        public void ShowProcessingProgress(string message, float fraction)
        {
            if (_processingPanel == null) return;
            if (_processingText != null && !string.IsNullOrEmpty(message))
                _processingText.text = message;
            if (_processingBarBg != null)
                _processingBarBg.gameObject.SetActive(true);
            if (_processingBarFill != null)
            {
                _processingBarFill.gameObject.SetActive(true);
                var rect = _processingBarFill.rectTransform;
                rect.sizeDelta = new Vector2(Mathf.Clamp01(fraction) * _processingBarWidth, rect.sizeDelta.y);
            }
            _processingPanel.SetActive(true);
            RaiseOverlays();
        }

        public void HideProcessing()
        {
            _playbackProcessingShown = false;
            if (_processingPanel != null) _processingPanel.SetActive(false);
        }

        // The plaque shown while a stream is being prepared. Remote sources
        // already show "Opening..." while their URL is resolved; the player
        // prepare step (Emby/Jellyfin metadata + MVC/ISO probe + ExoPlayer
        // first frame) used to run with no overlay. If preparation takes
        // longer than a moment, "Processing..." appears and stays until the
        // first prepared frame or a prepare error.
        private const float PlaybackProcessingDelay = 0.2f;

        private void BeginPlaybackProcessing()
        {
            _playbackPreparing = true;
            _playbackPrepareStartedAt = Time.unscaledTime;
            var alreadyVisible = _processingPanel != null && _processingPanel.activeSelf;
            _playbackProcessingShown = alreadyVisible;
            if (alreadyVisible)
                ShowProcessing("Processing...");
        }

        private void FinishPlaybackProcessing()
        {
            var wasShown = _playbackProcessingShown;
            _playbackPreparing = false;
            _playbackProcessingShown = false;
            if (wasShown) HideProcessing();
        }

        private void TickPlaybackProcessing()
        {
            if (!_playbackPreparing) return;
            if (_video == null || _video.IsPrepared || _video.HasFailed || _video.IsFinished)
            {
                FinishPlaybackProcessing();
                return;
            }
            if (!_playbackProcessingShown &&
                Time.unscaledTime - _playbackPrepareStartedAt >= PlaybackProcessingDelay)
            {
                _playbackProcessingShown = true;
                ShowProcessing("Processing...");
            }
        }

        private void BuildSmbPanel(RectTransform root)
        {
            const float w = 980f;
            const float h = 760f;

            var panelImage = CreatePanel(root, "SmbPanel", (CanvasWidth - w) * 0.5f, (CanvasHeight - h) * 0.5f,
                w, h, PanelFill, 18f, true);
            var panel = (RectTransform)panelImage.transform;
            var smbRim = panelImage.transform.Find("Rim").GetComponent<Image>();
            if (smbRim != null) smbRim.color = new Color(1f, 0.58f, 0.05f, 1f);
            _smbPanel = panelImage.gameObject;
            _smbPanel.SetActive(false);

            var title = CreateText(panel, "SmbTitle", "SMB network", 24, TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(title.rectTransform, 18f, 12f, 300f, 32f);

            _smbStatus = CreateText(panel, "SmbStatus", "", 15, TextAlignmentOptions.Left, TextDim);
            _smbStatus.textWrappingMode = TextWrappingModes.Normal;
            PlaceTopLeft(_smbStatus.rectTransform, 330f, 16f, w - 348f - 120f, 56f);

            CreateButton(panel, "SmbClose", "Close", w - 110f, 12f, 90f, 32f, HideSmbPanel, RowFill, 15f);

            _smbAddress = _smbAddress ?? SmbFs.Scheme;

            _smbAddressText = AddSmbField(panel, "SmbAddress", w - 36f, 78f, "Address", EditSmbAddress);
            _smbUserText = AddSmbField(panel, "SmbUser", w - 36f, 124f, "User", EditSmbUser);
            _smbPasswordText = AddSmbField(panel, "SmbPassword", w - 36f, 170f, "Password", EditSmbPassword);
            _smbDomainText = AddSmbField(panel, "SmbDomain", w - 36f, 216f, "Domain", EditSmbDomain);
            RefreshSmbFields();

            var listRoot = new GameObject("SmbSharesAndDevices", typeof(RectTransform));
            listRoot.transform.SetParent(panel, false);
            var listRect = (RectTransform)listRoot.transform;
            listRect.anchorMin = listRect.anchorMax = new Vector2(0f, 1f);
            listRect.pivot = new Vector2(0f, 1f);
            listRect.anchoredPosition = new Vector2(18f, -272f);
            listRect.sizeDelta = new Vector2(w - 36f, 400f);
            _smbListRoot = listRoot;

            const float btnY = h - 74f;
            const float btnH = 52f;
            CreateButton(panel, "SmbDiscover", "Discover", 18f, btnY, 150f, btnH, StartDiscoverSmb, RowFill, 17f);
            CreateButton(panel, "SmbConnect", "Connect", 182f, btnY, 150f, btnH, SmbConnect, RowFill, 17f);
            CreateButton(panel, "SmbClear", "Clear", 346f, btnY, 110f, btnH, SmbClearCredentials, RowFill, 17f);
        }

        private TextMeshProUGUI AddSmbField(Transform parent, string name, float width, float y,
            string placeholder, Action act)
        {
            var button = CreateButton(parent, name + "Btn", "", 18f, y, width, 42f, act, RowFill, 17f);
            var label = button.GetComponentInChildren<TextMeshProUGUI>();
            if (label != null)
            {
                StyleRow(button, TextAlignmentOptions.Left);
                label.text = placeholder + "   ...";
            }
            return label;
        }

        private void EditSmbAddress() => ShowKeyboardField(
            "SMB address   smb://host/share   or   computer IP", _smbAddress,
            v => { _smbAddress = v; RefreshSmbFields(); },
            _smbAddressText, "Address", false, RefreshSmbFields);

        private void EditSmbUser() => ShowKeyboardField("SMB user (empty = guest, no password)", SmbFs.User,
            v => { SmbFs.User = v; RefreshSmbFields(); },
            _smbUserText, "User", false, RefreshSmbFields);

        private void EditSmbPassword() => ShowKeyboardField("SMB password", SmbFs.Password,
            v => { SmbFs.Password = v; RefreshSmbFields(); },
            _smbPasswordText, "Password", true, RefreshSmbFields);

        private void EditSmbDomain() => ShowKeyboardField("SMB domain (optional)", SmbFs.Domain,
            v => { SmbFs.Domain = v; RefreshSmbFields(); },
            _smbDomainText, "Domain", false, RefreshSmbFields);

        private void SmbClearCredentials()
        {
            SmbFs.User = ""; SmbFs.Password = ""; SmbFs.Domain = ""; RefreshSmbFields();
            // Recents keep their address; only wipe stored login/password/domain.
            foreach (var recent in _smbRecent)
            {
                recent.User = ""; recent.Password = ""; recent.Domain = "";
            }
            SaveSmbRecent();
            RebuildSmbList();
        }

        private void RefreshSmbFields()
        {
            var addr = string.IsNullOrEmpty(_smbAddress) ? SmbFs.Scheme : _smbAddress;
            if (_smbAddressText != null)
                _smbAddressText.text = FormatMiniField(_smbAddressText, "Address", addr, 52, false, addr);
            if (_smbUserText != null)
                _smbUserText.text = FormatMiniField(_smbUserText, "User",
                    SmbFs.User.Length == 0 ? "(guest)" : SmbFs.User, 40, false, SmbFs.User);
            if (_smbPasswordText != null)
                _smbPasswordText.text = FormatMiniField(_smbPasswordText, "Password",
                    SmbFs.Password.Length == 0 ? "(empty)" : new string('*', Math.Min(24, SmbFs.Password.Length)),
                    40, true, SmbFs.Password);
            if (_smbDomainText != null)
                _smbDomainText.text = FormatMiniField(_smbDomainText, "Domain",
                    SmbFs.Domain.Length == 0 ? "(optional)" : SmbFs.Domain, 40, false, SmbFs.Domain);
        }

        public void ShowSmbPanel()
        {
            try
            {
                if (_smbPanel == null) return;
                _smbPanel.SetActive(true);
                RaiseOverlays();
                if (string.IsNullOrEmpty(_smbAddress)) _smbAddress = SmbFs.Scheme;
                LoadSmbRecent();
                RefreshSmbFields();
                RebuildSmbList();

                if (!SmbFs.Supported)
                {
                    SetSmbStatus("SMB (SMBJ) is only supported on Android.");
                    return;
                }

                SmbFs.Prepare();
                SetSmbStatus("Discover SMB devices and pick one to see its shared folders. " +
                    "Or enter smb://PC/Share. User empty = guest (no password).");
            }
            catch (Exception ex)
            {
                SetSmbStatus("SMB open failed: " + ex.Message);
                Debug.LogWarning("[KuruPlayer] SMB panel failed: " + ex);
            }
        }
        private void HideSmbPanel()
        {
            if (_smbPanel != null) _smbPanel.SetActive(false);
        }

        private void SetSmbStatus(string message)
        {
            var text = message ?? "";
            // Multi-line (or very long) text is an error/stack detail: show it
            // in the big list area, keep one short line in the status label.
            if (text.IndexOf('\n') >= 0)
            {
                _smbErrorText = text;
                var line = text;
                var cut = line.IndexOf('\n');
                if (cut >= 0) line = line.Substring(0, cut);
                if (line.Length > 110) line = line.Substring(0, 110) + "...";
                if (_smbStatus != null) _smbStatus.text = line + "   (details below)";
                RebuildSmbList();
                return;
            }

            _smbErrorText = "";
            if (_smbStatus != null) _smbStatus.text = text;
            RebuildSmbList();
        }

        private void RebuildSmbList()
        {
            if (_smbListRoot == null) return;

            for (var i = _smbListRoot.transform.childCount - 1; i >= 0; i--)
                Destroy(_smbListRoot.transform.GetChild(i).gameObject);

            var width = ((RectTransform)_smbListRoot.transform).sizeDelta.x;

            if (_smbProbing)
            {
                var scan = CreateText(_smbListRoot.transform, "SmbProbing", "Probing shares...", 17,
                    TextAlignmentOptions.Center, TextDim);
                PlaceTopLeft(scan.rectTransform, 0f, 8f, width, 30f);
                return;
            }

            if (_smbShares != null && _smbShares.Count > 0)
            {
                var server = _smbSharesServer ?? "";
                var shownShares = 0;
                foreach (var shareName in _smbShares)
                {
                    if (shownShares >= 9) break;
                    var s = shareName;
                    var label = "Share   " + s;
                    var button = CreateButton(_smbListRoot.transform, "SmbShare_" + shownShares, label,
                        0f, shownShares * 44f, width, 40f, () =>
                        {
                            var target = SmbFs.Build(server, s, "");
                            _smbShares.Clear();
                            AddSmbRecent(target);
                            HideSmbPanel();
                            NavigateTo(target);
                        }, RowFill, 17f);
                    StyleRow(button, TextAlignmentOptions.Left);
                    shownShares++;
                }
                return;
            }

            if (_smbDiscovering)
            {
                var scan = CreateText(_smbListRoot.transform, "SmbScanning", "Scanning the network...", 17,
                    TextAlignmentOptions.Center, TextDim);
                PlaceTopLeft(scan.rectTransform, 0f, 8f, width, 30f);
                return;
            }

            var rowY = 0f;
            if (!string.IsNullOrEmpty(_smbErrorText))
            {
                var err = CreateText(_smbListRoot.transform, "SmbError", _smbErrorText, 14,
                    TextAlignmentOptions.TopLeft, SmbErrorColor);
                err.textWrappingMode = TextWrappingModes.Normal;
                PlaceTopLeft(err.rectTransform, 0f, 0f, width, 186f);
                rowY = 192f;
            }

            var shown = 0;

            // Four most recent locations; click to retry without re-entering.
            // A small X on each line removes just that address.
            const float delW = 46f;
            foreach (var recent in _smbRecent)
            {
                if (shown >= SmbRecentMax) break;
                var recentCapture = recent;
                var address = recent.Address ?? "";
                var label = "Recent   " + Truncate(address, 46);
                var rowTop = rowY + shown * 46f;
                var button = CreateButton(_smbListRoot.transform, "SmbRecent_" + shown, label,
                    0f, rowTop, width - delW - 6f, 42f, () => PickSmbRecent(recentCapture), RowFill, 17f);
                StyleRow(button, TextAlignmentOptions.Left);
                var remove = CreateButton(_smbListRoot.transform, "SmbRecentDel_" + shown, "X",
                    width - delW, rowTop, delW, 42f, () => RemoveSmbRecent(address), RowFill, 16f);
                StyleRow(remove, TextAlignmentOptions.Center);
                var delLabel = remove.GetComponentInChildren<TextMeshProUGUI>();
                if (delLabel != null) delLabel.margin = new Vector4(4f, 0f, 4f, 0f);
                shown++;
            }

            // Discovered devices come after recents if any room remains.
            foreach (var device in _smbDevices)
            {
                if (shown >= SmbRecentMax) break;
                var d = device;
                var name = !string.IsNullOrEmpty(d.Name) ? d.Name : d.Host;
                var address = !string.IsNullOrEmpty(d.Address) ? d.Address : d.Host;
                var label = string.Equals(name, address, StringComparison.OrdinalIgnoreCase)
                    ? address
                    : Truncate(name, 24) + "   " + address;
                var button = CreateButton(_smbListRoot.transform, "SmbDev_" + shown, label,
                    0f, rowY + shown * 46f, width, 42f, () => SmbConnectToDevice(d), RowFill, 17f);
                StyleRow(button, TextAlignmentOptions.Left);
                shown++;
            }

            if (shown == 0 && string.IsNullOrEmpty(_smbErrorText))
            {
                var none = CreateText(_smbListRoot.transform, "SmbNone",
                    "No recent or announced shares. Connect smb://host/share or a computer IP + share.", 17,
                    TextAlignmentOptions.Center, TextDim);
                none.textWrappingMode = TextWrappingModes.Normal;
                PlaceTopLeft(none.rectTransform, 0f, 8f, width, 30f);
                return;
            }

            RaiseOverlays();
        }
        private void StartDiscoverSmb()
        {
            try
            {
                if (_smbDiscovering || !SmbFs.Supported) return;

                RequestSmbPermissions();

                _smbDiscovering = true;
                _smbDiscovered = false;
                _smbDevices.Clear();
                _smbShares.Clear();
                SetSmbStatus("Discovering SMB devices on the network...");
                RebuildSmbList();

                SmbFs.Prepare();
                var thread = new System.Threading.Thread(() =>
                {
                    List<SmbFs.SmbDevice> list = new List<SmbFs.SmbDevice>();
                    var attached = false;
                    try
                    {
                        attached = AndroidJNI.AttachCurrentThread() == 0;
                        if (attached)
                            list = SmbFs.Discover(5000);
                    }
                    catch { }
                    finally
                    {
                        if (attached)
                        {
                            try { AndroidJNI.DetachCurrentThread(); } catch { }
                        }
                    }

                    _smbDevices = list;
                    _smbDiscovering = false;
                    _smbDiscovered = true;
                });
                thread.IsBackground = true;
                thread.Start();
            }
            catch (Exception ex)
            {
                _smbDiscovering = false;
                _smbDiscovered = true;
                _smbDevices = new List<SmbFs.SmbDevice>();
                SetSmbStatus("SMB discovery failed: " + ex.Message);
                Debug.LogWarning("[KuruPlayer] SMB discovery failed: " + ex);
            }
        }

        private static void RequestSmbPermissions()
        {
#if UNITY_ANDROID
            if (Application.platform != RuntimePlatform.Android)
                return;

            const string nearby = "android.permission.NEARBY_WIFI_DEVICES";
            var sdk = 0;
            try
            {
                using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
                    sdk = version.GetStatic<int>("SDK_INT");
            }
            catch { }

            if (sdk >= 33 && !UnityEngine.Android.Permission.HasUserAuthorizedPermission(nearby))
                UnityEngine.Android.Permission.RequestUserPermission(nearby);
#endif
        }

        private void SmbConnect()
        {
            try
            {
                SmbConnectCore();
            }
            catch (Exception ex)
            {
                SetSmbStatus("SMB error: " + ex.Message);
                Debug.LogWarning("[KuruPlayer] SMB connect failed: " + ex);
            }
        }

        private void SmbConnectCore()
        {
            var raw = (_smbAddress ?? "").Trim();
            if (raw.Length == 0)
            {
                SetSmbStatus("Enter smb://host/share, a computer name, or an IP address.");
                return;
            }

            string server, share, rel, error;
            var smbPath = SmbFs.ConvertToSmb(raw);

            // A bare host (smb://PC or smb://192.168.1.5) opens the device's
            // share list, the same as picking a discovered device.
            if (SmbFs.TryParseHost(smbPath, out var hostOnly))
            {
                _smbAddress = SmbFs.BuildHostRoot(hostOnly);
                RefreshSmbFields();
                ProbeSharesAsync(hostOnly);
                return;
            }

            if (!SmbFs.TryParse(smbPath, out server, out share, out rel, out error))
            {
                SetSmbStatus(error + "   e.g. smb://host/share");
                return;
            }

            if (string.IsNullOrEmpty(share))
            {
                AddSmbRecent(smbPath);
                ProbeSharesAsync(server);
                return;
            }

            var target = SmbFs.Build(server, share, rel);
            AddSmbRecent(target);   // recent location; credentials are NOT stored
            HideSmbPanel();
            NavigateTo(target);

            if (SmbFs.LastError != null && SmbFs.LastError.Length > 0)
            {
                var message = SmbFs.LastError;
                ShowSmbPanel();
                SetSmbStatus(message + "\n\nCheck: share name (not C:\\folder), Windows user + password, " +
                    "File and printer sharing, same LAN.");
                ShowToast("SMB failed. Details are shown in the SMB window.", 3f);
                return;
            }

            _smbErrorText = "";
        }

        private void SmbConnectToDevice(SmbFs.SmbDevice device)
        {
            var host = !string.IsNullOrEmpty(device.Address) ? device.Address : device.Host;
            _smbAddress = SmbFs.BuildHostRoot(host);
            RefreshSmbFields();
            // Picking a discovered computer opens its share list. With empty
            // User/Password the Java bridge tries guest with no password; if
            // the server rejects it the window asks for a login and password.
            ProbeSharesAsync(host);
        }

        // ------------------------------------------------------------ share probe
        private void ProbeSharesAsync(string server)
        {
            try
            {
                if (_smbProbing) return;

                _smbProbing = true;
                _smbProbed = false;
                _smbProbeServer = server;
                _smbProbedShares.Clear();
                var who = string.IsNullOrEmpty(SmbFs.User) || string.Equals(SmbFs.User, "guest", StringComparison.OrdinalIgnoreCase)
                    ? "guest" : SmbFs.User;
                SetSmbStatus("Looking for shared folders on " + server + " as " + who + "...");
                RebuildSmbList();

                SmbFs.Prepare();
                var thread = new System.Threading.Thread(() =>
                {
                    List<string> shares = new List<string>();
                    var attached = false;
                    try
                    {
                        attached = AndroidJNI.AttachCurrentThread() == 0;
                        if (attached)
                            shares = SmbFs.ProbeShares(server);
                    }
                    catch { }
                    finally
                    {
                        if (attached)
                        {
                            try { AndroidJNI.DetachCurrentThread(); } catch { }
                        }
                    }

                    _smbProbedShares = shares;
                    _smbProbing = false;
                    _smbProbed = true;
                });
                thread.IsBackground = true;
                thread.Start();
            }
            catch (Exception ex)
            {
                _smbProbing = false;
                _smbProbed = false;
                SetSmbStatus("SMB share search failed: " + ex.Message);
                Debug.LogWarning("[KuruPlayer] SMB share probe failed: " + ex);
            }
        }

        // ---------------------------------------------------- UPnP (DMC + DMR)
        //
        // The app is both a receiver (AmbientUPnPRenderer) and a controller:
        // this panel discovers MediaServers, browses their ContentDirectory
        // tree and either plays an item locally or casts it to a discovered
        // MediaRenderer through AVTransport.

        private void BuildUPnPPanel(RectTransform root)
        {
            const float w = 640f;
            const float h = 660f;
            const float pad = 18f;

            var panelImage = CreatePanel(root, "UPnPPanel",
                (CanvasWidth - w) * 0.5f, (CanvasHeight - h) * 0.5f, w, h,
                PanelFill, 18f, true);
            panelImage.color = PanelFill;
            var upnpRim = panelImage.transform.Find("Rim").GetComponent<Image>();
            if (upnpRim != null) upnpRim.color = new Color(1f, 0.58f, 0.05f, 1f);
            _UPnPPanel = panelImage.gameObject;

            var title = CreateText(panelImage.transform, "UPnPTitle", "DLNA / UPnP browser", 24,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(title.rectTransform, pad, 12f, 300f, 32f);

            CreateButton(panelImage.transform, "UPnPClose", "Close", w - 108f, 12f, 88f, 30f,
                HideUPnPPanel, RowFill, 14.5f);

            var receiverBtn = CreateButton(panelImage.transform, "UPnPReceiver", "Receiver: OFF",
                w - 236f, 12f, 120f, 30f, ToggleUPnPReceiver, RowFill, 12.5f);
            _UPnPReceiverLabel = receiverBtn.GetComponentInChildren<TextMeshProUGUI>();

            var target = CreateButton(panelImage.transform, "UPnPTarget", "Play on: This device",
                pad, 54f, w - pad * 2f, 38f, CycleUPnPTarget, RowFill, 15.5f);
            StyleRow(target, TextAlignmentOptions.Left);
            _UPnPTargetLabel = target.GetComponentInChildren<TextMeshProUGUI>();

            var path = CreateText(panelImage.transform, "UPnPPath", "Servers", 13.5f,
                TextAlignmentOptions.Left, TextDim);
            PlaceTopLeft(path.rectTransform, pad, 98f, w - pad * 2f, 22f);
            _UPnPPathLabel = path;

            CreateButton(panelImage.transform, "UPnPUp", "Up", pad, 124f, 84f, 30f, UPnPGoUp, RowFill, 14.5f);
            CreateButton(panelImage.transform, "UPnPRescan", "Rescan", pad + 92f, 124f, 96f, 30f,
                UPnPRescan, RowFill, 14.5f);

            var status = CreateText(panelImage.transform, "UPnPStatus", "", 14f,
                TextAlignmentOptions.Left, new Color(1f, 0.78f, 0.35f));
            status.textWrappingMode = TextWrappingModes.Normal;
            PlaceTopLeft(status.rectTransform, pad, 160f, w - pad * 2f, 36f);
            _UPnPStatus = status;

            // Remote transport row: Play / Pause / Stop for the selected
            // target (or the local player when no target is set).
            var playBtn = CreateButton(panelImage.transform, "UPnPPlay", "Play", pad, 200f, 92f, 28f,
                () => UPnPTransportAction("Play"), RowFill, 14f);
            var pauseBtn = CreateButton(panelImage.transform, "UPnPPause", "Pause", pad + 94f, 200f, 92f, 28f,
                () => UPnPTransportAction("Pause"), RowFill, 14f);
            var stopBtn = CreateButton(panelImage.transform, "UPnPStop", "Stop", pad + 188f, 200f, 92f, 28f,
                () => UPnPTransportAction("Stop"), RowFill, 14f);
            _UPnPPlayLabel = playBtn.GetComponentInChildren<TextMeshProUGUI>();
            _UPnPPauseLabel = pauseBtn.GetComponentInChildren<TextMeshProUGUI>();
            _UPnPStopLabel = stopBtn.GetComponentInChildren<TextMeshProUGUI>();

            // Volume stepper row.
            var volLabel = CreateText(panelImage.transform, "UPnPVolLabel", "Vol", 13.5f,
                TextAlignmentOptions.Left, TextDim);
            PlaceTopLeft(volLabel.rectTransform, pad, 234f, 44f, 16f);
            var volValue = CreateText(panelImage.transform, "UPnPVolValue", "50%", 13.5f,
                TextAlignmentOptions.Right, TextDim);
            PlaceTopLeft(volValue.rectTransform, w - pad * 2f - 104f, 234f, 104f, 16f);
            _UPnPVolValue = volValue;
            var volMinus = CreateButton(panelImage.transform, "UPnPVolMinus", "-", pad + 150f, 232f, 36f, 22f,
                () => UPnPVolumeStep(-1), RowFill, 14f);
            var volPlus = CreateButton(panelImage.transform, "UPnPVolPlus", "+", pad + 192f, 232f, 36f, 22f,
                () => UPnPVolumeStep(1), RowFill, 14f);

            // Progress bar row: a button spanning the list width; clicking
            // it seeks the active playback to the tapped fraction.
            var progressBtn = CreateButton(panelImage.transform, "UPnPProgress", "0:00 / 0:00", pad, 260f,
                w - pad * 2f, 28f, UPnPSeekFromProgress, RowFill, 14f);
            _UPnPProgressRect = (RectTransform)progressBtn.gameObject.transform;
            _UPnPProgressTime = progressBtn.GetComponentInChildren<TextMeshProUGUI>();
            if (_UPnPProgressTime != null)
            {
                _UPnPProgressTime.text = "0:00 / 0:00";
                // Time sits in the upper part of the button; the thin bar
                // runs along its bottom edge so they never overlap.
                PlaceTopLeft(_UPnPProgressTime.rectTransform, 0f, 0f, w - pad * 2f, 22f);
                _UPnPProgressTime.fontSize = 13.5f;
            }

            CreateImage(progressBtn.transform, "UPnPProgressTrack", new Color(1f, 1f, 1f, 0.14f),
                0f, 21f, w - pad * 2f, 5f);
            var fill = CreateImage(progressBtn.transform, "UPnPProgressFill", AccentCyan,
                0f, 21f, 0f, 5f);
            _UPnPProgressFill = fill;

            var listGo = new GameObject("UPnPListRoot", typeof(RectTransform));
            listGo.transform.SetParent(panelImage.transform, false);
            _UPnPListRoot = (RectTransform)listGo.transform;
            _UPnPListRoot.anchorMin = new Vector2(0f, 1f);
            _UPnPListRoot.anchorMax = new Vector2(0f, 1f);
            _UPnPListRoot.pivot = new Vector2(0f, 1f);
            _UPnPListRoot.anchoredPosition = new Vector2(pad, -300f);
            _UPnPListRoot.sizeDelta = new Vector2(w - pad * 2f, 42f * UPnPRowsPerPage);

            // Wider draggable scrollbar in the right gutter of the list.
            _UPnPScrollBar = CreateScrollBar(panelImage.transform, "UPnPScrollBar",
                pad + (w - pad * 2f) - ScrollBarWidth, 300f, ScrollBarWidth, 42f * UPnPRowsPerPage - 2f);

            _UPnPPanel.SetActive(false);
        }

        private void ShowUPnPPanel()
        {
            if (_UPnPPanel == null) return;

            _UPnPPanel.SetActive(true);
            _UPnPOpen = true;
            RaiseOverlays();

            var running = UPnPControlPoint.Start();
            if (running)
                UPnPControlPoint.Search();

            _UPnPDevices = UPnPControlPoint.ListDevices();
            UPnPControlPoint.TakeControlResult();
            _UPnPItems.Clear();
            _UPnPBrowseToken = 0;
            _UPnPPage = 0;
            _UPnPServerPage = 0;
            _UPnPRefreshTimer = 0f;
            _UPnPSearchTimer = 0f;
            _UPnPRemoteTransport = null;
            _UPnPRemoteTransportTimer = 0f;

            RestoreUPnPState();

            UpdateUPnPHeader();
            RefreshUPnPTransportUI();

            if (_UPnPLocalMode)
            {
                // Land back in the local folder the window was closed on.
                LoadLocalFolder(_UPnPLocalPath);
                return;
            }

            if (!string.IsNullOrEmpty(_UPnPServerUdn))
            {
                // Land back in the server folder the window was closed on.
                StartUPnPBrowse(_UPnPObjectId);
                return;
            }

            SetUPnPStatus(running ? "Searching for UPnP servers..." : "UPnP control point unavailable.");
            PopulateUPnPPanel();
        }

        private void HideUPnPPanel()
        {
            if (_UPnPPanel != null)
                _UPnPPanel.SetActive(false);

            _UPnPOpen = false;
            _UPnPBrowseToken = 0;

            // Remember where the window was so reopening resumes there.
            // Playback is deliberately left running: a cast to a remote
            // device, or the headset's own renderer, keeps playing.
            SaveUPnPState();
        }

        private void ToggleUPnPReceiver()
        {
            if (UPnPReceiver.Instance == null)
            {
                SetUPnPStatus("UPnP receiver is unavailable.");
                return;
            }

            if (UPnPReceiver.Instance.IsRendererRunning())
            {
                UPnPReceiver.Instance.StopRenderer();
                UPnPReceiver.ReceiverEnabled = false;
                SetUPnPStatus("Receiver stopped.");
            }
            else
            {
                UPnPReceiver.Instance.StartRenderer("Kürü");
                UPnPReceiver.ReceiverEnabled = true;
                SetUPnPStatus("Receiver started - controllers can find \"Kürü\".");
            }

            RefreshUPnPReceiverLabel();
        }

        private void RefreshUPnPReceiverLabel()
        {
            if (_UPnPReceiverLabel == null) return;

            var on = UPnPReceiver.Instance != null && UPnPReceiver.Instance.IsRendererRunning();
            _UPnPReceiverLabel.text = on ? "Receiver: ON" : "Receiver: OFF";
            SetToggleState(_UPnPReceiverLabel, on);
        }

        private void UpdateUPnPHeader()
        {
            if (_UPnPTargetLabel != null)
                _UPnPTargetLabel.text = "Play on: " + (_UPnPTargetUdn.Length == 0 ? "This device" : _UPnPTargetName);

            RefreshUPnPReceiverLabel();

            if (_UPnPPathLabel != null)
            {
                if (_UPnPLocalMode)
                    _UPnPPathLabel.text = LocalBreadcrumb();
                else
                    _UPnPPathLabel.text = string.IsNullOrEmpty(_UPnPServerUdn)
                        ? "Media servers"
                        : "Server: " + _UPnPServerName + "   /   " + UPnPBreadcrumb();
            }
        }

        private string LocalBreadcrumb()
        {
            var root = MediaLibrary.RootPath;
            var path = _UPnPLocalPath ?? "";

            if (!string.IsNullOrEmpty(root) && path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                path = path.Length == root.Length ? "/" : path.Substring(root.Length);

            return "Local: " + path;
        }

        private string UPnPBreadcrumb()
        {
            if (_UPnPObjectStack.Count == 0)
                return "Root";

            return "Folder " + (_UPnPObjectStack.Count + 1);
        }

        private void CycleUPnPTarget()
        {
            _UPnPRemoteTransport = null;
            _UPnPRemoteTransportTimer = 0f;
            _UPnPLastRemoteSeekAt = -10f;

            var udns = new List<string> { "" };
            var names = new List<string> { "This device" };

            if (_UPnPDevices != null && _UPnPDevices.renderers != null)
            {
                foreach (var renderer in _UPnPDevices.renderers)
                {
                    if (renderer == null || string.IsNullOrEmpty(renderer.udn)) continue;

                    // Our own receiver would loop the stream back through the
                    // LAN; "This device" already plays it directly.
                    if (!string.IsNullOrEmpty(renderer.name) &&
                        (renderer.name.IndexOf("Kürü", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         renderer.name.IndexOf("KuruPlayer", StringComparison.OrdinalIgnoreCase) >= 0))
                        continue;

                    udns.Add(renderer.udn);
                    names.Add(string.IsNullOrEmpty(renderer.name) ? "UPnP renderer" : renderer.name);
                }
            }

            var current = udns.IndexOf(_UPnPTargetUdn);
            if (current < 0) current = 0;

            var next = (current + 1) % udns.Count;
            _UPnPTargetUdn = udns[next];
            _UPnPTargetName = names[next];

            if (_UPnPTargetUdn.Length > 0)
                SetUPnPStatus("Casting to " + _UPnPTargetName + ". Pick an item to play there.");
            else
                SetUPnPStatus("Playing on this headset.");

            UpdateUPnPHeader();
        }

        private void UPnPRescan()
        {
            _UPnPRefreshTimer = 0f;
            _UPnPSearchTimer = 0f;

            if (_UPnPLocalMode)
            {
                LoadLocalFolder(_UPnPLocalPath);
                return;
            }

            _UPnPDevices = UPnPControlPoint.ListDevices();

            // Always re-issue the M-SEARCH: a device-type-only search (the old
            // behaviour) never reaches Windows Media Player Sharing.
            UPnPControlPoint.Search();

            if (string.IsNullOrEmpty(_UPnPServerUdn))
            {
                PopulateUPnPPanel();
                SetUPnPStatus("Searching for UPnP servers...");
            }
            else
            {
                StartUPnPBrowse(_UPnPObjectId);
            }
        }

        private void UPnPChangePage(int delta)
        {
            var serversMode = string.IsNullOrEmpty(_UPnPServerUdn) && !_UPnPLocalMode;
            UPnPSetPage((serversMode ? _UPnPServerPage : _UPnPPage) + delta);
        }

        private int CountUPnPServers()
        {
            if (_UPnPDevices == null || _UPnPDevices.servers == null)
                return 0;

            var count = 0;
            foreach (var server in _UPnPDevices.servers)
            {
                if (server != null && !string.IsNullOrEmpty(server.udn))
                    count++;
            }
            return count;
        }

        private void UPnPSetPage(int page)
        {
            if (_UPnPPanel == null || !_UPnPPanel.activeSelf)
                return;

            if (string.IsNullOrEmpty(_UPnPServerUdn) && !_UPnPLocalMode)
            {
                // The first row is always the local catalog entry.
                var pages = Mathf.Max(1, Mathf.CeilToInt((1 + CountUPnPServers()) / (float)UPnPRowsPerPage));
                page = Mathf.Clamp(page, 0, pages - 1);
                if (page == _UPnPServerPage)
                    return;
                _UPnPServerPage = page;
            }
            else
            {
                var pages = Mathf.Max(1, Mathf.CeilToInt(_UPnPItems.Count / (float)UPnPRowsPerPage));
                page = Mathf.Clamp(page, 0, pages - 1);
                if (page == _UPnPPage)
                    return;
                _UPnPPage = page;
            }

            PopulateUPnPPanel();
        }

        private bool TryBeginUPnPScrollDrag()
        {
            if (_UPnPPanel == null || !_UPnPPanel.activeSelf || _UPnPScrollBar == null)
                return false;

            int pages;
            int current;
            if (string.IsNullOrEmpty(_UPnPServerUdn) && !_UPnPLocalMode)
            {
                pages = Mathf.Max(1, Mathf.CeilToInt((1 + CountUPnPServers()) / (float)UPnPRowsPerPage));
                current = _UPnPServerPage;
            }
            else
            {
                pages = Mathf.Max(1, Mathf.CeilToInt(_UPnPItems.Count / (float)UPnPRowsPerPage));
                current = _UPnPPage;
            }

            return BeginPagedScrollDrag(_UPnPScrollBar, current, pages, UPnPSetPage);
        }

        private void UPnPGoUp()
        {
            if (_UPnPLocalMode)
            {
                var localParent = MediaLibrary.ParentOf(_UPnPLocalPath);
                if (string.IsNullOrEmpty(localParent) || !MediaLibrary.IsInsideStorage(localParent))
                {
                    // Leaving the catalog returns to the server list.
                    _UPnPLocalMode = false;
                    _UPnPLocalPath = "";
                    _UPnPLocalFiles.Clear();
                    _UPnPItems.Clear();
                    _UPnPObjectStack.Clear();
                    _UPnPPage = 0;
                    UpdateUPnPHeader();
                    PopulateUPnPPanel();
                    return;
                }

                LoadLocalFolder(localParent);
                return;
            }

            if (string.IsNullOrEmpty(_UPnPServerUdn)) return;

            if (_UPnPObjectStack.Count == 0)
            {
                _UPnPServerUdn = "";
                _UPnPObjectId = "0";
                _UPnPItems.Clear();
                _UPnPBrowseToken = 0;
                _UPnPPage = 0;
                UpdateUPnPHeader();
                PopulateUPnPPanel();
                return;
            }

            var parent = _UPnPObjectStack[_UPnPObjectStack.Count - 1];
            _UPnPObjectStack.RemoveAt(_UPnPObjectStack.Count - 1);
            StartUPnPBrowse(parent);
        }

        private void SelectUPnPServer(UPnPDeviceEntry server)
        {
            if (server == null) return;

            _UPnPLocalMode = false;
            _UPnPLocalFiles.Clear();
            _UPnPServerUdn = server.udn ?? "";
            _UPnPServerName = string.IsNullOrEmpty(server.name) ? "UPnP server" : server.name;
            _UPnPObjectId = "0";
            _UPnPObjectStack.Clear();
            _UPnPPage = 0;
            UpdateUPnPHeader();
            StartUPnPBrowse("0");
        }

        private void StartUPnPBrowse(string objectId)
        {
            if (string.IsNullOrEmpty(_UPnPServerUdn)) return;

            _UPnPObjectId = string.IsNullOrEmpty(objectId) ? "0" : objectId;
            _UPnPPage = 0;
            _UPnPItems.Clear();
            SetUPnPStatus("Browsing " + _UPnPServerName + "...");

            _UPnPBrowseToken = UPnPControlPoint.Browse(_UPnPServerUdn, _UPnPObjectId);
            if (_UPnPBrowseToken == 0)
                SetUPnPStatus("Cannot start the browse request.");

            PopulateUPnPPanel();
        }

        /// <summary>Called from AppUI.Update; polls discovery and browse jobs.</summary>
        private void TickUPnP()
        {
            if (!_UPnPOpen) return;

            // Remote transport: the Java side caches the snapshot on its
            // single SOAP worker thread, so this only reads a string and
            // repaints the bar.
            if (_UPnPTargetUdn.Length > 0)
            {
                _UPnPRemoteTransportTimer -= Time.unscaledDeltaTime;
                if (_UPnPRemoteTransportTimer <= 0f)
                {
                    // Routine polling stays slow so fragile renderers are not
                    // flooded; after a command the timer is shortened so the
                    // fresh state appears at once.
                    _UPnPRemoteTransportTimer = 2f;
                    UPnPControlPoint.RequestTransportState(_UPnPTargetUdn);
                    ApplyUPnPTransportSnapshot(UPnPControlPoint.TakeTransportState());
                }
            }
            else
            {
                _UPnPRemoteTransport = null;
            }

            // A finished remote command comes with a snapshot that was
            // refreshed after it, so apply that immediately and surface any
            // failure instead of silently ignoring the tap.
            var controlResult = UPnPControlPoint.TakeControlResult();
            if (controlResult != null)
            {
                if (!string.IsNullOrEmpty(controlResult.udn) &&
                    controlResult.udn != _UPnPTargetUdn)
                {
                    // Belongs to a renderer that is no longer selected.
                }
                else
                {
                    if (!controlResult.ok)
                    {
                        var failedAction = string.IsNullOrEmpty(controlResult.action)
                            ? "UPnP command"
                            : controlResult.action;
                        var reason = string.IsNullOrEmpty(controlResult.error)
                            ? "target did not respond"
                            : controlResult.error;
                        SetUPnPStatus(failedAction + " failed: " + reason);
                        Debug.LogWarning("[KuruPlayer] UPnP " + failedAction + " failed: " + reason);
                    }

                    if (_UPnPTargetUdn.Length > 0)
                    {
                        ApplyUPnPTransportSnapshot(UPnPControlPoint.TakeTransportState());
                        _UPnPRemoteTransportTimer = 2f;
                    }
                }
            }

            RefreshUPnPTransportUI();

            _UPnPRefreshTimer += Time.unscaledDeltaTime;
            if (_UPnPRefreshTimer >= 2f)
            {
                _UPnPRefreshTimer = 0f;

                if (UPnPControlPoint.IsRunning())
                {
                    _UPnPDevices = UPnPControlPoint.ListDevices();

                    // A restored target can be gone after a reboot; fall back
                    // to this device once the renderer list is populated.
                    if (_UPnPTargetUdn.Length > 0 &&
                        _UPnPDevices != null && _UPnPDevices.renderers != null &&
                        _UPnPDevices.renderers.Length > 0)
                    {
                        var found = false;
                        foreach (var renderer in _UPnPDevices.renderers)
                        {
                            if (renderer == null || renderer.udn != _UPnPTargetUdn) continue;
                            found = true;
                            if (!string.IsNullOrEmpty(renderer.name))
                                _UPnPTargetName = renderer.name;
                            break;
                        }

                        if (!found)
                        {
                            _UPnPTargetUdn = "";
                            _UPnPTargetName = "This device";
                            _UPnPRemoteTransport = null;
                        }
                    }

                    UpdateUPnPHeader();

                    // Rebuild the server list while it is on screen so a
                    // server that answers late appears without a manual scan.
                    if (string.IsNullOrEmpty(_UPnPServerUdn) && !_UPnPLocalMode)
                        PopulateUPnPPanel();
                }
            }

            // Servers appear from a Multicast NOTIFY or a search reply; Windows
            // Media Player Sharing can take several seconds. Repeat the
            // M-SEARCH while nothing is selected so it is never missed.
            if (string.IsNullOrEmpty(_UPnPServerUdn) &&
                UPnPControlPoint.IsRunning() &&
                _UPnPDevices != null &&
                (_UPnPDevices.servers == null || _UPnPDevices.servers.Length == 0))
            {
                _UPnPSearchTimer += Time.unscaledDeltaTime;
                if (_UPnPSearchTimer >= 6f)
                {
                    _UPnPSearchTimer = 0f;
                    UPnPControlPoint.Search();
                }
            }

            if (_UPnPBrowseToken == 0) return;

            var result = UPnPControlPoint.TakeBrowse(_UPnPBrowseToken);
            if (result == null) return;

            _UPnPBrowseToken = 0;

            if (!result.ok)
            {
                SetUPnPStatus(string.IsNullOrEmpty(result.error) ? "Browse failed." : result.error);
                PopulateUPnPPanel();
                return;
            }

            _UPnPItems.Clear();
            if (result.items != null)
            {
                foreach (var item in result.items)
                {
                    if (item == null) continue;

                    // Images have their own local viewer and a UPnP still is
                    // rarely worth a dead button in the list.
                    if (!item.container && !string.IsNullOrEmpty(item.mime) &&
                        item.mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                        continue;

                    _UPnPItems.Add(item);
                }
            }

            SetUPnPStatus(_UPnPItems.Count == 0 ? "This folder is empty." : "");
            PopulateUPnPPanel();
        }

        private void PopulateUPnPPanel()
        {
            if (_UPnPListRoot == null) return;

            for (var i = _UPnPListRoot.childCount - 1; i >= 0; i--)
                Destroy(_UPnPListRoot.GetChild(i).gameObject);

            var width = _UPnPListRoot.sizeDelta.x;
            var rowWidth = width - ScrollBarRowInset;

            if (string.IsNullOrEmpty(_UPnPServerUdn) && !_UPnPLocalMode)
            {
                PopulateUPnPServers(rowWidth);
                return;
            }

            var pages = Mathf.Max(1, Mathf.CeilToInt(_UPnPItems.Count / (float)UPnPRowsPerPage));
            _UPnPPage = Mathf.Clamp(_UPnPPage, 0, pages - 1);
            var start = _UPnPPage * UPnPRowsPerPage;

            for (var i = 0; i < UPnPRowsPerPage; i++)
            {
                var index = start + i;
                if (index >= _UPnPItems.Count) break;

                var entry = _UPnPItems[index];
                var title = string.IsNullOrEmpty(entry.title) ? "(untitled)" : entry.title;
                var label = entry.container
                    ? ">  " + Truncate(title, 46)
                    : "    " + Truncate(title, 42) + UPnPItemSuffix(entry);

                var captured = entry;
                var button = CreateButton(_UPnPListRoot, "UPnPRow" + i, label,
                    0f, i * 42f, rowWidth, 38f, () => UPnPOpen(captured), RowFill, 15.5f);
                StyleRow(button, TextAlignmentOptions.Left);
            }

            UpdateScrollBar(_UPnPScrollBar, _UPnPPage, pages);

            if (_UPnPItems.Count > UPnPRowsPerPage)
                SetUPnPStatus($"{_UPnPItems.Count} item(s)   page {_UPnPPage + 1}/{pages}");

            RaiseOverlays();
        }

        private void PopulateUPnPServers(float width)
        {
            var serverList = new List<UPnPDeviceEntry>();
            if (_UPnPDevices != null && _UPnPDevices.servers != null)
            {
                foreach (var server in _UPnPDevices.servers)
                {
                    if (server != null && !string.IsNullOrEmpty(server.udn))
                        serverList.Add(server);
                }
            }

            // Row 0 is the local catalog; the remaining rows are discovered servers.
            var total = 1 + serverList.Count;
            var pages = Mathf.Max(1, Mathf.CeilToInt(total / (float)UPnPRowsPerPage));
            _UPnPServerPage = Mathf.Clamp(_UPnPServerPage, 0, pages - 1);
            var start = _UPnPServerPage * UPnPRowsPerPage;
            var end = Mathf.Min(total, start + UPnPRowsPerPage);

            for (var index = start; index < end; index++)
            {
                var row = index - start;
                if (index == 0)
                {
                    // The first row opens the headset's own catalog, so files can be
                    // picked here without leaving the window.
                    var localButton = CreateButton(_UPnPListRoot, "UPnPLocalEntry", ">  Local files (this device)",
                        0f, row * 42f, width, 38f, OpenLocalCatalog, RowFill, 16f);
                    StyleRow(localButton, TextAlignmentOptions.Left);
                    continue;
                }

                var server = serverList[index - 1];
                var captured = server;
                var name = string.IsNullOrEmpty(server.name) ? "UPnP server" : server.name;
                var button = CreateButton(_UPnPListRoot, "UPnPServer" + index, Truncate(name, 58),
                    0f, row * 42f, width, 38f, () => SelectUPnPServer(captured), RowFill, 16f);
                StyleRow(button, TextAlignmentOptions.Left);
            }

            UpdateScrollBar(_UPnPScrollBar, _UPnPServerPage, pages);

            if (serverList.Count == 0 && _UPnPServerPage == 0)
            {
                if (_UPnPDevices == null)
                {
                    SetUPnPStatus("UPnP control point unavailable.");
                }
                else if (!_UPnPDevices.running)
                {
                    SetUPnPStatus("UPnP control point is not running. Press Rescan.");
                }
                else
                {
                    // Show what the discovery loop actually saw: an empty list
                    // with replies means the descriptions were rejected, an
                    // empty list without replies means SSDP never reached the
                    // network. That distinction is otherwise invisible.
                    var ip = string.IsNullOrEmpty(_UPnPDevices.localIp) ? "no LAN IPv4" : _UPnPDevices.localIp;
                    var note = string.IsNullOrEmpty(_UPnPDevices.note) ? "" : "  " + _UPnPDevices.note;
                    SetUPnPStatus("No MediaServers. Replies: " + _UPnPDevices.responses +
                                  "   LAN: " + ip + note + "   Rescan to retry.");
                }
            }
            else
                SetUPnPStatus("");

            RaiseOverlays();
        }

        private static string UPnPItemSuffix(UPnPBrowseEntry entry)
        {
            if (entry.size <= 0) return "";

            var mb = entry.size / (1024f * 1024f);
            return mb >= 1f ? $"   {mb:0} MB" : "";
        }

        private void UPnPOpen(UPnPBrowseEntry entry)
        {
            if (entry == null) return;

            if (_UPnPLocalMode)
            {
                if (entry.container)
                {
                    LoadLocalFolder(entry.uri);
                    return;
                }

                // Local files play on this headset, or are served over the LAN
                // when a remote renderer is the current target.
                if (_UPnPLocalFiles.TryGetValue(entry.uri ?? "", out var media) && media != null)
                {
                    if (_UPnPTargetUdn.Length > 0)
                    {
                        CastLocalFileToRenderer(media);
                        return;
                    }

                    Play(media);
                    ShowToast("Playing: " + (string.IsNullOrEmpty(entry.title) ? "file" : entry.title), 2.5f);
                }
                return;
            }

            if (entry.container)
            {
                _UPnPObjectStack.Add(_UPnPObjectId);
                StartUPnPBrowse(entry.id);
                UpdateUPnPHeader();
                return;
            }

            if (string.IsNullOrEmpty(entry.uri))
            {
                SetUPnPStatus("This item has no stream URL.");
                return;
            }

            if (_UPnPTargetUdn.Length > 0)
            {
                UPnPControlPoint.PlayOn(_UPnPTargetUdn, entry.uri, entry.meta);
                SetUPnPStatus("Casting \"" + entry.title + "\" to " + _UPnPTargetName + ".");
                ShowToast("Casting to " + _UPnPTargetName, 2f);
                MarkUPnPCastStarted();
                return;
            }

            _video?.PlayFileAt(entry.uri, 0.0);
            ShowToast("UPnP: " + (string.IsNullOrEmpty(entry.title) ? "stream" : entry.title), 2.5f);
        }

        private void ReleaseUPnPLocalCast()
        {
            if (string.IsNullOrEmpty(_UPnPLocalCastUrl))
                return;

            try { LoopbackStreamProxy.Instance.ReleaseUrl(_UPnPLocalCastUrl); } catch { }
            _UPnPLocalCastUrl = "";
        }

        private string ResolveUPnPLanAddress()
        {
            // Discovery reports the headset's IPv4 addresses (comma separated).
            var reported = _UPnPDevices != null ? _UPnPDevices.localIp : "";
            if (!string.IsNullOrEmpty(reported))
            {
                foreach (var part in reported.Split(','))
                {
                    var ip = part.Trim();
                    if (ip.Length > 0 &&
                        !ip.StartsWith("127.", StringComparison.Ordinal) &&
                        !ip.StartsWith("169.254.", StringComparison.Ordinal))
                        return ip;
                }
            }

            return LoopbackStreamProxy.ResolveLanAddress();
        }

        /// <summary>
        /// Serves a headset-local file over the LAN (HTTP Range) and hands its
        /// token URL + DIDL metadata to the selected remote renderer.
        /// </summary>
        private void CastLocalFileToRenderer(MediaItem media)
        {
            var path = media != null ? media.Path : null;
            if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path))
            {
                SetUPnPStatus("File is not available.");
                return;
            }

            var lanIp = ResolveUPnPLanAddress();
            if (string.IsNullOrEmpty(lanIp))
            {
                SetUPnPStatus("No LAN IPv4 address to cast from this headset.");
                ShowToast("No LAN address for casting", 3f);
                return;
            }

            var mime = LoopbackStreamProxy.GuessContentType(path);
            var audio = MediaLibrary.IsAudioPath(path) ||
                        mime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase);
            long size = 0;
            try { size = new System.IO.FileInfo(path).Length; } catch { }

            string url;
            try
            {
                url = LoopbackStreamProxy.Instance.RegisterLocalFileForLan(path, size, mime, lanIp);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] LAN cast server failed: " + ex.Message);
                url = "";
            }

            if (string.IsNullOrEmpty(url))
            {
                SetUPnPStatus("Could not start the LAN file server.");
                ShowToast("Could not serve file for casting", 3f);
                return;
            }

            ReleaseUPnPLocalCast();
            _UPnPLocalCastUrl = url;

            var title = string.IsNullOrEmpty(media.DisplayName)
                ? System.IO.Path.GetFileName(path)
                : media.DisplayName;
            var metadata = UPnPControlPoint.BuildDidlMetadata(path, title, url, mime, audio, size);
            UPnPControlPoint.PlayOn(_UPnPTargetUdn, url, metadata);
            SetUPnPStatus("Casting \"" + title + "\" to " + _UPnPTargetName + ".");
            ShowToast("Casting to " + _UPnPTargetName, 2f);
            MarkUPnPCastStarted();
            Debug.Log($"[KuruPlayer] UPnP cast local '{System.IO.Path.GetFileName(path)}' via {lanIp} " +
                      $"as {mime} ({size} bytes)");
        }

        /// <summary>
        /// Optimistic state right after a cast was requested for the selected
        /// remote renderer: clear the old track's progress and show
        /// TRANSITIONING until the worker confirms the new stream.
        /// </summary>
        private void MarkUPnPCastStarted()
        {
            _UPnPRemoteTransport = new UPnPTransportSnapshot
            {
                udn = _UPnPTargetUdn,
                transportState = "TRANSITIONING",
                position = "00:00:00",
                duration = "00:00:00",
                volume = _UPnPRemoteTransport != null ? _UPnPRemoteTransport.volume : ""
            };
            _UPnPRemoteTransportTimer = 0.6f;
            _UPnPLastRemoteSeekAt = -10f;
            RefreshUPnPTransportUI();
        }

        private void SetUPnPStatus(string text)
        {
            if (_UPnPStatus != null)
                _UPnPStatus.text = text ?? "";
        }

        private static bool TryParseUPnPTransportSnapshot(string json, string targetUdn,
            out UPnPTransportSnapshot snapshot)
        {
            snapshot = null;
            if (string.IsNullOrEmpty(json) ||
                json.IndexOf("\"error\"", StringComparison.Ordinal) >= 0)
                return false;
            try
            {
                var parsed = JsonUtility.FromJson<UPnPTransportSnapshot>(json);
                if (parsed == null)
                    return false;
                if (!string.IsNullOrEmpty(parsed.udn) && parsed.udn != targetUdn)
                    return false;
                snapshot = parsed;
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Applies a cached snapshot only when it belongs to the selected renderer.</summary>
        private void ApplyUPnPTransportSnapshot(string json)
        {
            if (TryParseUPnPTransportSnapshot(json, _UPnPTargetUdn, out var snapshot) &&
                _UPnPTargetUdn.Length > 0)
                _UPnPRemoteTransport = snapshot;
        }

        // ------------------------------------------ UPnP remote transport UI
        // Play / Pause / Stop, volume and the seek bar all act on the
        // selected target renderer, or on the local player when the target
        // is "This device".

        private void UPnPTransportAction(string action)
        {
            if (_UPnPTargetUdn.Length > 0)
            {
                UPnPControlPoint.TransportAction(_UPnPTargetUdn, action);
                SetUPnPStatus(action + " -> " + _UPnPTargetName + ".");

                // Paint the expected state at once so the button reacts on the
                // same frame; the worker's refreshed snapshot confirms or
                // corrects it a moment later.
                if (_UPnPRemoteTransport == null)
                    _UPnPRemoteTransport = new UPnPTransportSnapshot();
                if (action == "Play")
                    _UPnPRemoteTransport.transportState = "PLAYING";
                else if (action == "Pause")
                    _UPnPRemoteTransport.transportState = "PAUSED_PLAYBACK";
                else if (action == "Stop")
                    _UPnPRemoteTransport.transportState = "STOPPED";
                RefreshUPnPTransportUI();

                // Short follow-up poll in case the worker result is delayed.
                _UPnPRemoteTransportTimer = 0.8f;
                return;
            }

            if (_video == null)
                return;

            if (action == "Play")
            {
                if (_video.IsPrepared && !_video.IsPlaying)
                    _video.TogglePlay();
            }
            else if (action == "Pause")
            {
                if (_video.IsPlaying)
                    _video.Pause();
            }
            else if (action == "Stop")
            {
                _video.StopPlayback();
            }
        }

        private void UPnPVolumeStep(int delta)
        {
            if (_UPnPTargetUdn.Length > 0)
            {
                // Targets without a RenderingControl service are reported by
                // the worker ("SetVolume failed: ..."); the button itself must
                // stay usable even before the first snapshot has arrived.
                var percent = Mathf.Clamp(CurrentRemoteVolumePercent() + delta * 10, 0, 100);
                UPnPControlPoint.VolumeSet(_UPnPTargetUdn, percent);
                SetUPnPStatus("Volume " + percent + "% -> " + _UPnPTargetName + ".");

                if (_UPnPRemoteTransport == null)
                    _UPnPRemoteTransport = new UPnPTransportSnapshot();
                _UPnPRemoteTransport.volume = percent.ToString();
                RefreshUPnPTransportUI();
                _UPnPRemoteTransportTimer = 1.2f;
                return;
            }

            var next = Mathf.Clamp01(AppState.MasterVolume + delta * 0.1f);
            AppState.SetMasterVolume(next);
            if (_video != null)
                _video.SetVolume(next);
            UpdateUPnPVolText(Mathf.RoundToInt(next * 100f));
        }

        private int CurrentRemoteVolumePercent()
        {
            if (_UPnPRemoteTransport != null &&
                !string.IsNullOrEmpty(_UPnPRemoteTransport.volume) &&
                int.TryParse(_UPnPRemoteTransport.volume, out var percent))
                return Mathf.Clamp(percent, 0, 100);

            return Mathf.RoundToInt(AppState.MasterVolume * 100f);
        }

        private void UpdateUPnPVolText(int percent)
        {
            _UPnPVolText = Mathf.Clamp(percent, 0, 100) + "%";
            if (_UPnPVolValue != null)
                _UPnPVolValue.text = _UPnPVolText;
        }

        private void UPnPSeekFromProgress()
        {
            if (_UPnPProgressRect == null || !PointerToLocal(_UPnPProgressRect, out var local))
                return;

            var width = Mathf.Max(1f, _UPnPProgressRect.rect.width);
            var fraction = Mathf.Clamp01(local.x / width);

            if (_UPnPTargetUdn.Length > 0)
            {
                var duration = _UPnPRemoteTransport != null
                    ? ParseUPnPClock(_UPnPRemoteTransport.duration)
                    : 0.0;

                if (duration <= 0.1)
                {
                    SetUPnPStatus("The target does not report a duration to seek in.");
                    return;
                }

                // Never seek a renderer that has no media loaded, and ignore
                // repeated taps (the beam can brush this bar right above the
                // file list). A stray Seek on LG webOS interrupts playback
                // and can send the TV back to its live channels.
                var state = _UPnPRemoteTransport != null
                    ? (_UPnPRemoteTransport.transportState ?? "")
                    : "";
                if (string.Equals(state, "STOPPED", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(state, "NO_MEDIA_PRESENT", StringComparison.OrdinalIgnoreCase))
                {
                    SetUPnPStatus("Nothing is playing on " + _UPnPTargetName + ".");
                    return;
                }
                if (Time.unscaledTime - _UPnPLastRemoteSeekAt < 0.8f)
                    return;
                _UPnPLastRemoteSeekAt = Time.unscaledTime;

                var seconds = fraction * duration;
                UPnPControlPoint.SeekTo(_UPnPTargetUdn, seconds);
                SetUPnPStatus("Seeking to " + Clock(seconds) + " on " + _UPnPTargetName + ".");
                _UPnPRemoteTransport.position = Clock(seconds);
                _UPnPRemoteTransportTimer = 1.0f;
                RefreshUPnPTransportUI();
                return;
            }

            if (_video == null || _video.Duration <= 0.1)
                return;

            _video.SeekTo(fraction * _video.Duration);
        }

        private void RefreshUPnPTransportUI()
        {
            if (_UPnPProgressRect == null) return;

            double position = 0.0;
            double duration = 0.0;

            if (_UPnPTargetUdn.Length > 0)
            {
                if (_UPnPRemoteTransport != null)
                {
                    position = ParseUPnPClock(_UPnPRemoteTransport.position);
                    duration = ParseUPnPClock(_UPnPRemoteTransport.duration);
                }
            }
            else if (_video != null)
            {
                position = _video.CurrentTime;
                duration = _video.Duration;
            }

            if (_UPnPProgressFill != null)
            {
                var width = Mathf.Max(1f, _UPnPProgressRect.rect.width);
                var fraction = duration > 0.1 ? Mathf.Clamp01((float)(position / duration)) : 0f;
                _UPnPProgressFill.rectTransform.sizeDelta = new Vector2(width * fraction, 5f);
            }

            if (_UPnPProgressTime != null)
                _UPnPProgressTime.text = Clock(position) + " / " + Clock(duration);

            UpdateUPnPVolText(_UPnPTargetUdn.Length > 0
                ? CurrentRemoteVolumePercent()
                : Mathf.RoundToInt(AppState.MasterVolume * 100f));

            // Tint the transport button that matches the reported state.
            var playing = _UPnPTargetUdn.Length > 0
                ? _UPnPRemoteTransport != null &&
                  string.Equals(_UPnPRemoteTransport.transportState, "PLAYING", StringComparison.OrdinalIgnoreCase)
                : _video != null && _video.IsPlaying;

            if (_UPnPPlayLabel != null) _UPnPPlayLabel.color = playing ? TextDim : TextMain;
            if (_UPnPPauseLabel != null) _UPnPPauseLabel.color = playing ? TextMain : TextDim;
            if (_UPnPStopLabel != null) _UPnPStopLabel.color = TextMain;
        }

        private static double ParseUPnPClock(string value)
        {
            if (string.IsNullOrEmpty(value))
                return 0.0;

            return TimeSpan.TryParse(value, out var span) ? Math.Max(0.0, span.TotalSeconds) : 0.0;
        }

        // ------------------------------------------------- local catalog mode

        private void OpenLocalCatalog()
        {
            _UPnPLocalMode = true;
            _UPnPServerUdn = "";
            _UPnPServerName = "";
            _UPnPObjectStack.Clear();
            _UPnPObjectId = "0";
            _UPnPPage = 0;
            _UPnPLocalPath = MediaLibrary.RootPath;
            LoadLocalFolder(_UPnPLocalPath);
        }

        private void LoadLocalFolder(string path)
        {
            if (string.IsNullOrEmpty(path) || !MediaLibrary.IsInsideStorage(path) ||
                !MediaLibrary.CanListDirectory(path))
                path = MediaLibrary.RootPath;

            _UPnPLocalMode = true;
            _UPnPLocalPath = path;
            _UPnPPage = 0;
            _UPnPItems.Clear();
            _UPnPLocalFiles.Clear();

            foreach (var dir in MediaLibrary.ListDirectories(path))
            {
                if (string.IsNullOrEmpty(dir)) continue;

                _UPnPItems.Add(new UPnPBrowseEntry
                {
                    container = true,
                    id = dir,
                    uri = dir,
                    title = System.IO.Path.GetFileName(dir)
                });
            }

            foreach (var item in MediaLibrary.ListVideos(path))
            {
                if (item == null || item.IsImage) continue;

                _UPnPLocalFiles[item.Path] = item;
                _UPnPItems.Add(new UPnPBrowseEntry
                {
                    container = false,
                    id = item.Path,
                    uri = item.Path,
                    title = item.DisplayName,
                    size = item.SizeBytes
                });
            }

            SetUPnPStatus(_UPnPItems.Count == 0 ? "This folder is empty." : "");
            UpdateUPnPHeader();
            PopulateUPnPPanel();
        }

        // ------------------------------------------------------- persistence

        private void SaveUPnPState()
        {
            PlayerPrefs.SetString(UPnPPrefServer, _UPnPServerUdn ?? "");
            PlayerPrefs.SetString(UPnPPrefServerName, _UPnPServerName ?? "");
            PlayerPrefs.SetString(UPnPPrefObject, _UPnPObjectId ?? "0");
            PlayerPrefs.SetString(UPnPPrefStack, string.Join("\n", _UPnPObjectStack.ToArray()));
            PlayerPrefs.SetInt(UPnPPrefLocal, _UPnPLocalMode ? 1 : 0);
            PlayerPrefs.SetString(UPnPPrefLocalPath, _UPnPLocalPath ?? "");
            PlayerPrefs.SetString(UPnPPrefTarget, _UPnPTargetUdn ?? "");
            PlayerPrefs.SetString(UPnPPrefTargetName, _UPnPTargetName ?? "");
            PlayerPrefs.Save();
        }

        private void RestoreUPnPState()
        {
            _UPnPServerUdn = PlayerPrefs.GetString(UPnPPrefServer, "");
            _UPnPServerName = PlayerPrefs.GetString(UPnPPrefServerName, "");
            _UPnPObjectId = PlayerPrefs.GetString(UPnPPrefObject, "0");
            if (string.IsNullOrEmpty(_UPnPObjectId)) _UPnPObjectId = "0";

            _UPnPObjectStack.Clear();
            var stack = PlayerPrefs.GetString(UPnPPrefStack, "");
            if (!string.IsNullOrEmpty(stack))
            {
                foreach (var id in stack.Split('\n'))
                    if (!string.IsNullOrEmpty(id))
                        _UPnPObjectStack.Add(id);
            }

            _UPnPLocalMode = PlayerPrefs.GetInt(UPnPPrefLocal, 0) == 1;
            _UPnPLocalPath = PlayerPrefs.GetString(UPnPPrefLocalPath, "");
            if (_UPnPLocalMode && string.IsNullOrEmpty(_UPnPLocalPath))
                _UPnPLocalPath = MediaLibrary.RootPath;

            _UPnPTargetUdn = PlayerPrefs.GetString(UPnPPrefTarget, "");
            _UPnPTargetName = _UPnPTargetUdn.Length > 0
                ? PlayerPrefs.GetString(UPnPPrefTargetName, "UPnP renderer")
                : "This device";

            // Refresh the saved names from discovery when the devices are
            // already known; otherwise keep what was stored.
            if (_UPnPDevices != null)
            {
                if (_UPnPDevices.servers != null)
                {
                    foreach (var server in _UPnPDevices.servers)
                    {
                        if (server == null || server.udn != _UPnPServerUdn) continue;
                        if (!string.IsNullOrEmpty(server.name)) _UPnPServerName = server.name;
                        break;
                    }
                }

                if (_UPnPDevices.renderers != null)
                {
                    foreach (var renderer in _UPnPDevices.renderers)
                    {
                        if (renderer == null || renderer.udn != _UPnPTargetUdn) continue;
                        if (!string.IsNullOrEmpty(renderer.name)) _UPnPTargetName = renderer.name;
                        break;
                    }
                }
            }
        }
    }

    /// <summary>
    /// One recent SMB location. Address + credentials are remembered per
    /// location (user request); passwords sit in app-private PlayerPrefs,
    /// NOT encrypted, and are restored only for that recent.
    /// </summary>
    [Serializable]
    public sealed class SmbRecentLocation
    {
        public string Address = "";
        public string User = "";
        public string Password = "";
        public string Domain = "";
    }

    /// <summary>
    /// One recent NFS location. Address + AUTH_SYS uid/gid are remembered per
    /// location in app-private PlayerPrefs (no secrets: NFSv3 has no login).
    /// </summary>
    [Serializable]
    public sealed class NfsRecentLocation
    {
        public string Address = "";
        public string Uid = "0";
        public string Gid = "0";
    }
}
