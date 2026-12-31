using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KuruPlayer
{
    /// <summary>
    /// Blu-ray ISO title / episode picker. The list comes from the .mpls
    /// playlists inside the image (first PlayItem clip + duration); choosing a
    /// row reopens the same media with that title index so both the MVC
    /// engine and ExoPlayer's ISO data source use the selected clip.
    /// </summary>
    public sealed partial class AppUI
    {
        private const int TitlePickerPageSize = 8;
        private const float TitlePickerRowStep = 42f;
        private const float TitlePickerRowHeight = 38f;
        private const float TitlePickerWidth = 760f;
        private const float TitlePickerHeight = 580f;
        private const float TitlePickerListWidth = TitlePickerWidth - 40f;

        [Serializable]
        private sealed class IsoTitleEntry
        {
            public int index;
            public string playlist = "";
            public string clip = "";
            public long durationMs;
            public bool ssif;
        }

        [Serializable]
        private sealed class IsoTitleList
        {
            public bool ok;
            public int selected = -1;
            public string error = "";
            public IsoTitleEntry[] titles;
        }

        private GameObject _titlePickerPanel;
        private RectTransform _titlePickerList;
        private TextMeshProUGUI _titlePickerMedia;
        private TextMeshProUGUI _titlePickerStatus;
        private TextMeshProUGUI _titlePickerPageLabel;
        private UiScrollBar _titlePickerScrollBar;
        private readonly List<GameObject> _titlePickerRows = new List<GameObject>();
        private readonly List<IsoTitleEntry> _titlePickerTitles = new List<IsoTitleEntry>();
        private int _titlePickerPage;
        private int _titlePickerSelected = -1;
        private string _titlePickerSourcePath = "";
        private string _titlePickerLoadedPath = "";
        private bool _titlePickerLoading;
        private int _titlePickerFetchToken;

        // Worker-thread -> main-thread handoff for the blocking ISO scan.
        private volatile bool _titleFetchDone;
        private volatile int _titleFetchToken;
        private volatile string _titleFetchJson = "";
        private volatile string _titleFetchError = "";

        private void BuildTitlePickerPanel(RectTransform root)
        {
            const float w = TitlePickerWidth;
            const float h = TitlePickerHeight;

            var panelImage = CreatePanel(root, "TitlePickerPanel",
                (CanvasWidth - w) * 0.5f, (CanvasHeight - h) * 0.5f, w, h,
                PanelFill, 18f, true);
            var panel = (RectTransform)panelImage.transform;
            var rim = panelImage.transform.Find("Rim").GetComponent<Image>();
            if (rim != null) rim.color = new Color(1f, 0.58f, 0.05f, 1f);
            _titlePickerPanel = panelImage.gameObject;

            var title = CreateText(panel, "TitlePickerTitle", "Titles / Episodes", 24,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(title.rectTransform, 18f, 12f, 360f, 32f);

            CreateButton(panel, "TitlePickerRefresh", "Refresh", 388f, 12f, 90f, 32f,
                RefreshTitlePicker, RowFill, 14f);
            CreateButton(panel, "TitlePickerClose", "Close", w - 108f, 12f, 90f, 32f,
                HideTitlePicker, RowFill, 15f);

            _titlePickerMedia = CreateText(panel, "TitlePickerMedia", "", 14,
                TextAlignmentOptions.Left, Dim);
            _titlePickerMedia.textWrappingMode = TextWrappingModes.NoWrap;
            PlaceTopLeft(_titlePickerMedia.rectTransform, 18f, 52f, w - 36f, 24f);

            _titlePickerStatus = CreateText(panel, "TitlePickerStatus", "", 14.5f,
                TextAlignmentOptions.TopLeft, TextMain);
            _titlePickerStatus.textWrappingMode = TextWrappingModes.Normal;
            PlaceTopLeft(_titlePickerStatus.rectTransform, 18f, 80f, w - 36f, 44f);

            var listGo = new GameObject("TitlePickerList", typeof(RectTransform));
            listGo.transform.SetParent(panel, false);
            _titlePickerList = (RectTransform)listGo.transform;
            PlaceTopLeft(_titlePickerList, 18f, 132f, TitlePickerListWidth,
                TitlePickerPageSize * TitlePickerRowStep);

            // Wider draggable scrollbar in the right gutter of the list.
            _titlePickerScrollBar = CreateScrollBar(panel, "TitlePickerScrollBar",
                TitlePickerWidth - 18f - ScrollBarWidth, 132f, ScrollBarWidth,
                TitlePickerPageSize * TitlePickerRowStep - 2f);

            _titlePickerPageLabel = CreateText(panel, "TitlePickerPage", "1/1", 13.5f,
                TextAlignmentOptions.Right, Dim);
            PlaceTopLeft(_titlePickerPageLabel.rectTransform, TitlePickerWidth - 286f, 480f, 268f, 30f);

            var hint = CreateText(panel, "TitlePickerHint",
                "Blu-ray ISO: pick a title or episode. Each row plays the first clip of that playlist " +
                "(3D titles use their MVC SSIF pair); BD-J / HDMV menus are skipped.",
                13f, TextAlignmentOptions.Left, Dim);
            hint.textWrappingMode = TextWrappingModes.Normal;
            PlaceTopLeft(hint.rectTransform, 18f, 520f, w - 36f, 44f);

            _titlePickerPanel.SetActive(false);
        }

        private void ShowTitlePicker()
        {
            if (_titlePickerPanel == null)
                return;

            if (_video == null || string.IsNullOrEmpty(_video.CurrentPath))
            {
                ShowToast("Open a video first, then pick a title.", 2.5f);
                return;
            }

            var source = _video.CurrentPath;
            _titlePickerSourcePath = source;
            _titlePickerPanel.SetActive(true);
            RaiseOverlays();

            if (_titlePickerMedia != null)
                _titlePickerMedia.text = "Media: " + Truncate(TitlePickerMediaName(source), 86);

            if (!MediaVideoBridge.LooksLikeIsoPath(source))
            {
                _titlePickerFetchToken++;
                _titlePickerLoading = false;
                _titlePickerTitles.Clear();
                _titlePickerLoadedPath = source;
                _titlePickerSelected = -1;
                _titlePickerPage = 0;
                if (_titlePickerStatus != null)
                    _titlePickerStatus.text =
                        "Titles / episodes are available for Blu-ray ISO (.iso) images.";
                RebuildTitlePicker();
                return;
            }

            if (string.Equals(_titlePickerLoadedPath, source, StringComparison.OrdinalIgnoreCase) &&
                _titlePickerTitles.Count > 0)
            {
                _titlePickerLoading = false;
                if (_titlePickerStatus != null)
                    _titlePickerStatus.text = $"{_titlePickerTitles.Count} title(s). Pick one to play.";
                RebuildTitlePicker();
                return;
            }

            BeginTitleFetch(source, true);
        }

        private void RefreshTitlePicker()
        {
            if (_video == null || string.IsNullOrEmpty(_video.CurrentPath))
                return;

            var source = _video.CurrentPath;
            _titlePickerSourcePath = source;
            if (!MediaVideoBridge.LooksLikeIsoPath(source))
            {
                ShowTitlePicker();
                return;
            }
            BeginTitleFetch(source, true);
        }

        private void BeginTitleFetch(string source, bool clearExisting)
        {
            var token = ++_titlePickerFetchToken;
            _titlePickerLoading = true;
            _titleFetchDone = false;
            _titleFetchJson = "";
            _titleFetchError = "";
            if (clearExisting)
            {
                _titlePickerTitles.Clear();
                _titlePickerLoadedPath = "";
                _titlePickerSelected = -1;
            }
            _titlePickerPage = 0;
            if (_titlePickerStatus != null)
                _titlePickerStatus.text = "Reading Blu-ray titles...";
            RebuildTitlePicker();

            _titleFetchToken = token;
            var thread = new Thread(() =>
            {
                var attached = false;
                var json = "";
                var error = "";
                try
                {
#if UNITY_ANDROID && !UNITY_EDITOR
                    attached = AndroidJNI.AttachCurrentThread() == 0;
#endif
                    json = MediaVideoBridge.FetchIsoTitles(source);
                    if (string.IsNullOrEmpty(json))
                        error = MediaVideoBridge.LastError;
                    if (string.IsNullOrEmpty(json) && string.IsNullOrEmpty(error))
                        error = "Title scan is unavailable";
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
                finally
                {
#if UNITY_ANDROID && !UNITY_EDITOR
                    if (attached)
                    {
                        try { AndroidJNI.DetachCurrentThread(); } catch { }
                    }
#endif
                }

                _titleFetchToken = token;
                _titleFetchJson = json ?? "";
                _titleFetchError = error ?? "";
                _titleFetchDone = true;
            })
            { IsBackground = true, Name = "KuruIsoTitles" };
            thread.Start();
        }

        /// <summary>Called every frame from AppUI.Update; applies a finished scan.</summary>
        private void TickTitlePicker()
        {
            if (!_titleFetchDone)
                return;

            _titleFetchDone = false;
            if (_titleFetchToken != _titlePickerFetchToken)
                return;

            _titlePickerLoading = false;
            ApplyTitleFetchResult(_titleFetchJson, _titleFetchError);
        }

        private void ApplyTitleFetchResult(string json, string error)
        {
            IsoTitleList parsed = null;
            if (!string.IsNullOrEmpty(json))
            {
                try { parsed = JsonUtility.FromJson<IsoTitleList>(json); }
                catch { parsed = null; }
            }

            if (parsed == null || !parsed.ok)
            {
                var reason = !string.IsNullOrEmpty(error)
                    ? error
                    : (parsed != null && !string.IsNullOrEmpty(parsed.error) ? parsed.error : "unknown error");
                _titlePickerTitles.Clear();
                _titlePickerLoadedPath = "";
                _titlePickerSelected = -1;
                _titlePickerLoading = false;
                if (_titlePickerStatus != null)
                    _titlePickerStatus.text = "Cannot read titles: " + reason;
                RebuildTitlePicker();
                return;
            }

            _titlePickerTitles.Clear();
            if (parsed.titles != null)
            {
                for (var i = 0; i < parsed.titles.Length; i++)
                {
                    if (parsed.titles[i] != null)
                        _titlePickerTitles.Add(parsed.titles[i]);
                }
            }
            _titlePickerSelected = parsed.selected;
            _titlePickerLoadedPath = _titlePickerSourcePath;
            _titlePickerLoading = false;

            if (_titlePickerTitles.Count == 0)
            {
                _titlePickerSelected = -1;
                if (_titlePickerStatus != null)
                    _titlePickerStatus.text = "No titles or episodes found in this ISO image.";
            }
            else
            {
                if (_titlePickerStatus != null)
                    _titlePickerStatus.text = $"{_titlePickerTitles.Count} title(s) found. Pick one to play.";
                var pages = Mathf.Max(1, Mathf.CeilToInt(_titlePickerTitles.Count / (float)TitlePickerPageSize));
                _titlePickerPage = _titlePickerSelected >= 0
                    ? Mathf.Clamp(_titlePickerSelected / TitlePickerPageSize, 0, pages - 1)
                    : 0;
            }

            RebuildTitlePicker();
        }

        private void HideTitlePicker()
        {
            // Invalidate an in-flight scan so its result does not overwrite the
            // next opening with another media file.
            _titlePickerFetchToken++;
            if (_titlePickerPanel != null)
                _titlePickerPanel.SetActive(false);
        }

        private void RebuildTitlePicker()
        {
            foreach (var row in _titlePickerRows)
            {
                if (row != null)
                    Destroy(row);
            }
            _titlePickerRows.Clear();

            var count = _titlePickerTitles.Count;
            var pages = Mathf.Max(1, Mathf.CeilToInt(count / (float)TitlePickerPageSize));
            _titlePickerPage = Mathf.Clamp(_titlePickerPage, 0, pages - 1);

            if (_titlePickerPageLabel != null)
                _titlePickerPageLabel.text = $"{_titlePickerPage + 1}/{pages}" +
                                              (count > 0 ? $"  ({count})" : string.Empty);

            if (count == 0)
            {
                UpdateScrollBar(_titlePickerScrollBar, 0, 1);
                return;
            }

            var start = _titlePickerPage * TitlePickerPageSize;
            var end = Mathf.Min(count, start + TitlePickerPageSize);
            var rowWidth = TitlePickerListWidth - ScrollBarRowInset;

            for (var i = start; i < end; i++)
            {
                var entry = _titlePickerTitles[i];
                var captured = entry;
                var number = entry.index + 1;
                var duration = entry.durationMs > 0
                    ? Clock(entry.durationMs / 1000.0)
                    : "--:--";
                var kind = entry.ssif ? "3D MVC" : "2D";
                var playlist = string.IsNullOrEmpty(entry.playlist)
                    ? (string.IsNullOrEmpty(entry.clip) ? "" : entry.clip.ToUpperInvariant() + ".M2TS")
                    : entry.playlist;
                var label = $"Title {number}    {duration}    {kind}    {playlist}";
                var selected = entry.index == _titlePickerSelected;

                var button = CreateButton(_titlePickerList, "TitlePickerRow_" + (i - start),
                    label, 0f, (i - start) * TitlePickerRowStep,
                    rowWidth, TitlePickerRowHeight,
                    () => ActivateTitlePickerRow(captured),
                    selected ? ActiveFillBlue : RowFill,
                    15.5f);
                StyleRow(button, TextAlignmentOptions.Left);
                _titlePickerRows.Add(button.gameObject);
            }

            UpdateScrollBar(_titlePickerScrollBar, _titlePickerPage, pages);
        }

        private void TitlePickerSetPage(int page)
        {
            var count = _titlePickerTitles.Count;
            var pages = Mathf.Max(1, Mathf.CeilToInt(count / (float)TitlePickerPageSize));
            var next = Mathf.Clamp(page, 0, pages - 1);
            if (next == _titlePickerPage)
                return;

            _titlePickerPage = next;
            RebuildTitlePicker();
        }

        private bool TryBeginTitleScrollDrag()
        {
            if (_titlePickerPanel == null || !_titlePickerPanel.activeSelf ||
                _titlePickerScrollBar == null)
                return false;

            var pages = Mathf.Max(1,
                Mathf.CeilToInt(_titlePickerTitles.Count / (float)TitlePickerPageSize));
            return BeginPagedScrollDrag(_titlePickerScrollBar, _titlePickerPage, pages,
                TitlePickerSetPage);
        }

        private void ActivateTitlePickerRow(IsoTitleEntry entry)
        {
            if (entry == null || _video == null)
                return;

            var source = _titlePickerSourcePath;
            if (string.IsNullOrEmpty(source))
                return;

            _titlePickerSelected = entry.index;
            MediaVideoBridge.SelectIsoTitle(source, entry.index);
            HideTitlePicker();
            ShowToast($"Title {entry.index + 1}: {Clock(entry.durationMs / 1000.0)}", 2f);
            _video.PlayFileAt(source, 0.0);
        }

        private static string TitlePickerMediaName(string path)
        {
            var clean = (path ?? "").Replace('\\', '/');
            var cut = clean.IndexOfAny(new[] { '?', '#' });
            if (cut >= 0)
                clean = clean.Substring(0, cut);
            var slash = clean.LastIndexOf('/');
            if (slash >= 0)
                clean = clean.Substring(slash + 1);
            try { clean = Uri.UnescapeDataString(clean); } catch { }
            return string.IsNullOrEmpty(clean) ? "media" : clean;
        }
    }
}
