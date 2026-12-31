using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace KuruPlayer
{
    /// <summary>
    /// WebDAV + URL-video windows, remote playback and remote still images.
    /// The windows follow the SMB panel layout; media plays through
    /// <see cref="LoopbackStreamProxy"/> (WebDAV always, plain HTTP URLs pass
    /// through untouched). Passwords and tokens are scrubbed from every
    /// visible string and log line.
    /// </summary>
    public sealed partial class AppUI
    {
        // ---- WebDAV panel ----
        private GameObject _webDavPanel;
        private TextMeshProUGUI _webDavStatus;
        private GameObject _webDavListRoot;
        private TextMeshProUGUI _webDavAddressText;
        private TextMeshProUGUI _webDavUserText;
        private TextMeshProUGUI _webDavPasswordText;
        private TextMeshProUGUI _webDavTokenText;
        private TextMeshProUGUI _webDavBearerLabel;
        private TextMeshProUGUI _webDavTrustLabel;
        private string _webDavAddress = "";
        private readonly List<WebDavFs.RecentLocation> _webDavRecent = new List<WebDavFs.RecentLocation>();
        private string _webDavErrorText = "";

        // ---- WebDAV async folder listing ----
        private volatile bool _webDavListDone;
        private string _webDavListingTarget = "";
        private WebDavFs.Listing _webDavListingResult;
        private readonly List<string> _webDavFolders = new List<string>();
        private readonly List<MediaItem> _webDavItems = new List<MediaItem>();

        // ---- URL video panel ----
        private GameObject _urlPanel;
        private TextMeshProUGUI _urlStatus;
        private GameObject _urlListRoot;
        private TextMeshProUGUI _urlAddressText;
        private TextMeshProUGUI _urlUserText;
        private TextMeshProUGUI _urlPasswordText;
        private TextMeshProUGUI _urlTrustLabel;
        private string _urlAddress = "";
        private string _urlUser = "";
        private string _urlPassword = "";
        private readonly List<HttpFs.RecentLocation> _urlRecent = new List<HttpFs.RecentLocation>();
        private string _urlErrorText = "";
        private volatile bool _urlProbing;
        private volatile bool _urlProbeDone;
        private HttpFs.ProbeResult _urlProbeResult;
        private string _urlPendingPlay = "";

        // ---- remote playback state ----
        private bool _remoteOpening;   // a remote open (stream or image) is in progress
        // Loopback / stream URL -> original remote browser path, so prev/next
        // and the playing-row highlight can find the source again.
        private readonly Dictionary<string, string> _streamSourceByUrl =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private string _lastStreamUrl = "";    // newest proxy URL handed to the player
        private string _imageProxyUrl = "";    // proxy URL behind a loading still image
        private string _remoteImageTemp = "";  // buffered remote image file, deleted on ClearImage

        /// <summary>Thread-completion holder for remote opens.</summary>
        private sealed class RemoteOp
        {
            public volatile bool Done;
            public string Result;
            public long Length = -1;
            public Exception Error;
        }

        // ================================================== WebDAV panel

        private void BuildWebDavPanel(RectTransform root)
        {
            const float w = 980f;
            const float h = 760f;

            var panelImage = CreatePanel(root, "WebDavPanel", (CanvasWidth - w) * 0.5f, (CanvasHeight - h) * 0.5f,
                w, h, PanelFill, 18f, true);
            var panel = (RectTransform)panelImage.transform;
            var webDavRim = panelImage.transform.Find("Rim").GetComponent<Image>();
            if (webDavRim != null) webDavRim.color = new Color(1f, 0.58f, 0.05f, 1f);
            _webDavPanel = panelImage.gameObject;
            _webDavPanel.SetActive(false);

            var title = CreateText(panel, "WebDavTitle", "WebDAV", 24, TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(title.rectTransform, 18f, 12f, 300f, 32f);

            _webDavStatus = CreateText(panel, "WebDavStatus", "", 15, TextAlignmentOptions.Left, TextDim);
            _webDavStatus.textWrappingMode = TextWrappingModes.Normal;
            PlaceTopLeft(_webDavStatus.rectTransform, 330f, 16f, w - 348f - 120f, 56f);

            CreateButton(panel, "WebDavClose", "Close", w - 110f, 12f, 90f, 32f, HideWebDavPanel, RowFill, 15f);

            _webDavAddressText = AddSmbField(panel, "WebDavAddress", w - 36f, 78f, "Address", EditWebDavAddress);
            _webDavUserText = AddSmbField(panel, "WebDavUser", w - 36f, 124f, "User", EditWebDavUser);
            _webDavPasswordText = AddSmbField(panel, "WebDavPassword", w - 36f, 170f, "Password", EditWebDavPassword);
            _webDavTokenText = AddSmbField(panel, "WebDavToken", w - 36f, 216f, "Token", EditWebDavToken);

            var bearer = CreateButton(panel, "WebDavBearer", "Bearer token", 18f, 262f, 300f, 42f,
                ToggleWebDavBearer, RowFill, 17f);
            StyleRow(bearer, TextAlignmentOptions.Center);
            _webDavBearerLabel = bearer.GetComponentInChildren<TextMeshProUGUI>();

            var trust = CreateButton(panel, "WebDavTrust", "Trust self-signed HTTPS", 330f, 262f, 340f, 42f,
                ToggleWebDavTrust, RowFill, 17f);
            StyleRow(trust, TextAlignmentOptions.Center);
            _webDavTrustLabel = trust.GetComponentInChildren<TextMeshProUGUI>();

            var listRoot = new GameObject("WebDavRecents", typeof(RectTransform));
            listRoot.transform.SetParent(panel, false);
            var listRect = (RectTransform)listRoot.transform;
            listRect.anchorMin = listRect.anchorMax = new Vector2(0f, 1f);
            listRect.pivot = new Vector2(0f, 1f);
            listRect.anchoredPosition = new Vector2(18f, -316f);
            listRect.sizeDelta = new Vector2(w - 36f, 356f);
            _webDavListRoot = listRoot;

            const float btnY = h - 74f;
            const float btnH = 52f;
            CreateButton(panel, "WebDavConnect", "Connect", 18f, btnY, 150f, btnH, WebDavConnect, RowFill, 17f);
            CreateButton(panel, "WebDavClear", "Clear", 182f, btnY, 110f, btnH, WebDavClearFields, RowFill, 17f);
        }

        public void ShowWebDavPanel()
        {
            if (_webDavPanel == null) return;
            _webDavPanel.SetActive(true);
            RaiseOverlays();
            if (string.IsNullOrEmpty(_webDavAddress)) _webDavAddress = WebDavFs.Scheme;
            LoadWebDavRecent();
            RefreshWebDavFields();
            RebuildWebDavList();
            SetWebDavStatus("webdav://host:port/path or webdavs://host:port/path. Paths start at the server root: " +
                "for wsgidav --root=SHARE use webdav://HOST:8080 (no /SHARE). A media-file address opens directly. " +
                "User/Password or Bearer token; self-signed HTTPS is opt-in.");
        }

        public void HideWebDavPanel()
        {
            if (_webDavPanel != null) _webDavPanel.SetActive(false);
        }

        private void EditWebDavAddress() => ShowKeyboardField(
            "WebDAV address   webdav://host/path   or   webdavs://host/path", _webDavAddress,
            v => { _webDavAddress = v; RefreshWebDavFields(); },
            _webDavAddressText, "Address", false, RefreshWebDavFields);

        private void EditWebDavUser() => ShowKeyboardField("WebDAV user (empty = anonymous)", WebDavFs.User,
            v => { WebDavFs.User = v; RefreshWebDavFields(); },
            _webDavUserText, "User", false, RefreshWebDavFields);

        private void EditWebDavPassword() => ShowKeyboardField("WebDAV password", WebDavFs.Password,
            v => { WebDavFs.Password = v; RefreshWebDavFields(); },
            _webDavPasswordText, "Password", true, RefreshWebDavFields);

        private void EditWebDavToken() => ShowKeyboardField(
            "Bearer token (Yandex Disk OAuth, Nextcloud app password)", WebDavFs.Token,
            v => { WebDavFs.Token = v; RefreshWebDavFields(); },
            _webDavTokenText, "Token", true, RefreshWebDavFields);

        private void ToggleWebDavBearer()
        {
            WebDavFs.UseBearer = !WebDavFs.UseBearer;
            RefreshWebDavFields();
        }

        private void ToggleWebDavTrust()
        {
            WebDavFs.TrustSelfSigned = !WebDavFs.TrustSelfSigned;
            RefreshWebDavFields();
        }

        private void RefreshWebDavFields()
        {
            var addr = string.IsNullOrEmpty(_webDavAddress) ? WebDavFs.Scheme : _webDavAddress;
            if (_webDavAddressText != null)
                _webDavAddressText.text = FormatMiniField(_webDavAddressText, "Address",
                    WebDavFs.ScrubCredentials(addr), 52, false, addr);
            if (_webDavUserText != null)
                _webDavUserText.text = FormatMiniField(_webDavUserText, "User",
                    WebDavFs.User.Length == 0 ? "(anonymous)" : WebDavFs.User, 40, false, WebDavFs.User);
            if (_webDavPasswordText != null)
                _webDavPasswordText.text = FormatMiniField(_webDavPasswordText, "Password",
                    WebDavFs.Password.Length == 0 ? "(empty)" : new string('*', Math.Min(24, WebDavFs.Password.Length)),
                    40, true, WebDavFs.Password);
            if (_webDavTokenText != null)
                _webDavTokenText.text = FormatMiniField(_webDavTokenText, "Token",
                    WebDavFs.Token.Length == 0 ? "(empty)" : new string('*', Math.Min(20, WebDavFs.Token.Length)),
                    40, true, WebDavFs.Token);
            SetToggleState(_webDavBearerLabel, WebDavFs.UseBearer);
            SetToggleState(_webDavTrustLabel, WebDavFs.TrustSelfSigned);
        }

        private void WebDavClearFields()
        {
            // Clear the entered data only; the Recent list stays untouched.
            _webDavAddress = WebDavFs.Scheme;
            WebDavFs.User = "";
            WebDavFs.Password = "";
            WebDavFs.Token = "";
            WebDavFs.UseBearer = false;
            RefreshWebDavFields();
            SetWebDavStatus("Input fields cleared. Recent list is untouched.");
        }

        private void WebDavConnect()
        {
            var raw = (_webDavAddress ?? "").Trim();
            if (raw.Length == 0)
            {
                SetWebDavStatus("Enter webdav://host/path or webdavs://host/path");
                return;
            }

            if (!raw.StartsWith("webdav", StringComparison.OrdinalIgnoreCase))
                raw = WebDavFs.Scheme + raw;

            if (!WebDavFs.TryParse(raw, out var t, out var error))
            {
                SetWebDavStatus(error);
                return;
            }

            var full = t.HasCredentials
                ? WebDavFs.BuildUrl(raw, null, null, t.Path)
                : WebDavFs.BuildUrl(raw, WebDavFs.User, WebDavFs.Password, t.Path);

            if (string.IsNullOrEmpty(full))
            {
                SetWebDavStatus("Host required");
                return;
            }

            // Show the normalized effective target (bare hosts get webdav://)
            // so the address field matches what is actually requested.
            if (!t.HasCredentials && string.IsNullOrEmpty(WebDavFs.User))
            {
                _webDavAddress = WebDavFs.NormalizeDir(full);
                RefreshWebDavFields();
            }

            // An address that points at a media file opens that file; listing
            // it as a folder only produces a PROPFIND 404 on most servers.
            // Typing webdav://host/share/movie.mp4 therefore plays the movie.
            // A query part (?token=...) belongs to the URL, not the file name.
            var lastSegment = full.Substring(full.LastIndexOf('/') + 1);
            var query = lastSegment.IndexOfAny(new[] { '?', '#' });
            if (query >= 0) lastSegment = lastSegment.Substring(0, query);
            if (MediaLibrary.IsListedMediaPath(lastSegment))
            {
                WebDavFs.RememberRecent(full, WebDavFs.User, WebDavFs.Password, WebDavFs.Token,
                    WebDavFs.UseBearer, WebDavFs.TrustSelfSigned);

                HideWebDavPanel();
                PlayRemote(new MediaItem
                {
                    Path = full,
                    DisplayName = System.IO.Path.GetFileNameWithoutExtension(lastSegment),
                    IsImage = MediaLibrary.IsImagePath(lastSegment),
                    IsAudio = MediaLibrary.IsAudioPath(lastSegment)
                });
                return;
            }

            WebDavFs.RememberRecent(full, WebDavFs.User, WebDavFs.Password, WebDavFs.Token,
                WebDavFs.UseBearer, WebDavFs.TrustSelfSigned);

            HideWebDavPanel();
            NavigateTo(full);
        }

        private void LoadWebDavRecent()
        {
            _webDavRecent.Clear();
            var saved = WebDavFs.LoadRecent();
            foreach (var entry in saved)
            {
                if (entry == null || string.IsNullOrEmpty(entry.Address)) continue;
                if (!WebDavFs.IsWebDav(entry.Address)) continue;
                if (_webDavRecent.Exists(r =>
                        string.Equals(r.Address, entry.Address, StringComparison.OrdinalIgnoreCase)))
                    continue;
                _webDavRecent.Add(entry);
                if (_webDavRecent.Count >= WebDavFs.RecentMax) break;
            }
        }

        private void PickWebDavRecent(WebDavFs.RecentLocation recent)
        {
            if (recent == null) return;
            _webDavAddress = recent.Address ?? "";
            WebDavFs.User = recent.User ?? "";
            WebDavFs.Password = recent.Password ?? "";
            WebDavFs.Token = recent.Token ?? "";
            WebDavFs.UseBearer = recent.UseBearer;
            WebDavFs.TrustSelfSigned = recent.TrustSelfSigned;
            RefreshWebDavFields();
            WebDavConnect();
        }

        private void RemoveWebDavRecent(string address)
        {
            var match = WebDavFs.NormalizeDir(address ?? "");
            for (var i = _webDavRecent.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_webDavRecent[i].Address, match, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(_webDavRecent[i].Address, address, StringComparison.OrdinalIgnoreCase))
                    _webDavRecent.RemoveAt(i);
            }
            WebDavFs.SaveRecent(_webDavRecent);
            RebuildWebDavList();
        }

        private void SetWebDavStatus(string message)
        {
            var text = WebDavFs.ScrubCredentials(message ?? "");
            // Multi-line (or very long) text is an error/stack detail: show it
            // in the big list area, keep one short line in the status label.
            if (text.IndexOf('\n') >= 0)
            {
                _webDavErrorText = text;
                var line = text;
                var cut = line.IndexOf('\n');
                if (cut >= 0) line = line.Substring(0, cut);
                if (line.Length > 110) line = line.Substring(0, 110) + "...";
                if (_webDavStatus != null) _webDavStatus.text = line + "   (details below)";
                RebuildWebDavList();
                return;
            }

            _webDavErrorText = "";
            if (_webDavStatus != null) _webDavStatus.text = text;
            RebuildWebDavList();
        }

        private void RebuildWebDavList()
        {
            if (_webDavListRoot == null) return;

            for (var i = _webDavListRoot.transform.childCount - 1; i >= 0; i--)
                Destroy(_webDavListRoot.transform.GetChild(i).gameObject);

            var width = ((RectTransform)_webDavListRoot.transform).sizeDelta.x;

            var rowY = 0f;
            if (!string.IsNullOrEmpty(_webDavErrorText))
            {
                var err = CreateText(_webDavListRoot.transform, "WebDavError", _webDavErrorText, 14,
                    TextAlignmentOptions.TopLeft, SmbErrorColor);
                err.textWrappingMode = TextWrappingModes.Normal;
                PlaceTopLeft(err.rectTransform, 0f, 0f, width, 186f);
                rowY = 192f;
            }

            var shown = 0;
            const float delW = 46f;
            foreach (var recent in _webDavRecent)
            {
                if (shown >= WebDavFs.RecentMax) break;
                var capture = recent;
                var address = recent.Address ?? "";
                var label = "Recent   " + Truncate(address, 46);
                var rowTop = rowY + shown * 46f;
                var button = CreateButton(_webDavListRoot.transform, "WebDavRecent_" + shown, label,
                    0f, rowTop, width - delW - 6f, 42f, () => PickWebDavRecent(capture), RowFill, 17f);
                StyleRow(button, TextAlignmentOptions.Left);
                var remove = CreateButton(_webDavListRoot.transform, "WebDavRecentDel_" + shown, "X",
                    width - delW, rowTop, delW, 42f, () => RemoveWebDavRecent(address), RowFill, 16f);
                StyleRow(remove, TextAlignmentOptions.Center);
                var delLabel = remove.GetComponentInChildren<TextMeshProUGUI>();
                if (delLabel != null) delLabel.margin = new Vector4(4f, 0f, 4f, 0f);
                shown++;
            }

            if (shown == 0 && string.IsNullOrEmpty(_webDavErrorText))
            {
                var none = CreateText(_webDavListRoot.transform, "WebDavNone",
                    "No recent WebDAV servers. Enter webdav://host/path (or webdavs://) and press Connect.",
                    17, TextAlignmentOptions.Center, TextDim);
                none.textWrappingMode = TextWrappingModes.Normal;
                PlaceTopLeft(none.rectTransform, 0f, 8f, width, 56f);
                return;
            }

            RaiseOverlays();
        }

        // ================================================== URL video panel

        private void BuildUrlPanel(RectTransform root)
        {
            const float w = 860f;
            const float h = 620f;

            var panelImage = CreatePanel(root, "UrlVideoPanel", (CanvasWidth - w) * 0.5f, (CanvasHeight - h) * 0.5f,
                w, h, PanelFill, 18f, true);
            var panel = (RectTransform)panelImage.transform;
            var urlRim = panelImage.transform.Find("Rim").GetComponent<Image>();
            if (urlRim != null) urlRim.color = new Color(1f, 0.58f, 0.05f, 1f);
            _urlPanel = panelImage.gameObject;
            _urlPanel.SetActive(false);

            var title = CreateText(panel, "UrlVideoTitle", "URL video", 24, TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(title.rectTransform, 18f, 12f, 300f, 32f);

            _urlStatus = CreateText(panel, "UrlVideoStatus", "", 15, TextAlignmentOptions.Left, TextDim);
            _urlStatus.textWrappingMode = TextWrappingModes.Normal;
            PlaceTopLeft(_urlStatus.rectTransform, 300f, 16f, w - 318f - 120f, 56f);

            CreateButton(panel, "UrlVideoClose", "Close", w - 110f, 12f, 90f, 32f, HideUrlPanel, RowFill, 15f);

            _urlAddressText = AddSmbField(panel, "UrlVideoAddress", w - 36f, 78f, "URL", EditUrlAddress);
            _urlUserText = AddSmbField(panel, "UrlVideoUser", w - 36f, 124f, "User", EditUrlUser);
            _urlPasswordText = AddSmbField(panel, "UrlVideoPassword", w - 36f, 170f, "Password", EditUrlPassword);

            var trust = CreateButton(panel, "UrlVideoTrust", "Trust self-signed HTTPS", 18f, 226f, 340f, 42f,
                ToggleUrlTrust, RowFill, 17f);
            StyleRow(trust, TextAlignmentOptions.Center);
            _urlTrustLabel = trust.GetComponentInChildren<TextMeshProUGUI>();

            var listRoot = new GameObject("UrlVideoRecents", typeof(RectTransform));
            listRoot.transform.SetParent(panel, false);
            var listRect = (RectTransform)listRoot.transform;
            listRect.anchorMin = listRect.anchorMax = new Vector2(0f, 1f);
            listRect.pivot = new Vector2(0f, 1f);
            listRect.anchoredPosition = new Vector2(18f, -286f);
            listRect.sizeDelta = new Vector2(w - 36f, h - 286f - 92f);
            _urlListRoot = listRoot;

            const float btnY = h - 74f;
            const float btnH = 52f;
            CreateButton(panel, "UrlVideoPlay", "Play", 18f, btnY, 150f, btnH, UrlConnect, RowFill, 17f);
            CreateButton(panel, "UrlVideoClear", "Clear", 182f, btnY, 110f, btnH, UrlClearCredentials, RowFill, 17f);
        }

        public void ShowUrlPanel()
        {
            if (_urlPanel == null) return;
            _urlPanel.SetActive(true);
            RaiseOverlays();
            if (string.IsNullOrEmpty(_urlAddress)) _urlAddress = "https://";
            LoadUrlRecent();
            RefreshUrlFields();
            RebuildUrlList();
            SetUrlStatus("Direct media link (http:// or https://). user:pass@host in the URL or " +
                "User/Password fields for Basic auth.");
        }

        public void HideUrlPanel()
        {
            if (_urlPanel != null) _urlPanel.SetActive(false);
        }

        private void EditUrlAddress() => ShowKeyboardField("Media URL   http://host/file.mp4", _urlAddress,
            v => { _urlAddress = v; RefreshUrlFields(); },
            _urlAddressText, "URL", false, RefreshUrlFields);

        private void EditUrlUser() => ShowKeyboardField("User for Basic auth (optional)", _urlUser,
            v => { _urlUser = v; RefreshUrlFields(); },
            _urlUserText, "User", false, RefreshUrlFields);

        private void EditUrlPassword() => ShowKeyboardField("Password for Basic auth (optional)", _urlPassword,
            v => { _urlPassword = v; RefreshUrlFields(); },
            _urlPasswordText, "Password", true, RefreshUrlFields);

        private void ToggleUrlTrust()
        {
            HttpFs.TrustSelfSigned = !HttpFs.TrustSelfSigned;
            RefreshUrlFields();
        }

        private void RefreshUrlFields()
        {
            var addr = string.IsNullOrEmpty(_urlAddress) ? "https://" : _urlAddress;
            if (_urlAddressText != null)
                _urlAddressText.text = FormatMiniField(_urlAddressText, "URL",
                    HttpFs.ScrubCredentials(addr), 56, false, addr);
            if (_urlUserText != null)
                _urlUserText.text = FormatMiniField(_urlUserText, "User",
                    _urlUser.Length == 0 ? "(none)" : _urlUser, 40, false, _urlUser);
            if (_urlPasswordText != null)
                _urlPasswordText.text = FormatMiniField(_urlPasswordText, "Password",
                    _urlPassword.Length == 0 ? "(empty)" : new string('*', Math.Min(24, _urlPassword.Length)),
                    40, true, _urlPassword);
            SetToggleState(_urlTrustLabel, HttpFs.TrustSelfSigned);
        }

        private void UrlClearCredentials()
        {
            _urlUser = "";
            _urlPassword = "";
            RefreshUrlFields();
            // Recents keep their address; only wipe stored credentials.
            foreach (var recent in _urlRecent)
            {
                recent.User = "";
                recent.Password = "";
            }
            HttpFs.SaveRecent(_urlRecent);
            RebuildUrlList();
        }

        private void UrlConnect()
        {
            if (_urlProbing || _remoteOpening) return;

            var raw = (_urlAddress ?? "").Trim();
            if (raw.Length == 0)
            {
                SetUrlStatus("Enter http:// or https:// URL");
                return;
            }

            if (!raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                raw = "http://" + raw;

            if (!HttpFs.TryParseAuth(raw, out _, out _, out _, out _))
            {
                SetUrlStatus("Invalid URL (http:// or https:// required)");
                return;
            }

            var full = HttpFs.WithCredentials(raw, _urlUser, _urlPassword);

            _urlProbing = true;
            _urlProbeDone = false;
            _urlPendingPlay = full;
            SetUrlStatus("Checking URL...");
            RebuildUrlList();

            var thread = new System.Threading.Thread(() =>
            {
                HttpFs.ProbeResult result;
                try { result = HttpFs.Probe(full); }
                catch (Exception ex)
                {
                    result = new HttpFs.ProbeResult { Error = HttpFs.ScrubCredentials(ex.Message) };
                }
                _urlProbeResult = result;
                _urlProbeDone = true;
            })
            { IsBackground = true, Name = "KuruUrlProbe" };
            thread.Start();
        }

        /// <summary>Runs on the main thread when the URL probe thread finishes.</summary>
        private void HandleUrlProbeFinished()
        {
            _urlProbing = false;

            var result = _urlProbeResult;
            var target = _urlPendingPlay;

            if (result == null || !result.Ok)
            {
                var message = result != null && !string.IsNullOrEmpty(result.Error)
                    ? result.Error : "URL check failed";
                SetUrlStatus(message);
                ShowToast("URL check failed: " + message, 3f);
                RebuildUrlList();
                return;
            }

            var type = string.IsNullOrEmpty(result.ContentType) ? "unknown type" : result.ContentType;
            var sizeText = FormatUrlSize(result.ContentLength);
            var status = "OK   HTTP " +
                result.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture) + "   " + type;
            if (sizeText.Length > 0) status += "   " + sizeText;
            if (result.AcceptRanges) status += "   seekable";
            SetUrlStatus(status);

            if (string.IsNullOrEmpty(target))
                return;

            HttpFs.RememberRecent(target, _urlUser, _urlPassword);
            LoadUrlRecent();

            HideUrlPanel();
            ShowToast("URL OK: " + type + (sizeText.Length > 0 ? ", " + sizeText : ""), 2f);

            var clean = TrimUrlForKind(target);
            var isImage = (result.ContentType != null &&
                           result.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) ||
                          MediaLibrary.IsImagePath(clean);
            var isAudio = !isImage &&
                          ((result.ContentType != null &&
                            result.ContentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)) ||
                           MediaLibrary.IsAudioPath(clean));

            StartCoroutine(PlayRemoteUrlRoutine(target, isImage, isAudio));
        }

        private void LoadUrlRecent()
        {
            _urlRecent.Clear();
            var saved = HttpFs.LoadRecent();
            foreach (var entry in saved)
            {
                if (entry == null || string.IsNullOrEmpty(entry.Address)) continue;
                if (!HttpFs.IsHttp(entry.Address)) continue;
                if (_urlRecent.Exists(r =>
                        string.Equals(r.Address, entry.Address, StringComparison.OrdinalIgnoreCase)))
                    continue;
                _urlRecent.Add(entry);
                if (_urlRecent.Count >= HttpFs.RecentMax) break;
            }
        }

        private void PickUrlRecent(HttpFs.RecentLocation recent)
        {
            if (recent == null) return;
            _urlAddress = recent.Address ?? "";
            _urlUser = recent.User ?? "";
            _urlPassword = recent.Password ?? "";
            RefreshUrlFields();
            UrlConnect();
        }

        private void RemoveUrlRecent(string address)
        {
            for (var i = _urlRecent.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_urlRecent[i].Address, address, StringComparison.OrdinalIgnoreCase))
                    _urlRecent.RemoveAt(i);
            }
            HttpFs.SaveRecent(_urlRecent);
            RebuildUrlList();
        }

        private void SetUrlStatus(string message)
        {
            var text = HttpFs.ScrubCredentials(message ?? "");
            if (text.IndexOf('\n') >= 0)
            {
                _urlErrorText = text;
                var line = text;
                var cut = line.IndexOf('\n');
                if (cut >= 0) line = line.Substring(0, cut);
                if (line.Length > 110) line = line.Substring(0, 110) + "...";
                if (_urlStatus != null) _urlStatus.text = line + "   (details below)";
                RebuildUrlList();
                return;
            }

            _urlErrorText = "";
            if (_urlStatus != null) _urlStatus.text = text;
            RebuildUrlList();
        }

        private void RebuildUrlList()
        {
            if (_urlListRoot == null) return;

            for (var i = _urlListRoot.transform.childCount - 1; i >= 0; i--)
                Destroy(_urlListRoot.transform.GetChild(i).gameObject);

            var width = ((RectTransform)_urlListRoot.transform).sizeDelta.x;

            if (_urlProbing)
            {
                var scan = CreateText(_urlListRoot.transform, "UrlProbing", "Checking URL...", 17,
                    TextAlignmentOptions.Center, TextDim);
                PlaceTopLeft(scan.rectTransform, 0f, 8f, width, 30f);
                return;
            }

            var rowY = 0f;
            if (!string.IsNullOrEmpty(_urlErrorText))
            {
                var err = CreateText(_urlListRoot.transform, "UrlError", _urlErrorText, 14,
                    TextAlignmentOptions.TopLeft, SmbErrorColor);
                err.textWrappingMode = TextWrappingModes.Normal;
                PlaceTopLeft(err.rectTransform, 0f, 0f, width, 132f);
                rowY = 138f;
            }

            var shown = 0;
            const float delW = 46f;
            foreach (var recent in _urlRecent)
            {
                if (shown >= HttpFs.RecentMax) break;
                var capture = recent;
                var address = recent.Address ?? "";
                var label = "Recent   " + Truncate(address, 48);
                var rowTop = rowY + shown * 46f;
                var button = CreateButton(_urlListRoot.transform, "UrlRecent_" + shown, label,
                    0f, rowTop, width - delW - 6f, 42f, () => PickUrlRecent(capture), RowFill, 17f);
                StyleRow(button, TextAlignmentOptions.Left);
                var remove = CreateButton(_urlListRoot.transform, "UrlRecentDel_" + shown, "X",
                    width - delW, rowTop, delW, 42f, () => RemoveUrlRecent(address), RowFill, 16f);
                StyleRow(remove, TextAlignmentOptions.Center);
                var delLabel = remove.GetComponentInChildren<TextMeshProUGUI>();
                if (delLabel != null) delLabel.margin = new Vector4(4f, 0f, 4f, 0f);
                shown++;
            }

            if (shown == 0 && string.IsNullOrEmpty(_urlErrorText) && !_urlProbing)
            {
                var none = CreateText(_urlListRoot.transform, "UrlNone",
                    "No recent URLs. Paste a direct http:// or https:// media link and press Play.",
                    17, TextAlignmentOptions.Center, TextDim);
                none.textWrappingMode = TextWrappingModes.Normal;
                PlaceTopLeft(none.rectTransform, 0f, 8f, width, 56f);
                return;
            }

            RaiseOverlays();
        }

        // ================================================== navigation + playback

        /// <summary>WebDAV folder navigation: list on a worker thread, apply in Update.</summary>
        private void NavigateWebDav(string path)
        {
            var target = WebDavFs.NormalizeDir(path);

            _folderPath = target;
            _folderPage = 0;
            _page = 0;
            _webDavFolders.Clear();
            _webDavItems.Clear();

            if (_hint != null)
                _hint.text = WebDavFs.ScrubCredentials(target);

            ShowProcessing("Loading WebDAV folder...");
            _webDavListDone = false;
            _webDavListingTarget = target;

            var thread = new System.Threading.Thread(() =>
            {
                WebDavFs.Listing listing;
                try { listing = WebDavFs.List(target); }
                catch (Exception ex)
                {
                    listing = new WebDavFs.Listing { Error = WebDavFs.CleanError(ex) };
                }
                _webDavListingResult = listing;
                _webDavListDone = true;
            })
            { IsBackground = true, Name = "KuruWebDavList" };
            thread.Start();
        }

        /// <summary>A plain URL has no folder listing: navigation means "play it".</summary>
        private void NavigateHttp(string url)
        {
            var clean = TrimUrlForKind(url);
            var isImage = MediaLibrary.IsImagePath(clean);
            var isAudio = !isImage && MediaLibrary.IsAudioPath(clean);
            StartCoroutine(PlayRemoteUrlRoutine(url, isImage, isAudio));
        }

        private void PlayRemote(MediaItem item, double startSeconds = 0.0, bool allowResumePrompt = true)
        {
            if (item == null) return;

            if (_remoteOpening)
            {
                ShowToast("Still processing...", 2f);
                return;
            }

            var scrubbed = WebDavFs.IsWebDav(item.Path)
                ? WebDavFs.ScrubCredentials(item.Path)
                : HttpFs.ScrubCredentials(item.Path);
            Debug.Log($"[KuruPlayer] Remote open '{item.DisplayName}' -> {scrubbed}");

            // Text files open in the editor through a local copy. WebDAV
            // only: HTTP URLs have no upload path back to the server.
            if (MediaLibrary.IsTextPath(item.Path))
            {
                if (WebDavFs.IsWebDav(item.Path))
                    StartCoroutine(OpenWebDavTextRoutine(item));
                else
                    ShowToast("Remote text files are supported from WebDAV only", 2.5f);
                return;
            }

            if (item.IsImage || MediaLibrary.IsImagePath(item.Path))
                StartCoroutine(ShowRemoteImageRoutine(item));
            else
                StartCoroutine(PlayRemoteStreamRoutine(item, startSeconds, allowResumePrompt));
        }

        // Remote text files (.txt/.md/...) open in the editor through a local
        // copy. Safety: extension whitelist (only IsTextPath paths reach this
        // code), a hard 1 MB download cap, an app-private cache directory, a
        // file name derived from a URL hash so a crafted name cannot escape
        // the folder, and the viewer renders content as escaped text —
        // nothing is ever executed.
        private const long RemoteTextMaxBytes = 1024 * 1024;

        private static string RemoteTextLocalPath(string remotePath)
        {
            var dir = Path.Combine(Application.temporaryCachePath, "remote-text");
            Directory.CreateDirectory(dir);

            var hash = new System.Text.StringBuilder();
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                foreach (var b in sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(remotePath ?? "")))
                    hash.Append(b.ToString("x2"));
            }

            var ext = Path.GetExtension(FileOps.NameOf(remotePath));
            if (ext.Length == 0 || ext.Length > 8 || ext.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                ext = ".txt";

            return Path.Combine(dir, hash.ToString(0, 12) + ext);
        }

        private IEnumerator OpenWebDavTextRoutine(MediaItem item)
        {
            _remoteOpening = true;
            ShowProcessing("Opening...");

            var remotePath = item.Path;
            var localPath = RemoteTextLocalPath(remotePath);

            var op = new RemoteOp();
            var thread = new System.Threading.Thread(() =>
            {
                try
                {
                    try { File.Delete(localPath); } catch { }
                    WebDavFs.DownloadTo(remotePath, localPath, RemoteTextMaxBytes);
                }
                catch (Exception ex) { op.Error = ex; }
                op.Done = true;
            })
            { IsBackground = true, Name = "KuruWebDavTextOpen" };
            thread.Start();

            while (!op.Done)
                yield return null;

            _remoteOpening = false;
            HideProcessing();

            if (op.Error != null)
            {
                var detail = WebDavFs.CleanError(op.Error);
                var first = FirstDisplayLine(detail);
                ShowToast("WebDAV open failed: " + first, 4f);
                Debug.LogWarning("[KuruPlayer] Remote text download failed: " + first);
                ShowWebDavPanel();
                SetWebDavStatus(detail);
                yield break;
            }

            ShowTextViewer(localPath, remotePath, item.DisplayName);
        }

        /// <summary>
        /// WebDAV / URL video: prepare a playable stream URL on a worker
        /// thread (loopback proxy for WebDAV, direct or proxy for HTTP), then
        /// hand it to the player. The UI keeps rendering meanwhile.
        /// </summary>
        private IEnumerator PlayRemoteStreamRoutine(MediaItem item, double startSeconds = 0.0,
            bool allowResumePrompt = true)
        {
            _remoteOpening = true;
            ShowProcessing("Opening...");

            var sourcePath = item.Path;
            var webDav = WebDavFs.IsWebDav(sourcePath);

            var op = new RemoteOp();
            var thread = new System.Threading.Thread(() =>
            {
                try
                {
                    op.Result = webDav
                        ? WebDavFs.GetStreamUrl(sourcePath, out op.Length)
                        : HttpFs.GetStreamUrl(sourcePath, out op.Length);
                }
                catch (Exception ex) { op.Error = ex; }
                op.Done = true;
            })
            { IsBackground = true, Name = webDav ? "KuruWebDavOpen" : "KuruUrlOpen" };
            thread.Start();

            while (!op.Done)
                yield return null;

            _remoteOpening = false;

            if (op.Error != null || string.IsNullOrEmpty(op.Result))
            {
                HideProcessing();
                var message = op.Error != null
                    ? (webDav ? WebDavFs.CleanError(op.Error) : HttpFs.ScrubCredentials(op.Error.Message))
                    : "no stream URL";
                ShowToast((webDav ? "WebDAV open failed: " : "URL open failed: ") + FirstDisplayLine(message), 4f);
                Debug.LogWarning("[KuruPlayer] Remote open failed: " + FirstDisplayLine(message));
                if (webDav)
                {
                    // Bring the address panel back with the full, actionable
                    // reason instead of leaving the browser on a silent hang.
                    ShowWebDavPanel();
                    SetWebDavStatus(message);
                }
                yield break;
            }

            var streamUrl = op.Result;
            var length = op.Length > 0 ? op.Length : item.SizeBytes;

            // The stream size is known only now, so the name + size resume
            // prompt is checked here (unless the caller already chose).
            if (allowResumePrompt && startSeconds <= 0.0 && !item.IsImage &&
                AppState.TryGetResumeFor(sourcePath, length, out var resumeSeconds))
            {
                HideProcessing();
                if (LoopbackStreamProxy.IsProxyUrl(streamUrl))
                {
                    try { LoopbackStreamProxy.Instance.ReleaseUrl(streamUrl); } catch { }
                }
                var promptItem = new MediaItem
                {
                    Path = sourcePath,
                    DisplayName = item.DisplayName,
                    SizeBytes = length,
                    DurationSeconds = item.DurationSeconds,
                    IsImage = false,
                    IsAudio = item.IsAudio
                };
                ShowResumePrompt(promptItem, resumeSeconds);
                yield break;
            }

            _streamSourceByUrl[streamUrl] = sourcePath;

            var streaming = new MediaItem
            {
                Path = streamUrl,
                DisplayName = item.DisplayName,
                SizeBytes = length,
                DurationSeconds = item.DurationSeconds,
                IsImage = false,
                IsAudio = item.IsAudio
            };

            StartPlaybackStreaming(streaming, item.IsAudio, sourcePath, startSeconds, sourcePath, length);
        }

        /// <summary>Plays a URL from the URL-video panel (image / audio / video).</summary>
        private IEnumerator PlayRemoteUrlRoutine(string url, bool isImage, bool isAudio)
        {
            _remoteOpening = true;
            ShowProcessing("Opening...");

            var op = new RemoteOp();
            var thread = new System.Threading.Thread(() =>
            {
                try { op.Result = HttpFs.GetStreamUrl(url, out op.Length); }
                catch (Exception ex) { op.Error = ex; }
                op.Done = true;
            })
            { IsBackground = true, Name = "KuruUrlOpen" };
            thread.Start();

            while (!op.Done)
                yield return null;

            _remoteOpening = false;

            if (op.Error != null || string.IsNullOrEmpty(op.Result))
            {
                HideProcessing();
                var message = op.Error != null ? HttpFs.ScrubCredentials(op.Error.Message) : "no stream URL";
                ShowToast("URL open failed: " + message, 3f);
                Debug.LogWarning("[KuruPlayer] URL open failed: " + message);
                yield break;
            }

            var streamUrl = op.Result;
            var displayName = DisplayNameFromUrl(url);
            var length = op.Length > 0 ? op.Length : 0;

            if (isImage)
            {
                HideProcessing();
                BeginHttpImage(url, displayName, streamUrl);
                yield break;
            }

            if (AppState.TryGetResumeFor(url, length, out var resumeSeconds))
            {
                HideProcessing();
                if (LoopbackStreamProxy.IsProxyUrl(streamUrl))
                {
                    try { LoopbackStreamProxy.Instance.ReleaseUrl(streamUrl); } catch { }
                }
                var promptItem = new MediaItem
                {
                    Path = url,
                    DisplayName = displayName,
                    SizeBytes = length,
                    IsImage = false,
                    IsAudio = isAudio
                };
                ShowResumePrompt(promptItem, resumeSeconds);
                yield break;
            }

            _streamSourceByUrl[streamUrl] = url;

            var streaming = new MediaItem
            {
                Path = streamUrl,
                DisplayName = displayName,
                SizeBytes = length,
                IsImage = false,
                IsAudio = isAudio
            };

            StartPlaybackStreaming(streaming, isAudio, url, 0.0, url, length);
        }

        // ================================================== remote images

        /// <summary>WebDAV image: buffer into the temp cache with a progress bar, then show.</summary>
        private IEnumerator ShowRemoteImageRoutine(MediaItem item)
        {
            _remoteOpening = true;
            ShowProcessing("Loading image...");

            // FileOps.TempDir reads Unity state: resolve on the main thread.
            var tempRoot = "";
            try { tempRoot = FileOps.TempDir(); } catch { }

            RemoteTransferJob job = null;
            Exception error = null;

            if (string.IsNullOrEmpty(tempRoot))
                error = new IOException("Cannot create the temporary folder");
            else
            {
                try { job = WebDavFs.StartDownloadToCache(item.Path, tempRoot, item.SizeBytes); }
                catch (Exception ex) { error = ex; }
            }

            while (job != null && error == null && !job.Done)
            {
                var text = job.ProgressText;
                ShowProcessingProgress(string.IsNullOrEmpty(text) ? "Loading image..." : text, job.Fraction);
                yield return null;
            }

            _remoteOpening = false;
            HideProcessing();

            var localPath = job != null ? job.LocalPath : "";
            var jobError = job != null ? job.Error : "";

            if (error != null || job == null || !string.IsNullOrEmpty(jobError) ||
                string.IsNullOrEmpty(localPath) || !File.Exists(localPath))
            {
                var message = error != null ? WebDavFs.CleanError(error)
                    : !string.IsNullOrEmpty(jobError) ? jobError : "Download failed";
                ShowToast("Image failed: " + FirstDisplayLine(message), 4f);
                Debug.LogWarning("[KuruPlayer] WebDAV image failed: " + FirstDisplayLine(message));
                ShowWebDavPanel();
                SetWebDavStatus(message);
                yield break;
            }

            _remoteImageTemp = localPath;
            ShowLocalImageFromPath(item, localPath);
        }

        /// <summary>Direct http(s) image: straight UnityWebRequestTexture (proxy when auth is present).</summary>
        private void ShowHttpImage(MediaItem item)
        {
            string requestUrl;
            try { requestUrl = HttpFs.GetImageUrl(item.Path); }
            catch (Exception ex)
            {
                ShowToast("Image failed: " + HttpFs.ScrubCredentials(ex.Message), 3f);
                Debug.LogWarning("[KuruPlayer] HTTP image failed: " + ex);
                return;
            }

            BeginHttpImage(item.Path, item.DisplayName, requestUrl);
        }

        private void BeginHttpImage(string sourcePath, string displayName, string requestUrl)
        {
            _video.StopPlayback();

            if (_imageRoutine != null)
            {
                StopCoroutine(_imageRoutine);
                _imageRoutine = null;
            }

            _screen?.SetVideo(null);
            ClearImageTexture();

            if (LoopbackStreamProxy.IsProxyUrl(requestUrl))
                _imageProxyUrl = requestUrl;   // released with the texture or on ClearImage

            _imageMode = true;
            _imageName = displayName;
            _imagePath = sourcePath;

            _imageRequest = UnityWebRequestTexture.GetTexture(requestUrl, true);
            _imageRoutine = StartCoroutine(LoadImageRoutine(
                new MediaItem { Path = sourcePath, DisplayName = displayName, IsImage = true }, requestUrl));

            if (_status != null)
                _status.text = Truncate(displayName, 42);

            if (_hint != null)
                _hint.text = "Image";
        }

        // ================================================== helpers

        private static string FirstDisplayLine(string text)
        {
            var line = (text ?? "").Trim();
            var cut = line.IndexOf('\n');
            if (cut >= 0) line = line.Substring(0, cut).Trim();
            if (line.Length > 150) line = line.Substring(0, 150) + "...";
            return line;
        }

        /// <summary>Maps a playing loopback / stream URL back to its original path.</summary>
        private string ResolveSourcePath(string url)
        {
            if (string.IsNullOrEmpty(url))
                return url;

            if (_streamSourceByUrl.Count > 0 && _streamSourceByUrl.TryGetValue(url, out var source))
                return source;

            return url;
        }

        /// <summary>
        /// Drops the mapping of the previous remote stream and frees its
        /// proxy source, so a long listening session does not accumulate
        /// HTTP clients.
        /// </summary>
        private void ReleasePreviousRemoteStream()
        {
            var previous = _lastStreamUrl;
            _lastStreamUrl = "";

            if (string.IsNullOrEmpty(previous))
                return;

            _streamSourceByUrl.Remove(previous);
            ForgetPreparedStream(previous);

            if (LoopbackStreamProxy.IsProxyUrl(previous))
            {
                try { LoopbackStreamProxy.Instance.ReleaseUrl(previous); } catch { }
            }
        }

        /// <summary>Frees the proxy source behind a loading still image, if any.</summary>
        private void ReleaseImageProxy()
        {
            var url = _imageProxyUrl;
            _imageProxyUrl = "";

            if (string.IsNullOrEmpty(url) || !LoopbackStreamProxy.IsProxyUrl(url))
                return;

            try { LoopbackStreamProxy.Instance.ReleaseUrl(url); } catch { }
        }

        /// <summary>Deletes the buffered remote image file, if one is shown.</summary>
        private void ClearRemoteImageTemp()
        {
            var temp = _remoteImageTemp;
            _remoteImageTemp = "";

            if (string.IsNullOrEmpty(temp))
                return;

            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }

        private static string TrimUrlForKind(string url)
        {
            var clean = url ?? "";
            var cut = clean.IndexOfAny(new[] { '?', '#' });
            if (cut >= 0) clean = clean.Substring(0, cut);
            return clean;
        }

        private static string DisplayNameFromUrl(string url)
        {
            var name = FileOps.NameOf(TrimUrlForKind(url));
            try { name = Uri.UnescapeDataString(name); } catch { }
            name = Path.GetFileNameWithoutExtension(name);
            return string.IsNullOrEmpty(name) ? "URL stream" : name;
        }

        private static string FormatUrlSize(long bytes)
        {
            if (bytes <= 0) return "";
            const double mib = 1024.0 * 1024.0;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            return bytes >= mib
                ? (bytes / mib).ToString("0.0", inv) + " MB"
                : (bytes / 1024.0).ToString("0", inv) + " KB";
        }
    }
}
