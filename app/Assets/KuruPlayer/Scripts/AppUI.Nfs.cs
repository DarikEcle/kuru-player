using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KuruPlayer
{
    /// <summary>
    /// NFS network window, remembered locations, export probe, discovery and
    /// NFS playback (loopback stream for media, temp copy for stills/text).
    /// Mirrors the SMB panel and stays inside the regular folder browser.
    /// </summary>
    public sealed partial class AppUI
    {
        // ---- NFS panel state ----
        private GameObject _nfsPanel;
        private TextMeshProUGUI _nfsStatus;
        private GameObject _nfsListRoot;
        private TextMeshProUGUI _nfsAddressText;
        private TextMeshProUGUI _nfsUidText;
        private TextMeshProUGUI _nfsGidText;
        private string _nfsAddress = "";
        private List<NfsFs.NfsDevice> _nfsDevices = new List<NfsFs.NfsDevice>();
        private volatile bool _nfsDiscovering;
        private volatile bool _nfsDiscovered;

        private readonly List<string> _nfsExports = new List<string>();
        private volatile bool _nfsProbing;
        private volatile bool _nfsProbed;
        private volatile string _nfsProbeServer = "";
        private List<string> _nfsProbedExports = new List<string>();
        private string _nfsErrorText = "";
        private bool _nfsOpening;   // an NFS open + temp copy is in progress
        private static readonly Color NfsErrorColor = new Color(1f, 0.72f, 0.32f, 1f);

        // ------------------------------------------------------------ recents
        private const int NfsRecentMax = 4;
        private const string NfsRecentKey = "kuruplayer_nfs_recent_locations";
        private readonly List<NfsRecentLocation> _nfsRecent = new List<NfsRecentLocation>();

        private void LoadNfsRecent()
        {
            _nfsRecent.Clear();
            var saved = PlayerPrefs.GetString(NfsRecentKey, "");
            if (saved.Length == 0) return;

            foreach (var raw in saved.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;

                NfsRecentLocation entry = null;
                if (line.StartsWith("{", StringComparison.Ordinal))
                {
                    try { entry = JsonUtility.FromJson<NfsRecentLocation>(line); }
                    catch { entry = null; }
                }
                if (entry == null)
                    entry = new NfsRecentLocation { Address = line };

                var address = NfsFs.NormalizeDir(entry.Address ?? "");
                if (!NfsFs.IsNfs(address)) continue;
                address = NfsFs.NormalizeDir(NfsFs.ConvertToNfs(address));
                if (address.Length == 0) continue;

                var duplicate = false;
                foreach (var existing in _nfsRecent)
                {
                    if (string.Equals(existing.Address, address, StringComparison.OrdinalIgnoreCase))
                    { duplicate = true; break; }
                }
                if (duplicate) continue;

                _nfsRecent.Add(new NfsRecentLocation
                {
                    Address = address,
                    Uid = string.IsNullOrWhiteSpace(entry.Uid) ? "0" : entry.Uid.Trim(),
                    Gid = string.IsNullOrWhiteSpace(entry.Gid) ? "0" : entry.Gid.Trim()
                });
                if (_nfsRecent.Count >= NfsRecentMax) break;
            }
        }

        private void SaveNfsRecent()
        {
            var lines = new List<string>();
            foreach (var entry in _nfsRecent)
            {
                lines.Add(JsonUtility.ToJson(new NfsRecentLocation
                {
                    Address = entry.Address ?? "",
                    Uid = entry.Uid ?? "0",
                    Gid = entry.Gid ?? "0"
                }));   // one JSON object per line
            }
            PlayerPrefs.SetString(NfsRecentKey, string.Join("\n", lines.ToArray()));
            PlayerPrefs.Save();
        }

        private void AddNfsRecent(string address)
        {
            var normalized = NfsFs.NormalizeDir(NfsFs.ConvertToNfs(address ?? ""));
            if (!NfsFs.IsNfs(normalized)) return;
            if (normalized.Length == 0) return;

            for (var i = _nfsRecent.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_nfsRecent[i].Address, normalized, StringComparison.OrdinalIgnoreCase))
                    _nfsRecent.RemoveAt(i);
            }

            _nfsRecent.Insert(0, new NfsRecentLocation
            {
                Address = normalized,
                Uid = NfsFs.Uid ?? "0",
                Gid = NfsFs.Gid ?? "0"
            });
            while (_nfsRecent.Count > NfsRecentMax)
                _nfsRecent.RemoveAt(_nfsRecent.Count - 1);

            SaveNfsRecent();
            RebuildNfsList();
        }

        private void PickNfsRecent(NfsRecentLocation recent)
        {
            if (recent == null) return;

            _nfsAddress = recent.Address ?? "";
            NfsFs.Uid = string.IsNullOrWhiteSpace(recent.Uid) ? "0" : recent.Uid;
            NfsFs.Gid = string.IsNullOrWhiteSpace(recent.Gid) ? "0" : recent.Gid;

            RefreshNfsFields();
            NfsConnect();
        }

        private void RemoveNfsRecent(string address)
        {
            var match = NfsFs.NormalizeDir(address ?? "");
            for (var i = _nfsRecent.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_nfsRecent[i].Address, match, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(_nfsRecent[i].Address, address, StringComparison.OrdinalIgnoreCase))
                    _nfsRecent.RemoveAt(i);
            }
            SaveNfsRecent();
            RebuildNfsList();
        }

        // ------------------------------------------------------------ panel
        private void BuildNfsPanel(RectTransform root)
        {
            const float w = 980f;
            const float h = 760f;

            var panelImage = CreatePanel(root, "NfsPanel", (CanvasWidth - w) * 0.5f, (CanvasHeight - h) * 0.5f,
                w, h, PanelFill, 18f, true);
            var panel = (RectTransform)panelImage.transform;
            var nfsRim = panelImage.transform.Find("Rim").GetComponent<Image>();
            if (nfsRim != null) nfsRim.color = new Color(1f, 0.58f, 0.05f, 1f);
            _nfsPanel = panelImage.gameObject;
            _nfsPanel.SetActive(false);

            var title = CreateText(panel, "NfsTitle", "NFS network", 24, TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(title.rectTransform, 18f, 12f, 300f, 32f);

            _nfsStatus = CreateText(panel, "NfsStatus", "", 15, TextAlignmentOptions.Left, TextDim);
            _nfsStatus.textWrappingMode = TextWrappingModes.Normal;
            PlaceTopLeft(_nfsStatus.rectTransform, 330f, 16f, w - 348f - 120f, 56f);

            CreateButton(panel, "NfsClose", "Close", w - 110f, 12f, 90f, 32f, HideNfsPanel, RowFill, 15f);

            if (string.IsNullOrEmpty(_nfsAddress)) _nfsAddress = NfsFs.Scheme;

            _nfsAddressText = AddSmbField(panel, "NfsAddress", w - 36f, 78f, "Address", EditNfsAddress);
            _nfsUidText = AddSmbField(panel, "NfsUid", w - 36f, 124f, "UID", EditNfsUid);
            _nfsGidText = AddSmbField(panel, "NfsGid", w - 36f, 170f, "GID", EditNfsGid);
            RefreshNfsFields();

            var listRoot = new GameObject("NfsExportsAndDevices", typeof(RectTransform));
            listRoot.transform.SetParent(panel, false);
            var listRect = (RectTransform)listRoot.transform;
            listRect.anchorMin = listRect.anchorMax = new Vector2(0f, 1f);
            listRect.pivot = new Vector2(0f, 1f);
            listRect.anchoredPosition = new Vector2(18f, -228f);
            listRect.sizeDelta = new Vector2(w - 36f, 444f);
            _nfsListRoot = listRoot;

            const float btnY = h - 74f;
            const float btnH = 52f;
            CreateButton(panel, "NfsDiscover", "Discover", 18f, btnY, 150f, btnH, StartDiscoverNfs, RowFill, 17f);
            CreateButton(panel, "NfsConnect", "Connect", 182f, btnY, 150f, btnH, NfsConnect, RowFill, 17f);
            CreateButton(panel, "NfsClear", "Clear", 346f, btnY, 110f, btnH, NfsClearCredentials, RowFill, 17f);
        }

        private void EditNfsAddress() => ShowKeyboardField(
            "NFS address   nfs://host/export   or   host:/export", _nfsAddress,
            v => { _nfsAddress = v; RefreshNfsFields(); },
            _nfsAddressText, "Address", false, RefreshNfsFields);

        private void EditNfsUid() => ShowKeyboardField("NFS AUTH_SYS uid (0 = root / anonymous)", NfsFs.Uid,
            v => { NfsFs.Uid = string.IsNullOrWhiteSpace(v) ? "0" : v.Trim(); RefreshNfsFields(); },
            _nfsUidText, "UID", false, RefreshNfsFields);

        private void EditNfsGid() => ShowKeyboardField("NFS AUTH_SYS gid", NfsFs.Gid,
            v => { NfsFs.Gid = string.IsNullOrWhiteSpace(v) ? "0" : v.Trim(); RefreshNfsFields(); },
            _nfsGidText, "GID", false, RefreshNfsFields);

        private void NfsClearCredentials()
        {
            NfsFs.Uid = "0";
            NfsFs.Gid = "0";
            RefreshNfsFields();
            foreach (var recent in _nfsRecent)
            {
                recent.Uid = "0";
                recent.Gid = "0";
            }
            SaveNfsRecent();
            RebuildNfsList();
        }

        private void RefreshNfsFields()
        {
            var addr = string.IsNullOrEmpty(_nfsAddress) ? NfsFs.Scheme : _nfsAddress;
            var uid = string.IsNullOrWhiteSpace(NfsFs.Uid) ? "0" : NfsFs.Uid;
            var gid = string.IsNullOrWhiteSpace(NfsFs.Gid) ? "0" : NfsFs.Gid;
            if (_nfsAddressText != null)
                _nfsAddressText.text = FormatMiniField(_nfsAddressText, "Address", addr, 60, false, addr);
            if (_nfsUidText != null)
                _nfsUidText.text = FormatMiniField(_nfsUidText, "UID", uid, 12, false, uid);
            if (_nfsGidText != null)
                _nfsGidText.text = FormatMiniField(_nfsGidText, "GID", gid, 12, false, gid);
        }

        public void ShowNfsPanel()
        {
            try
            {
                if (_nfsPanel == null) return;
                _nfsPanel.SetActive(true);
                RaiseOverlays();
                if (string.IsNullOrEmpty(_nfsAddress)) _nfsAddress = NfsFs.Scheme;
                LoadNfsRecent();
                RefreshNfsFields();
                RebuildNfsList();

                if (!NfsFs.Supported)
                {
                    SetNfsStatus("NFS is only supported on Android.");
                    return;
                }

                NfsFs.Prepare();
                SetNfsStatus("Address nfs://host/export (export = folder shared by the NFS server). " +
                    "Connect on a bare host lists exports. UID/GID default to 0.");
            }
            catch (Exception ex)
            {
                SetNfsStatus("NFS open failed: " + ex.Message);
                Debug.LogWarning("[KuruPlayer] NFS panel failed: " + ex);
            }
        }

        private void HideNfsPanel()
        {
            if (_nfsPanel != null) _nfsPanel.SetActive(false);
        }

        private void SetNfsStatus(string message)
        {
            var text = message ?? "";
            if (text.IndexOf('\n') >= 0)
            {
                _nfsErrorText = text;
                var line = text;
                var cut = line.IndexOf('\n');
                if (cut >= 0) line = line.Substring(0, cut);
                if (line.Length > 110) line = line.Substring(0, 110) + "...";
                if (_nfsStatus != null) _nfsStatus.text = line + "   (details below)";
                RebuildNfsList();
                return;
            }

            _nfsErrorText = "";
            if (_nfsStatus != null) _nfsStatus.text = text;
            RebuildNfsList();
        }

        private void RebuildNfsList()
        {
            if (_nfsListRoot == null) return;

            for (var i = _nfsListRoot.transform.childCount - 1; i >= 0; i--)
                Destroy(_nfsListRoot.transform.GetChild(i).gameObject);

            var width = ((RectTransform)_nfsListRoot.transform).sizeDelta.x;

            if (_nfsProbing)
            {
                var scan = CreateText(_nfsListRoot.transform, "NfsProbing", "Probing exports...", 17,
                    TextAlignmentOptions.Center, TextDim);
                PlaceTopLeft(scan.rectTransform, 0f, 8f, width, 30f);
                return;
            }

            if (_nfsExports != null && _nfsExports.Count > 0)
            {
                var server = _nfsProbeServer ?? "";
                var shownExports = 0;
                foreach (var exportPath in _nfsExports)
                {
                    if (shownExports >= 8) break;
                    var ex = exportPath;
                    var label = "Export   " + ex;
                    var button = CreateButton(_nfsListRoot.transform, "NfsExport_" + shownExports, label,
                        0f, shownExports * 46f, width, 42f, () =>
                        {
                            var target = NfsFs.Build(server, ex);
                            _nfsExports.Clear();
                            AddNfsRecent(target);
                            HideNfsPanel();
                            NavigateTo(target);
                        }, RowFill, 17f);
                    StyleRow(button, TextAlignmentOptions.Left);
                    shownExports++;
                }
                return;
            }

            if (_nfsDiscovering)
            {
                var scan = CreateText(_nfsListRoot.transform, "NfsScanning", "Scanning the network...", 17,
                    TextAlignmentOptions.Center, TextDim);
                PlaceTopLeft(scan.rectTransform, 0f, 8f, width, 30f);
                return;
            }

            var rowY = 0f;
            if (!string.IsNullOrEmpty(_nfsErrorText))
            {
                var err = CreateText(_nfsListRoot.transform, "NfsError", _nfsErrorText, 14,
                    TextAlignmentOptions.TopLeft, NfsErrorColor);
                err.textWrappingMode = TextWrappingModes.Normal;
                PlaceTopLeft(err.rectTransform, 0f, 0f, width, 214f);
                rowY = 220f;
            }

            var shown = 0;

            const float delW = 46f;
            foreach (var recent in _nfsRecent)
            {
                if (shown >= NfsRecentMax) break;
                var recentCapture = recent;
                var address = recent.Address ?? "";
                var label = "Recent   " + Truncate(address, 46);
                var rowTop = rowY + shown * 46f;
                var button = CreateButton(_nfsListRoot.transform, "NfsRecent_" + shown, label,
                    0f, rowTop, width - delW - 6f, 42f, () => PickNfsRecent(recentCapture), RowFill, 17f);
                StyleRow(button, TextAlignmentOptions.Left);
                var remove = CreateButton(_nfsListRoot.transform, "NfsRecentDel_" + shown, "X",
                    width - delW, rowTop, delW, 42f, () => RemoveNfsRecent(address), RowFill, 16f);
                StyleRow(remove, TextAlignmentOptions.Center);
                var delLabel = remove.GetComponentInChildren<TextMeshProUGUI>();
                if (delLabel != null) delLabel.margin = new Vector4(4f, 0f, 4f, 0f);
                shown++;
            }

            foreach (var device in _nfsDevices)
            {
                if (shown >= NfsRecentMax) break;
                var d = device;
                var name = !string.IsNullOrEmpty(d.Name) ? d.Name : d.Host;
                var address = !string.IsNullOrEmpty(d.Address) ? d.Address : d.Host;
                var label = Truncate(name, 24) + "   " + address;
                var button = CreateButton(_nfsListRoot.transform, "NfsDev_" + shown, label,
                    0f, rowY + shown * 46f, width, 42f, () => NfsConnectToDevice(d), RowFill, 17f);
                StyleRow(button, TextAlignmentOptions.Left);
                shown++;
            }

            if (shown == 0 && string.IsNullOrEmpty(_nfsErrorText))
            {
                var none = CreateText(_nfsListRoot.transform, "NfsNone",
                    "No recent NFS servers. Connect nfs://host/export or host:/export; " +
                    "a bare host lists its exports.",
                    17, TextAlignmentOptions.Center, TextDim);
                none.textWrappingMode = TextWrappingModes.Normal;
                PlaceTopLeft(none.rectTransform, 0f, 8f, width, 40f);
                return;
            }

            RaiseOverlays();
        }

        // ------------------------------------------------------------ discover
        private void StartDiscoverNfs()
        {
            try
            {
                if (_nfsDiscovering || !NfsFs.Supported) return;

                RequestSmbPermissions();

                _nfsDiscovering = true;
                _nfsDiscovered = false;
                _nfsDevices.Clear();
                _nfsExports.Clear();
                SetNfsStatus("Discovering NFS devices on the network...");
                RebuildNfsList();

                NfsFs.Prepare();
                var thread = new System.Threading.Thread(() =>
                {
                    List<NfsFs.NfsDevice> list = new List<NfsFs.NfsDevice>();
                    var attached = false;
                    try
                    {
                        attached = AndroidJNI.AttachCurrentThread() == 0;
                        if (attached)
                            list = NfsFs.Discover(5000);
                    }
                    catch { }
                    finally
                    {
                        if (attached)
                        {
                            try { AndroidJNI.DetachCurrentThread(); } catch { }
                        }
                    }

                    _nfsDevices = list;
                    _nfsDiscovering = false;
                    _nfsDiscovered = true;
                });
                thread.IsBackground = true;
                thread.Start();
            }
            catch (Exception ex)
            {
                _nfsDiscovering = false;
                _nfsDiscovered = true;
                _nfsDevices = new List<NfsFs.NfsDevice>();
                SetNfsStatus("NFS discovery failed: " + ex.Message);
                Debug.LogWarning("[KuruPlayer] NFS discovery failed: " + ex);
            }
        }

        // ------------------------------------------------------------ connect
        private void NfsConnect()
        {
            try
            {
                NfsConnectCore();
            }
            catch (Exception ex)
            {
                SetNfsStatus("NFS error: " + ex.Message);
                Debug.LogWarning("[KuruPlayer] NFS connect failed: " + ex);
            }
        }

        private void NfsConnectCore()
        {
            var raw = (_nfsAddress ?? "").Trim();
            if (raw.Length == 0)
            {
                SetNfsStatus("Enter nfs://host/export, host:/export, a host name, or an IP address.");
                return;
            }

            var nfsPath = NfsFs.ConvertToNfs(raw);
            if (!NfsFs.TryParse(nfsPath, out var host, out var abs, out var error))
            {
                SetNfsStatus(error + "   e.g. nfs://host/export or host:/export");
                return;
            }

            if (abs.Length == 0)
            {
                AddNfsRecent(nfsPath);
                ProbeExportsAsync(host);
                return;
            }

            var target = NfsFs.Build(host, abs);
            AddNfsRecent(target);
            HideNfsPanel();
            NavigateTo(target);

            if (NfsFs.LastError != null && NfsFs.LastError.Length > 0)
            {
                var message = NfsFs.LastError;
                ShowNfsPanel();
                SetNfsStatus(message + "\n\nCheck: export path, export permissions (uid/gid, root_squash), " +
                    "NFSv3 enabled on the server, same LAN.");
                ShowToast("NFS failed. Details are shown in the NFS window.", 3f);
                return;
            }

            _nfsErrorText = "";
        }

        private void NfsConnectToDevice(NfsFs.NfsDevice device)
        {
            var host = !string.IsNullOrEmpty(device.Address) ? device.Address : device.Host;
            _nfsAddress = NfsFs.Scheme + host;
            RefreshNfsFields();
            SetNfsStatus("Device picked. Press Connect on a bare host to list exports, or add /export.");
        }

        private void ProbeExportsAsync(string server)
        {
            try
            {
                if (_nfsProbing) return;

                _nfsProbing = true;
                _nfsProbed = false;
                _nfsProbeServer = server;
                _nfsProbedExports.Clear();
                _nfsExports.Clear();
                SetNfsStatus("No export given. Looking for NFS exports on " + server + "...");
                RebuildNfsList();

                NfsFs.Prepare();
                var thread = new System.Threading.Thread(() =>
                {
                    List<string> exports = new List<string>();
                    var attached = false;
                    try
                    {
                        attached = AndroidJNI.AttachCurrentThread() == 0;
                        if (attached)
                            exports = NfsFs.ProbeExports(server);
                    }
                    catch { }
                    finally
                    {
                        if (attached)
                        {
                            try { AndroidJNI.DetachCurrentThread(); } catch { }
                        }
                    }

                    _nfsProbedExports = exports;
                    _nfsProbing = false;
                    _nfsProbed = true;
                });
                thread.IsBackground = true;
                thread.Start();
            }
            catch (Exception ex)
            {
                _nfsProbing = false;
                _nfsProbed = false;
                SetNfsStatus("NFS export search failed: " + ex.Message);
                Debug.LogWarning("[KuruPlayer] NFS export probe failed: " + ex);
            }
        }

        private void TickNfs()
        {
            if (_nfsDiscovered)
            {
                _nfsDiscovered = false;
                RebuildNfsList();
                var count = _nfsDevices.Count;
                if (count > 0)
                    SetNfsStatus(count + " device(s) found. Pick one, or type nfs://host/export. Connect on a bare host lists exports.");
                else if (!_nfsProbing)
                    SetNfsStatus(string.IsNullOrEmpty(NfsFs.LastError)
                        ? "0 NFS devices found. mDNS is often blocked; type nfs://host/export or host:/export."
                        : NfsFs.LastError);
            }

            if (_nfsProbed)
            {
                _nfsProbed = false;
                _nfsExports.Clear();
                var server = _nfsProbeServer ?? "";

                if (_nfsProbedExports != null && _nfsProbedExports.Count > 0)
                {
                    foreach (var e in _nfsProbedExports) _nfsExports.Add(e);

                    if (_nfsExports.Count == 1)
                    {
                        var exportPath = _nfsExports[0];
                        _nfsExports.Clear();
                        var target = NfsFs.Build(server, exportPath);
                        HideNfsPanel();
                        AddNfsRecent(target);
                        NavigateTo(target);
                        if (!string.IsNullOrEmpty(NfsFs.LastError))
                        {
                            ShowNfsPanel();
                            SetNfsStatus(NfsFs.LastError);
                            ShowToast("NFS failed. Details are shown in the NFS window.", 3f);
                        }
                        else
                        {
                            ShowToast("NFS export: " + exportPath, 2f);
                        }
                    }
                    else
                    {
                        SetNfsStatus(_nfsExports.Count + " export(s) found. Pick one.");
                        RebuildNfsList();
                    }
                }
                else
                {
                    SetNfsStatus(string.IsNullOrEmpty(NfsFs.LastError)
                        ? "No NFS exports announced by " + server + ". Type nfs://host/export."
                        : NfsFs.LastError);
                    RebuildNfsList();
                }
            }
        }

        // ------------------------------------------------------------ browser
        private void NavigateNfs(string path)
        {
            var target = NfsFs.NormalizeDir(path);

            _folderPath = target;
            _folderPage = 0;
            _page = 0;
            BuildBrowser(ContentRoot);

            if (_hint != null)
                _hint.text = _folderPath;

            if (_vaultPanel != null && _vaultPanel.activeSelf)
                UpdateVaultTargetLabel();
        }

        // ------------------------------------------------------------ playback
        private void PlayNfs(MediaItem item, double startSeconds = 0.0)
        {
            if (item == null) return;

            if (_nfsOpening)
            {
                ShowToast("Still processing...", 2f);
                return;
            }

            Debug.Log($"[KuruPlayer] NFS open '{item.DisplayName}' -> {item.Path}");

            if (item.IsText || MediaLibrary.IsTextPath(item.Path) ||
                item.IsImage || MediaLibrary.IsImagePath(item.Path))
                StartCoroutine(PlayNfsCoroutine(item));
            else
                PlayNfsStream(item, startSeconds);
        }

        /// <summary>
        /// NFS media streaming: register a random token; ExoPlayer reads
        /// arbitrary HTTP ranges, which map to NFSv3 random READs. No full-file
        /// temp copy. Original export is untouched.
        /// </summary>
        private void PlayNfsStream(MediaItem item, double startSeconds = 0.0)
        {
            _nfsOpening = true;
            ShowProcessing("Processing...");
            try
            {
                var streamUrl = NfsFs.GetStreamUrl(item.Path);
                if (string.IsNullOrEmpty(streamUrl))
                    throw new InvalidOperationException("No NFS streaming URL");

                var streaming = new MediaItem
                {
                    Path = streamUrl,
                    DisplayName = item.DisplayName,
                    SizeBytes = item.SizeBytes,
                    DurationSeconds = item.DurationSeconds,
                    IsImage = false,
                    IsAudio = item.IsAudio || MediaLibrary.IsAudioPath(item.Path)
                };

                StartPlaybackStreaming(streaming, streaming.IsAudio, item.Path, startSeconds);
            }
            catch (Exception ex)
            {
                FinishPlaybackProcessing();
                HideProcessing();
                ShowToast("NFS open failed: " + FirstDisplayLine(ex.Message), 3.5f);
                Debug.LogWarning("[KuruPlayer] NFS streaming failed: " + ex);
            }
            finally { _nfsOpening = false; }
        }

        /// <summary>
        /// Still images and text documents need a local copy first; the copy
        /// runs inside Java and is polled here so the UI keeps rendering.
        /// </summary>
        private IEnumerator PlayNfsCoroutine(MediaItem item)
        {
            _nfsOpening = true;
            ShowProcessing("Processing...");

            var tempRoot = "";
            try { tempRoot = FileOps.TempDir(); } catch { }

            var sourcePath = item.Path;
            string localPath = null;
            Exception error = null;

            NfsFs.NfsDownloadJob job = null;
            try { job = NfsFs.StartDownloadToCache(sourcePath, tempRoot); }
            catch (Exception ex) { error = ex; }

            while (error == null)
            {
                var done = false;
                try { done = NfsFs.PollDownloadToCache(job); }
                catch (Exception ex) { error = ex; break; }

                if (done)
                {
                    localPath = job.LocalPath;
                    break;
                }
                ShowProcessing(string.IsNullOrEmpty(NfsFs.DownloadProgressText)
                    ? "Processing..." : NfsFs.DownloadProgressText);
                yield return null;
            }

            _nfsOpening = false;
            HideProcessing();

            if (error != null)
            {
                ShowToast("NFS open failed: " + FirstDisplayLine(error.Message), 3.5f);
                Debug.LogWarning("[KuruPlayer] NFS download failed: " + error);
                yield break;
            }

            if (string.IsNullOrEmpty(localPath))
            {
                ShowToast("NFS open failed: no local copy was created.", 3f);
                yield break;
            }

            if (!File.Exists(localPath))
            {
                ShowToast("NFS open failed: local copy is missing.", 3f);
                yield break;
            }

            if (MediaLibrary.IsTextPath(sourcePath))
            {
                ShowTextViewer(localPath, sourcePath, item.DisplayName);
                yield break;
            }

            // Still image: show the buffered copy and let ClearImage delete it.
            ClearRemoteImageTemp();
            _remoteImageTemp = localPath;
            ShowLocalImageFromPath(item, localPath);
        }
    }
}
