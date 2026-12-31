using System;
using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KuruPlayer
{
    /// <summary>
    /// SSH console window, encrypted command history and the per-profile
    /// command buttons picker.
    ///
    /// Console theme: standard panel background, neon magenta frame/buttons,
    /// cyan output (#05D9E8), orange active controls (same as the timer
    /// window) and acid-green success lines (#39FF14). Headings use Orbitron,
    /// the output uses Fira Code. Output is line-oriented (PTY shell with the
    /// ANSI stream normalised by AmbientSsh): no full-screen terminal apps.
    /// </summary>
    public sealed partial class AppUI
    {
        private const int SshConsolePage = 20;
        private const int SshConsoleMaxLines = 800;
        private const int SshConsoleWrap = 100;

        // ---- console ----
        private GameObject _sshConsolePanel;
        private TextMeshProUGUI _sshConsoleSubtitle;
        private TextMeshProUGUI _sshConsoleStatus;
        private TextMeshProUGUI _sshConsoleInfo;
        private TextMeshProUGUI _sshConsoleOutput;
        private string _sshConsoleProfileId = "";
        private int _sshConsoleGen;
        private bool _sshConsoleShellOpen;
        private float _sshPollTimer;
        private int _sshConsoleScroll;
        private string _sshConsolePartial = "";
        private readonly List<string> _sshConsoleLines = new List<string>();
        private bool _sshExecBusy;
        private float _sshExecStartedReal;

        // ---- history ----
        private GameObject _sshHistoryPanel;
        private GameObject _sshHistoryListRoot;
        private TextMeshProUGUI _sshHistoryPageLabel;
        private Button _sshHistoryPrevBtn;
        private Button _sshHistoryNextBtn;
        private string _sshHistoryProfileId = "";
        private int _sshHistoryPage;
        private readonly List<string> _sshHistoryItems = new List<string>();

        // ---- buttons to run ----
        private GameObject _sshRunButtonsPanel;
        private TextMeshProUGUI _sshRunButtonsTitle;
        private GameObject _sshRunButtonsListRoot;
        private TextMeshProUGUI _sshRunButtonsPageLabel;
        private Button _sshRunButtonsPrevBtn;
        private Button _sshRunButtonsNextBtn;
        private string _sshRunButtonsProfileId = "";
        private int _sshRunButtonsPage;

        // ============================================================ build

        private void BuildSshConsolePanel(RectTransform root)
        {
            const float w = 1060f, h = 700f;
            var panel = SshMakePanel(root, "SshConsolePanel", w, h, out var go);
            _sshConsolePanel = go;

            SshTitle(panel, "SshConsoleTitle", "SSH CONSOLE", 24f, 12f, 300f, 26f);
            _sshConsoleSubtitle = SshCodeText(panel, "SshConsoleSubtitle", "", 332f, 17f, 600f, 24f, 15f, SshCyan, false);
            SshSmallBtn(panel, "SshConsoleClose", "Close", w - 114f, 12f, 90f, 34f, CloseSshConsole);

            _sshConsoleStatus = SshCodeText(panel, "SshConsoleStatus", "", 24f, 54f, 760f, 24f, 14f, TextDim, false);
            _sshConsoleInfo = SshCodeText(panel, "SshConsoleInfo", "", w - 356f, 54f, 332f, 22f, 12.5f, TextDim, false);
            _sshConsoleInfo.alignment = TextAlignmentOptions.Right;

            var lineTop = CreateImage(panel, "SshConsoleLineTop", new Color(1f, 0f, 0.498f, 0.55f), 24f, 88f, w - 48f, 1.5f);
            lineTop.raycastTarget = false;

            _sshConsoleOutput = SshCodeText(panel, "SshConsoleOutput", "", 26f, 96f, w - 52f, 446f, 16f, SshCyan, false);
            _sshConsoleOutput.richText = true;
            _sshConsoleOutput.textWrappingMode = TextWrappingModes.NoWrap;
            _sshConsoleOutput.overflowMode = TextOverflowModes.Overflow;
            _sshConsoleOutput.lineSpacing = 6f;

            var lineBottom = CreateImage(panel, "SshConsoleLineBottom", new Color(1f, 0f, 0.498f, 0.55f), 24f, h - 150f, w - 48f, 1.5f);
            lineBottom.raycastTarget = false;

            const float y1 = h - 140f, bh = 46f;
            SshBtn(panel, "SshConsoleCommand", "Command...   (tap to type)", 24f, y1, 300f, bh, OnSshConsoleCommandClicked, true, 14f);
            SshBtn(panel, "SshConsoleHistory", "History", 332f, y1, 130f, bh, OnSshConsoleHistoryClicked);
            SshBtn(panel, "SshConsoleButtons", "Buttons", 470f, y1, 130f, bh, OnSshConsoleButtonsClicked);
            SshBtn(panel, "SshConsoleFiles", "Files", 608f, y1, 120f, bh, OnSshConsoleFilesClicked);
            SshBtn(panel, "SshConsoleReconnect", "Reconnect", 736f, y1, 140f, bh, OnSshConsoleReconnectClicked);
            SshBtn(panel, "SshConsoleClear", "Clear", 884f, y1, 152f, bh, OnSshConsoleClearClicked);

            const float y2 = h - 82f, bh2 = 44f;
            SshBtn(panel, "SshConsoleCtrlC", "^C", 24f, y2, 110f, bh2, () => SshConsoleSendRaw("\u0003"));
            SshBtn(panel, "SshConsoleTab", "Tab", 142f, y2, 100f, bh2, () => SshConsoleSendRaw("\t"));
            SshBtn(panel, "SshConsoleEsc", "Esc", 250f, y2, 100f, bh2, () => SshConsoleSendRaw("\u001b"));
            SshBtn(panel, "SshConsolePgUp", "PgUp", 358f, y2, 110f, bh2, () => SshConsoleScrollBy(SshConsolePage - 2));
            SshBtn(panel, "SshConsolePgDn", "PgDn", 476f, y2, 110f, bh2, () => SshConsoleScrollBy(-(SshConsolePage - 2)));

            var hint = CreateText(panel, "SshConsoleHint",
                "Line-mode shell: ^C interrupts, Tab completes, Esc cancels. Buttons run one-shot commands on the same session.",
                12.5f, TextAlignmentOptions.Right, TextDim);
            hint.textWrappingMode = TextWrappingModes.Normal;
            hint.overflowMode = TextOverflowModes.Overflow;
            PlaceTopLeft(hint.rectTransform, 600f, y2 - 2f, 436f, 46f);

            _sshConsolePanel.SetActive(false);
        }

        private void BuildSshHistoryPanel(RectTransform root)
        {
            const float w = 760f, h = 560f;
            var panel = SshMakePanel(root, "SshHistoryPanel", w, h, out var go);
            _sshHistoryPanel = go;

            SshTitle(panel, "SshHistoryTitle", "SSH history", 24f, 12f, 420f, 24f);
            SshSmallBtn(panel, "SshHistoryClose", "Close", w - 114f, 12f, 90f, 32f, HideSshHistory);

            var note = CreateText(panel, "SshHistoryNote", "Last commands (newest first, stored encrypted). Tap to send to the shell.", 13f, TextAlignmentOptions.Left, TextDim);
            PlaceTopLeft(note.rectTransform, 24f, 50f, w - 48f, 20f);

            var listRoot = new GameObject("SshHistoryListRoot", typeof(RectTransform));
            listRoot.transform.SetParent(panel, false);
            var listRect = (RectTransform)listRoot.transform;
            listRect.anchorMin = listRect.anchorMax = new Vector2(0f, 1f);
            listRect.pivot = new Vector2(0f, 1f);
            listRect.anchoredPosition = new Vector2(18f, -78f);
            listRect.sizeDelta = new Vector2(w - 36f, 414f);
            _sshHistoryListRoot = listRoot;

            const float by = h - 62f, bh = 44f;
            SshBtn(panel, "SshHistoryClear", "Clear", 24f, by, 120f, bh, OnSshHistoryClear);
            _sshHistoryPrevBtn = SshBtn(panel, "SshHistoryPrev", "Prev", 300f, by, 90f, bh, () => SshHistoryChangePage(-1));
            _sshHistoryPageLabel = CreateText(panel, "SshHistoryPage", "", 13f, TextAlignmentOptions.Center, TextDim);
            PlaceTopLeft(_sshHistoryPageLabel.rectTransform, 394f, by + 10f, 80f, 24f);
            _sshHistoryNextBtn = SshBtn(panel, "SshHistoryNext", "Next", 478f, by, 90f, bh, () => SshHistoryChangePage(1));
            SshBtn(panel, "SshHistoryBack", "Back", w - 194f, by, 170f, bh, HideSshHistory);

            _sshHistoryPanel.SetActive(false);
        }

        private void BuildSshRunButtonsPanel(RectTransform root)
        {
            const float w = 760f, h = 580f;
            var panel = SshMakePanel(root, "SshRunButtonsPanel", w, h, out var go);
            _sshRunButtonsPanel = go;

            _sshRunButtonsTitle = SshTitle(panel, "SshRunButtonsTitle", "Buttons", 24f, 12f, 520f, 24f);
            SshSmallBtn(panel, "SshRunButtonsClose", "Close", w - 114f, 12f, 90f, 32f, HideSshRunButtons);

            var note = CreateText(panel, "SshRunButtonsNote", "Tap a button to run its command over SSH (exec). Shutdown-like buttons treat a dropped connection as sent.", 13f, TextAlignmentOptions.Left, TextDim);
            PlaceTopLeft(note.rectTransform, 24f, 50f, w - 48f, 20f);

            var listRoot = new GameObject("SshRunButtonsListRoot", typeof(RectTransform));
            listRoot.transform.SetParent(panel, false);
            var listRect = (RectTransform)listRoot.transform;
            listRect.anchorMin = listRect.anchorMax = new Vector2(0f, 1f);
            listRect.pivot = new Vector2(0f, 1f);
            listRect.anchoredPosition = new Vector2(18f, -78f);
            listRect.sizeDelta = new Vector2(w - 36f, 440f);
            _sshRunButtonsListRoot = listRoot;

            const float by = h - 62f, bh = 44f;
            _sshRunButtonsPrevBtn = SshBtn(panel, "SshRunButtonsPrev", "Prev", 24f, by, 90f, bh, () => SshRunButtonsChangePage(-1));
            _sshRunButtonsPageLabel = CreateText(panel, "SshRunButtonsPage", "", 13f, TextAlignmentOptions.Center, TextDim);
            PlaceTopLeft(_sshRunButtonsPageLabel.rectTransform, 118f, by + 10f, 80f, 24f);
            _sshRunButtonsNextBtn = SshBtn(panel, "SshRunButtonsNext", "Next", 202f, by, 90f, bh, () => SshRunButtonsChangePage(1));
            SshBtn(panel, "SshRunButtonsEdit", "Edit...", 310f, by, 140f, bh, OnSshRunButtonsEdit);
            SshBtn(panel, "SshRunButtonsBack", "Back", w - 194f, by, 170f, bh, HideSshRunButtons);

            _sshRunButtonsPanel.SetActive(false);
        }

        // ============================================================ console lifecycle

        private void OnSshConsoleCommandClicked()
        {
            if (string.IsNullOrEmpty(_sshConsoleProfileId)) return;
            if (!_sshConsoleShellOpen)
            {
                ShowToast("Shell is not open. Press Reconnect first.", 2.5f);
                return;
            }
            // One-shot input: ShowKeyboard (not ShowKeyboardField) so only the
            // accepted line is sent, not every keystroke.
            ShowKeyboard("SSH command (Enter to run in the shell)", "", OnSshConsoleCommandAccept);
        }

        private void OnSshConsoleCommandAccept(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            SshConsoleSendLine(text);
        }

        private void OnSshConsoleHistoryClicked()
        {
            var p = SshFs.Find(_sshConsoleProfileId);
            if (p == null) return;
            ShowSshHistory(p);
        }

        private void OnSshConsoleButtonsClicked()
        {
            var p = SshFs.Find(_sshConsoleProfileId);
            if (p == null) return;
            ShowSshRunButtons(p);
        }

        private void OnSshConsoleFilesClicked()
        {
            var p = SshFs.Find(_sshConsoleProfileId);
            if (p == null) return;
            CloseSshConsole();
            StartSshFilesOpen(p);
        }

        private void OnSshConsoleReconnectClicked()
        {
            var p = SshFs.Find(_sshConsoleProfileId);
            if (p == null) return;
            FlushSshConsolePartial();
            AppendSshConsoleColoredLine("[reconnecting\u2026]", SshOrangeHex);
            RefreshSshConsole();
            StartSshConsoleOpen(p);
        }

        private void OnSshConsoleClearClicked()
        {
            _sshConsoleLines.Clear();
            _sshConsolePartial = "";
            _sshConsoleScroll = 0;
            RefreshSshConsole();
        }

        private void CloseSshConsole()
        {
            var id = _sshConsoleProfileId;
            _sshConsoleGen++;
            _sshConsoleProfileId = "";
            _sshConsoleShellOpen = false;
            HideSshHistory();
            HideSshRunButtons();
            if (!string.IsNullOrEmpty(id)) SshFs.ShellClose(id);
            if (_sshConsolePanel != null) _sshConsolePanel.SetActive(false);
        }

        private void OpenSshConsole(SshProfile p, bool resetBuffer)
        {
            if (p == null || _sshConsolePanel == null) return;
            if (!SshFs.Supported)
            {
                ShowToast("SSH is supported on Quest/Android only", 3f);
                return;
            }
            SshFs.Prepare();
            var changed = !string.Equals(_sshConsoleProfileId, p.Id, StringComparison.Ordinal);
            if (changed && !string.IsNullOrEmpty(_sshConsoleProfileId))
                SshFs.ShellClose(_sshConsoleProfileId);
            _sshConsoleProfileId = p.Id;
            _sshConsoleSubtitle.text = (p.User ?? "") + "@" + (p.Host ?? "") + ":" + p.Port + "  [" + (p.Auth == "key" ? "key" : "password") + "]";
            if (resetBuffer || changed)
            {
                _sshConsoleLines.Clear();
                _sshConsolePartial = "";
                _sshConsoleScroll = 0;
            }
            _sshConsoleShellOpen = false;
            HideSshPanel();
            HideSshEditPanel();
            HideSshHistory();
            HideSshRunButtons();
            _sshConsolePanel.SetActive(true);
            RefreshSshConsole();
            RaiseOverlays();
            StartSshConsoleOpen(p);
        }

        private void StartSshConsoleOpen(SshProfile p)
        {
            if (p == null) return;
            var gen = ++_sshConsoleGen;
            SshFs.ShellClose(p.Id);
            _sshConsoleShellOpen = false;
            _sshExecBusy = false;
            SetSshConsoleStatus("Connecting to " + p.User + "@" + p.Host + ":" + p.Port + "\u2026", "busy");
            var task = new SshTask { Kind = SshTaskConsole, ProfileId = p.Id, Gen = gen, Profile = SshFs.Clone(p) };
            StartSshTask(task, t =>
            {
                t.Connect = SshFs.Connect(t.Profile, 4000);
                if (t.Connect.ok)
                {
                    var sh = SshFs.ShellOpen(t.Profile.Id);
                    if (!sh.ok) t.Error = string.IsNullOrEmpty(sh.error) ? "shell failed" : sh.error;
                }
            });
        }

        private void HandleSshConsoleResult(SshTask task)
        {
            if (task.Gen != _sshConsoleGen) return;
            var cr = task.Connect;
            if (cr != null && cr.needTrust)
            {
                SshShowTrustIfNeeded(task, "console");
                return;
            }
            var p = SshFs.Find(task.ProfileId);
            var who = p != null ? p.User + "@" + p.Host + ":" + p.Port : task.ProfileId;
            if (cr == null || !cr.ok)
            {
                var msg = cr != null && !string.IsNullOrEmpty(cr.error) ? cr.error : (string.IsNullOrEmpty(task.Error) ? "Connection failed" : task.Error);
                SetSshConsoleStatus("Connection failed: " + msg, "error");
                AppendSshConsoleColoredLine("[failed] " + msg, "FF6B8A");
                RefreshSshConsole();
                return;
            }
            if (!string.IsNullOrEmpty(task.Error))
            {
                SetSshConsoleStatus("Shell failed: " + task.Error, "error");
                AppendSshConsoleColoredLine("[failed] shell: " + task.Error, "FF6B8A");
                RefreshSshConsole();
                return;
            }
            _sshConsoleShellOpen = true;
            _sshPollTimer = 0f;
            _sshConsoleScroll = 0;
            SetSshConsoleStatus("Connected \u2014 " + who + " \u00b7 " + task.ElapsedMs + " ms", "ok");
            FlushSshConsolePartial();
            AppendSshConsoleColoredLine("[connected] " + who + "  (" + task.ElapsedMs + " ms)", SshGreenHex);
            RefreshSshConsole();
        }

        private void SetSshConsoleStatus(string text, string kind)
        {
            if (_sshConsoleStatus == null) return;
            _sshConsoleStatus.text = text ?? "";
            _sshConsoleStatus.color = SshKindColor(kind);
        }

        private void TickSshConsole()
        {
            if (_sshConsolePanel == null || !_sshConsolePanel.activeSelf) return;
            if (string.IsNullOrEmpty(_sshConsoleProfileId) || !_sshConsoleShellOpen) return;
            _sshPollTimer -= Time.unscaledDeltaTime;
            if (_sshPollTimer > 0f) return;
            _sshPollTimer = 0.06f;
            var r = SshFs.ShellPoll(_sshConsoleProfileId);
            if (r == null) return;
            if (!string.IsNullOrEmpty(r.output))
            {
                AppendSshConsoleText(r.output);
                RefreshSshConsole();
            }
            if (!r.open)
            {
                _sshConsoleShellOpen = false;
                FlushSshConsolePartial();
                AppendSshConsoleColoredLine("[shell closed" + (r.exit >= 0 ? " \u00b7 exit " + r.exit : "") + "]", SshOrangeHex);
                SetSshConsoleStatus("Shell closed \u2014 press Reconnect. Session stays up, buttons still run.", "busy");
                RefreshSshConsole();
            }
        }

        private void SshConsoleSendRaw(string keys)
        {
            if (string.IsNullOrEmpty(_sshConsoleProfileId)) return;
            if (!_sshConsoleShellOpen)
            {
                ShowToast("Shell is not open. Press Reconnect first.", 2.5f);
                return;
            }
            SshFs.ShellWrite(_sshConsoleProfileId, keys);
        }

        private void SshConsoleSendLine(string command)
        {
            if (string.IsNullOrEmpty(_sshConsoleProfileId)) return;
            if (!_sshConsoleShellOpen)
            {
                ShowToast("Shell is not open. Press Reconnect first.", 2.5f);
                return;
            }
            var p = SshFs.Find(_sshConsoleProfileId);
            if (p != null) SshFs.RememberCommand(p, command);
            var r = SshFs.ShellWrite(_sshConsoleProfileId, command + "\r");
            if (r != null && !r.ok)
                ShowToast("Shell write failed: " + SshFirstLine(r.error ?? ""), 2.5f);
            _sshConsoleScroll = 0;
            RefreshSshConsole();
        }

        // ============================================================ console output buffer

        private static string EscapeSshTmp(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            // A zero-width space after '<' stops TMP from treating output as tags.
            return s.Replace("<", "<\u200B");
        }

        private void AddSshConsoleLine(string line)
        {
            _sshConsoleLines.Add(line ?? "");
            if (_sshConsoleLines.Count > SshConsoleMaxLines)
                _sshConsoleLines.RemoveRange(0, _sshConsoleLines.Count - SshConsoleMaxLines);
        }

        private void WrapPushSshConsoleLine(string line)
        {
            if (line == null) line = "";
            while (line.Length > SshConsoleWrap)
            {
                var cut = line.LastIndexOf(' ', SshConsoleWrap);
                if (cut < SshConsoleWrap / 2) cut = SshConsoleWrap;
                AddSshConsoleLine(line.Substring(0, cut));
                line = line.Substring(cut);
            }
            AddSshConsoleLine(line);
        }

        /// <summary>Appends raw shell/exec text; a trailing piece without a newline stays as the live prompt.</summary>
        private void AppendSshConsoleText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            var before = _sshConsoleLines.Count;
            text = text.Replace("\r\n", "\n").Replace('\r', '\n');
            var parts = text.Split('\n');
            for (var i = 0; i < parts.Length; i++)
            {
                var piece = parts[i];
                if (i == parts.Length - 1)
                {
                    _sshConsolePartial += piece;
                    while (_sshConsolePartial.Length > SshConsoleWrap)
                    {
                        var cut = _sshConsolePartial.LastIndexOf(' ', SshConsoleWrap);
                        if (cut < SshConsoleWrap / 2) cut = SshConsoleWrap;
                        AddSshConsoleLine(_sshConsolePartial.Substring(0, cut));
                        _sshConsolePartial = _sshConsolePartial.Substring(cut);
                    }
                }
                else
                {
                    var line = _sshConsolePartial + piece;
                    _sshConsolePartial = "";
                    WrapPushSshConsoleLine(line);
                }
            }
            if (_sshConsoleScroll > 0)
            {
                var added = _sshConsoleLines.Count - before;
                if (added > 0) _sshConsoleScroll += added;
            }
        }

        private void FlushSshConsolePartial()
        {
            if (string.IsNullOrEmpty(_sshConsolePartial)) return;
            var line = _sshConsolePartial;
            _sshConsolePartial = "";
            WrapPushSshConsoleLine(EscapeSshTmp(line));
        }

        /// <summary>Appends one or more coloured status lines (real TMP rich-text tags, content escaped).</summary>
        private void AppendSshConsoleColoredLine(string text, string colorHex)
        {
            FlushSshConsolePartial();
            if (string.IsNullOrEmpty(text)) text = "";
            var before = _sshConsoleLines.Count;
            foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                var line = raw.Length > SshConsoleWrap ? raw.Substring(0, SshConsoleWrap - 1) + "\u2026" : raw;
                AddSshConsoleLine("<color=#" + colorHex + ">" + EscapeSshTmp(line) + "</color>");
            }
            if (_sshConsoleScroll > 0)
            {
                var added = _sshConsoleLines.Count - before;
                if (added > 0) _sshConsoleScroll += added;
            }
        }

        private void SshConsoleScrollBy(int delta)
        {
            _sshConsoleScroll += delta;
            RefreshSshConsole();
        }

        private void RefreshSshConsole()
        {
            if (_sshConsoleOutput == null) return;
            var total = _sshConsoleLines.Count + (_sshConsolePartial.Length > 0 ? 1 : 0);
            var maxScroll = Mathf.Max(0, total - 6);
            _sshConsoleScroll = Mathf.Clamp(_sshConsoleScroll, 0, maxScroll);
            var end = total - _sshConsoleScroll;
            var start = Mathf.Max(0, end - SshConsolePage);
            var sb = new StringBuilder(4096);
            for (var i = start; i < end; i++)
            {
                if (i == _sshConsoleLines.Count) sb.Append(EscapeSshTmp(_sshConsolePartial));
                else sb.Append(_sshConsoleLines[i]);
                if (i < end - 1) sb.Append('\n');
            }
            _sshConsoleOutput.text = sb.ToString();
            if (_sshConsoleInfo != null)
                _sshConsoleInfo.text = total == 0
                    ? ""
                    : (total <= SshConsolePage ? total + " line(s)" : (start + 1) + "-" + end + " of " + total + " lines");
        }

        // ============================================================ exec (command buttons)

        private void ShowSshRunButtons(SshProfile p)
        {
            if (p == null || _sshRunButtonsPanel == null) return;
            _sshRunButtonsProfileId = p.Id;
            _sshRunButtonsPage = 0;
            _sshRunButtonsTitle.text = "Buttons \u2014 " + Truncate(SshFs.DisplayName(p), 28);
            HideSshHistory();
            _sshRunButtonsPanel.SetActive(true);
            RebuildSshRunButtons();
            RaiseOverlays();
        }

        private void HideSshRunButtons()
        {
            if (_sshRunButtonsPanel != null) _sshRunButtonsPanel.SetActive(false);
        }

        private void SshRunButtonsChangePage(int delta)
        {
            _sshRunButtonsPage = Mathf.Max(0, _sshRunButtonsPage + delta);
            RebuildSshRunButtons();
        }

        private void RebuildSshRunButtons()
        {
            if (_sshRunButtonsListRoot == null) return;
            var root = _sshRunButtonsListRoot.transform;
            for (var i = root.childCount - 1; i >= 0; i--)
                Destroy(root.GetChild(i).gameObject);
            var p = SshFs.Find(_sshRunButtonsProfileId);
            var buttons = p != null ? p.Buttons : null;
            var count = buttons != null ? buttons.Count : 0;
            const int perPage = 8;
            var pages = Mathf.Max(1, Mathf.CeilToInt(count / (float)perPage));
            _sshRunButtonsPage = Mathf.Clamp(_sshRunButtonsPage, 0, pages - 1);
            if (_sshRunButtonsPageLabel != null) _sshRunButtonsPageLabel.text = pages > 1 ? (_sshRunButtonsPage + 1) + "/" + pages : "";
            if (_sshRunButtonsPrevBtn != null) _sshRunButtonsPrevBtn.gameObject.SetActive(pages > 1);
            if (_sshRunButtonsNextBtn != null) _sshRunButtonsNextBtn.gameObject.SetActive(pages > 1);

            if (count == 0)
            {
                var none = CreateText(root, "SshRunButtonsNone",
                    "No buttons for this profile yet.\nPress Edit... (or SSH / SFTP \u2192 Buttons) to add one; the Windows template offers Shutdown PC  (shutdown /s /t 0).",
                    16f, TextAlignmentOptions.Center, TextDim);
                none.textWrappingMode = TextWrappingModes.Normal;
                none.overflowMode = TextOverflowModes.Overflow;
                PlaceTopLeft(none.rectTransform, 0f, 130f, 724f, 90f);
                RaiseOverlays();
                return;
            }

            var start = _sshRunButtonsPage * perPage;
            for (var i = 0; i < perPage; i++)
            {
                var index = start + i;
                if (index >= count) break;
                var b = buttons[index];
                var shutdown = b.Shutdown || SshFs.IsShutdownCommand(b.Command);
                var text = (string.IsNullOrWhiteSpace(b.Label) ? "(no label)" : b.Label) + "   \u2014   " + Truncate(b.Command ?? "", 52) +
                           (b.Confirm ? "   [confirm]" : "") + (shutdown ? "   [shutdown]" : "");
                var captured = b;
                var row = SshRowBtn(root, "SshRunButton" + i, text, 0f, i * 50f, 724f, 46f, () =>
                {
                    HideSshRunButtons();
                    ExecuteSshButton(p, captured);
                }, false, false, 14.5f);
                if (shutdown) SetRim(row, TimerAccent);
            }
            RaiseOverlays();
        }

        private void OnSshRunButtonsEdit()
        {
            var p = SshFs.Find(_sshRunButtonsProfileId);
            if (p == null) return;
            HideSshRunButtons();
            CloseSshConsole();
            ShowSshButtons(p);
        }

        private void ExecuteSshButton(SshProfile p, SshButtonDef b)
        {
            if (p == null || b == null) return;
            if (_sshConsolePanel == null || !_sshConsolePanel.activeSelf || !string.Equals(_sshConsoleProfileId, p.Id, StringComparison.Ordinal))
                OpenSshConsole(p, false);
            var shutdown = b.Shutdown || SshFs.IsShutdownCommand(b.Command);
            var label = string.IsNullOrWhiteSpace(b.Label) ? "Command" : b.Label;
            var command = b.Command ?? "";
            if (b.Confirm)
            {
                ShowSshConfirm("Run this command on " + SshFs.DisplayName(p) + " (" + p.Host + ")?", command,
                    shutdown
                        ? "Shutdown-like command: the PC goes down and the SSH session drops. A dropped connection after sending counts as success."
                        : "Runs as a one-shot SSH exec command on the same session.",
                    "Run", shutdown);
                _sshConfirmAction = () => RunSshExec(p, label, command, shutdown);
            }
            else
            {
                RunSshExec(p, label, command, shutdown);
            }
        }

        private void RunSshExec(SshProfile p, string label, string command, bool shutdown)
        {
            if (p == null) return;
            if (_sshExecBusy)
            {
                ShowToast("A command is already running\u2026", 2.5f);
                return;
            }
            if (string.IsNullOrWhiteSpace(command))
            {
                ShowToast("The button has an empty command", 2.5f);
                return;
            }
            if (_sshConsolePanel == null || !_sshConsolePanel.activeSelf || _sshConsoleProfileId != p.Id)
                OpenSshConsole(p, false);
            _sshExecBusy = true;
            _sshExecStartedReal = Time.realtimeSinceStartup;
            SetSshConsoleStatus("Running" + (string.IsNullOrEmpty(label) ? "" : ": " + label) + "\u2026", "busy");
            AppendSshConsoleColoredLine("$ " + command, SshOrangeHex);
            RefreshSshConsole();
            var task = new SshTask
            {
                Kind = SshTaskExec,
                ProfileId = p.Id,
                Command = command,
                Label = label ?? "",
                Shutdown = shutdown,
                Profile = SshFs.Clone(p)
            };
            StartSshTask(task, t =>
            {
                var cr = SshFs.Connect(t.Profile, 4000);
                t.Connect = cr;
                if (!cr.ok)
                {
                    t.Error = cr.needTrust ? "Host key is not trusted" : (cr.error ?? "Connection failed");
                    return;
                }
                t.Exec = SshFs.Exec(t.ProfileId, t.Command, 20000);
            });
        }

        private void HandleSshExecResult(SshTask task)
        {
            _sshExecBusy = false;
            if (!string.IsNullOrEmpty(task.Error) && task.Exec == null)
            {
                AppendSshConsoleColoredLine("[failed] " + task.Error, "FF6B8A");
                SetSshConsoleStatus((string.IsNullOrEmpty(task.Label) ? "Command" : task.Label) + " \u2014 failed: " + task.Error, "error");
                RefreshSshConsole();
                return;
            }
            var r = task.Exec;
            if (r == null)
            {
                AppendSshConsoleColoredLine("[failed] no reply", "FF6B8A");
                SetSshConsoleStatus("Command failed: no reply", "error");
                RefreshSshConsole();
                return;
            }
            if (!string.IsNullOrEmpty(r.output))
                AppendSshConsoleText(r.output);

            var dropped = r.opened && r.exit < 0 && !r.timedOut && string.IsNullOrEmpty(r.error);
            var success = r.ok || (task.Shutdown && (dropped || (r.exit < 0 && r.timedOut && r.opened)));

            if (success)
            {
                var detail = r.ok
                    ? "exit " + r.exit
                    : (dropped ? "connection closed \u2014 PC is shutting down" : "sent; no exit code (shutdown-like command)");
                if (r.ok && r.exit == 0) AppendSshConsoleColoredLine("[ok] exit 0 \u00b7 " + task.ElapsedMs + " ms", SshGreenHex);
                else AppendSshConsoleColoredLine("[sent] " + detail + " \u00b7 " + task.ElapsedMs + " ms", SshGreenHex);
                SetSshConsoleStatus((string.IsNullOrEmpty(task.Label) ? "Command" : task.Label) + " \u2014 done (" + detail + ", " + task.ElapsedMs + " ms)", "ok");
            }
            else
            {
                var msg = r.timedOut ? "timed out" : (!string.IsNullOrEmpty(r.error) ? r.error : "exit " + r.exit);
                AppendSshConsoleColoredLine("[failed] " + msg + " \u00b7 " + task.ElapsedMs + " ms", "FF6B8A");
                SetSshConsoleStatus((string.IsNullOrEmpty(task.Label) ? "Command" : task.Label) + " \u2014 failed: " + SshFirstLine(msg), "error");
            }
            RefreshSshConsole();
        }

        // ============================================================ history panel

        private void ShowSshHistory(SshProfile p)
        {
            if (p == null || _sshHistoryPanel == null) return;
            _sshHistoryProfileId = p.Id;
            _sshHistoryItems.Clear();
            _sshHistoryItems.AddRange(SshFs.LoadHistory(p));
            _sshHistoryPage = 0;
            HideSshRunButtons();
            _sshHistoryPanel.SetActive(true);
            RebuildSshHistory();
            RaiseOverlays();
        }

        private void HideSshHistory()
        {
            if (_sshHistoryPanel != null) _sshHistoryPanel.SetActive(false);
        }

        private void SshHistoryChangePage(int delta)
        {
            _sshHistoryPage = Mathf.Max(0, _sshHistoryPage + delta);
            RebuildSshHistory();
        }

        private void OnSshHistoryClear()
        {
            var p = SshFs.Find(_sshHistoryProfileId);
            if (p != null)
            {
                SshFs.ClearHistory(p);
                SshFs.Disconnect(p.Id);
            }
            _sshHistoryItems.Clear();
            _sshHistoryPage = 0;
            RebuildSshHistory();
        }

        private void RebuildSshHistory()
        {
            if (_sshHistoryListRoot == null) return;
            var root = _sshHistoryListRoot.transform;
            for (var i = root.childCount - 1; i >= 0; i--)
                Destroy(root.GetChild(i).gameObject);
            const int perPage = 9;
            var pages = Mathf.Max(1, Mathf.CeilToInt(_sshHistoryItems.Count / (float)perPage));
            _sshHistoryPage = Mathf.Clamp(_sshHistoryPage, 0, pages - 1);
            if (_sshHistoryPageLabel != null) _sshHistoryPageLabel.text = pages > 1 ? (_sshHistoryPage + 1) + "/" + pages : "";
            if (_sshHistoryPrevBtn != null) _sshHistoryPrevBtn.gameObject.SetActive(pages > 1);
            if (_sshHistoryNextBtn != null) _sshHistoryNextBtn.gameObject.SetActive(pages > 1);

            if (_sshHistoryItems.Count == 0)
            {
                var none = CreateText(root, "SshHistoryNone", "No commands yet.\nCommands sent from the SSH console are remembered here (last 50, stored encrypted in Android Keystore).",
                    16f, TextAlignmentOptions.Center, TextDim);
                none.textWrappingMode = TextWrappingModes.Normal;
                none.overflowMode = TextOverflowModes.Overflow;
                PlaceTopLeft(none.rectTransform, 0f, 130f, 724f, 76f);
                RaiseOverlays();
                return;
            }

            var start = _sshHistoryPage * perPage;
            for (var i = 0; i < perPage; i++)
            {
                var index = start + i;
                if (index >= _sshHistoryItems.Count) break;
                var cmd = _sshHistoryItems[index];
                var oneLine = cmd.Replace("\r", "").Replace("\n", " \u23ce ");
                var captured = cmd;
                SshRowBtn(root, "SshHistoryRow" + i, oneLine, 0f, i * 46f, 724f, 42f, () =>
                {
                    HideSshHistory();
                    SshConsoleSendLine(captured);
                }, false, true, 14f);
            }
            RaiseOverlays();
        }
    }
}
