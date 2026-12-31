using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace KuruPlayer
{
    /// <summary>
    /// Free text viewer / editor windows for TXT, Markdown and LOG files,
    /// laid out like the Help window: orange neon frame, clipped scrolling
    /// viewport, stick scrolling. Up to three different files can be open at
    /// the same time; every window has its own close button and state, and a
    /// window is only closed by pressing that button. Adds an Edit toggle: in
    /// edit mode Markdown renders as escaped plain text, Save writes UTF-8
    /// back to the same path, the on-screen keyboard and the system clipboard
    /// (via <see cref="ClipboardBridge"/>) provide input. Local files, plus
    /// WebDAV files opened through a private temp copy — Save pushes edits
    /// back to the server.
    /// </summary>
    public sealed partial class AppUI
    {
        // ---- Text viewer windows ----
        private const int TextViewerMaxWindows = 3;

        public sealed class TextViewerWindow
        {
            public GameObject Panel;
            public RectTransform WindowRect;
            public RectTransform ViewportRect;
            public Vector3 DefaultPosition;
            public TextMeshProUGUI Title;
            public TextMeshProUGUI Content;
            public TextMeshProUGUI Status;
            public RectTransform ScrollTrack;
            public RectTransform ScrollThumb;
            public Button EditButton;
            public Button SaveButton;
            public Button CopyButton;
            public Button PasteButton;
            public Button KeyboardButton;
            public Button SystemKeyboardButton;
            public Button UndoButton;
            public Button RedoButton;
            public Button CloseButton;
            public Button AutoSaveButton;
            public TextMeshProUGUI AutoSaveLabel;
            // Thin bar marking the insertion point inside the document.
            public RectTransform CaretBar;

            public string FilePath;
            // Non-empty when the file is a WebDAV remote opened through a
            // local copy: Save writes locally, then pushes the text back.
            public string RemotePath;
            public string OriginalText;
            public bool IsEditing;
            public bool IsDirty;
            public bool Uploading;
            public bool CloseAfterSave;
            public bool AutoSave;
            public bool AutoSaveUpload;
            public float AutoSaveTimer;
            public float Scroll;
            public float ContentHeight;

            // Bumped whenever the window is opened with a new file or closed,
            // so a late keyboard/upload callback cannot touch new content.
            public int Generation;

            // Free-window drag (same gesture as the Help window: grip over
            // the window, sweep, release; the position is remembered).
            public Vector3 DragStartHand;
            public Vector3 DragStartPos;

            // Caret and selection (original-text indices). The selection spans
            // [start, end); both -1 when nothing is selected.
            public int Caret;
            public int SelectionStart = -1;
            public int SelectionEnd = -1;
            public bool Selecting;

            // Undo history: snapshots taken before every text mutation.
            public readonly List<(string text, int caret)> Undo = new List<(string, int)>();
            // Redo history: states removed by Undo, cleared by any new edit.
            public readonly List<(string text, int caret)> Redo = new List<(string, int)>();

            // Maps each index of the string currently assigned to the TMP
            // label (escaped text plus any selection markup) back to an index
            // in OriginalText, so beam hit tests survive escaping.
            public int[] DisplayMap;

            // Complex-script / emoji rendering through Android's system text
            // stack (see TextViewerSystemText). A worker thread shapes chunks
            // and paints a tall strip (several viewports) into one texture;
            // scrolling only moves the strip's UV window, so no shaping or
            // pixel transfer happens on the main thread while scrolling.
            public RawImage SystemTextImage;
            public Texture2D SystemTextTexture;
            public int SystemTextId;
            public bool SystemTextActive;
            internal readonly TextViewerSystemTextToken SystemTextToken = new TextViewerSystemTextToken();
            public int SystemTextLayoutVersion;
            public int SystemTextSerial;
            public bool SystemTextWantRender;
            public float SystemTextWantRenderAt;
            internal TextViewerSystemRenderJob SystemTextJob;
            internal TextViewerSystemTextResult SystemTextJobResult;
            // Currently displayed strip, in content pixels at SystemTextScale.
            public bool SystemTextStripValid;
            public int SystemTextStripLayoutVersion = -1;
            public int SystemTextStripTopPx;
            public int SystemTextStripHeightPx;
            public int SystemTextStripViewW;
            public int SystemTextStripViewH;
            public int SystemTextStripContentHeightPx;
            public int SystemTextStripSelStart = -1;
            public int SystemTextStripSelEnd = -1;
            public int SystemTextStripCaret = -1;
            public bool SystemTextStripEditing;

            public bool IsOpen => Panel != null && Panel.activeSelf;
        }

        private readonly List<TextViewerWindow> _textViewerWindows = new List<TextViewerWindow>();
        private TextViewerWindow _textViewerActive;

        // Text viewer "Save?" close confirmation.
        private GameObject _textViewerSaveConfirm;
        private TextViewerWindow _textViewerSaveTarget;
        private int _textViewerSaveGeneration;
        private bool _exitAfterTextViewerSave;
        private const string TextViewerAutoSaveKey = "kuruplayer.textautosave";
        private const float TextViewerAutoSaveInterval = 60f;

        private const float TextViewerWidth = 1200f;
        private const float TextViewerHeight = 800f;
        private const float TextViewerPad = 36f;
        private const float TextViewerViewportTop = 120f;
        private const float TextViewerViewportWidth = TextViewerWidth - TextViewerPad * 2f - 10f;
        // Stops above the button row (window 800: viewport 120..700, buttons 714..754).
        private const float TextViewerViewportHeight = 580f;
        private const float TextViewerContentWidth = TextViewerViewportWidth - 6f;
        private const int TextViewerMaxChars = 100000;

        private const float TextViewerDragGain = 2.6f;
        private const int TextViewerUndoMax = 30;

        // Drag state (the window being dragged is tracked separately).
        private bool _textViewerDrag;
        private TextViewerWindow _textViewerDragWindow;

        private bool IsTextViewerOpen
        {
            get
            {
                for (var i = 0; i < _textViewerWindows.Count; i++)
                    if (_textViewerWindows[i].IsOpen)
                        return true;
                return false;
            }
        }

        private TextViewerWindow ActiveTextViewerWindow()
        {
            if (_textViewerActive != null && _textViewerActive.IsOpen)
                return _textViewerActive;

            TextViewerWindow best = null;
            for (var i = 0; i < _textViewerWindows.Count; i++)
            {
                var window = _textViewerWindows[i];
                if (!window.IsOpen)
                    continue;
                if (best == null ||
                    window.Panel.transform.GetSiblingIndex() > best.Panel.transform.GetSiblingIndex())
                    best = window;
            }

            return best;
        }

        private static bool IsMarkdownTextViewerPath(string path) =>
            !string.IsNullOrEmpty(path) &&
            (path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ||
             path.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase));

        /// <summary>True while the label shows rendered Markdown instead of the file text.</summary>
        private static bool IsTextViewerMarkdownView(TextViewerWindow window) =>
            window.FilePath != null && !window.IsEditing && IsMarkdownTextViewerPath(window.FilePath);

        private IEnumerator DebugOpenHelpRoutine()
        {
            yield return new WaitForSecondsRealtime(1.5f);
            var waited = 0f;
            while (_splashUiHidden && waited < 10f)
            {
                waited += 0.2f;
                yield return new WaitForSecondsRealtime(0.2f);
            }
            yield return new WaitForSecondsRealtime(0.3f);
            ShowHelp();
            Debug.Log("[KuruPlayer] debug help opened");
        }

        private void BuildTextViewerPanel(RectTransform root)
        {
            for (var i = 0; i < TextViewerMaxWindows; i++)
                _textViewerWindows.Add(BuildOneTextViewerWindow(root, i));
            BuildTextViewerSaveConfirm(root);
        }

        /// <summary>
        /// adb developer aid (ui-debug.txt = "text" / "keyboard"): opens all
        /// three free text windows with generated files and optionally the
        /// on-screen keyboard, so the overlay pass can be checked on device.
        /// </summary>
        private IEnumerator DebugOpenTextViewersRoutine(bool withKeyboard)
        {
            yield return new WaitForSecondsRealtime(1.5f);
            // The splash hides every canvas child each frame and restores
            // them only at the end; wait until it is really gone.
            var waited = 0f;
            while (_splashUiHidden && waited < 10f)
            {
                waited += 0.2f;
                yield return new WaitForSecondsRealtime(0.2f);
            }
            yield return new WaitForSecondsRealtime(0.3f);
            try
            {
                var paths = new List<string>();
                for (var i = 0; i < TextViewerMaxWindows; i++)
                {
                    var path = Path.Combine(Application.persistentDataPath,
                        "kuru_debug_text_" + (i + 1) + ".txt");
                    var body = "Kürü text viewer window " + (i + 1) + "\n\n" +
                               "This is a draggable free window rendered by the overlay pass.\n" +
                               "Window " + (i + 1) + " of " + TextViewerMaxWindows + ".\n" +
                               "The on-screen keyboard must appear above all text windows.\n" +
                               "0123456789 ABCDEFGHIJKLMNOPQRSTUVWXYZ abcdefghijklmnopqrstuvwxyz\n";
                    File.WriteAllText(path, body);
                    paths.Add(path);
                }

                for (var i = 0; i < paths.Count; i++)
                {
                    ShowTextViewer(paths[i]);
                    // Test layout: three windows in a row far outside the old
                    // RT bounds (left / centre / right, with gaps).
                    var w = _textViewerWindows[i];
                    if (w != null && w.WindowRect != null)
                        w.WindowRect.localPosition = new Vector3(-1840f + i * 1240f, 420f, 0f);
                }

                var active = ActiveTextViewerWindow();
                if (active != null)
                    ActivateAndToggleTextViewerEdit(active);
                if (withKeyboard && active != null)
                    ShowTextViewerKeyboard(active, false);
                Debug.Log($"[KuruPlayer] debug text viewers opened: {paths.Count}, keyboard={withKeyboard}");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] debug text viewer open failed: " + ex.Message);
            }
        }

        private void BuildTextViewerSaveConfirm(RectTransform root)
        {
            const float w = 520f;
            const float h = 210f;

            var panelImage = CreatePanel(root, "TextViewerSaveConfirm",
                (CanvasWidth - w) * 0.5f, (CanvasHeight - h) * 0.5f, w, h,
                PanelFill, 18f, true);
            panelImage.color = new Color(PanelFill.r, PanelFill.g, PanelFill.b, 1f);
            MarkUiOverlay(panelImage.gameObject);
            var panel = (RectTransform)panelImage.transform;
            var confirmRim = panelImage.transform.Find("Rim").GetComponent<Image>();
            if (confirmRim != null)
                confirmRim.color = new Color(1f, 0.58f, 0f, 1f);
            _textViewerSaveConfirm = panelImage.gameObject;
            _textViewerSaveConfirm.SetActive(false);

            var title = CreateText(panel, "TextViewerSaveTitle", "Save?", 30,
                TextAlignmentOptions.Center, TextMain);
            PlaceTopLeft(title.rectTransform, 20f, 18f, w - 100f, 40f);

            var cancelButton = CreateButton(panel, "TextViewerSaveCancel", "\u0425",
                w - 70f, 14f, 48f, 42f, CancelTextViewerSaveConfirm, RowFill, 24f);
            var cancelLabel = cancelButton.GetComponentInChildren<TextMeshProUGUI>();
            if (cancelLabel != null)
                cancelLabel.color = AccentMagenta;

            CreateButton(panel, "TextViewerSaveYes", "Yes", 60f, h - 74f,
                180f, 48f, ConfirmTextViewerSave, RowFill, 22f);
            CreateButton(panel, "TextViewerSaveNo", "No", w - 240f, h - 74f,
                180f, 48f, DiscardTextViewerSaveConfirm, RowFill, 22f);
        }

        private void PositionTextViewerSaveConfirm(TextViewerWindow window)
        {
            if (window == null || window.WindowRect == null || _textViewerSaveConfirm == null)
                return;

            var windowRect = window.WindowRect;
            var confirmRect = (RectTransform)_textViewerSaveConfirm.transform;
            var windowCenter = windowRect.localPosition + new Vector3(
                (0.5f - windowRect.pivot.x) * windowRect.sizeDelta.x,
                (0.5f - windowRect.pivot.y) * windowRect.sizeDelta.y, 0f);
            var confirmPosition = windowCenter - new Vector3(
                (0.5f - confirmRect.pivot.x) * confirmRect.sizeDelta.x,
                (0.5f - confirmRect.pivot.y) * confirmRect.sizeDelta.y, 0f);
            confirmPosition.z = confirmRect.localPosition.z;
            confirmRect.localPosition = confirmPosition;
        }

        private void ShowTextViewerSaveConfirm(TextViewerWindow window)
        {
            if (_textViewerSaveConfirm == null)
                return;

            _textViewerSaveTarget = window;
            _textViewerSaveGeneration = window.Generation;
            if (window.IsOpen && window.Generation == _textViewerSaveGeneration)
            {
                PositionTextViewerSaveConfirm(window);
                _textViewerSaveConfirm.SetActive(true);
                RaiseOverlays();
            }
        }

        private void HideTextViewerSaveConfirm()
        {
            if (_textViewerSaveConfirm != null)
                _textViewerSaveConfirm.SetActive(false);
            _textViewerSaveTarget = null;
            _textViewerSaveGeneration = 0;
        }

        private void CancelTextViewerSaveConfirm()
        {
            _exitAfterTextViewerSave = false;
            HideTextViewerSaveConfirm();
        }

        private void ConfirmTextViewerSave()
        {
            var target = _textViewerSaveTarget;
            var gen = _textViewerSaveGeneration;
            HideTextViewerSaveConfirm();
            if (target == null || !target.IsOpen || target.Generation != gen)
                return;
            SaveTextViewerText(target, true);
        }

        private void DiscardTextViewerSaveConfirm()
        {
            var target = _textViewerSaveTarget;
            var gen = _textViewerSaveGeneration;
            HideTextViewerSaveConfirm();
            if (target == null || !target.IsOpen || target.Generation != gen)
                return;
            CloseTextViewerWindow(target);
        }

        private TextViewerWindow BuildOneTextViewerWindow(RectTransform root, int index)
        {
            const float w = TextViewerWidth;
            const float h = TextViewerHeight;
            const float pad = TextViewerPad;

            var window = new TextViewerWindow();

            var panelImage = CreatePanel(root,
                index == 0 ? "TextViewerPanel" : "TextViewerPanel" + (index + 1),
                (CanvasWidth - w) * 0.5f, (CanvasHeight - h) * 0.5f, w, h,
                PanelFill, 20f, true);
            // Free windows are rendered by the overlay pass, above the main
            // panel and wings, and can be dragged anywhere in the content area.
            MarkUiOverlay(panelImage.gameObject);
            // Free windows render directly on the free-world canvas: keep the
            // fill fully opaque so the main panel cannot ghost through it.
            panelImage.color = new Color(PanelFill.r, PanelFill.g, PanelFill.b, 1f);
            // Free window (like Help): the panel fill must not eat the beam,
            // buttons and the text viewport handle their own raycasts.
            panelImage.raycastTarget = false;
            window.Panel = panelImage.gameObject;
            window.WindowRect = (RectTransform)panelImage.transform;
            window.DefaultPosition = window.WindowRect.localPosition;

            // Orange-neon frame, same as the Help and Directory windows.
            var panelRim = panelImage.transform.Find("Rim").GetComponent<Image>();
            if (panelRim != null)
                panelRim.color = new Color(1f, 0.58f, 0.05f, 1f);

            window.Title = CreateText(window.WindowRect, "TextViewerTitle", "Text Viewer", 34f,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(window.Title.rectTransform, pad, 22f, 430f, 48f);
            window.Title.textWrappingMode = TextWrappingModes.NoWrap;
            window.Title.overflowMode = TextOverflowModes.Ellipsis;

            window.AutoSaveButton = CreateButton(window.WindowRect, "TextViewerAutoSave",
                "Autosave 1m: OFF", 474f, 27f, 200f, 38f,
                () => ToggleTextViewerAutoSave(window), RowFill, 13.5f);
            window.AutoSaveLabel = window.AutoSaveButton.GetComponentInChildren<TextMeshProUGUI>();

            // Keep the mode / char / caret hint left of the close button so
            // the two never overlap.
            window.Status = CreateText(window.WindowRect, "TextViewerStatus", "View", 16f,
                TextAlignmentOptions.Right, TextDim);
            window.Status.textWrappingMode = TextWrappingModes.NoWrap;
            window.Status.overflowMode = TextOverflowModes.Ellipsis;
            PlaceTopLeft(window.Status.rectTransform, w - pad - 56f - 12f - 360f, 30f, 360f, 24f);

            window.CloseButton = CreateButton(window.WindowRect, "TextViewerClose", "\u0425",
                w - pad - 56f, 24f, 56f, 56f, () => RequestCloseTextViewer(window), RowFill, 28f);
            var closeLabel = window.CloseButton.GetComponentInChildren<TextMeshProUGUI>();
            if (closeLabel != null)
                closeLabel.color = AccentMagenta;

            CreateGradientBar(window.WindowRect, "TextViewerHeaderLine", pad, 94f, w - pad * 2f, 2f);

            // Clipped scrolling viewport, same construction as the Help body.
            var viewportImage = CreateImage(window.WindowRect, "TextViewerViewport",
                new Color(0f, 0f, 0f, 0f), pad, TextViewerViewportTop, TextViewerViewportWidth, TextViewerViewportHeight);
            viewportImage.raycastTarget = true;
            viewportImage.gameObject.AddComponent<RectMask2D>();
            window.ViewportRect = viewportImage.rectTransform;

            window.Content = CreateText(viewportImage.transform, "TextViewerContent", string.Empty, 20f,
                TextAlignmentOptions.TopLeft, TextMain);
            window.Content.textWrappingMode = TextWrappingModes.Normal;
            window.Content.overflowMode = TextOverflowModes.Overflow;
            window.Content.richText = true;
            window.Content.lineSpacing = 14f;
            window.Content.raycastTarget = false;
            var contentRect = window.Content.rectTransform;
            contentRect.anchorMin = new Vector2(0f, 1f);
            contentRect.anchorMax = new Vector2(0f, 1f);
            contentRect.pivot = new Vector2(0f, 1f);
            contentRect.anchoredPosition = Vector2.zero;
            contentRect.sizeDelta = new Vector2(TextViewerContentWidth, TextViewerViewportHeight);

            // Caret bar, a child of the text so it scrolls with the document.
            var caretBar = CreateImage(window.Content.rectTransform, "TextViewerCaret",
                new Color(0.55f, 0.36f, 1f, 0.9f), 0f, 0f, 3f, 24f);
            caretBar.raycastTarget = false;
            window.CaretBar = caretBar.rectTransform;
            window.CaretBar.gameObject.SetActive(false);

            // System-shaped text overlay (used only for complex scripts and
            // color emoji, see TextViewerSystemText). Hidden until needed.
            var systemTextGo = new GameObject("TextViewerSystemText", typeof(RectTransform));
            systemTextGo.transform.SetParent(viewportImage.transform, false);
            systemTextGo.layer = 0;
            var systemTextImage = systemTextGo.AddComponent<RawImage>();
            systemTextImage.raycastTarget = false;
            systemTextImage.color = Color.white;
            systemTextImage.enabled = false;
            PlaceTopLeft(systemTextImage.rectTransform, 0f, 0f,
                TextViewerViewportWidth, TextViewerViewportHeight);
            window.SystemTextImage = systemTextImage;
            window.SystemTextId = index;

            // Draggable scrollbar on the right edge of the viewport: 18 px wide
            // (the old indicator was 10 px) so the beam can grab the thumb.
            var track = CreateImage(window.WindowRect, "TextViewerScrollTrack",
                new Color(1f, 1f, 1f, 0.10f), pad + TextViewerViewportWidth + 4f, TextViewerViewportTop,
                ScrollBarWidth, TextViewerViewportHeight);
            track.sprite = RoundedSprite(Mathf.RoundToInt(ScrollBarWidth * 0.5f));
            track.type = Image.Type.Sliced;
            track.raycastTarget = true;
            window.ScrollTrack = track.rectTransform;

            var thumb = CreateImage(track.transform, "TextViewerScrollThumb",
                new Color(0.45f, 0.75f, 1f, 0.85f), 0f, 0f, ScrollBarWidth, 80f);
            thumb.sprite = RoundedSprite(Mathf.RoundToInt(ScrollBarWidth * 0.5f));
            thumb.type = Image.Type.Sliced;
            thumb.raycastTarget = true;
            window.ScrollThumb = thumb.rectTransform;
            window.ScrollThumb.anchorMin = new Vector2(0f, 1f);
            window.ScrollThumb.anchorMax = new Vector2(0f, 1f);
            window.ScrollThumb.pivot = new Vector2(0f, 1f);
            window.ScrollThumb.anchoredPosition = Vector2.zero;
            window.ScrollThumb.sizeDelta = new Vector2(ScrollBarWidth, 80f);

            // Control row between the viewport bottom edge and the window rim.
            // Seven edit buttons plus the right-aligned Save must fit in one row.
            const float buttonY = h - pad - 50f;
            const float buttonHeight = 40f;
            const float buttonSpacing = 7f;
            const float buttonWidth = 132f;

            window.EditButton = CreateButton(window.WindowRect, "TextViewerEdit", "Edit",
                pad, buttonY, buttonWidth, buttonHeight,
                () => ActivateAndToggleTextViewerEdit(window), RowFill, 16f);

            window.UndoButton = CreateButton(window.WindowRect, "TextViewerUndo", "Undo",
                pad + (buttonWidth + buttonSpacing), buttonY, buttonWidth, buttonHeight,
                () => ActivateAndUndoTextViewer(window), RowFill, 16f);

            window.RedoButton = CreateButton(window.WindowRect, "TextViewerRedo", "Redo",
                pad + (buttonWidth + buttonSpacing) * 2, buttonY, buttonWidth, buttonHeight,
                () => ActivateAndRedoTextViewer(window), RowFill, 16f);

            window.CopyButton = CreateButton(window.WindowRect, "TextViewerCopy", "Copy",
                pad + (buttonWidth + buttonSpacing) * 3, buttonY, buttonWidth, buttonHeight,
                () => ActivateAndCopyTextViewer(window), RowFill, 16f);

            window.PasteButton = CreateButton(window.WindowRect, "TextViewerPaste", "Paste",
                pad + (buttonWidth + buttonSpacing) * 4, buttonY, buttonWidth, buttonHeight,
                () => ActivateAndPasteTextViewer(window), RowFill, 16f);

            window.KeyboardButton = CreateButton(window.WindowRect, "TextViewerKeyboard", "Our keyboard",
                pad + (buttonWidth + buttonSpacing) * 5, buttonY, buttonWidth, buttonHeight,
                () => ActivateAndShowTextViewerKeyboard(window, false), RowFill, 15f);

            window.SystemKeyboardButton = CreateButton(window.WindowRect, "TextViewerSystemKeyboard", "System keyboard",
                pad + (buttonWidth + buttonSpacing) * 6, buttonY, buttonWidth, buttonHeight,
                () => ActivateAndShowTextViewerKeyboard(window, true), RowFill, 15f);

            window.SaveButton = CreateButton(window.WindowRect, "TextViewerSave", "Save",
                w - pad - 140f, buttonY, 140f, buttonHeight,
                () => ActivateAndSaveTextViewer(window), ActiveFillBlue, 16f);

            window.Panel.SetActive(false);
            window.ScrollTrack.gameObject.SetActive(false);
            return window;
        }

        /// <summary>
        /// Makes the given window the active one (keyboard host, stick scroll,
        /// drag target) and raises it above the other text windows while
        /// keeping global overlays (keyboard, processing) on top.
        /// </summary>
        private void ActivateTextViewerWindow(TextViewerWindow window)
        {
            if (window == null || !window.IsOpen)
                return;

            // If the keyboard is open (on any host) and the target text
            // window differs, switch: commit the pending input and close
            // that keyboard.
            if (((_keyboardPanel != null && _keyboardPanel.activeSelf) || _systemKeyboard != null) &&
                _keyboardTextViewer != window)
            {
                CommitKeyboard();
                _keyboardTextViewer = null;
            }

            _textViewerActive = window;
            RaiseOverlays();
        }

        private void CommitTextViewerKeyboard(TextViewerWindow window)
        {
            if (window != null && _keyboardTextViewer == window)
                CommitKeyboard();
        }

        private void ActivateAndToggleTextViewerEdit(TextViewerWindow window)
        {
            ActivateTextViewerWindow(window);
            CommitTextViewerKeyboard(window);
            ToggleTextViewerEdit(window);
        }

        private void ActivateAndUndoTextViewer(TextViewerWindow window)
        {
            ActivateTextViewerWindow(window);
            CommitTextViewerKeyboard(window);
            UndoTextViewer(window);
        }

        private void ActivateAndRedoTextViewer(TextViewerWindow window)
        {
            ActivateTextViewerWindow(window);
            CommitTextViewerKeyboard(window);
            RedoTextViewer(window);
        }

        private void ActivateAndCopyTextViewer(TextViewerWindow window)
        {
            ActivateTextViewerWindow(window);
            CopyTextViewerText(window);
        }

        private void ActivateAndPasteTextViewer(TextViewerWindow window)
        {
            ActivateTextViewerWindow(window);
            CommitTextViewerKeyboard(window);
            PasteTextViewerText(window);
        }

        private void ActivateAndShowTextViewerKeyboard(TextViewerWindow window, bool useSystemKeyboard)
        {
            ActivateTextViewerWindow(window);
            ShowTextViewerKeyboard(window, useSystemKeyboard);
        }

        private void ActivateAndSaveTextViewer(TextViewerWindow window)
        {
            ActivateTextViewerWindow(window);
            CommitTextViewerKeyboard(window);
            SaveTextViewerText(window);
        }

        /// <summary>
        /// Opens a file in a free text window (or raises the existing window
        /// when the same file is already open). Up to three windows may be
        /// open; a fourth different file is refused with a toast rather than
        /// replacing or auto-closing a user's window.
        /// </summary>
        private bool ShowTextViewer(string filePath, string remotePath = null, string displayName = null)
        {
            if (_textViewerWindows.Count == 0 || string.IsNullOrEmpty(filePath))
                return false;

            // The same file never gets two windows: focus the open one.
            for (var i = 0; i < _textViewerWindows.Count; i++)
            {
                var open = _textViewerWindows[i];
                if (open.IsOpen && string.Equals(open.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrEmpty(remotePath))
                        open.RemotePath = remotePath;
                    if (!string.IsNullOrEmpty(displayName))
                        open.Title.text = displayName;
                    ActivateTextViewerWindow(open);
                    RememberRecentTextFile(string.IsNullOrEmpty(remotePath) ? open.FilePath : remotePath,
                        string.IsNullOrEmpty(displayName) ? open.Title.text : displayName);
                    return true;
                }
            }

            if (!File.Exists(filePath))
            {
                ShowToast("File not found: " + Path.GetFileName(filePath), 3f);
                return false;
            }

            TextViewerWindow window = null;
            var openCount = 0;
            for (var i = 0; i < _textViewerWindows.Count; i++)
            {
                if (_textViewerWindows[i].IsOpen)
                    openCount++;
                else if (window == null)
                    window = _textViewerWindows[i];
            }

            if (window == null)
            {
                ShowToast("Up to " + TextViewerMaxWindows + " text windows can be open. Close one first.", 3f);
                return false;
            }

            var fileInfo = new FileInfo(filePath);
            if (fileInfo.Length > 1024 * 1024)
                ShowToast("File too large (>1 MB). Only the first 100 KB will be shown.", 4f);

            string text;
            try
            {
                text = ReadTextFile(filePath);
            }
            catch (Exception ex)
            {
                ShowToast("Failed to read file: " + ex.Message, 3f);
                return false;
            }

            if (text.Length > TextViewerMaxChars)
                text = text.Substring(0, TextViewerMaxChars) +
                       "\n\n... [File truncated, showing first 100 KB] ...";

            window.Generation++;
            window.FilePath = filePath;
            window.RemotePath = remotePath;
            window.IsEditing = false;
            window.IsDirty = false;
            window.Uploading = false;
            window.AutoSaveUpload = false;
            window.AutoSave = PlayerPrefs.GetInt(TextViewerAutoSaveKey, 0) != 0;
            window.AutoSaveTimer = 0f;
            window.Scroll = 0f;
            window.ContentHeight = TextViewerViewportHeight + 4f;
            window.Caret = 0;
            window.SelectionStart = -1;
            window.SelectionEnd = -1;
            window.Selecting = false;
            window.Undo.Clear();
            window.Redo.Clear();
            window.DisplayMap = null;
            window.OriginalText = text;

            window.Title.text = string.IsNullOrEmpty(displayName) ? Path.GetFileName(filePath) : displayName;
            UpdateTextViewerContent(window, text);
            UpdateTextViewerButtons(window);
            UpdateTextViewerAutoSaveButton(window);
            UpdateTextViewerStatus(window);

            // Free window: reopen where the user left it (first run: centred);
            // additional windows cascade so their title bars stay reachable.
            var position = AppState.HasTextViewerPosition
                ? AppState.TextViewerPosition
                : window.DefaultPosition;
            // Free placement restored: cascade like the original direct-UI
            // version, with no RT bounds clamp — windows can be parked anywhere.
            position += new Vector3(48f, -48f, 0f) * openCount;
            window.WindowRect.localPosition = position;

            window.Panel.SetActive(true);
            _textViewerActive = window;
            RaiseOverlays();
            RememberRecentTextFile(string.IsNullOrEmpty(remotePath) ? filePath : remotePath,
                string.IsNullOrEmpty(displayName) ? window.Title.text : displayName);
            return true;
        }

        // -------------------------------------------- recent text file buttons

        private const int RecentTextButtonCount = 3;
        private readonly Button[] _recentTextButtons = new Button[RecentTextButtonCount];
        private readonly TextMeshProUGUI[] _recentTextLabels = new TextMeshProUGUI[RecentTextButtonCount];

        private void BuildRecentTextButtons(RectTransform root)
        {
            const float buttonW = 132f;
            const float buttonH = 34f;
            const float gap = 6f;
            const float rightEdge = FileX + FileWidth + 4f + BrowserScrollBarWidth;   // 818
            const float top = 662f;

            for (var i = 0; i < RecentTextButtonCount; i++)
            {
                var slot = i;
                var x = rightEdge - (RecentTextButtonCount - i) * buttonW -
                        (RecentTextButtonCount - 1 - i) * gap;
                var button = CreateButton(root, "RecentTextBtn" + i, "", x, top, buttonW, buttonH,
                    () => OpenRecentTextFile(slot), RowFill, 12.5f);
                _recentTextButtons[i] = button;
                _recentTextLabels[i] = button.GetComponentInChildren<TextMeshProUGUI>();
                button.gameObject.SetActive(false);
            }

            RefreshRecentTextButtons();
        }

        private void RememberRecentTextFile(string sourcePath, string displayName)
        {
            if (string.IsNullOrEmpty(sourcePath))
                return;

            var name = string.IsNullOrEmpty(displayName) ? FileOps.NameOf(sourcePath) : displayName;
            AppState.AddRecentTextFile(sourcePath, name);
            RefreshRecentTextButtons();
        }

        private static string ShortRecentTextName(string name, string path)
        {
            var shortName = !string.IsNullOrEmpty(name) ? name : FileOps.NameOf(path ?? "");
            var ext = Path.GetExtension(shortName);
            if (!string.IsNullOrEmpty(ext))
                shortName = shortName.Substring(0, shortName.Length - ext.Length);
            shortName = shortName.Trim();
            if (shortName.Length == 0)
                shortName = "text";
            return shortName.Length > 16 ? shortName.Substring(0, 14) + ".." : shortName;
        }

        private void RefreshRecentTextButtons()
        {
            var recent = AppState.LoadRecentTextFiles();
            for (var i = 0; i < _recentTextButtons.Length; i++)
            {
                var button = _recentTextButtons[i];
                if (button == null)
                    continue;

                var hasEntry = i < recent.Count && recent[i] != null &&
                               !string.IsNullOrEmpty(recent[i].Path);
                var visible = hasEntry && !_fileSelectMode;
                if (button.gameObject.activeSelf != visible)
                    button.gameObject.SetActive(visible);
                if (hasEntry && _recentTextLabels[i] != null)
                    _recentTextLabels[i].text = ShortRecentTextName(recent[i].Name, recent[i].Path);
            }
        }

        private void OpenRecentTextFile(int slot)
        {
            var recent = AppState.LoadRecentTextFiles();
            if (slot < 0 || slot >= recent.Count || recent[slot] == null ||
                string.IsNullOrEmpty(recent[slot].Path))
                return;

            var entry = recent[slot];
            Play(new MediaItem
            {
                Path = entry.Path,
                DisplayName = string.IsNullOrEmpty(entry.Name) ? FileOps.NameOf(entry.Path) : entry.Name
            });
        }

        private void RequestCloseTextViewer(TextViewerWindow window)
        {
            if (window == null || !window.IsOpen)
                return;

            if (window.Uploading)
            {
                ShowToast("Uploading... wait before closing.", 2.5f);
                return;
            }

            // If this window owns the current keyboard, commit its pending
            // input before deciding, so typed text is not lost.
            if (_keyboardTextViewer == window)
            {
                CommitKeyboard();
                _keyboardTextViewer = null;
            }

            if (window.IsDirty)
            {
                ShowTextViewerSaveConfirm(window);
                return;
            }

            CloseTextViewerWindow(window);
        }

        private void CloseTextViewerWindow(TextViewerWindow window)
        {
            if (window == null || !window.IsOpen)
                return;

            window.Panel.SetActive(false);
            window.Generation++;
            window.FilePath = null;
            window.RemotePath = null;
            window.OriginalText = null;
            window.DisplayMap = null;
            window.Selecting = false;
            window.Undo.Clear();
            window.Redo.Clear();
            window.Scroll = 0f;
            window.CloseAfterSave = false;
            window.AutoSaveTimer = 0f;
            window.AutoSaveUpload = false;
            DisableTextViewerSystemText(window);

            if (_textViewerDragWindow == window)
            {
                _textViewerDrag = false;
                _textViewerDragWindow = null;
            }

            if (_textViewerActive == window)
                _textViewerActive = null;

            _textViewerActive = ActiveTextViewerWindow();

            if (_keyboardTextViewer == window)
            {
                _keyboardTextViewer = null;
                HideKeyboard();
            }

            if (_exitAfterTextViewerSave)
                ContinueExitAfterTextViewerSave();
        }

        private void ToggleTextViewerAutoSave(TextViewerWindow window)
        {
            if (window == null)
                return;
            window.AutoSave = !window.AutoSave;
            window.AutoSaveTimer = 0f;
            PlayerPrefs.SetInt(TextViewerAutoSaveKey, window.AutoSave ? 1 : 0);
            PlayerPrefs.Save();
            UpdateTextViewerAutoSaveButton(window);
            ShowToast(window.AutoSave
                ? "Autosave every 1 minute: ON"
                : "Autosave: OFF", 2.2f);
        }

        private void UpdateTextViewerAutoSaveButton(TextViewerWindow window)
        {
            if (window == null || window.AutoSaveLabel == null)
                return;
            window.AutoSaveLabel.text = window.AutoSave ? "Autosave 1m: ON" : "Autosave 1m: OFF";
            var fill = window.AutoSave ? ActiveFillBlue : RowFill;
            if (window.AutoSaveButton != null)
            {
                var image = window.AutoSaveButton.GetComponent<Image>();
                if (image != null)
                    image.color = fill;
            }
        }

        /// <summary>Called every frame: writes dirty documents once a minute when autosave is on.</summary>
        private void TickTextViewerAutoSave()
        {
            for (var i = 0; i < _textViewerWindows.Count; i++)
            {
                var window = _textViewerWindows[i];
                if (window == null || !window.IsOpen)
                    continue;
                if (!window.AutoSave || !window.IsDirty || window.Uploading ||
                    (_textViewerSaveTarget == window))
                {
                    window.AutoSaveTimer = 0f;
                    continue;
                }
                window.AutoSaveTimer += Time.unscaledDeltaTime;
                if (window.AutoSaveTimer < TextViewerAutoSaveInterval)
                    continue;
                window.AutoSaveTimer = 0f;
                SaveTextViewerText(window, false, true);
            }
        }

        private TextViewerWindow NextDirtyTextViewerWindow()
        {
            for (var i = 0; i < _textViewerWindows.Count; i++)
            {
                var window = _textViewerWindows[i];
                if (window != null && window.IsOpen && window.IsDirty &&
                    !window.Uploading)
                    return window;
            }
            return null;
        }

        /// <summary>
        /// Exit button flow: if any open text window has unsaved edits, ask to
        /// save first and continue quitting only after every window is resolved.
        /// </summary>
        private void BeginExitWithTextViewerCheck()
        {
            var dirty = NextDirtyTextViewerWindow();
            if (dirty == null)
            {
                _exitAfterTextViewerSave = false;
                PerformExit();
                return;
            }
            _exitAfterTextViewerSave = true;
            ShowTextViewerSaveConfirm(dirty);
        }

        private void ContinueExitAfterTextViewerSave()
        {
            if (!_exitAfterTextViewerSave)
                return;
            var next = NextDirtyTextViewerWindow();
            if (next != null)
            {
                ShowTextViewerSaveConfirm(next);
                return;
            }
            _exitAfterTextViewerSave = false;
            PerformExit();
        }

        /// <summary>UTF-8 / UTF-16 BOM aware read in a single pass.</summary>
        private static string ReadTextFile(string filePath)
        {
            var bytes = File.ReadAllBytes(filePath);

            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
                return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
                return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

            var text = Encoding.UTF8.GetString(bytes);
            // Normalise every line ending to LF inside the editing
            // buffer; files are written back with Windows CRLF.
            text = text.Replace("\r\n", "\n").Replace("\r", "\n");
            return text;
        }

        private void UpdateTextViewerContent(TextViewerWindow window, string text, bool deferSystemRender = false)
        {
            if (window.Content == null)
                return;

            if (IsTextViewerMarkdownView(window))
            {
                DisableTextViewerSystemText(window);
                var rich = TextViewerMarkdownToTmp(text);
                if (string.IsNullOrEmpty(rich) || rich.Trim().Length == 0)
                    rich = "<color=#8A94B0><i>Empty Markdown document. Press Edit to write.</i></color>";
                window.Content.text = rich;
                window.DisplayMap = null;   // rendered output, no hit mapping
                FinishTextViewerTmpContent(window);
                return;
            }

            if (TextViewerNeedsSystemText(text) && TextViewerSystemText.IsAvailable)
            {
                if (!window.SystemTextActive)
                    ActivateTextViewerSystemText(window);
                window.SystemTextLayoutVersion++;
                window.SystemTextToken.Generation++;
                window.Content.text = string.Empty;
                // Keep the previous strip visible while an edit is shaped and
                // re-rendered in the background (typing debounces 50 ms like
                // before). A freshly opened window has no strip yet.
                ScheduleTextViewerSystemRender(window, deferSystemRender ? 0.05f : 0f,
                    deferSystemRender);
                return;
            }

            DisableTextViewerSystemText(window);
            FinishTextViewerTmpContent(window);
        }

        private void FinishTextViewerTmpContent(TextViewerWindow window)
        {
            if (window.Content == null)
                return;

            RebuildTextViewerDisplay(window);
            window.Content.ForceMeshUpdate(true, true);
            var height = Mathf.Max(window.Content.preferredHeight + 8f, TextViewerViewportHeight + 4f);
            window.Content.rectTransform.sizeDelta = new Vector2(TextViewerContentWidth, height);
            window.ContentHeight = height;
            ApplyTextViewerScroll(window);
        }

        // ------------------------------------------- system complex-script text
        private const float SystemTextScale = 1.5f;
        private const float SystemTextFontSize = 20f;
        private const float SystemTextLineSpacingMult = 1.12f;
        private const int SystemTextSelectionArgb = unchecked((int)0x668A5CFF);
        private const int SystemTextCaretArgb = unchecked((int)0xE68C5CFF);
        // Rendered strip height in viewports (2.5 gives the background worker
        // enough lead time before the viewport reaches the cached edge).
        private const int SystemTextStripViewportsNum = 5;
        private const int SystemTextStripViewportsDen = 2;
        private const int SystemTextPrefetchLeadPx = 180;

        private static int SystemTextViewW =>
            Mathf.Max(1, Mathf.RoundToInt(TextViewerViewportWidth * SystemTextScale));
        private static int SystemTextViewH =>
            Mathf.Max(1, Mathf.RoundToInt(TextViewerViewportHeight * SystemTextScale));
        private static int SystemTextStripHeightPx =>
            Mathf.Max(SystemTextViewH, SystemTextViewH * SystemTextStripViewportsNum / SystemTextStripViewportsDen);
        private static int SystemTextContentWidthPx =>
            Mathf.Max(1, Mathf.RoundToInt(TextViewerContentWidth * SystemTextScale));

        /// <summary>
        /// True when the text contains scripts or emoji that TMP 2.6 cannot
        /// shape or reorder (Devanagari, Arabic/Hebrew, Georgian, Indic, Thai,
        /// bidi controls, surrogate-pair/emoji symbols). Plain Latin/Cyrillic
        /// and CJK keep the faster TMP path.
        /// </summary>
        private static bool TextViewerNeedsSystemText(string text)
        {
            if (string.IsNullOrEmpty(text))
                return false;

            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c >= 0xD800 && c <= 0xDFFF) return true;          // 4-byte UTF-8: emoji, symbols
                if (c >= 0x0590 && c <= 0x1FFF) return true;          // Hebrew, Arabic, Indic, Thai, Georgian
                if (c >= 0x2D00 && c <= 0x2D2F) return true;          // Georgian Supplement
                if (c == 0x200C || c == 0x200D || c == 0x200E || c == 0x200F) return true;
                if (c >= 0x202A && c <= 0x202E) return true;          // bidi embedding/override
                if (c >= 0x2066 && c <= 0x2069) return true;          // bidi isolates
                if (c >= 0x2300 && c <= 0x23FF) return true;          // watch, hourglass, media symbols
                if (c >= 0x2600 && c <= 0x27BF) return true;          // misc symbols, dingbats (emoji)
                if (c >= 0x2B00 && c <= 0x2BFF) return true;          // arrows/stars used as emoji
                if (c >= 0xFB50 && c <= 0xFDFF) return true;          // Arabic presentation forms A
                if (c >= 0xFE70 && c <= 0xFEFF) return true;          // Arabic presentation forms B
                if (c == 0x20E3 || c == 0xFE0E || c == 0xFE0F) return true; // keycap / variation selectors
            }
            return false;
        }

        private static bool TextViewerHasSelection(TextViewerWindow window)
        {
            return window.SelectionStart >= 0 && window.SelectionEnd >= 0 &&
                   window.SelectionStart != window.SelectionEnd;
        }

        private static int TextViewerSelectionStart(TextViewerWindow window)
        {
            return TextViewerHasSelection(window)
                ? Mathf.Min(window.SelectionStart, window.SelectionEnd)
                : -1;
        }

        private static int TextViewerSelectionEnd(TextViewerWindow window)
        {
            return TextViewerHasSelection(window)
                ? Mathf.Max(window.SelectionStart, window.SelectionEnd)
                : -1;
        }

        private static int TextViewerSystemCaret(TextViewerWindow window)
        {
            if (!window.IsEditing || window.OriginalText == null) return -1;
            return Mathf.Clamp(window.Caret, 0, window.OriginalText.Length);
        }

        private void ActivateTextViewerSystemText(TextViewerWindow window)
        {
            if (window.SystemTextActive)
                return;

            window.SystemTextActive = true;
            window.SystemTextStripValid = false;
            window.SystemTextStripLayoutVersion = -1;
            window.SystemTextLayoutVersion++;
            window.SystemTextToken.Generation++;
            window.SystemTextWantRender = false;
            if (window.SystemTextImage != null)
            {
                window.SystemTextImage.enabled = false;
                window.SystemTextImage.texture = null;
            }
            if (window.Content != null)
            {
                window.Content.text = string.Empty;
                window.Content.enabled = false;
            }
            if (window.CaretBar != null && window.CaretBar.gameObject.activeSelf)
                window.CaretBar.gameObject.SetActive(false);
        }

        private void DisableTextViewerSystemText(TextViewerWindow window)
        {
            if (window.SystemTextImage != null)
            {
                window.SystemTextImage.enabled = false;
                window.SystemTextImage.texture = null;
            }
            if (window.SystemTextTexture != null)
            {
                UnityEngine.Object.Destroy(window.SystemTextTexture);
                window.SystemTextTexture = null;
            }
            if (window.SystemTextActive || window.SystemTextJob != null)
            {
                // Cancel queued/worker work and drop the Java side entry. A
                // worker job that is still running is harvested later and
                // releases any entry it creates too.
                window.SystemTextToken.Generation++;
                window.SystemTextSerial++;
                TextViewerSystemText.Dispose(window.SystemTextId);
            }
            window.SystemTextActive = false;
            window.SystemTextWantRender = false;
            window.SystemTextStripValid = false;
            window.SystemTextStripLayoutVersion = -1;
            window.SystemTextStripTopPx = 0;
            window.SystemTextStripHeightPx = 0;
            window.SystemTextStripViewW = 0;
            window.SystemTextStripViewH = 0;
            window.SystemTextStripContentHeightPx = 0;
            window.SystemTextStripSelStart = -1;
            window.SystemTextStripSelEnd = -1;
            window.SystemTextStripCaret = -1;
            window.SystemTextStripEditing = false;
            if (window.Content != null)
                window.Content.enabled = true;
        }

        private static bool SystemTextLayoutPending(TextViewerWindow window)
        {
            return !window.SystemTextStripValid ||
                   window.SystemTextStripLayoutVersion != window.SystemTextLayoutVersion;
        }

        /// <summary>
        /// True when the cached strip no longer comfortably covers the
        /// viewport (uncovered, or the cached margin ahead runs low so the
        /// worker should prefetch a recentred strip).
        /// </summary>
        private static bool SystemTextScrollNeedsRefresh(TextViewerWindow window)
        {
            if (!window.SystemTextStripValid || window.SystemTextStripHeightPx <= 0 ||
                window.SystemTextStripViewH <= 0)
                return true;

            var stripH = window.SystemTextStripHeightPx;
            var viewH = window.SystemTextStripViewH;
            var contentPx = window.SystemTextStripContentHeightPx;
            var maxScrollPx = Mathf.Max(0, contentPx - viewH);
            var scrollPx = Mathf.Clamp(Mathf.RoundToInt(Mathf.Max(0f, window.Scroll) * SystemTextScale),
                0, maxScrollPx);
            var top = window.SystemTextStripTopPx;
            if (scrollPx < top || scrollPx + viewH > top + stripH)
                return true;

            var margin = Mathf.Max(0, (stripH - viewH) / 2);
            var threshold = Mathf.Max(64, margin - SystemTextPrefetchLeadPx);
            var maxTop = Mathf.Max(0, contentPx - stripH);
            var idealTop = Mathf.Clamp(scrollPx - margin, 0, maxTop);
            return Mathf.Abs(idealTop - top) >= threshold;
        }

        private static bool SystemTextNeedsRender(TextViewerWindow window)
        {
            if (!window.SystemTextActive)
                return false;
            if (SystemTextLayoutPending(window))
                return true;
            if (window.SystemTextStripSelStart != TextViewerSelectionStart(window) ||
                window.SystemTextStripSelEnd != TextViewerSelectionEnd(window) ||
                window.SystemTextStripCaret != TextViewerSystemCaret(window) ||
                window.SystemTextStripEditing != window.IsEditing)
                return true;
            return SystemTextScrollNeedsRefresh(window);
        }

        /// <summary>Queues a throttled background strip render (scroll, caret/selection, text).</summary>
        private void ScheduleTextViewerSystemRender(TextViewerWindow window, float delay, bool extend)
        {
            if (!window.SystemTextActive)
                return;
            if (window.SystemTextJob == null && !SystemTextNeedsRender(window))
            {
                window.SystemTextWantRender = false;
                return;
            }

            var due = Time.unscaledTime + Mathf.Max(0f, delay);
            if (!window.SystemTextWantRender)
            {
                window.SystemTextWantRender = true;
                window.SystemTextWantRenderAt = due;
            }
            else if (extend)
            {
                window.SystemTextWantRenderAt = due;
            }
            else if (due < window.SystemTextWantRenderAt && !SystemTextLayoutPending(window))
            {
                // Scroll/caret redraws may tighten the delay, but must not
                // defeat the trailing debounce while text is still changing.
                window.SystemTextWantRenderAt = due;
            }
        }

        /// <summary>Per-frame pump: harvest finished strips, start due renders.</summary>
        private void UpdateTextViewerSystemTextPending()
        {
            for (var i = 0; i < _textViewerWindows.Count; i++)
            {
                var window = _textViewerWindows[i];
                HarvestTextViewerSystemTextJob(window);

                if (!window.IsOpen || !window.SystemTextActive || window.SystemTextJob != null)
                    continue;

                if (!SystemTextNeedsRender(window))
                {
                    window.SystemTextWantRender = false;
                    continue;
                }

                if (!window.SystemTextWantRender)
                {
                    window.SystemTextWantRender = true;
                    window.SystemTextWantRenderAt = Time.unscaledTime;
                }

                if (Time.unscaledTime < window.SystemTextWantRenderAt)
                    continue;

                StartTextViewerSystemRenderJob(window);
            }
        }

        private void StartTextViewerSystemRenderJob(TextViewerWindow window)
        {
            window.SystemTextWantRender = false;
            var job = new TextViewerSystemRenderJob
            {
                WindowId = window.SystemTextId,
                Serial = ++window.SystemTextSerial,
                LayoutVersion = window.SystemTextLayoutVersion,
                Generation = window.SystemTextToken.Generation,
                Token = window.SystemTextToken,
                Text = window.OriginalText ?? string.Empty,
                WidthPx = SystemTextContentWidthPx,
                TextSizePx = SystemTextFontSize * SystemTextScale,
                SpacingMult = SystemTextLineSpacingMult,
                SpacingAddPx = 0f,
                AnchorScrollPx = Mathf.RoundToInt(Mathf.Max(0f, window.Scroll) * SystemTextScale),
                ViewW = SystemTextViewW,
                ViewH = SystemTextViewH,
                StripHeightPx = SystemTextStripHeightPx,
                SelStart = TextViewerSelectionStart(window),
                SelEnd = TextViewerSelectionEnd(window),
                Caret = TextViewerSystemCaret(window),
                DrawCaret = window.IsEditing,
                SelColor = SystemTextSelectionArgb,
                CaretColor = SystemTextCaretArgb,
            };
            window.SystemTextJob = job;
            window.SystemTextJobResult = TextViewerSystemText.Enqueue(job);
        }

        private void HarvestTextViewerSystemTextJob(TextViewerWindow window)
        {
            var result = window.SystemTextJobResult;
            if (window.SystemTextJob == null || result == null || !result.Done)
                return;

            window.SystemTextJob = null;
            window.SystemTextJobResult = null;

            var active = window.SystemTextActive && window.IsOpen;
            if (active && result.Cancelled)
            {
                // Cancelled but the window is still on system text: queue a
                // fresh render for the current state.
                window.SystemTextWantRender = true;
                window.SystemTextWantRenderAt = Time.unscaledTime;
                return;
            }
            var current = active && result.LayoutVersion == window.SystemTextLayoutVersion;
            if (!current)
            {
                // Stale (newer edit/open) or closed window: drop the pixels.
                // If the window is no longer on system text, release the Java
                // entry the worker may have created after Disable().
                if (!active)
                    TextViewerSystemText.Dispose(window.SystemTextId);
                return;
            }

            var viewW = result.ViewW;
            var stripH = result.StripHeightPx;
            if (result.Failed || result.Pixels == null || viewW < 1 || stripH < 1 ||
                result.Pixels.Length < viewW * stripH * 4)
            {
                if (!string.IsNullOrEmpty(result.Error))
                    Debug.LogWarning("[KuruPlayer] System text render failed: " + result.Error);
                TextViewerSystemText.ReportFailure();
                DisableTextViewerSystemText(window);
                if (!IsTextViewerMarkdownView(window))
                    FinishTextViewerTmpContent(window);
                return;
            }

            if (window.SystemTextTexture == null ||
                window.SystemTextTexture.width != viewW ||
                window.SystemTextTexture.height != stripH)
            {
                if (window.SystemTextTexture != null)
                    UnityEngine.Object.Destroy(window.SystemTextTexture);
                window.SystemTextTexture = new Texture2D(viewW, stripH, TextureFormat.RGBA32, false);
                window.SystemTextTexture.wrapMode = TextureWrapMode.Clamp;
                window.SystemTextTexture.filterMode = FilterMode.Bilinear;
            }

            window.SystemTextTexture.LoadRawTextureData(result.Pixels);
            window.SystemTextTexture.Apply(false, false);

            window.SystemTextStripValid = true;
            window.SystemTextStripLayoutVersion = result.LayoutVersion;
            window.SystemTextStripTopPx = result.TopPx;
            window.SystemTextStripHeightPx = stripH;
            window.SystemTextStripViewW = viewW;
            window.SystemTextStripViewH = SystemTextViewH;
            window.SystemTextStripContentHeightPx = result.ContentHeightPx;
            window.SystemTextStripSelStart = result.SelStart;
            window.SystemTextStripSelEnd = result.SelEnd;
            window.SystemTextStripCaret = result.Caret;
            window.SystemTextStripEditing = result.Editing;

            window.ContentHeight = Mathf.Max(result.ContentHeightPx / SystemTextScale + 8f,
                TextViewerViewportHeight + 4f);
            var maxScroll = Mathf.Max(0f, window.ContentHeight - TextViewerViewportHeight);
            window.Scroll = Mathf.Clamp(window.Scroll, 0f, maxScroll);
            window.Content.rectTransform.anchoredPosition = new Vector2(0f, window.Scroll);
            UpdateTextViewerScrollTrack(window, maxScroll);

            window.SystemTextImage.texture = window.SystemTextTexture;
            window.SystemTextImage.enabled = true;
            if (window.Content != null && window.Content.enabled)
                window.Content.enabled = false;
            if (window.CaretBar != null && window.CaretBar.gameObject.activeSelf)
                window.CaretBar.gameObject.SetActive(false);

            UpdateSystemTextStripUv(window);
            if (SystemTextNeedsRender(window))
                ScheduleTextViewerSystemRender(window, 0f, false);
        }

        /// <summary>
        /// Shows the current scroll position by moving the strip's UV window.
        /// Runs every scroll frame with no Java calls and no texture upload;
        /// if the viewport is briefly past the cached strip the UV offset
        /// clamps at the edge until the worker delivers the recentred strip.
        /// </summary>
        private void UpdateSystemTextStripUv(TextViewerWindow window)
        {
            if (window.SystemTextImage == null || !window.SystemTextStripValid)
                return;

            var stripH = window.SystemTextStripHeightPx;
            var viewH = window.SystemTextStripViewH;
            if (stripH <= 0 || viewH <= 0 || viewH > stripH)
                return;

            var contentPx = window.SystemTextStripContentHeightPx;
            var maxScrollPx = Mathf.Max(0, contentPx - viewH);
            var scrollPx = Mathf.Clamp(Mathf.RoundToInt(Mathf.Max(0f, window.Scroll) * SystemTextScale),
                0, maxScrollPx);
            var offset = Mathf.Clamp(scrollPx - window.SystemTextStripTopPx, 0, stripH - viewH);
            window.SystemTextImage.uvRect = new Rect(0f,
                1f - (offset + viewH) / (float)stripH, 1f, viewH / (float)stripH);
        }

        private void UpdateTextViewerScrollTrack(TextViewerWindow window, float maxScroll)
        {
            var trackHeight = TextViewerViewportHeight;
            var thumbHeight = Mathf.Max(48f, trackHeight * trackHeight / Mathf.Max(trackHeight, window.ContentHeight));
            UpdateContinuousScrollBar(window.ScrollTrack, window.ScrollThumb, ScrollBarWidth,
                trackHeight, thumbHeight, maxScroll, window.Scroll);
        }

        /// <summary>
        /// Starts dragging the scrollbar of the topmost open text window whose
        /// track is under the beam. Returns false when the beam is not on one.
        /// </summary>
        private bool TryBeginTextViewerScrollDrag()
        {
            TextViewerWindow target = null;
            var bestIndex = -1;

            for (var i = 0; i < _textViewerWindows.Count; i++)
            {
                var window = _textViewerWindows[i];
                if (!window.IsOpen || window.ScrollTrack == null || !window.ScrollTrack.gameObject.activeInHierarchy)
                    continue;
                if (!PointerInRectangle(window.ScrollTrack))
                    continue;
                // A panel above the window (keyboard, modal) owns the press.
                if (!TextViewerHitBelongsTo(window, _raycastResults))
                    continue;

                var sibling = window.Panel.transform.GetSiblingIndex();
                if (sibling > bestIndex)
                {
                    target = window;
                    bestIndex = sibling;
                }
            }

            if (target == null)
                return false;

            var trackHeight = TextViewerViewportHeight;
            var maxScroll = Mathf.Max(0f, target.ContentHeight - TextViewerViewportHeight);
            if (maxScroll <= 1f)
                return false;

            var thumbHeight = Mathf.Max(48f, trackHeight * trackHeight / Mathf.Max(trackHeight, target.ContentHeight));
            var fraction = Mathf.Clamp01(target.Scroll / maxScroll);

            return BeginScrollDragAtPointer(target.ScrollTrack, trackHeight, thumbHeight, fraction, f =>
            {
                if (!target.IsOpen)
                    return;

                target.Scroll = Mathf.Clamp01(f) * Mathf.Max(0f, target.ContentHeight - TextViewerViewportHeight);
                ApplyTextViewerScroll(target);
            });
        }

        /// <summary>
        /// Builds the plain-text label content: TMP-escaped, with the active
        /// selection highlighted, and the display→original index map used by
        /// the caret and selection hit tests.
        /// </summary>
        private void RebuildTextViewerDisplay(TextViewerWindow window)
        {
            // Rendered Markdown is already in window.Content.text; rebuilding
            // the plain-text label here would overwrite it.
            if (IsTextViewerMarkdownView(window))
                return;

            if (window.SystemTextActive)
            {
                // Caret/selection are drawn by the system renderer; the chunk
                // layout itself is unchanged, so only the strip is repainted
                // in the background.
                ScheduleTextViewerSystemRender(window, 0.02f, false);
                return;
            }

            var text = window.OriginalText ?? "";
            var selStart = -1;
            var selEnd = -1;

            if (window.SelectionStart >= 0 && window.SelectionEnd >= 0 &&
                window.SelectionStart != window.SelectionEnd)
            {
                selStart = Mathf.Min(window.SelectionStart, window.SelectionEnd);
                selEnd = Mathf.Max(window.SelectionStart, window.SelectionEnd);
            }

            var sb = new System.Text.StringBuilder(text.Length + 64);
            var map = new List<int>(text.Length + 64);

            for (var i = 0; i < text.Length; i++)
            {
                if (i == selStart)
                    AppendTextViewerMarkup(sb, map, selStart, "<color=#8a5cff><b>");
                if (i == selEnd)
                    AppendTextViewerMarkup(sb, map, i, "</b></color>");

                var ch = text[i];
                if (ch == '&') AppendMapped(sb, map, i, "&amp;");
                else if (ch == '<') AppendMapped(sb, map, i, "&lt;");
                else if (ch == '>') AppendMapped(sb, map, i, "&gt;");
                else
                {
                    sb.Append(ch);
                    map.Add(i);
                }
            }

            if (selEnd >= 0 && selEnd >= text.Length)
                AppendTextViewerMarkup(sb, map, text.Length - 1, "</b></color>");

            window.Content.text = sb.ToString();
            window.DisplayMap = map.ToArray();
        }

        // ------------------------------------------------- markdown (.md) view
        // Basic Markdown -> TMP rich text renderer used only when a .md /
        // .markdown file is shown read-only. Editing shows the raw text.
        private static string TextViewerMdEscape(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            return value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        }

        private static string TextViewerMdEscapeChar(char c)
        {
            if (c == '&') return "&amp;";
            if (c == '<') return "&lt;";
            if (c == '>') return "&gt;";
            return c.ToString();
        }

        private static string TextViewerMdInlinePlain(string value)
        {
            return TextViewerMdEscape((value ?? "").Replace("**", "").Replace("*", "").Replace("`", ""));
        }

        private static string TextViewerMdInline(string input)
        {
            if (string.IsNullOrEmpty(input)) return "";
            var sb = new StringBuilder(input.Length + 32);
            var bold = false;
            var italic = false;
            var strike = false;
            var i = 0;
            while (i < input.Length)
            {
                var c = input[i];
                if (c == '\\' && i + 1 < input.Length && !char.IsLetterOrDigit(input[i + 1]))
                {
                    sb.Append(TextViewerMdEscapeChar(input[i + 1]));
                    i += 2;
                    continue;
                }
                if (c == '`')
                {
                    var end = input.IndexOf('`', i + 1);
                    if (end > i)
                    {
                        sb.Append("<color=#F6C177><b>")
                          .Append(TextViewerMdEscape(input.Substring(i + 1, end - i - 1)))
                          .Append("</b></color>");
                        i = end + 1;
                        continue;
                    }
                }
                if (c == '!' && i + 1 < input.Length && input[i + 1] == '[')
                {
                    var close = input.IndexOf(']', i + 2);
                    if (close > i + 2 && close + 1 < input.Length && input[close + 1] == '(')
                    {
                        var par = input.IndexOf(')', close + 2);
                        if (par > 0)
                        {
                            var alt = input.Substring(i + 2, close - i - 2);
                            sb.Append("<color=#9CA3AF><i>[image: ")
                              .Append(TextViewerMdInlinePlain(alt))
                              .Append("]</i></color>");
                            i = par + 1;
                            continue;
                        }
                    }
                }
                if (c == '[')
                {
                    var close = input.IndexOf(']', i + 1);
                    if (close > i && close + 1 < input.Length && input[close + 1] == '(')
                    {
                        var par = input.IndexOf(')', close + 2);
                        if (par > 0)
                        {
                            var label = input.Substring(i + 1, close - i - 1);
                            var url = input.Substring(close + 2, par - close - 2).Trim();
                            sb.Append("<color=#7CD2FF><u>")
                              .Append(TextViewerMdInline(string.IsNullOrEmpty(label) ? url : label))
                              .Append("</u></color>");
                            if (url.Length > 0 && url.Length <= 70 &&
                                !string.Equals(url, label, StringComparison.OrdinalIgnoreCase))
                            {
                                sb.Append(" <size=15><color=#8892B0>")
                                  .Append(TextViewerMdEscape(url))
                                  .Append("</color></size>");
                            }
                            i = par + 1;
                            continue;
                        }
                    }
                }
                if (c == '~' && i + 1 < input.Length && input[i + 1] == '~')
                {
                    sb.Append(strike ? "</s>" : "<s>");
                    strike = !strike;
                    i += 2;
                    continue;
                }
                if (c == '*' || c == '_')
                {
                    var doubleMark = i + 1 < input.Length && input[i + 1] == c;
                    if (c == '_')
                    {
                        var prevWord = i > 0 && char.IsLetterOrDigit(input[i - 1]);
                        var nextWord = i + 1 < input.Length && char.IsLetterOrDigit(input[i + 1]);
                        var nextWord2 = i + 2 < input.Length && char.IsLetterOrDigit(input[i + 2]);
                        if (prevWord || (!doubleMark && nextWord) || (doubleMark && nextWord2))
                        {
                            sb.Append(c);
                            i++;
                            continue;
                        }
                    }
                    if (doubleMark)
                    {
                        sb.Append(bold ? "</b>" : "<b>");
                        bold = !bold;
                        i += 2;
                        continue;
                    }
                    sb.Append(italic ? "</i>" : "<i>");
                    italic = !italic;
                    i++;
                    continue;
                }
                sb.Append(TextViewerMdEscapeChar(c));
                i++;
            }
            if (italic) sb.Append("</i>");
            if (bold) sb.Append("</b>");
            if (strike) sb.Append("</s>");
            return sb.ToString();
        }

        private static List<string> TextViewerMdSplitRow(string line)
        {
            var cells = new List<string>();
            var s = (line ?? "").Trim();
            if (s.StartsWith("|", StringComparison.Ordinal)) s = s.Substring(1);
            if (s.EndsWith("|", StringComparison.Ordinal) && s.Length > 0) s = s.Substring(0, s.Length - 1);
            var current = new StringBuilder();
            var escaped = false;
            for (var i = 0; i < s.Length; i++)
            {
                var c = s[i];
                if (escaped)
                {
                    current.Append(c);
                    escaped = false;
                }
                else if (c == '\\')
                {
                    escaped = true;
                }
                else if (c == '|')
                {
                    cells.Add(current.ToString().Trim());
                    current.Length = 0;
                }
                else
                {
                    current.Append(c);
                }
            }
            cells.Add(current.ToString().Trim());
            return cells;
        }

        private static bool TextViewerMdIsTableSeparator(string line)
        {
            if (string.IsNullOrEmpty(line) || line.IndexOf('|') < 0) return false;
            var cells = TextViewerMdSplitRow(line);
            if (cells.Count == 0) return false;
            for (var i = 0; i < cells.Count; i++)
            {
                var cell = cells[i].Trim();
                if (cell.Length == 0) return false;
                if (cell[0] == ':') cell = cell.Substring(1);
                if (cell.Length > 0 && cell[cell.Length - 1] == ':') cell = cell.Substring(0, cell.Length - 1);
                if (cell.Length < 3) return false;
                for (var k = 0; k < cell.Length; k++)
                    if (cell[k] != '-') return false;
            }
            return true;
        }

        private static int TextViewerMdWidth(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return 0;
            var width = 0;
            for (var i = 0; i < raw.Length; i++)
            {
                var c = raw[i];
                if (c == '*' || c == '_' || c == '`' || c == '~' || c == '\\') continue;
                if (c == '[' || c == ']' || c == '(' || c == ')') continue;
                var wide = c >= 0x1100 && (c <= 0x115F ||
                           (c >= 0x2E80 && c <= 0xA4CF) ||
                           (c >= 0xAC00 && c <= 0xD7A3) ||
                           (c >= 0xF900 && c <= 0xFAFF) ||
                           (c >= 0xFE30 && c <= 0xFE4F) ||
                           (c >= 0xFF00 && c <= 0xFF60) ||
                           (c >= 0xFFE0 && c <= 0xFFE6));
                width += wide ? 2 : 1;
            }
            return width;
        }

        private static bool TextViewerMdIsRule(string trimmed)
        {
            if (string.IsNullOrEmpty(trimmed) || trimmed.Length < 3) return false;
            var markers = 0;
            for (var i = 0; i < trimmed.Length; i++)
            {
                var c = trimmed[i];
                if (c == '-' || c == '*' || c == '_') markers++;
                else if (c != ' ' && c != '\t') return false;
            }
            return markers >= 3;
        }

        private static string TextViewerMarkdownToTmp(string markdown)
        {
            var normalized = (markdown ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            var lines = normalized.Split('\n');
            var sb = new StringBuilder(normalized.Length * 2 + 128);
            var codeOpen = false;
            var codeBuffer = new List<string>();
            var lastWasBlank = false;

            Action flushCode = () =>
            {
                if (codeBuffer.Count == 0) return;
                sb.Append("<size=17><color=#F6C177>");
                for (var k = 0; k < codeBuffer.Count; k++)
                {
                    if (k > 0) sb.Append('\n');
                    var codeLine = codeBuffer[k].Replace("\t", "    ");
                    sb.Append(TextViewerMdEscape(codeLine).Replace(" ", "\u00A0"));
                }
                sb.Append("</color></size>\n");
                codeBuffer.Clear();
                lastWasBlank = false;
            };

            for (var i = 0; i < lines.Length; i++)
            {
                var raw = lines[i].TrimEnd();
                var trimmed = raw.Trim();

                if (trimmed.StartsWith("```", StringComparison.Ordinal) ||
                    trimmed.StartsWith("~~~", StringComparison.Ordinal))
                {
                    if (codeOpen)
                    {
                        flushCode();
                        codeOpen = false;
                    }
                    else
                    {
                        codeOpen = true;
                        codeBuffer.Clear();
                    }
                    continue;
                }

                if (codeOpen)
                {
                    codeBuffer.Add(raw);
                    continue;
                }

                if (trimmed.Length == 0)
                {
                    if (!lastWasBlank)
                    {
                        sb.Append('\n');
                        lastWasBlank = true;
                    }
                    continue;
                }

                // Pipe table: header row followed by a |---|:---:| separator row.
                if (trimmed.IndexOf('|') >= 0 && i + 1 < lines.Length &&
                    TextViewerMdIsTableSeparator(lines[i + 1]))
                {
                    var header = TextViewerMdSplitRow(raw);
                    var columns = header.Count;
                    var widths = new int[columns];
                    for (var c = 0; c < columns; c++)
                        widths[c] = Mathf.Clamp(TextViewerMdWidth(header[c]), 1, 26);

                    var rows = new List<List<string>>();
                    var j = i + 2;
                    while (j < lines.Length)
                    {
                        var rowLine = lines[j].Trim();
                        if (rowLine.Length == 0 || rowLine.IndexOf('|') < 0) break;
                        if (rowLine.StartsWith("#", StringComparison.Ordinal)) break;
                        var cells = TextViewerMdSplitRow(rowLine);
                        rows.Add(cells);
                        for (var c = 0; c < columns && c < cells.Count; c++)
                            widths[c] = Mathf.Clamp(Math.Max(widths[c], TextViewerMdWidth(cells[c])), 1, 26);
                        j++;
                    }

                    Func<List<string>, bool, string> tableRow = (cells, isHeader) =>
                    {
                        var lineSb = new StringBuilder();
                        lineSb.Append("<size=18>");
                        if (isHeader) lineSb.Append("<color=#7CD2FF><b>");
                        for (var c = 0; c < columns; c++)
                        {
                            var cell = c < cells.Count ? cells[c] : "";
                            var pad = Math.Max(0, widths[c] - TextViewerMdWidth(cell));
                            lineSb.Append("│ ")
                                  .Append(TextViewerMdInline(cell))
                                  .Append('\u00A0', pad)
                                  .Append(' ');
                        }
                        if (isHeader) lineSb.Append("</b></color>");
                        lineSb.Append("│</size>");
                        return lineSb.ToString();
                    };

                    sb.Append(tableRow(header, true)).Append('\n');
                    var rule = new StringBuilder("<size=18><color=#4B5563>");
                    for (var c = 0; c < columns; c++)
                    {
                        rule.Append(c == 0 ? "├" : "┼");
                        rule.Append('─', widths[c] + 2);
                    }
                    rule.Append("┤</color></size>");
                    sb.Append(rule).Append('\n');
                    for (var r = 0; r < rows.Count; r++)
                        sb.Append(tableRow(rows[r], false)).Append('\n');

                    lastWasBlank = false;
                    i = j - 1;
                    continue;
                }

                // ATX heading (# .. ######)
                if (trimmed.StartsWith("#", StringComparison.Ordinal))
                {
                    var level = 0;
                    while (level < trimmed.Length && level < 6 && trimmed[level] == '#') level++;
                    if (level > 0 && (level == trimmed.Length || trimmed[level] == ' ' || trimmed[level] == '\t'))
                    {
                        var text = trimmed.Substring(level).Trim().TrimEnd('#').TrimEnd();
                        int size;
                        string color;
                        switch (level)
                        {
                            case 1: size = 34; color = "#7CD2FF"; break;
                            case 2: size = 30; color = "#9E59FF"; break;
                            case 3: size = 26; color = "#C4AEFF"; break;
                            case 4: size = 23; color = "#E8D5FF"; break;
                            case 5: size = 21; color = "#B8C4E0"; break;
                            default: size = 20; color = "#9CA3AF"; break;
                        }
                        sb.Append("<size=").Append(size).Append("><b><color=").Append(color).Append(">")
                          .Append(TextViewerMdInline(text))
                          .Append("</color></b></size>\n");
                        lastWasBlank = false;
                        continue;
                    }
                }

                if (TextViewerMdIsRule(trimmed))
                {
                    sb.Append("<color=#4B5563>").Append('─', 56).Append("</color>\n");
                    lastWasBlank = false;
                    continue;
                }

                // Blockquote
                if (trimmed.StartsWith(">", StringComparison.Ordinal))
                {
                    var quote = trimmed;
                    while (quote.StartsWith(">", StringComparison.Ordinal))
                        quote = quote.Substring(1).TrimStart();
                    sb.Append("<color=#9CA3AF>│ ")
                      .Append(TextViewerMdInline(quote))
                      .Append("</color>\n");
                    lastWasBlank = false;
                    continue;
                }

                // Lists: bullets, ordered numbers, task checkboxes
                var indentSpaces = 0;
                while (indentSpaces < raw.Length && raw[indentSpaces] == ' ') indentSpaces++;
                var indented = raw.Substring(indentSpaces);
                var indentText = new string('\u00A0', Mathf.Min(4, indentSpaces / 2) * 4);
                var listHandled = false;

                if (indented.Length >= 2 && (indented[0] == '-' || indented[0] == '*' || indented[0] == '+')
                    && (indented[1] == ' ' || indented[1] == '\t'))
                {
                    var content = indented.Substring(2).TrimStart();
                    if (content.StartsWith("[ ] ", StringComparison.Ordinal) ||
                        content.StartsWith("[x] ", StringComparison.OrdinalIgnoreCase))
                    {
                        var done = content[1] == 'x' || content[1] == 'X';
                        sb.Append(indentText)
                          .Append(done ? "<color=#6EE7B7>☑</color> " : "<color=#9CA3AF>☐</color> ")
                          .Append(TextViewerMdInline(content.Substring(4)))
                          .Append('\n');
                    }
                    else
                    {
                        sb.Append(indentText)
                          .Append("<color=#6EC8FF>•</color>  ")
                          .Append(TextViewerMdInline(content))
                          .Append('\n');
                    }
                    listHandled = true;
                }
                else if (indented.Length >= 3 && char.IsDigit(indented[0]))
                {
                    var p = 0;
                    while (p < indented.Length && char.IsDigit(indented[p])) p++;
                    if (p > 0 && p + 1 < indented.Length &&
                        (indented[p] == '.' || indented[p] == ')') && indented[p + 1] == ' ')
                    {
                        var marker = indented.Substring(0, p + 1);
                        var content = indented.Substring(p + 2).TrimStart();
                        sb.Append(indentText)
                          .Append("<color=#C4AEFF><b>").Append(marker).Append("</b></color> ")
                          .Append(TextViewerMdInline(content))
                          .Append('\n');
                        listHandled = true;
                    }
                }

                if (listHandled)
                {
                    lastWasBlank = false;
                    continue;
                }

                sb.Append(TextViewerMdInline(trimmed)).Append('\n');
                lastWasBlank = false;
            }

            if (codeOpen)
                flushCode();

            return sb.ToString();
        }

        private void AppendMapped(System.Text.StringBuilder sb, List<int> map, int sourceIndex, string chunk)
        {
            sb.Append(chunk);
            for (var k = 0; k < chunk.Length; k++)
                map.Add(sourceIndex);
        }

        private void AppendTextViewerMarkup(System.Text.StringBuilder sb, List<int> map,
            int sourceIndex, string markup)
        {
            AppendMapped(sb, map, sourceIndex, markup);
        }

        private void ToggleTextViewerEdit(TextViewerWindow window)
        {
            window.IsEditing = !window.IsEditing;
            window.SelectionStart = -1;
            window.SelectionEnd = -1;
            window.Selecting = false;
            UpdateTextViewerContent(window, window.OriginalText);
            UpdateTextViewerButtons(window);
            UpdateTextViewerStatus(window);
        }

        private void UpdateTextViewerButtons(TextViewerWindow window)
        {
            if (window.EditButton != null)
            {
                var label = window.EditButton.GetComponentInChildren<TextMeshProUGUI>();
                if (label != null)
                    label.text = window.IsEditing ? "View" : "Edit";
            }

            if (window.SaveButton != null)
                window.SaveButton.interactable = window.IsEditing && window.IsDirty;

            if (window.KeyboardButton != null)
                window.KeyboardButton.gameObject.SetActive(window.IsEditing);

            if (window.SystemKeyboardButton != null)
                window.SystemKeyboardButton.gameObject.SetActive(window.IsEditing);

            if (window.UndoButton != null)
                window.UndoButton.gameObject.SetActive(window.IsEditing);

            if (window.RedoButton != null)
                window.RedoButton.gameObject.SetActive(window.IsEditing);

            if (window.PasteButton != null)
                window.PasteButton.gameObject.SetActive(window.IsEditing);
        }

        private void UpdateTextViewerStatus(TextViewerWindow window)
        {
            if (window.Status == null)
                return;

            var mode = window.IsEditing ? "Edit" : "View";
            var dirty = window.IsDirty ? " *" : "";
            var chars = window.OriginalText != null ? window.OriginalText.Length : 0;
            window.Status.text = $"{mode}{dirty}   {chars} chars   caret {Mathf.Clamp(window.Caret, 0, chars)}";
            UpdateTextViewerCaretBar(window);
        }

        private void CopyTextViewerText(TextViewerWindow window)
        {
            if (window.OriginalText == null)
                return;

            if (window.SelectionStart >= 0 && window.SelectionEnd >= 0 &&
                window.SelectionStart != window.SelectionEnd)
            {
                var start = Mathf.Min(window.SelectionStart, window.SelectionEnd);
                var end = Mathf.Max(window.SelectionStart, window.SelectionEnd);
                var selected = window.OriginalText.Substring(start, end - start);
                ClipboardBridge.SetText(selected);
                ShowToast("Selection copied (" + (end - start) + " chars)", 2f);
            }
            else if (!string.IsNullOrEmpty(window.OriginalText))
            {
                ClipboardBridge.SetText(window.OriginalText);
                ShowToast("Text copied to clipboard", 2f);
            }
        }

        private void PasteTextViewerText(TextViewerWindow window)
        {
            if (!window.IsEditing)
                return;

            var clipboard = ClipboardBridge.GetText();
            if (string.IsNullOrEmpty(clipboard))
            {
                ShowToast("Clipboard is empty", 2f);
                return;
            }

            // Insert at the beam caret; without a hit test it appends.
            var text = window.OriginalText ?? "";
            var caret = Mathf.Clamp(window.Caret, 0, text.Length);
            PushTextViewerUndo(window);
            window.OriginalText = text.Insert(caret, clipboard);
            window.Caret = caret + clipboard.Length;
            window.IsDirty = true;
            UpdateTextViewerContent(window, window.OriginalText);
            UpdateTextViewerButtons(window);
            UpdateTextViewerStatus(window);
            ShowToast("Text pasted", 2f);
        }

        /// <summary>Snapshots the text before a mutation for the Undo button.</summary>
        private void PushTextViewerUndo(TextViewerWindow window)
        {
            if (window.OriginalText == null)
                return;

            window.Undo.Add((window.OriginalText, window.Caret));
            if (window.Undo.Count > TextViewerUndoMax)
                window.Undo.RemoveAt(0);

            // A fresh edit invalidates the redo branch, as in Notepad.
            window.Redo.Clear();
        }

        private void RestoreTextViewerSnapshot(TextViewerWindow window, (string text, int caret) snapshot)
        {
            window.OriginalText = snapshot.text ?? "";
            window.Caret = Mathf.Clamp(snapshot.caret, 0, window.OriginalText.Length);
            window.SelectionStart = -1;
            window.SelectionEnd = -1;
            window.Selecting = false;
            window.IsDirty = true;
            UpdateTextViewerContent(window, window.OriginalText);
            UpdateTextViewerButtons(window);
            UpdateTextViewerStatus(window);
        }

        private void UndoTextViewer(TextViewerWindow window)
        {
            if (window.Undo.Count == 0)
            {
                ShowToast("Nothing to undo", 1.5f);
                return;
            }

            var last = window.Undo[window.Undo.Count - 1];
            window.Undo.RemoveAt(window.Undo.Count - 1);

            // Remember the current state so Redo can bring it back.
            window.Redo.Add((window.OriginalText ?? "", window.Caret));
            if (window.Redo.Count > TextViewerUndoMax)
                window.Redo.RemoveAt(0);

            RestoreTextViewerSnapshot(window, last);
        }

        private void RedoTextViewer(TextViewerWindow window)
        {
            if (window.Redo.Count == 0)
            {
                ShowToast("Nothing to redo", 1.5f);
                return;
            }

            var next = window.Redo[window.Redo.Count - 1];
            window.Redo.RemoveAt(window.Redo.Count - 1);

            // Put the current state back on the Undo stack, but keep the
            // remaining redo branch intact.
            window.Undo.Add((window.OriginalText ?? "", window.Caret));
            if (window.Undo.Count > TextViewerUndoMax)
                window.Undo.RemoveAt(0);

            RestoreTextViewerSnapshot(window, next);
        }

        private void ShowTextViewerKeyboard(TextViewerWindow window, bool? useSystemKeyboard = null)
        {
            if (!window.IsEditing)
                return;

            // Read the latest native text before capturing the initial state,
            // so switching keyboards cannot lose the last typed characters.
            if (_systemKeyboard != null && _keyboardTextViewer == window)
                SyncSystemKeyboardFromNative(_systemKeyboard);

            var generation = window.Generation;
            var initialText = window.OriginalText ?? "";
            var initialCaret = Mathf.Clamp(window.Caret, 0, initialText.Length);
            var initialDirty = window.IsDirty;
            var initialUndoCount = window.Undo.Count;
            // Typing clears the redo branch; a cancelled session must bring it back.
            var initialRedo = new List<(string text, int caret)>(window.Redo);
            var undoPushed = false;

            window.Caret = initialCaret;
            window.SelectionStart = -1;
            window.SelectionEnd = -1;
            window.Selecting = false;

            Action<string> applyLive = newText =>
            {
                if (!window.IsOpen || window.Generation != generation)
                    return;

                newText = newText ?? "";
                var caret = Mathf.Clamp(_keyboardCaret, 0, newText.Length);
                var selectionStart = _keyboardSelectionStart;
                var selectionEnd = _keyboardSelectionEnd;
                if (selectionStart < 0 || selectionEnd < 0)
                {
                    selectionStart = caret;
                    selectionEnd = caret;
                }
                selectionStart = Mathf.Clamp(selectionStart, 0, newText.Length);
                selectionEnd = Mathf.Clamp(selectionEnd, 0, newText.Length);
                caret = Mathf.Clamp(selectionEnd, 0, newText.Length);

                if (newText != (window.OriginalText ?? ""))
                {
                    if (!undoPushed)
                    {
                        PushTextViewerUndo(window);
                        undoPushed = true;
                    }

                    window.OriginalText = newText;
                    window.IsDirty = newText != initialText ? true : initialDirty;
                }

                window.Caret = caret;
                window.SelectionStart = selectionStart;
                window.SelectionEnd = selectionEnd;
                window.Selecting = false;
                // Typing redraws on a short trailing delay so fast key repeats
                // do not rebuild the whole system layout on every event.
                UpdateTextViewerContent(window, newText, true);
                UpdateTextViewerButtons(window);
                UpdateTextViewerStatus(window);
            };

            Action<string> accept = newText =>
            {
                newText = newText ?? "";
                if (!window.IsOpen || window.Generation != generation)
                    return;

                applyLive(newText);
                window.IsDirty = newText != initialText ? true : initialDirty;
                UpdateTextViewerButtons(window);
                UpdateTextViewerStatus(window);
            };

            // Closing our keyboard (its X button) must KEEP what was typed.
            // Every keystroke is already applied live to window.OriginalText,
            // so the close callback only refreshes the window chrome and never
            // restores the text captured before the keyboard was opened.
            Action cancel = () =>
            {
                if (!window.IsOpen || window.Generation != generation)
                    return;

                window.SelectionStart = -1;
                window.SelectionEnd = -1;
                window.Selecting = false;
                UpdateTextViewerButtons(window);
                UpdateTextViewerStatus(window);
            };

            ShowKeyboard("Edit text", initialText, accept, window,
                onLive: applyLive, onCancel: cancel, initialCaret: initialCaret,
                systemKeyboard: useSystemKeyboard);
        }

        private void SaveTextViewerText(TextViewerWindow window, bool closeAfterSave = false, bool auto = false)
        {
            if (!window.IsDirty || string.IsNullOrEmpty(window.FilePath))
                return;

            try
            {
                // Windows line endings: the buffer is LF-normalised,
                // the file on disk always gets CRLF so Notepad and
                // other Windows tools show real line breaks.
                var toWrite = window.OriginalText.Replace("\r\n", "\n").Replace("\r", "\n");
                toWrite = toWrite.Replace("\n", "\r\n");
                File.WriteAllText(window.FilePath, toWrite, new UTF8Encoding(false));
                window.IsDirty = false;
                window.AutoSaveTimer = 0f;
                UpdateTextViewerButtons(window);
                UpdateTextViewerStatus(window);
                if (auto)
                    Debug.Log("[KuruPlayer] text autosaved: " + Path.GetFileName(window.FilePath));
                else
                    ShowToast("File saved", 2f);

                // A remote file's local copy: push the saved text back to the
                // server. The local write already succeeded, so nothing is
                // lost when the upload fails - the dirty flag is restored for
                // a retry with the next Save press.
                if (!string.IsNullOrEmpty(window.RemotePath))
                {
                    window.CloseAfterSave = closeAfterSave;
                    window.AutoSaveUpload = auto;
                    StartCoroutine(UploadTextViewerRemoteRoutine(window));
                }
                else
                {
                    window.AutoSaveUpload = false;
                    if (closeAfterSave)
                        CloseTextViewerWindow(window);
                }
            }
            catch (Exception ex)
            {
                ShowToast((auto ? "Autosave failed: " : "Save failed: ") + ex.Message, 3f);
                if (closeAfterSave && _exitAfterTextViewerSave)
                    _exitAfterTextViewerSave = false;
            }
        }

        private IEnumerator UploadTextViewerRemoteRoutine(TextViewerWindow window)
        {
            if (window.Uploading || string.IsNullOrEmpty(window.RemotePath))
                yield break;

            window.Uploading = true;
            var auto = window.AutoSaveUpload;
            if (!auto)
                ShowProcessing("Uploading...");
            var generation = window.Generation;
            var remotePath = window.RemotePath;
            var localPath = window.FilePath;
            var isSmb = SmbFs.IsSmb(remotePath);
            var isNfs = NfsFs.IsNfs(remotePath);
            var isSftp = SshFs.IsSftp(remotePath);

            // Resolve the Android bridge on the main thread before handing the
            // upload to a worker. JNI calls from that worker must attach first,
            // just like SMB discovery and share probing do.
            if (isSmb) SmbFs.Prepare();
            if (isNfs) NfsFs.Prepare();
            if (isSftp) SshFs.Prepare();

            var op = new RemoteOp();
            var thread = new System.Threading.Thread(() =>
            {
                var attached = false;
                try
                {
                    if (isSmb)
                    {
                        attached = AndroidJNI.AttachCurrentThread() == 0;
                        if (!attached)
                            throw new InvalidOperationException("Could not attach SMB upload thread to JVM");
                        SmbFs.UploadFromLocal(localPath, remotePath);
                    }
                    else if (isNfs)
                    {
                        attached = AndroidJNI.AttachCurrentThread() == 0;
                        if (!attached)
                            throw new InvalidOperationException("Could not attach NFS upload thread to JVM");
                        NfsFs.UploadFromLocal(localPath, remotePath);
                    }
                    else if (isSftp)
                    {
                        // SshFs.Upload attaches the worker thread to the JVM itself.
                        SshFs.TryParse(remotePath, out var sftpProfileId, out var sftpRemote);
                        var sftpUpload = SshFs.Upload(sftpProfileId, localPath, sftpRemote);
                        if (!sftpUpload.ok)
                            throw new IOException(string.IsNullOrEmpty(sftpUpload.error) ? "SFTP upload failed" : sftpUpload.error);
                    }
                    else
                    {
                        WebDavFs.UploadFromLocal(localPath, remotePath);
                    }
                }
                catch (Exception ex) { op.Error = ex; }
                finally
                {
                    if (attached)
                    {
                        try { AndroidJNI.DetachCurrentThread(); } catch { }
                    }
                    op.Done = true;
                }
            })
            { IsBackground = true, Name = "KuruTextSave" };
            thread.Start();

            while (!op.Done)
                yield return null;

            window.Uploading = false;
            if (!auto)
                HideProcessing();

            if (op.Error != null)
            {
                if (window.IsOpen && window.Generation == generation)
                {
                    window.IsDirty = true;
                    var wantedClose = window.CloseAfterSave;
                    window.CloseAfterSave = false;
                    window.AutoSaveUpload = false;
                    if (wantedClose && _exitAfterTextViewerSave)
                        _exitAfterTextViewerSave = false;
                    UpdateTextViewerButtons(window);
                    UpdateTextViewerStatus(window);
                }
                ShowToast((auto ? "Autosave upload failed: " : "Upload failed: ") +
                          ((isSmb || isNfs || isSftp) ? FirstDisplayLine(op.Error.Message) : WebDavFs.CleanError(op.Error)), 4f);
                yield break;
            }

            var closeAfterUpload = window.IsOpen && window.Generation == generation &&
                                   window.CloseAfterSave;
            window.AutoSaveUpload = false;
            if (closeAfterUpload)
                CloseTextViewerWindow(window);

            if (!auto)
                ShowToast(isSmb ? "Saved to SMB" : (isNfs ? "Saved to NFS" : (isSftp ? "Saved to SFTP" : "Saved to WebDAV")), 2.5f);
        }

        private void ScrollTextViewer(float delta)
        {
            // Scroll the document under the beam, not whichever window was
            // activated last when several editors are open.
            var stickHand = ActivePointerHand(out _);
            var window = TextViewerUnderHand(stickHand, true) ?? ActiveTextViewerWindow();
            if (window == null)
                return;

            window.Scroll += delta;
            ApplyTextViewerScroll(window);
        }

        private void ApplyTextViewerScroll(TextViewerWindow window)
        {
            if (window.Content == null)
                return;

            var maxScroll = Mathf.Max(0f, window.ContentHeight - TextViewerViewportHeight);
            window.Scroll = Mathf.Clamp(window.Scroll, 0f, maxScroll);
            window.Content.rectTransform.anchoredPosition = new Vector2(0f, window.Scroll);
            UpdateTextViewerScrollTrack(window, maxScroll);

            // The system-rendered overlay stays fixed to the viewport: a
            // scroll just moves the cached strip's UV window (no Java work,
            // no texture upload). A background repaint is queued only when
            // the viewport nears the edge of the cached strip.
            if (window.SystemTextActive)
            {
                UpdateSystemTextStripUv(window);
                if (SystemTextNeedsRender(window))
                    ScheduleTextViewerSystemRender(window, 0f, false);
            }
        }

        private TextViewerWindow TopTextViewerAtScreen(Vector2 screenPoint, bool contentOnly)
        {
            if (_camera == null)
                return null;

            TextViewerWindow best = null;
            var bestIndex = -1;

            for (var i = 0; i < _textViewerWindows.Count; i++)
            {
                var window = _textViewerWindows[i];
                if (!window.IsOpen)
                    continue;

                var rect = contentOnly && window.ViewportRect != null
                    ? window.ViewportRect
                    : window.WindowRect;
                if (rect == null ||
                    !RectTransformUtility.RectangleContainsScreenPoint(rect, screenPoint, _camera))
                    continue;

                var sibling = window.Panel.transform.GetSiblingIndex();
                if (sibling > bestIndex)
                {
                    best = window;
                    bestIndex = sibling;
                }
            }

            return best;
        }

        /// <summary>
        /// Direct hand-ray hit test for buttons inside the free text viewer
        /// windows. The world-space GraphicRaycaster mapping becomes awkward
        /// when the panel is close or seen at a steep angle, so the actual
        /// hand ray is intersected with the window plane and tested against
        /// each button's rect with the shared button ranking (strict rect
        /// containment first, then margin / angular snap, coplanar overlaps
        /// resolved by draw order).
        /// </summary>
        private Button HitTextViewerButtonByRay(Ray ray)
        {
            TextViewerWindow best = null;
            var bestSibling = -1;

            for (var i = 0; i < _textViewerWindows.Count; i++)
            {
                var window = _textViewerWindows[i];
                if (!window.IsOpen || window.WindowRect == null || window.Panel == null)
                    continue;
                var wr = window.WindowRect;
                if (!TryRayHitRect(ray, wr, out _))
                    continue;
                var sibling = window.Panel.transform.GetSiblingIndex();
                if (sibling >= bestSibling)
                {
                    bestSibling = sibling;
                    best = window;
                }
            }

            if (best == null)
                return null;

            return FindButtonByRay(ray, best.Panel.transform, 10f, 1.0f, out _, out _);
        }

        /// <summary>True when the pointer lies over any open text window.</summary>
        private bool IsPointerOverTextViewer(Vector2 screenPoint)
        {
            return TopTextViewerAtScreen(screenPoint, false) != null;
        }

        /// <summary>Topmost open text window under the hand's projected beam on the canvas plane.</summary>
        private TextViewerWindow TextViewerUnderHand(HandState hand, bool contentOnly = false)
        {
            if (!IsTextViewerOpen || _camera == null || !hand.tracked)
                return null;

            var rect = (RectTransform)transform;
            var ray = new Ray(hand.position, hand.aim);
            var plane = new Plane(rect.forward, rect.position);

            if (!plane.Raycast(ray, out var enter) || enter <= 0f)
                return null;

            var world = ray.GetPoint(enter);
            var screen = RectTransformUtility.WorldToScreenPoint(_camera, world);
            return TopTextViewerAtScreen(screen, contentOnly);
        }

        private void DragTextViewer(Vector3 handPosition)
        {
            var window = _textViewerDragWindow;
            if (window == null || window.WindowRect == null)
                return;

            var delta = handPosition - window.DragStartHand;

            // The window lives in canvas space, so a world-space hand delta
            // has to be expressed in the canvas axes (and scale) first.
            if (window.WindowRect.parent != null)
                delta = window.WindowRect.parent.InverseTransformVector(delta);

            window.WindowRect.localPosition = window.DragStartPos + delta * TextViewerDragGain;
        }

        /// <summary>True when the candidate object belongs to any open text window.</summary>
        private bool IsInsideOpenTextViewer(Transform candidate)
        {
            if (candidate == null)
                return false;

            for (var i = 0; i < _textViewerWindows.Count; i++)
            {
                var window = _textViewerWindows[i];
                if (window.IsOpen && window.Panel != null &&
                    candidate.IsChildOf(window.Panel.transform))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Beam hit test on the document text. The trigger sets the caret,
        /// holding and sweeping extends the selection. Returns true when the
        /// beam is on the text so the click is not forwarded to rows behind
        /// the window. Disabled while rendered Markdown is shown.
        /// </summary>
        private bool UpdateTextViewerTextPointer(bool triggerPressed, List<RaycastResult> results)
        {
            if (_camera == null || _pointer == null)
                return false;

            var active = _textViewerActive != null && _textViewerActive.IsOpen ? _textViewerActive : null;

            // A selection sweep keeps tracking the window it started in even
            // if the beam leaves its viewport (including over another window).
            if (active != null && active.Selecting && _triggerHeld)
            {
                if (active.Content == null || active.ViewportRect == null ||
                    IsTextViewerMarkdownView(active) || active.OriginalText == null)
                    return false;

                if (!RectTransformUtility.RectangleContainsScreenPoint(
                        active.ViewportRect, _pointer.position, _camera))
                {
                    var textLen = active.OriginalText.Length;
                    var boundary = SweepBoundaryOutside(active, active.ViewportRect, textLen);
                    if (boundary.HasValue && boundary.Value != active.SelectionEnd)
                    {
                        active.SelectionEnd = boundary.Value;
                        active.Caret = boundary.Value;
                        RebuildTextViewerDisplay(active);
                        UpdateTextViewerStatus(active);
                    }
                    return true;
                }

                // The keyboard and any other panel above the window own the
                // click; only the document itself may swallow it.
                if (!TextViewerHitBelongsTo(active, results))
                    return false;

                return UpdateTextViewerTextPointerInWindow(active, triggerPressed);
            }

            if (active != null && active.Selecting && !_triggerHeld)
                active.Selecting = false;

            var target = TopTextViewerAtScreen(_pointer.position, true);
            if (target == null)
                return false;

            if (target.Content == null || IsTextViewerMarkdownView(target) || target.OriginalText == null)
                return false;

            if (!TextViewerHitBelongsTo(target, results))
                return false;

            return UpdateTextViewerTextPointerInWindow(target, triggerPressed);
        }

        /// <summary>
        /// True when the nearest UI element under the beam belongs to this
        /// window. When the on-screen keyboard (or another panel raised above
        /// the document) covers the text, it is the nearest element and the
        /// key press must reach it instead of being swallowed as a caret hit.
        /// </summary>
        private static bool TextViewerHitBelongsTo(TextViewerWindow window, List<RaycastResult> results)
        {
            if (window == null || results == null)
                return false;

            for (var i = 0; i < results.Count; i++)
            {
                var go = results[i].gameObject;
                if (go == null)
                    continue;

                return go.transform.IsChildOf(window.Panel.transform);
            }

            return false;
        }

        private bool UpdateTextViewerTextPointerInWindow(TextViewerWindow window, bool triggerPressed)
        {
            var insertIndex = TextViewerInsertIndexAtBeam(window);
            if (insertIndex < 0)
                return true;   // on the viewport, just not on a glyph: swallow

            if (triggerPressed)
            {
                var keyboardOpen = (_keyboardPanel != null && _keyboardPanel.activeSelf) || _systemKeyboard != null;
                var keyboardSystemMode = _keyboardSystemMode;
                ActivateTextViewerWindow(window);
                window.Caret = insertIndex;

                // Keep the keyboard caret synchronized when the document is
                // clicked in the window that already owns the keyboard. In
                // particular, do not commit/close a system keyboard on LostFocus.
                if (window.IsEditing && _keyboardTextViewer == window)
                {
                    _keyboardCaret = Mathf.Clamp(insertIndex, 0, _keyboardBuffer.Length);
                    _keyboardSelectionStart = _keyboardCaret;
                    _keyboardSelectionEnd = _keyboardCaret;
                    _systemKeyboardCaretDirty = true;
                    UpdateKbdDisplay();
                    if (_keyboardSystemMode && _systemKeyboard != null)
                    {
                        SetSystemKeyboardSelectionFromBuffer(_systemKeyboard);
                        RefocusSystemKeyboard();
                    }
                }

                window.SelectionStart = insertIndex;
                window.SelectionEnd = insertIndex;
                window.Selecting = true;

                // A document click only positions the caret. If a keyboard is
                // already open on another window, move it here in the same mode;
                // otherwise use the two explicit keyboard buttons to open one.
                if (window.IsEditing && keyboardOpen && _keyboardTextViewer != window)
                    ShowTextViewerKeyboard(window, keyboardSystemMode);
            }
            else if (window.Selecting && _triggerHeld)
            {
                if (insertIndex != window.SelectionEnd)
                {
                    window.SelectionEnd = insertIndex;
                    window.Caret = insertIndex;
                    RebuildTextViewerDisplay(window);
                }
            }
            else if (window.Selecting && !_triggerHeld)
            {
                window.Selecting = false;
                if (window.IsEditing && _keyboardTextViewer == window)
                {
                    _keyboardCaret = Mathf.Clamp(window.Caret, 0, _keyboardBuffer.Length);
                    if (window.SelectionStart >= 0 && window.SelectionEnd >= 0)
                    {
                        _keyboardSelectionStart = window.SelectionStart;
                        _keyboardSelectionEnd = window.SelectionEnd;
                    }
                    else
                    {
                        _keyboardSelectionStart = _keyboardCaret;
                        _keyboardSelectionEnd = _keyboardCaret;
                    }
                    _systemKeyboardCaretDirty = true;
                    UpdateKbdDisplay();
                    if (_keyboardSystemMode && _systemKeyboard != null)
                    {
                        SetSystemKeyboardSelectionFromBuffer(_systemKeyboard);
                        RefocusSystemKeyboard();
                    }
                }
            }

            UpdateTextViewerStatus(window);
            return true;
        }

        private int? SweepBoundaryOutside(TextViewerWindow window, RectTransform contentRect, int textLen)
        {
            var corners = new Vector3[4];
            contentRect.GetWorldCorners(corners);
            var bl = RectTransformUtility.WorldToScreenPoint(_camera, corners[0]);
            var tr = RectTransformUtility.WorldToScreenPoint(_camera, corners[2]);

            if (_pointer.position.y > tr.y)
                return 0;            // above the document: back to the top
            if (_pointer.position.y < bl.y)
                return textLen;      // below: to the very end

            return window.SelectionEnd;   // horizontal overshoot: keep
        }

        /// <summary>
        /// Insert boundary under the beam: TMP gives the character entry (its
        /// index points into the displayed rich string), the display map
        /// converts that into an OriginalText index, and the right half of
        /// the glyph means the boundary after it — so the last character is
        /// selectable and the caret can reach the end.
        /// </summary>
        private int TextViewerInsertIndexAtBeam(TextViewerWindow window)
        {
            if (window.SystemTextActive)
            {
                if (window.OriginalText == null || window.ViewportRect == null ||
                    _camera == null || _pointer == null)
                    return -1;
                if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                        window.ViewportRect, _pointer.position, _camera, out var local))
                    return -1;

                var viewRect = window.ViewportRect.rect;
                var width = Mathf.Max(1f, viewRect.width);
                var height = Mathf.Max(1f, viewRect.height);
                var xUnits = (local.x - viewRect.xMin) / width * TextViewerViewportWidth;
                var yUnits = (viewRect.yMax - local.y) / height * TextViewerViewportHeight;
                var hit = TextViewerSystemText.HitTest(window.SystemTextId,
                    xUnits * SystemTextScale, (window.Scroll + yUnits) * SystemTextScale);
                if (hit < 0)
                    return -1;
                return Mathf.Clamp(hit, 0, window.OriginalText.Length);
            }

            var info = window.Content.textInfo;
            if (info == null || info.characterCount == 0 || window.DisplayMap == null)
                return -1;

            var charEntry = TMP_TextUtilities.FindNearestCharacter(
                window.Content, _pointer.position, _camera, true);
            if (charEntry < 0 || charEntry >= info.characterCount)
                return -1;

            var cInfo = info.characterInfo[charEntry];
            var richIndex = cInfo.index;
            if (richIndex < 0)
                return -1;
            if (richIndex >= window.DisplayMap.Length)
                richIndex = window.DisplayMap.Length - 1;

            var originalIndex = window.DisplayMap[richIndex];

            var rect = window.Content.rectTransform;
            var center = rect.TransformPoint((cInfo.bottomLeft + cInfo.topRight) * 0.5f);
            var centerScreen = RectTransformUtility.WorldToScreenPoint(_camera, center);
            if (_pointer.position.x > centerScreen.x)
                originalIndex += Mathf.Max(1, cInfo.stringLength);

            return Mathf.Clamp(originalIndex, 0, window.OriginalText.Length);
        }

        // -------------------------------------------------------- caret visual
        /// <summary>Moves the caret bar to the insertion point, or hides it.</summary>
        private void UpdateTextViewerCaretBar(TextViewerWindow window)
        {
            if (window.CaretBar == null)
                return;

            if (window.SystemTextActive)
            {
                // The system renderer paints the caret/selection into its
                // strip; keep the TMP bar hidden and refresh the strip.
                if (window.CaretBar.gameObject.activeSelf)
                    window.CaretBar.gameObject.SetActive(false);
                ScheduleTextViewerSystemRender(window, 0.012f, false);
                return;
            }

            var selectionActive = window.SelectionStart >= 0 &&
                                  window.SelectionEnd >= 0 &&
                                  window.SelectionStart != window.SelectionEnd;
            var show = !IsTextViewerMarkdownView(window) && window.OriginalText != null &&
                       (window.IsEditing || selectionActive);

            var info = show ? window.Content.textInfo : null;
            if (info == null || info.characterCount == 0)
            {
                if (window.CaretBar.gameObject.activeSelf)
                    window.CaretBar.gameObject.SetActive(false);
                return;
            }

            // Lean on the glyph before the caret (or the first one at pos 0).
            var textLen = window.OriginalText.Length;
            var caret = Mathf.Clamp(window.Caret, 0, textLen);
            var anchorOriginal = caret > 0 ? caret - 1 : caret;
            var entry = CharacterEntryOfOriginal(window, anchorOriginal);
            if (entry < 0)
            {
                if (window.CaretBar.gameObject.activeSelf)
                    window.CaretBar.gameObject.SetActive(false);
                return;
            }

            var cInfo = info.characterInfo[entry];
            var x = caret > 0 ? cInfo.xAdvance : cInfo.origin;
            var y = (cInfo.ascender + cInfo.descender) * 0.5f;
            var height = Mathf.Max(8f, cInfo.ascender - cInfo.descender);

            window.CaretBar.gameObject.SetActive(true);
            window.CaretBar.sizeDelta = new Vector2(3f, height);
            window.CaretBar.localPosition = new Vector3(x, y, 0f);
        }

        /// <summary>First characterInfo entry rendering the given original index.</summary>
        private int CharacterEntryOfOriginal(TextViewerWindow window, int originalIndex)
        {
            var richIndex = RichIndexOfOriginal(window, originalIndex);
            if (richIndex < 0)
                return -1;

            var info = window.Content.textInfo;
            var lo = 0;
            var hi = info.characterCount - 1;
            while (lo <= hi)
            {
                var mid = (lo + hi) / 2;
                if (info.characterInfo[mid].index < richIndex)
                    lo = mid + 1;
                else
                    hi = mid - 1;
            }

            return lo < info.characterCount ? lo : -1;
        }

        /// <summary>First displayed-string index mapping to the original index.</summary>
        private int RichIndexOfOriginal(TextViewerWindow window, int originalIndex)
        {
            var map = window.DisplayMap;
            if (map == null || originalIndex < 0)
                return -1;

            var lo = 0;
            var hi = map.Length - 1;
            while (lo <= hi)
            {
                var mid = (lo + hi) / 2;
                if (map[mid] < originalIndex)
                    lo = mid + 1;
                else
                    hi = mid - 1;
            }

            return lo < map.Length ? lo : -1;
        }
    }
}
