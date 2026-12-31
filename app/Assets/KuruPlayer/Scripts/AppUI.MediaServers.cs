using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using TMPro;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace KuruPlayer
{
    /// <summary>
    /// Plex / Jellyfin / Emby panel, LAN discovery, PIN / Quick Connect
    /// sign-in, server browsing, direct-play opening and progress sync.
    /// Tokens are only sent in headers and never shown in the UI or logs.
    /// </summary>
    public sealed partial class AppUI
    {
        // ---- panel widgets ----
        private GameObject _mediaServerPanel;
        private TextMeshProUGUI _msStatusText;
        private TextMeshProUGUI _msCodeText;
        private TextMeshProUGUI _msAddressText;
        private TextMeshProUGUI _msUserText;
        private TextMeshProUGUI _msPasswordText;
        private TextMeshProUGUI _msTrustLabel;
        private Button _msDiscoverButton;
        private TextMeshProUGUI _msDiscoverLabel;
        private GameObject _msListRoot;
        private string _msAddress = "";
        private string _msUser = "";
        private string _msPassword = "";
        private bool _msTrust;
        private string _msStatus = "";

        // ---- saved / discovered servers ----
        private readonly List<MediaServerConfig> _msServers = new List<MediaServerConfig>();
        private readonly List<DiscoveredServer> _msDiscovered = new List<DiscoveredServer>();
        private int _msServerPage;
        private UiScrollBar _msScrollBar;
        private const int MsServersPerPage = 4;

        // ---- auth state ----
        private sealed class MsJob
        {
            public volatile bool Done;
            public string Kind = "";
            public object Result;
            public string Error = "";
        }

        private sealed class MsPinStart
        {
            public int PinId;
            public string Code = "";
        }

        private sealed class MsQcStart
        {
            public string Secret = "";
            public string Code = "";
            public string Url = "";
            public bool Trust;
        }

        private sealed class MsBrowseResult
        {
            public List<ServerMediaItem> Items;
            public string Title = "";
            public string Error = "";
        }

        private sealed class MsPrepareOp
        {
            public volatile bool Done;
            public PreparedServerStream Result;
            public Exception Error;
        }

        private MsJob _msJob;
        private bool _msPinActive;
        private int _msPinId;
        private string _msPinCode = "";
        private bool _msQcActive;
        private string _msQcSecret = "";
        private string _msQcCode = "";
        private MediaServerConfig _msQcDraft;
        private float _msNextPoll;
        private string _msSearchServerId = "";
        private string _msSearchQuery = "";

        // ---- browser state for mediaserver:// paths ----
        private readonly List<string> _msFolders = new List<string>();
        private readonly List<MediaItem> _msItems = new List<MediaItem>();
        private readonly Dictionary<string, string> _msFolderTitles =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ServerMediaItem> _serverItems =
            new Dictionary<string, ServerMediaItem>(StringComparer.OrdinalIgnoreCase);
        private string _msBrowseTitle = "Media server";
        private string _msBrowseTarget = "";
        private string _msBrowsePrevious = "";

        // ---- prepared streams / playback reporting ----
        private sealed class MsPlaybackState
        {
            public MediaServerConfig Config;
            public ServerMediaItem Item;
            public string VirtualPath = "";
            public string PlaySessionId = "";
            public double Duration;
            public double LastPosition;
            public float LastReportTime;
            public bool Started;
            public bool LastPaused;
        }

        private readonly Dictionary<string, PreparedServerStream> _serverPrepared =
            new Dictionary<string, PreparedServerStream>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _serverPrefetching =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly object _serverPreparedLock = new object();
        private MsPlaybackState _msPlayback;

        // ================================================== panel

        private void BuildMediaServerPanel(RectTransform root)
        {
            const float w = 980f;
            const float h = 700f;

            var panelImage = CreatePanel(root, "MediaServerPanel", (CanvasWidth - w) * 0.5f,
                (CanvasHeight - h) * 0.5f, w, h, PanelFill, 18f, true);
            var panel = (RectTransform)panelImage.transform;
            var rim = panelImage.transform.Find("Rim").GetComponent<Image>();
            if (rim != null) rim.color = new Color(1f, 0.58f, 0.05f, 1f);
            _mediaServerPanel = panelImage.gameObject;
            _mediaServerPanel.SetActive(false);

            var title = CreateText(panel, "MediaServerTitle", "Media servers", 24, TextAlignmentOptions.Left,
                HeaderColor);
            PlaceTopLeft(title.rectTransform, 18f, 12f, 300f, 32f);

            _msStatusText = CreateText(panel, "MediaServerStatus", "", 15, TextAlignmentOptions.Left, TextDim);
            _msStatusText.textWrappingMode = TextWrappingModes.Normal;
            PlaceTopLeft(_msStatusText.rectTransform, 300f, 14f, w - 318f - 120f, 54f);

            CreateButton(panel, "MediaServerClose", "Close", w - 110f, 12f, 90f, 32f, HideMediaServerPanel,
                RowFill, 15f);

            var listRoot = new GameObject("MediaServerList", typeof(RectTransform));
            listRoot.transform.SetParent(panel, false);
            var listRect = (RectTransform)listRoot.transform;
            listRect.anchorMin = listRect.anchorMax = new Vector2(0f, 1f);
            listRect.pivot = new Vector2(0f, 1f);
            listRect.anchoredPosition = new Vector2(18f, -76f);
            listRect.sizeDelta = new Vector2(w - 36f, 330f);
            _msListRoot = listRoot;

            // Wider draggable scrollbar beside the saved-server rows.
            _msScrollBar = CreateScrollBar(panel, "MsScrollBar", w - 36f - ScrollBarWidth, 76f,
                ScrollBarWidth, MsServersPerPage * 44f - 2f);

            _msAddressText = AddSmbField(panel, "MediaServerAddress", w - 36f, 412f, "Address", EditMsAddress);
            _msUserText = AddSmbField(panel, "MediaServerUser", w - 36f, 454f, "User", EditMsUser);
            _msPasswordText = AddSmbField(panel, "MediaServerPassword", w - 36f, 496f, "Password", EditMsPassword);

            var trust = CreateButton(panel, "MediaServerTrust", "Trust self-signed HTTPS", 18f, 542f, 300f, 44f,
                ToggleMsTrust, RowFill, 16f);
            StyleRow(trust, TextAlignmentOptions.Center);
            _msTrustLabel = trust.GetComponentInChildren<TextMeshProUGUI>();

            CreateButton(panel, "MediaServerPlexPin", "Plex PIN", 326f, 542f, 140f, 44f, MsPlexPin, RowFill, 16f);
            CreateButton(panel, "MediaServerQuickConnect", "Quick Connect", 472f, 542f, 170f, 44f,
                MsQuickConnect, RowFill, 16f);
            CreateButton(panel, "MediaServerSignIn", "Sign in", 648f, 542f, 120f, 44f, MsSignIn, RowFill, 16f);
            _msDiscoverButton = CreateButton(panel, "MediaServerDiscover", "Discover LAN", 774f, 542f, 150f, 44f,
                MsDiscover, RowFill, 16f);
            _msDiscoverLabel = _msDiscoverButton.GetComponentInChildren<TextMeshProUGUI>();

            _msCodeText = CreateText(panel, "MediaServerCode", "", 20, TextAlignmentOptions.Center, HeaderColor);
            _msCodeText.fontStyle = FontStyles.Bold;
            _msCodeText.textWrappingMode = TextWrappingModes.Normal;
            PlaceTopLeft(_msCodeText.rectTransform, 18f, 596f, w - 36f, 38f);

            var hint = CreateText(panel, "MediaServerHint",
                "Plex: press Plex PIN and enter the 4-digit code at https://plex.tv/link, or enter the Plex account login + password and press Sign in. " +
                "Jellyfin: Quick Connect (code in the server web UI) or User + Password. Emby: User + Password. " +
                "Discover LAN finds servers automatically. Tap a saved server to browse; Search opens its catalog search.",
                13, TextAlignmentOptions.Center, TextDim);
            hint.textWrappingMode = TextWrappingModes.Normal;
            PlaceTopLeft(hint.rectTransform, 18f, 638f, w - 36f, 54f);
        }

        public void ShowMediaServerPanel()
        {
            if (_mediaServerPanel == null) return;
            MediaServer.InitClientId();
            _mediaServerPanel.SetActive(true);
            RaiseOverlays();
            _msServers.Clear();
            _msServers.AddRange(MediaServer.LoadServers());
            RefreshMsFields();
            if (string.IsNullOrEmpty(_msStatus))
                _msStatus = "Sign in to Plex, Jellyfin or Emby, or pick a saved server.";
            if (_msStatusText != null) _msStatusText.text = _msStatus;
            SetMsDiscoverBusy(_msJob != null && _msJob.Kind == "discover");
            RebuildMsList();
        }

        /// <summary>Visible pressed/searching state for the Discover LAN button.</summary>
        private void SetMsDiscoverBusy(bool busy)
        {
            if (_msDiscoverLabel != null)
            {
                var label = busy ? "Searching..." : "Discover LAN";
                if (_msDiscoverLabel.text != label)
                    _msDiscoverLabel.text = label;
            }

            if (_msDiscoverButton != null)
            {
                var image = _msDiscoverButton.GetComponent<Image>();
                if (image != null)
                {
                    var fill = busy ? ActiveFill : RowFill;
                    if (image.color != fill)
                        image.color = fill;
                }
            }
        }

        public void HideMediaServerPanel()
        {
            if (_mediaServerPanel != null) _mediaServerPanel.SetActive(false);
        }

        private void EditMsAddress() => ShowKeyboardField(
            "Media server address   http://192.168.1.10:8096   or   http://host:32400", _msAddress,
            v => { _msAddress = v; RefreshMsFields(); },
            _msAddressText, "Address", false, RefreshMsFields);

        private void EditMsUser() => ShowKeyboardField("Media server user", _msUser,
            v => { _msUser = v; RefreshMsFields(); },
            _msUserText, "User", false, RefreshMsFields);

        private void EditMsPassword() => ShowKeyboardField("Media server password", _msPassword,
            v => { _msPassword = v; RefreshMsFields(); },
            _msPasswordText, "Password", true, RefreshMsFields);

        private void ToggleMsTrust()
        {
            _msTrust = !_msTrust;
            RefreshMsFields();
        }

        private void RefreshMsFields()
        {
            if (_msAddressText != null)
                _msAddressText.text = FormatMiniField(_msAddressText, "Address",
                    string.IsNullOrEmpty(_msAddress) ? "(http://host:port)" : _msAddress, 52, false, _msAddress);
            if (_msUserText != null)
                _msUserText.text = FormatMiniField(_msUserText, "User",
                    string.IsNullOrEmpty(_msUser) ? "(empty)" : _msUser, 40, false, _msUser);
            if (_msPasswordText != null)
                _msPasswordText.text = FormatMiniField(_msPasswordText, "Password",
                    string.IsNullOrEmpty(_msPassword) ? "(empty)" : new string('*', Math.Min(24, _msPassword.Length)),
                    40, true, _msPassword);
            SetToggleState(_msTrustLabel, _msTrust);
        }

        private void SetMsStatus(string message)
        {
            _msStatus = MediaServer.CleanError(message ?? "");
            if (_msStatus.Length > 220) _msStatus = _msStatus.Substring(0, 220) + "...";
            if (_msStatusText != null) _msStatusText.text = _msStatus;
        }

        private void SetMsCode(string message)
        {
            if (_msCodeText != null) _msCodeText.text = message ?? "";
        }

        private void MsClearFields()
        {
            _msAddress = "";
            _msUser = "";
            _msPassword = "";
            _msTrust = false;
            _msPinActive = false;
            _msQcActive = false;
            SetMsCode("");
            RefreshMsFields();
            SetMsStatus("Input fields cleared. Saved servers are untouched.");
        }

        // ================================================== list

        private MediaServerConfig FindMsServer(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            for (var i = 0; i < _msServers.Count; i++)
            {
                var server = _msServers[i];
                if (server != null && string.Equals(server.Id, id, StringComparison.OrdinalIgnoreCase))
                    return server;
            }
            return null;
        }

        /// <summary>Saved/discovered kind for an address, used as a hint when probing.</summary>
        private string KnownMsKindForUrl(string url)
        {
            var normalized = MediaServer.NormalizeBaseUrl(url);
            if (normalized.Length == 0) return "";
            for (var i = 0; i < _msServers.Count; i++)
            {
                var server = _msServers[i];
                if (server != null &&
                    string.Equals(MediaServer.NormalizeBaseUrl(server.Url), normalized,
                        StringComparison.OrdinalIgnoreCase))
                    return server.Kind ?? "";
            }
            for (var i = 0; i < _msDiscovered.Count; i++)
            {
                var server = _msDiscovered[i];
                if (server != null &&
                    string.Equals(MediaServer.NormalizeBaseUrl(server.Url), normalized,
                        StringComparison.OrdinalIgnoreCase))
                    return server.Kind ?? "";
            }
            return "";
        }

        private MediaServerConfig AddOrUpdateMsServer(MediaServerConfig config)
        {
            if (config == null) return null;
            if (string.IsNullOrEmpty(config.Id)) config.Id = MediaServer.NewId();
            var saved = MediaServer.UpsertServer(_msServers, config);
            MediaServer.SaveServers(_msServers);
            return saved;
        }

        private void RemoveMsServer(string id)
        {
            for (var i = _msServers.Count - 1; i >= 0; i--)
            {
                if (_msServers[i] != null &&
                    string.Equals(_msServers[i].Id, id, StringComparison.OrdinalIgnoreCase))
                    _msServers.RemoveAt(i);
            }
            MediaServer.SaveServers(_msServers);
            SetMsStatus("Server removed.");
            RebuildMsList();
        }

        private void RebuildMsList()
        {
            if (_msListRoot == null) return;

            for (var i = _msListRoot.transform.childCount - 1; i >= 0; i--)
                Destroy(_msListRoot.transform.GetChild(i).gameObject);

            var width = ((RectTransform)_msListRoot.transform).sizeDelta.x;

            var pages = Mathf.Max(1, Mathf.CeilToInt(_msServers.Count / (float)MsServersPerPage));
            _msServerPage = Mathf.Clamp(_msServerPage, 0, pages - 1);
            var start = _msServerPage * MsServersPerPage;

            var nameW = width - ScrollBarRowInset - 12f - 130f - 66f;   // 710 at 980 px panel
            const float searchW = 130f;
            const float delW = 66f;
            var shown = 0;
            for (var i = 0; i < MsServersPerPage; i++)
            {
                var index = start + i;
                if (index >= _msServers.Count) break;
                var server = _msServers[index];
                if (server == null) continue;
                var capture = server;
                var id = server.Id ?? "";
                var rowY = i * 44f;
                var label = MediaServer.KindLabel(server.Kind) + "  \u00b7  " + (server.Name ?? "Server") +
                            "   " + Truncate(server.Url ?? "", 34);
                var open = CreateButton(_msListRoot.transform, "MsServer_" + i, label, 0f, rowY, nameW, 42f,
                    () => OpenMediaServer(capture), RowFill, 16f);
                StyleRow(open, TextAlignmentOptions.Left);
                var search = CreateButton(_msListRoot.transform, "MsSearch_" + i, "Search", nameW + 6f, rowY,
                    searchW, 42f, () => BeginMediaServerSearch(capture), RowFill, 15f);
                StyleRow(search, TextAlignmentOptions.Center);
                var remove = CreateButton(_msListRoot.transform, "MsRemove_" + i, "X", nameW + 6f + searchW + 6f,
                    rowY, delW, 42f, () => RemoveMsServer(id), RowFill, 15f);
                StyleRow(remove, TextAlignmentOptions.Center);
                shown++;
            }

            if (shown == 0)
            {
                var none = CreateText(_msListRoot.transform, "MsNone",
                    "No saved servers yet. Use Discover LAN, Plex PIN, Quick Connect or Sign in below.",
                    16, TextAlignmentOptions.Center, TextDim);
                none.textWrappingMode = TextWrappingModes.Normal;
                PlaceTopLeft(none.rectTransform, 0f, 10f, width - ScrollBarRowInset, 48f);
            }

            UpdateScrollBar(_msScrollBar, _msServerPage, pages);

            if (pages > 1)
            {
                var pageText = CreateText(_msListRoot.transform, "MsPageLabel",
                    "Servers " + (_msServerPage + 1) + "/" + pages, 14, TextAlignmentOptions.Center, TextDim);
                PlaceTopLeft(pageText.rectTransform, 116f, 184f, 200f, 26f);
            }

            if (_msDiscovered.Count > 0)
            {
                var header = CreateText(_msListRoot.transform, "MsDiscoveredHeader",
                    "Discovered on LAN (tap to sign in)", 14, TextAlignmentOptions.Left, TextDim);
                PlaceTopLeft(header.rectTransform, 0f, 220f, width, 22f);
                for (var i = 0; i < _msDiscovered.Count && i < 2; i++)
                {
                    var ds = _msDiscovered[i];
                    if (ds == null) continue;
                    var capture = ds;
                    var label = MediaServer.KindLabel(ds.Kind) + "  \u00b7  " + (ds.Name ?? "Server") +
                                "   " + (ds.Url ?? "");
                    var row = CreateButton(_msListRoot.transform, "MsDiscovered_" + i, label, 0f,
                        244f + i * 44f, width, 40f, () => PickDiscoveredServer(capture), RowFill, 15f);
                    StyleRow(row, TextAlignmentOptions.Left);
                }
            }

            RaiseOverlays();
        }

        private void MsSetPage(int page)
        {
            var pages = Mathf.Max(1, Mathf.CeilToInt(_msServers.Count / (float)MsServersPerPage));
            page = Mathf.Clamp(page, 0, pages - 1);
            if (page == _msServerPage)
                return;

            _msServerPage = page;
            RebuildMsList();
        }

        private bool TryBeginMsScrollDrag()
        {
            if (_mediaServerPanel == null || !_mediaServerPanel.activeSelf || _msScrollBar == null)
                return false;

            var pages = Mathf.Max(1, Mathf.CeilToInt(_msServers.Count / (float)MsServersPerPage));
            return BeginPagedScrollDrag(_msScrollBar, _msServerPage, pages, MsSetPage);
        }

        private void OpenMediaServer(MediaServerConfig config)
        {
            if (config == null) return;
            HideMediaServerPanel();
            NavigateTo(MediaServer.BuildVirtual(config.Id, "home"));
        }

        private void BeginMediaServerSearch(MediaServerConfig config)
        {
            if (config == null) return;
            _msSearchServerId = config.Id ?? "";
            var serverName = config.Name ?? "server";
            ShowKeyboard("Search " + serverName, _msSearchQuery, value =>
            {
                _msSearchQuery = (value ?? "").Trim();
                if (_msSearchQuery.Length == 0) return;
                HideMediaServerPanel();
                NavigateTo(MediaServer.BuildVirtual(_msSearchServerId,
                    "search?q=" + Uri.EscapeDataString(_msSearchQuery)));
            }, null, value => _msSearchQuery = value ?? "");
        }

        private void PickDiscoveredServer(DiscoveredServer ds)
        {
            if (ds == null || string.IsNullOrEmpty(ds.Url)) return;
            _msAddress = MediaServer.NormalizeBaseUrl(ds.Url);
            _msTrust = _msAddress.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            RefreshMsFields();
            if (string.Equals(ds.Kind, MediaServer.KindPlex, StringComparison.OrdinalIgnoreCase))
            {
                SetMsStatus("Plex server address set. Press Plex PIN (4-digit code) or enter your Plex account login + password and press Sign in.");
                return;
            }
            if (string.Equals(ds.Kind, MediaServer.KindEmby, StringComparison.OrdinalIgnoreCase))
            {
                SetMsStatus("Emby server address set. Enter User + Password and press Sign in.");
                return;
            }
            SetMsStatus("Jellyfin server address set. Press Quick Connect or enter User + Password and press Sign in.");
            MsQuickConnect();
        }

        // ================================================== auth actions

        private void StartMsJob(string kind, Func<object> work)
        {
            var job = new MsJob { Kind = kind };
            _msJob = job;
            var thread = new Thread(() =>
            {
                try { job.Result = work(); }
                catch (Exception ex) { job.Error = MediaServer.CleanError(ex); }
                job.Done = true;
            })
            { IsBackground = true, Name = "KuruMediaServer" };
            thread.Start();
        }

        private void MsPlexPin()
        {
            if (_msJob != null) { ShowToast("Still processing...", 2f); return; }
            _msQcActive = false;
            _msPinActive = false;
            SetMsCode("");
            SetMsStatus("Requesting Plex PIN...");
            StartMsJob("pinStart", () =>
            {
                int pinId;
                string code, error;
                if (!MediaServer.PlexPinStart(out pinId, out code, out error))
                    throw new IOException(string.IsNullOrEmpty(error) ? "Plex PIN request failed" : error);
                return new MsPinStart { PinId = pinId, Code = code };
            });
        }

        private void MsQuickConnect()
        {
            if (_msJob != null) { ShowToast("Still processing...", 2f); return; }
            var url = MediaServer.NormalizeBaseUrl(_msAddress);
            if (url.Length == 0)
            {
                SetMsStatus("Enter the Jellyfin / Emby server address first (or use Discover LAN).");
                return;
            }
            _msPinActive = false;
            _msQcActive = false;
            SetMsCode("");
            SetMsStatus("Requesting Quick Connect code...");
            var trust = _msTrust || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            StartMsJob("qcStart", () =>
            {
                string secret, code, error;
                if (!MediaServer.QuickConnectStart(url, trust, out secret, out code, out error))
                    throw new IOException(string.IsNullOrEmpty(error) ? "Quick Connect failed" : error);
                return new MsQcStart { Secret = secret, Code = code, Url = url, Trust = trust };
            });
        }

        private void MsSignIn()
        {
            if (_msJob != null) { ShowToast("Still processing...", 2f); return; }
            var url = MediaServer.NormalizeBaseUrl(_msAddress);
            if (url.Length == 0)
            {
                SetMsStatus("Enter the Jellyfin / Emby server address first.");
                return;
            }
            _msPinActive = false;
            _msQcActive = false;
            SetMsCode("");
            SetMsStatus("Signing in...");
            var user = _msUser ?? "";
            var pass = _msPassword ?? "";
            var trust = _msTrust || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            var knownKind = KnownMsKindForUrl(url);
            StartMsJob("login", () =>
            {
                var kind = MediaServer.DetectServerKind(url, trust, out _);
                if (string.IsNullOrEmpty(kind) && !string.IsNullOrEmpty(knownKind))
                    kind = knownKind;
                if (string.IsNullOrEmpty(kind) && url.IndexOf(":32400", StringComparison.Ordinal) >= 0)
                    kind = MediaServer.KindPlex;
                MediaServerConfig config;
                string error;
                if (string.Equals(kind, MediaServer.KindPlex, StringComparison.OrdinalIgnoreCase))
                {
                    var plexServers = MediaServer.PlexPasswordSignIn(url, trust, user, pass, out error);
                    if (plexServers == null || plexServers.Count == 0)
                        throw new IOException(string.IsNullOrEmpty(error) ? "Plex sign-in failed" : error);
                    return plexServers;
                }
                if (!MediaServer.LoginByName(kind, url, trust, user, pass, out config, out error))
                    throw new IOException(string.IsNullOrEmpty(error) ? "Sign in failed" : error);
                return new List<MediaServerConfig> { config };
            });
        }

        private void MsDiscover()
        {
            if (_msJob != null) { ShowToast("Still processing...", 2f); return; }

            // Immediate feedback: the button itself changes to "Searching..."
            // with the active fill, the status line updates and a toast pops.
            SetMsDiscoverBusy(true);
            SetMsStatus("Searching LAN for Plex / Jellyfin / Emby...");
            ShowToast("Searching LAN for media servers...", 1.5f);
            StartMsJob("discover", () => MediaServer.Discover(1600));
        }

        // ================================================== job pump

        private void TickMediaServers()
        {
            if (_msJob != null && _msJob.Done)
            {
                var job = _msJob;
                _msJob = null;
                HandleMsJob(job);
            }

            if (_msPinActive && _msJob == null && Time.unscaledTime >= _msNextPoll)
            {
                _msNextPoll = Time.unscaledTime + 2f;
                var pinId = _msPinId;
                StartMsJob("pinPoll", () =>
                {
                    string token, error;
                    if (MediaServer.PlexPinPoll(pinId, out token, out error))
                        return token ?? "";
                    if (!string.IsNullOrEmpty(error)) throw new IOException(error);
                    return "";
                });
            }

            if (_msQcActive && _msJob == null && Time.unscaledTime >= _msNextPoll)
            {
                _msNextPoll = Time.unscaledTime + 2f;
                var draft = MediaServer.Clone(_msQcDraft);
                var secret = _msQcSecret;
                StartMsJob("qcPoll", () =>
                {
                    bool authenticated;
                    string error;
                    if (!MediaServer.QuickConnectPoll(draft, secret, out authenticated, out error))
                        throw new IOException(string.IsNullOrEmpty(error) ? "Quick Connect failed" : error);
                    if (!authenticated) return null;
                    MediaServer.RefreshServerInfo(draft);
                    return draft;
                });
            }
        }

        private void HandleMsJob(MsJob job)
        {
            if (job == null) return;
            switch (job.Kind)
            {
                case "discover":
                {
                    SetMsDiscoverBusy(false);
                    _msDiscovered.Clear();
                    var list = job.Result as List<DiscoveredServer>;
                    if (list != null) _msDiscovered.AddRange(list);
                    if (!string.IsNullOrEmpty(job.Error))
                        SetMsStatus("LAN discovery failed: " + job.Error);
                    else if (_msDiscovered.Count == 0)
                        SetMsStatus("No servers answered on LAN. Enter the address manually (Jellyfin/Emby :8096, Plex :32400).");
                    else
                        SetMsStatus(_msDiscovered.Count + " server(s) found on LAN. Tap one to sign in.");
                    RebuildMsList();
                    break;
                }
                case "pinStart":
                {
                    if (!string.IsNullOrEmpty(job.Error))
                    {
                        SetMsStatus("Plex PIN failed: " + job.Error);
                        break;
                    }
                    var start = job.Result as MsPinStart;
                    if (start == null) { SetMsStatus("Plex PIN failed."); break; }
                    _msPinActive = true;
                    _msPinId = start.PinId;
                    _msPinCode = start.Code ?? "";
                    _msNextPoll = Time.unscaledTime + 1.5f;
                    SetMsCode("Plex PIN: " + _msPinCode + "   \u2014   open https://plex.tv/link and enter it");
                    SetMsStatus("Waiting for Plex approval...");
                    break;
                }
                case "pinPoll":
                {
                    if (!string.IsNullOrEmpty(job.Error))
                    {
                        SetMsStatus("Plex PIN check failed, retrying: " + job.Error);
                        break;
                    }
                    var token = job.Result as string ?? "";
                    if (token.Length == 0)
                    {
                        SetMsCode("Plex PIN: " + _msPinCode + "   \u2014   waiting for approval at https://plex.tv/link");
                        break;
                    }
                    _msPinActive = false;
                    var address = MediaServer.NormalizeBaseUrl(_msAddress);
                    var trust = _msTrust || address.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
                    SetMsCode("Plex PIN accepted. Loading servers...");
                    SetMsStatus("Plex sign-in accepted.");
                    StartMsJob("plexAdd", () =>
                    {
                        string error;
                        var found = MediaServer.PlexTokenSignIn(address, trust, token, out error);
                        if ((found == null || found.Count == 0) && !string.IsNullOrEmpty(error))
                            throw new IOException(error);
                        return found;
                    });
                    break;
                }
                case "plexAdd":
                {
                    if (!string.IsNullOrEmpty(job.Error))
                    {
                        SetMsCode("");
                        SetMsStatus("Plex: " + job.Error);
                        break;
                    }
                    var servers = job.Result as List<MediaServerConfig>;
                    if (servers == null || servers.Count == 0)
                    {
                        SetMsCode("");
                        SetMsStatus("No Plex servers on this account. Enter the server address (http://host:32400) and try Plex PIN again.");
                        break;
                    }
                    foreach (var server in servers) AddOrUpdateMsServer(server);
                    SetMsCode("");
                    SetMsStatus("Added " + servers.Count + " Plex server(s).");
                    RebuildMsList();
                    break;
                }
                case "qcStart":
                {
                    if (!string.IsNullOrEmpty(job.Error))
                    {
                        SetMsStatus("Quick Connect: " + job.Error);
                        break;
                    }
                    var start = job.Result as MsQcStart;
                    if (start == null) { SetMsStatus("Quick Connect failed."); break; }
                    _msQcActive = true;
                    _msQcSecret = start.Secret ?? "";
                    _msQcCode = start.Code ?? "";
                    _msQcDraft = new MediaServerConfig
                    {
                        Id = MediaServer.NewId(),
                        Kind = MediaServer.KindJellyfin,
                        Url = start.Url ?? "",
                        TrustSelfSigned = start.Trust
                    };
                    _msNextPoll = Time.unscaledTime + 2f;
                    SetMsCode("Quick Connect code: " + _msQcCode + "   \u2014   approve it in the server web UI");
                    SetMsStatus("Waiting for Quick Connect approval...");
                    break;
                }
                case "qcPoll":
                {
                    if (!string.IsNullOrEmpty(job.Error))
                    {
                        SetMsStatus("Quick Connect check failed, retrying: " + job.Error);
                        break;
                    }
                    var config = job.Result as MediaServerConfig;
                    if (config == null)
                    {
                        SetMsCode("Quick Connect code: " + _msQcCode + "   \u2014   waiting for approval");
                        break;
                    }
                    _msQcActive = false;
                    AddOrUpdateMsServer(config);
                    SetMsCode("");
                    SetMsStatus("Signed in to " + (config.Name ?? "server") +
                                (string.IsNullOrEmpty(config.Username) ? "" : " as " + config.Username) + ".");
                    RebuildMsList();
                    break;
                }
                case "login":
                {
                    if (!string.IsNullOrEmpty(job.Error))
                    {
                        SetMsStatus("Sign in failed: " + job.Error);
                        break;
                    }
                    var configs = job.Result as List<MediaServerConfig>;
                    if (configs == null || configs.Count == 0) { SetMsStatus("Sign in failed."); break; }
                    foreach (var config in configs) AddOrUpdateMsServer(config);
                    var first = configs[0];
                    SetMsStatus("Signed in to " + (first.Name ?? "server") +
                                (string.IsNullOrEmpty(first.Username) ? "" : " as " + first.Username) +
                                (configs.Count > 1 ? " (+" + (configs.Count - 1) + " more server(s))" : "") + ".");
                    RebuildMsList();
                    break;
                }
                case "browse":
                    HandleMsBrowseFinished(job);
                    break;
            }
        }

        // ================================================== browsing

        private void NavigateMediaServer(string path)
        {
            string serverId, tail;
            if (!MediaServer.TryParseVirtual(path, out serverId, out tail))
            {
                ShowToast("Invalid media server path", 2.5f);
                return;
            }
            var config = FindMsServer(serverId);
            if (config == null)
            {
                ShowToast("Media server is not configured", 2.5f);
                ShowMediaServerPanel();
                return;
            }

            var previous = _folderPath;
            _folderPath = path;
            _folderPage = 0;
            _page = 0;
            _msFolders.Clear();
            _msItems.Clear();
            _msFolderTitles.Clear();
            _msBrowseTarget = path;
            _msBrowsePrevious = previous;
            if (_hint != null) _hint.text = config.Name ?? "Media server";

            ShowProcessing("Loading " + (config.Name ?? "media server") + "...");
            var cfg = MediaServer.Clone(config);
            StartMsJob("browse", () =>
            {
                string title, error;
                var items = MediaServer.Browse(cfg, tail, out title, out error);
                return new MsBrowseResult { Items = items, Title = title, Error = error };
            });
        }

        private void HandleMsBrowseFinished(MsJob job)
        {
            HideProcessing();
            var target = _msBrowseTarget;
            if (!string.Equals(_folderPath, target, StringComparison.Ordinal))
                return;

            var result = job.Result as MsBrowseResult;
            var error = job.Error ?? "";
            if (result == null && error.Length == 0) error = "Media server returned no data.";
            if (result != null && !string.IsNullOrEmpty(result.Error) &&
                (result.Items == null || result.Items.Count == 0))
                error = result.Error;

            if (error.Length > 0)
            {
                var first = FirstDisplayLine(error);
                ShowToast("Media server: " + first, 4f);
                Debug.LogWarning("[KuruPlayer] media server browse failed: " + first);
                var back = _msBrowsePrevious;
                if (string.IsNullOrEmpty(back) || MediaServer.IsVirtual(back) || !Directory.Exists(back))
                    back = MediaLibrary.RootPath;
                _folderPath = back;
                BuildBrowser(ContentRoot);
                ShowMediaServerPanel();
                SetMsStatus(error);
                return;
            }

            _msFolders.Clear();
            _msItems.Clear();
            _msFolderTitles.Clear();
            _msBrowseTitle = string.IsNullOrEmpty(result.Title) ? "Media server" : result.Title;
            if (result.Items != null)
            {
                foreach (var si in result.Items)
                {
                    if (si == null || string.IsNullOrEmpty(si.VirtualPath)) continue;
                    _serverItems[si.VirtualPath] = si;
                    if (si.IsFolder)
                    {
                        _msFolders.Add(si.VirtualPath);
                        _msFolderTitles[si.VirtualPath] = si.Title ?? "";
                    }
                    else
                    {
                        var display = string.IsNullOrEmpty(si.Title) ? "Untitled" : si.Title;
                        if (si.ResumeSeconds > 1.0)
                        {
                            var resumeText = MediaServer.FormatSeconds(si.ResumeSeconds);
                            if (!string.IsNullOrEmpty(resumeText))
                                display = "Continue watching " + resumeText + "  \u00b7  " + display;
                        }
                        _msItems.Add(new MediaItem
                        {
                            Path = si.VirtualPath,
                            DisplayName = display,
                            SizeBytes = si.SizeBytes,
                            DurationSeconds = si.DurationSeconds,
                            IsAudio = si.IsAudio
                        });
                    }
                }
            }
            BuildBrowser(ContentRoot);
            if (!string.IsNullOrEmpty(result.Error)) SetMsStatus(result.Error);
        }

        // ================================================== playback

        private void PlayMediaServer(MediaItem item)
        {
            if (item == null) return;
            if (_remoteOpening)
            {
                ShowToast("Still processing...", 2f);
                return;
            }
            StartCoroutine(PlayMediaServerRoutine(item));
        }

        private IEnumerator PlayMediaServerRoutine(MediaItem item)
        {
            _remoteOpening = true;
            ShowProcessing("Opening from media server...");

            var virtualPath = item.Path ?? "";
            string serverId, tail;
            MediaServer.TryParseVirtual(virtualPath, out serverId, out tail);
            var config = FindMsServer(serverId);
            ServerMediaItem si = null;
            _serverItems.TryGetValue(virtualPath, out si);

            if (config == null || si == null)
            {
                _remoteOpening = false;
                HideProcessing();
                ShowToast("Media server item is no longer available", 3f);
                yield break;
            }

            var cfg = MediaServer.Clone(config);
            var itemCopy = si.Clone();
            var op = new MsPrepareOp();
            var thread = new Thread(() =>
            {
                try { op.Result = MediaServer.PrepareStream(cfg, itemCopy); }
                catch (Exception ex) { op.Error = ex; }
                op.Done = true;
            })
            { IsBackground = true, Name = "KuruMediaServerOpen" };
            thread.Start();

            while (!op.Done)
                yield return null;

            _remoteOpening = false;

            var prepared = op.Result;
            if (op.Error != null || prepared == null || !prepared.Ok || string.IsNullOrEmpty(prepared.StreamUrl))
            {
                HideProcessing();
                var message = op.Error != null ? MediaServer.CleanError(op.Error)
                    : (prepared != null && !string.IsNullOrEmpty(prepared.Error) ? prepared.Error : "open failed");
                ShowToast("Media server open failed: " + FirstDisplayLine(message), 4f);
                Debug.LogWarning("[KuruPlayer] media server open failed: " + FirstDisplayLine(message));
                yield break;
            }

            if (prepared.Item != null)
            {
                prepared.Item.VirtualPath = virtualPath;
                _serverItems[virtualPath] = prepared.Item;
                si = prepared.Item;
            }
            StorePrepared(virtualPath, prepared);

            var streamUrl = prepared.StreamUrl;
            _streamSourceByUrl[streamUrl] = virtualPath;

            var streaming = new MediaItem
            {
                Path = streamUrl,
                DisplayName = item.DisplayName,
                SizeBytes = si.SizeBytes,
                DurationSeconds = si.DurationSeconds,
                IsImage = false,
                IsAudio = si.IsAudio
            };

            _video.VrHint = prepared.VrHint ?? "";
            _video.AutoDetectPathHint = prepared.OriginalName ?? "";

            // Resume is keyed by file name + size, like every other source:
            // the server's own position wins, then a local entry made while
            // the same file played from SMB, WebDAV or USB.
            var progressName = !string.IsNullOrEmpty(prepared.OriginalName)
                ? prepared.OriginalName : virtualPath;
            var progressSize = prepared.ContentLength > 0 ? prepared.ContentLength : si.SizeBytes;
            var duration = si.DurationSeconds > 0 ? si.DurationSeconds : prepared.DurationSeconds;

            var resume = si.ResumeSeconds > 1.0 ? si.ResumeSeconds : 0.0;
            if (resume <= 0.0 && AppState.TryGetResumeFor(progressName, progressSize, out var localResume))
                resume = localResume;
            if (resume > 0 && duration > 0 && resume > duration - 5.0) resume = 0;

            StartPlaybackStreaming(streaming, si.IsAudio, virtualPath, resume, progressName, progressSize);
            PrefetchNextServerItem(virtualPath);
        }

        private void StorePrepared(string virtualPath, PreparedServerStream prepared)
        {
            if (string.IsNullOrEmpty(virtualPath) || prepared == null) return;
            PreparedServerStream old = null;
            lock (_serverPreparedLock)
            {
                _serverPrepared.TryGetValue(virtualPath, out old);
                _serverPrepared[virtualPath] = prepared;
            }
            if (old != null && !ReferenceEquals(old, prepared) &&
                !string.IsNullOrEmpty(old.StreamUrl) &&
                !string.Equals(old.StreamUrl, prepared.StreamUrl, StringComparison.Ordinal) &&
                !string.Equals(old.StreamUrl, _lastStreamUrl, StringComparison.Ordinal) &&
                LoopbackStreamProxy.IsProxyUrl(old.StreamUrl))
            {
                try { LoopbackStreamProxy.Instance.ReleaseUrl(old.StreamUrl); } catch { }
            }
        }

        /// <summary>Drops cached prepared entries whose stream URL was released.</summary>
        private void ForgetPreparedStream(string streamUrl)
        {
            if (string.IsNullOrEmpty(streamUrl)) return;
            lock (_serverPreparedLock)
            {
                List<string> remove = null;
                foreach (var pair in _serverPrepared)
                {
                    if (pair.Value != null &&
                        string.Equals(pair.Value.StreamUrl, streamUrl, StringComparison.Ordinal))
                    {
                        if (remove == null) remove = new List<string>();
                        remove.Add(pair.Key);
                    }
                }
                if (remove != null)
                {
                    for (var i = 0; i < remove.Count; i++)
                        _serverPrepared.Remove(remove[i]);
                }
            }
        }

        /// <summary>
        /// Prepares the next media-server item in the background so auto-next
        /// can hand the player a ready loopback URL without blocking the main
        /// thread. Only the immediate next virtual item is prefetched.
        /// </summary>
        private void PrefetchNextServerItem(string virtualPath)
        {
            if (_playlist == null || _playlist.Count == 0) return;
            var index = _playlist.FindIndex(it => it != null &&
                string.Equals(it.Path, virtualPath, StringComparison.OrdinalIgnoreCase));
            if (index < 0) return;

            for (var i = index + 1; i < _playlist.Count; i++)
            {
                var next = _playlist[i];
                if (next == null) continue;
                if (!MediaServer.IsVirtual(next.Path)) return;
                if (next.IsImage || next.IsVault) continue;

                lock (_serverPreparedLock)
                {
                    if (_serverPrepared.ContainsKey(next.Path) || _serverPrefetching.Contains(next.Path))
                        return;
                    _serverPrefetching.Add(next.Path);
                }

                string sid, tail;
                if (!MediaServer.TryParseVirtual(next.Path, out sid, out tail)) return;
                var config = FindMsServer(sid);
                ServerMediaItem si;
                if (config == null || !_serverItems.TryGetValue(next.Path, out si) || si == null) return;

                var cfg = MediaServer.Clone(config);
                var itemCopy = si.Clone();
                var path = next.Path;
                var prefetch = new Thread(() =>
                {
                    PreparedServerStream result = null;
                    try { result = MediaServer.PrepareStream(cfg, itemCopy); } catch { }
                    lock (_serverPreparedLock)
                    {
                        _serverPrefetching.Remove(path);
                        if (result != null && result.Ok && result.Item != null &&
                            !string.IsNullOrEmpty(result.StreamUrl))
                        {
                            result.Item.VirtualPath = path;
                            if (!_serverPrepared.ContainsKey(path))
                                _serverPrepared[path] = result;
                            else if (LoopbackStreamProxy.IsProxyUrl(result.StreamUrl))
                            {
                                try { LoopbackStreamProxy.Instance.ReleaseUrl(result.StreamUrl); } catch { }
                            }
                        }
                    }
                })
                { IsBackground = true, Name = "KuruMediaServerPrefetch" };
                prefetch.Start();
                return;
            }
        }

        private List<SubtitleTrack> ResolveServerSubtitles(string path)
        {
            var source = ResolveSourcePath(path);
            if (!MediaServer.IsVirtual(source)) return null;
            PreparedServerStream prepared = null;
            lock (_serverPreparedLock) { _serverPrepared.TryGetValue(source, out prepared); }
            if (prepared == null || prepared.SubtitleTracks == null || prepared.SubtitleTracks.Count == 0)
                return null;
            return new List<SubtitleTrack>(prepared.SubtitleTracks);
        }

        // ================================================== progress sync

        private void TickMediaServerPlayback()
        {
            if (_video == null) return;
            var currentRaw = _video.CurrentPath ?? "";
            var currentVirtual = ResolveSourcePath(currentRaw);
            var isServer = MediaServer.IsVirtual(currentVirtual);

            if (_msPlayback != null)
            {
                var state = _msPlayback;
                var same = isServer &&
                           string.Equals(currentVirtual, state.VirtualPath, StringComparison.OrdinalIgnoreCase);
                if (!same)
                {
                    FinishMsPlayback(state, state.LastPosition, state.Duration, false);
                    _msPlayback = null;
                }
                else
                {
                    var duration = _video.Duration > 0.5 ? _video.Duration : state.Duration;
                    if (duration > 0) state.Duration = duration;
                    var pos = _video.CurrentTime;
                    if (pos >= 0) state.LastPosition = pos;

                    if (_video.IsFinished)
                    {
                        FinishMsPlayback(state, state.Duration > 0 ? state.Duration : state.LastPosition,
                            state.Duration, true);
                        _msPlayback = null;
                        return;
                    }

                    if (_video.IsPrepared)
                    {
                        var paused = !_video.IsPlaying;
                        var now = Time.unscaledTime;
                        if (!state.Started)
                        {
                            state.Started = true;
                            state.LastPaused = paused;
                            state.LastReportTime = now;
                            QueueMsReport(state, "start", paused, false);
                        }
                        else if (paused != state.LastPaused)
                        {
                            state.LastPaused = paused;
                            state.LastReportTime = now;
                            QueueMsReport(state, "progress", paused, false);
                        }
                        else if (now - state.LastReportTime >= 12f)
                        {
                            state.LastReportTime = now;
                            QueueMsReport(state, "progress", paused, false);
                        }
                    }
                }
            }

            if (_msPlayback == null && isServer && _video.IsPrepared && !_video.IsFinished)
            {
                // Auto-next (or any playback that bypassed PlayMediaServerRoutine).
                PreparedServerStream prepared = null;
                lock (_serverPreparedLock) { _serverPrepared.TryGetValue(currentVirtual, out prepared); }
                ServerMediaItem si = null;
                _serverItems.TryGetValue(currentVirtual, out si);
                if (si != null)
                {
                    var config = FindMsServer(si.ServerId);
                    if (config != null)
                    {
                        _msPlayback = new MsPlaybackState
                        {
                            Config = MediaServer.Clone(config),
                            Item = si.Clone(),
                            VirtualPath = currentVirtual,
                            PlaySessionId = prepared != null ? prepared.PlaySessionId ?? "" : "",
                            Duration = _video.Duration > 0.5 ? _video.Duration : si.DurationSeconds,
                            LastPosition = _video.CurrentTime,
                            LastReportTime = Time.unscaledTime,
                            Started = false
                        };
                        PrefetchNextServerItem(currentVirtual);
                    }
                }
            }
        }

        private void QueueMsReport(MsPlaybackState state, string kind, bool paused, bool watched)
        {
            if (state == null || state.Config == null || state.Item == null) return;
            var config = MediaServer.Clone(state.Config);
            var item = state.Item.Clone();
            var session = state.PlaySessionId ?? "";
            var position = state.LastPosition;
            var duration = state.Duration;
            var reportKind = kind ?? "progress";
            try
            {
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        string error;
                        var ok = MediaServer.ReportPlayback(config, item, session, position, duration,
                            reportKind, paused, watched, out error);
                        if (!ok && !string.IsNullOrEmpty(error))
                            Debug.LogWarning("[KuruPlayer] media server " + reportKind +
                                             " report failed: " + FirstDisplayLine(error));
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning("[KuruPlayer] media server report failed: " +
                                         FirstDisplayLine(MediaServer.CleanError(ex)));
                    }
                });
            }
            catch { }
        }

        private void FinishMsPlayback(MsPlaybackState state, double position, double duration, bool finished)
        {
            if (state == null) return;
            state.LastPosition = position;
            state.Duration = duration;
            var watched = finished ||
                          (duration > 0 && (position >= duration * 0.9 ||
                                            (duration - position <= 60.0 && position > duration * 0.5)));
            QueueMsReport(state, "stop", false, watched);
        }

        private void ShutdownMediaServers()
        {
            _msPinActive = false;
            _msQcActive = false;

            var state = _msPlayback;
            _msPlayback = null;
            if (state != null && state.Config != null && state.Item != null)
            {
                var pos = state.LastPosition;
                var dur = state.Duration;
                if (_video != null && !string.IsNullOrEmpty(_video.CurrentPath) &&
                    string.Equals(ResolveSourcePath(_video.CurrentPath), state.VirtualPath,
                        StringComparison.OrdinalIgnoreCase))
                {
                    if (_video.Duration > 0.5) dur = _video.Duration;
                    if (_video.CurrentTime >= 0) pos = _video.CurrentTime;
                }
                var watched = dur > 0 && (pos >= dur * 0.9 || (dur - pos) <= 60.0 && pos > dur * 0.5);
                var config = MediaServer.Clone(state.Config);
                var item = state.Item.Clone();
                var session = state.PlaySessionId ?? "";
                try
                {
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try
                        {
                            string error;
                            MediaServer.ReportPlayback(config, item, session, pos, dur, "stop", false,
                                watched, out error);
                        }
                        catch { }
                    });
                }
                catch { }
            }

            lock (_serverPreparedLock)
            {
                foreach (var pair in _serverPrepared)
                {
                    var prepared = pair.Value;
                    if (prepared == null || string.IsNullOrEmpty(prepared.StreamUrl)) continue;
                    if (!LoopbackStreamProxy.IsProxyUrl(prepared.StreamUrl)) continue;
                    try { LoopbackStreamProxy.Instance.ReleaseUrl(prepared.StreamUrl); } catch { }
                }
                _serverPrepared.Clear();
                _serverPrefetching.Clear();
            }
        }

        // ================================================== row posters

        /// <summary>
        /// Adds a lazy poster thumbnail to a visible media-server row. Only the
        /// rows currently built by BuildFileList (one page) request images, so
        /// large libraries never load more than a handful of posters at once.
        /// </summary>
        private void AddServerRowThumbnail(Button button, MediaItem item)
        {
            if (button == null || item == null) return;
            ServerMediaItem si;
            if (!_serverItems.TryGetValue(item.Path, out si) || si == null) return;
            if (string.IsNullOrEmpty(si.PosterPath)) return;
            var config = FindMsServer(si.ServerId);
            if (config == null) return;

            var thumbGo = new GameObject("Thumb", typeof(RectTransform), typeof(RawImage));
            thumbGo.transform.SetParent(button.transform, false);
            thumbGo.layer = 0;
            var rect = (RectTransform)thumbGo.transform;
            rect.anchorMin = new Vector2(0f, 0.5f);
            rect.anchorMax = new Vector2(0f, 0.5f);
            rect.pivot = new Vector2(0f, 0.5f);
            rect.anchoredPosition = new Vector2(3f, 0f);
            rect.sizeDelta = new Vector2(78f, 44f);

            var raw = thumbGo.GetComponent<RawImage>();
            raw.raycastTarget = false;
            raw.enabled = false;
            raw.color = Color.white;

            var label = button.GetComponentInChildren<TextMeshProUGUI>();
            if (label != null)
                label.margin = new Vector4(88f, 0f, 10f, 0f);

            var loader = thumbGo.AddComponent<ServerPosterLoader>();
            loader.Begin(MediaServer.Clone(config), si.Clone(), raw);
        }
    }

    /// <summary>
    /// Loads one media-server poster through the loopback proxy (auth headers
    /// stay in the proxy) and frees the proxy source and texture when the row
    /// is rebuilt or destroyed.
    /// </summary>
    public sealed class ServerPosterLoader : MonoBehaviour
    {
        private RawImage _target;
        private string _proxyUrl = "";
        private UnityWebRequest _request;
        private Texture2D _texture;

        public void Begin(MediaServerConfig config, ServerMediaItem item, RawImage target)
        {
            _target = target;
            StartCoroutine(LoadRoutine(config, item));
        }

        private IEnumerator LoadRoutine(MediaServerConfig config, ServerMediaItem item)
        {
            string url = "";
            string error = "";
            var done = false;
            var thread = new Thread(() =>
            {
                try { url = MediaServer.PrepareImageUrl(config, item, 160, 90, out error); }
                catch (Exception ex) { error = MediaServer.CleanError(ex); }
                done = true;
            })
            { IsBackground = true, Name = "KuruPosterUrl" };
            thread.Start();
            while (!done) yield return null;

            if (this == null || _target == null)
            {
                ReleaseProxy(url);
                yield break;
            }
            if (string.IsNullOrEmpty(url)) yield break;

            _proxyUrl = url;
            _request = UnityWebRequestTexture.GetTexture(url, true);
            _request.timeout = 15;
            yield return _request.SendWebRequest();
            if (this == null) yield break;

            if (_request != null && _request.result == UnityWebRequest.Result.Success && _target != null)
            {
                _texture = DownloadHandlerTexture.GetContent(_request);
                if (_texture != null)
                {
                    _target.texture = _texture;
                    _target.enabled = true;
                }
            }
            CleanupRequest();
            ReleaseProxy(_proxyUrl);
            _proxyUrl = "";
        }

        private void CleanupRequest()
        {
            if (_request == null) return;
            try { _request.Dispose(); } catch { }
            _request = null;
        }

        private static void ReleaseProxy(string url)
        {
            if (string.IsNullOrEmpty(url) || !LoopbackStreamProxy.IsProxyUrl(url)) return;
            try { LoopbackStreamProxy.Instance.ReleaseUrl(url); } catch { }
        }

        private void OnDestroy()
        {
            StopAllCoroutines();
            CleanupRequest();
            ReleaseProxy(_proxyUrl);
            _proxyUrl = "";
            if (_texture != null)
            {
                Destroy(_texture);
                _texture = null;
            }
            if (_target != null) _target.texture = null;
        }
    }
}
