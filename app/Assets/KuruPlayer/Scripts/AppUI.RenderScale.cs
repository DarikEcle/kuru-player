using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KuruPlayer
{
    public sealed partial class AppUI
    {
        private GameObject _scalePanel;
        private TextMeshProUGUI _scaleButtonLabel;
        private TextMeshProUGUI _scaleCurrent;
        private TextMeshProUGUI _scaleInfo;
        private TextMeshProUGUI _scaleWarning;
        private TextMeshProUGUI _scaleAutoLabel;
        private TextMeshProUGUI _scaleBoostLabel;
        private readonly List<(float value, TextMeshProUGUI label)> _scalePresetLabels =
            new List<(float, TextMeshProUGUI)>();
        private int _scaleNoticeSeq;

        /// <summary>Settings-column button that opens the render scale window.</summary>
        private void BuildRenderScaleButton(RectTransform root, float x, float y, float w, float height, float font)
        {
            var button = CreateButton(root, "ScaleBtn", "Scale: 1.50", x, y, w, height,
                () => SetRenderScalePanel(_scalePanel == null || !_scalePanel.activeSelf), RowFill, font);
            _scaleButtonLabel = button.GetComponentInChildren<TextMeshProUGUI>();
        }

        /// <summary>
        /// Render scale window: Auto toggle plus the manual presets
        /// 0.2x..4.0x, current source resolution, the extra-load breakdown and
        /// the overload guard status.
        /// </summary>
        private void BuildRenderScalePanel(RectTransform root)
        {
            const float w = 640f;
            const float h = 652f;

            var go = new GameObject("RenderScalePanel", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(root, false);
            var panel = (RectTransform)go.transform;
            PlaceTopLeft(panel, (CanvasWidth - w) * 0.5f, (CanvasHeight - h) * 0.5f, w, h);
            StylePanel(go, PanelFill, 18f);
            var rim = go.transform.Find("Rim") != null
                ? go.transform.Find("Rim").GetComponent<Image>()
                : null;
            if (rim != null)
                rim.color = new Color(1f, 0.72f, 0.25f, 1f);

            var title = CreateText(panel, "ScaleTitle", "RENDER SCALE", 24,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(title.rectTransform, 20f, 14f, 400f, 34f);

            CreateButton(panel, "ScaleClose", "Close", 510f, 14f, 110f, 30f,
                () => SetRenderScalePanel(false), RowFill, 14f);

            CreateGradientBar(panel, "ScaleGlow", 20f, 50f, 600f, 2f);

            _scaleCurrent = CreateText(panel, "ScaleCurrent", "", 17f,
                TextAlignmentOptions.Left, TextMain);
            PlaceTopLeft(_scaleCurrent.rectTransform, 20f, 62f, 600f, 26f);

            var presetHeader = CreateText(panel, "ScalePresetHeader", "PRESETS", 13f,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(presetHeader.rectTransform, 20f, 94f, 200f, 18f);

            // 4 columns x 3 rows: Auto + the 11 presets.
            const float cellW = 142f;
            const float cellH = 34f;
            const float stepX = 152f;
            const float stepY = 38f;
            const float gridX = 20f;
            const float gridY = 116f;

            var autoButton = CreateButton(panel, "ScaleAutoBtn", "Auto: OFF", gridX, gridY, cellW, cellH,
                () => { AppState.ToggleRenderScaleAuto(); RefreshRenderScaleLabels(); }, RowFill, 14f);
            _scaleAutoLabel = autoButton.GetComponentInChildren<TextMeshProUGUI>();

            for (var i = 0; i < AppState.RenderScalePresets.Length; i++)
            {
                var value = AppState.RenderScalePresets[i];
                var cell = i + 1;                    // cell 0 is Auto
                var col = cell % 4;
                var row = cell / 4;
                var label = value.ToString("0.00", CultureInfo.InvariantCulture) + "x";
                var button = CreateButton(panel, "ScalePreset_" + i, label,
                    gridX + col * stepX, gridY + row * stepY, cellW, cellH,
                    () => { AppState.SetManualRenderScale(value); RefreshRenderScaleLabels(); },
                    RowFill, 14f);
                _scalePresetLabels.Add((value, button.GetComponentInChildren<TextMeshProUGUI>()));
            }

            var boostButton = CreateButton(panel, "ScaleBoostBtn", "FFR 2x: OFF", 20f, 232f, 600f, 34f,
                () => { AppState.ToggleFoveationBoost(); RefreshRenderScaleLabels(); }, RowFill, 14f);
            _scaleBoostLabel = boostButton.GetComponentInChildren<TextMeshProUGUI>();

            _scaleInfo = CreateText(panel, "ScaleInfo", "", 13.5f,
                TextAlignmentOptions.TopLeft, TextMain);
            _scaleInfo.textWrappingMode = TextWrappingModes.Normal;
            _scaleInfo.overflowMode = TextOverflowModes.Overflow;
            PlaceTopLeft(_scaleInfo.rectTransform, 20f, 276f, 600f, 170f);

            _scaleWarning = CreateText(panel, "ScaleWarning", "", 14.5f,
                TextAlignmentOptions.Left, TextDim);
            _scaleWarning.textWrappingMode = TextWrappingModes.NoWrap;
            _scaleWarning.overflowMode = TextOverflowModes.Ellipsis;
            PlaceTopLeft(_scaleWarning.rectTransform, 20f, 448f, 600f, 24f);

            var note = CreateText(panel, "ScaleNote",
                "Auto picks the largest preset for the source resolution whose estimated load stays under 88%. " +
                "Unknown source resolution uses 1.50x. Auto is always ON when the player starts. " +
                "Load is measured from OVR Metrics app GPU time against the frame budget; if OVR Metrics is " +
                "unavailable a model estimate is used. Extra loads (3D converter, colour key, filters, curve, " +
                "ambient, visualizer) are included in the model. If measured GPU load stays at 95%+ (or FPS " +
                "stays low when GPU time is unavailable), the scale is lowered ONE preset at a time with a " +
                "warning. STALE is shown for information only and never lowers the scale. " +
                "FFR 2x is an experimental toggle: it forces 2.00x render scale with fixed foveated rendering " +
                "High (sharp centre, cheaper periphery) and pauses the load guard; switch it off to return to " +
                "Auto/manual.",
                12.5f, TextAlignmentOptions.TopLeft, Dim);
            note.textWrappingMode = TextWrappingModes.Normal;
            note.overflowMode = TextOverflowModes.Overflow;
            PlaceTopLeft(note.rectTransform, 20f, 480f, 600f, 160f);

            _scalePanel = go;
            _scaleNoticeSeq = AppState.RenderScaleNoticeSeq;
            go.SetActive(false);
            RefreshRenderScaleLabels();
        }

        private void SetRenderScalePanel(bool open)
        {
            if (_scalePanel == null)
                return;

            if (open)
            {
                if (_aboutPanel != null && _aboutPanel.activeSelf)
                    SetAbout(false);
                if (_visualizerPanel != null && _visualizerPanel.activeSelf)
                    SetVisualizer(false);
                SetResetPanel(false);

                _scalePanel.SetActive(true);
                _scalePanel.transform.SetAsLastSibling();
                RefreshRenderScaleLabels();
            }
            else
            {
                _scalePanel.SetActive(false);
            }

            RefreshRenderScaleLabels();
        }

        /// <summary>Cheap per-refresh update: settings button, open panel and overload toasts.</summary>
        private void RefreshRenderScaleStatus()
        {
            if (_scaleButtonLabel != null)
            {
                var actual = AppState.RenderScaleActual;
                var boost = AppState.FoveationBoost;
                _scaleButtonLabel.text = boost
                    ? "FFR 2x: On (" + actual.ToString("0.00", CultureInfo.InvariantCulture) + "x)"
                    : AppState.RenderScaleAuto
                        ? "Scale: Auto " + actual.ToString("0.00", CultureInfo.InvariantCulture)
                        : "Scale: " + actual.ToString("0.00", CultureInfo.InvariantCulture);
                SetToggleState(_scaleButtonLabel, boost || AppState.RenderScaleAuto);
            }

            if (_scalePanel != null && _scalePanel.activeSelf)
                RefreshRenderScaleLabels();

            var seq = AppState.RenderScaleNoticeSeq;
            if (seq != _scaleNoticeSeq)
            {
                _scaleNoticeSeq = seq;
                var notice = AppState.RenderScaleNoticeText;
                if (!string.IsNullOrEmpty(notice))
                    ShowToast(notice, 5f);
            }
        }

        private void RefreshRenderScaleLabels()
        {
            if (_scalePanel == null)
                return;

            var selected = AppState.RenderScale;
            var actual = AppState.RenderScaleActual;
            var auto = AppState.RenderScaleAuto;
            var boost = AppState.FoveationBoost;
            var inv = CultureInfo.InvariantCulture;

            if (_scaleCurrent != null)
            {
                var now = new StringBuilder(96);
                now.Append("Now: ").Append(actual.ToString("0.00", inv)).Append("x ");
                if (boost)
                    now.Append("(FFR 2x, base ").Append(selected.ToString("0.00", inv)).Append("x ")
                        .Append(auto ? "Auto" : "Manual").Append(')');
                else
                    now.Append(auto ? "(Auto)" : "(Manual)");
                if (AppState.RenderScaleOverridden)
                    now.Append("  [debug override]");
                now.Append("   Load: ").Append(Mathf.RoundToInt(AppState.LoadPercent)).Append('%');
                _scaleCurrent.text = now.ToString();
                _scaleCurrent.color = TextMain;
            }

            if (_scaleAutoLabel != null)
            {
                _scaleAutoLabel.text = auto ? "Auto: ON" : "Auto: OFF";
                SetToggleState(_scaleAutoLabel, auto);
            }

            if (_scaleBoostLabel != null)
            {
                _scaleBoostLabel.text = boost
                    ? "FFR 2x: ON  (2.00x + foveation High)"
                    : "FFR 2x: OFF  (force 2.00x + foveation High)";
                SetToggleState(_scaleBoostLabel, boost);
            }

            for (var i = 0; i < _scalePresetLabels.Count; i++)
            {
                var entry = _scalePresetLabels[i];
                SetToggleState(entry.label,
                    Mathf.Approximately(selected, entry.value) && !AppState.RenderScaleOverridden);
            }

            if (_scaleInfo != null)
            {
                var info = new StringBuilder(320);
                info.Append("Source: ").Append(AppState.SourceResolutionText).Append('\n');
                info.Append("Extra load: ").Append(AppState.ExtraLoadDescription).Append('\n');
                if (AppState.LoadIsMeasured)
                {
                    info.Append("Load: ").Append(Mathf.RoundToInt(Mathf.Clamp(AppState.LoadRawPercent, 0f, 999f)))
                        .Append("%  —  app GPU ").Append(AppState.AppGpuTimeMs.ToString("0.0", inv))
                        .Append(" ms / ").Append(AppState.FrameBudgetMs.ToString("0.0", inv))
                        .Append(" ms budget (OVR Metrics, VR GPU ")
                        .Append(AppState.DeviceGpuUtilizationPercent).Append("%)").Append('\n');
                }
                else
                {
                    info.Append("Load: ").Append(Mathf.RoundToInt(Mathf.Clamp(AppState.LoadRawPercent, 0f, 999f)))
                        .Append("%  —  estimate (OVR Metrics unavailable)").Append('\n');
                }
                info.Append("Model at ").Append(actual.ToString("0.00", inv)).Append("x: ")
                    .Append(Mathf.RoundToInt(Mathf.Clamp(AppState.ModelLoadPercent, 0f, 999f)))
                    .Append("% (heavy from 95%)\n");
                if (AppState.SourceResolutionKnown)
                {
                    info.Append("Auto for this source: ").Append(AppState.AutoRenderScale.ToString("0.00", inv))
                        .Append("x (cap ").Append(AppState.AutoSourceCap.ToString("0.00", inv))
                        .Append("x, budget 88%)");
                }
                else
                {
                    info.Append("Auto without source info: 1.50x (unknown resolution fallback)");
                }

                if (auto && selected < AppState.AutoRenderScale - 0.001f)
                {
                    info.Append("\nAuto is holding ").Append(selected.ToString("0.00", inv))
                        .Append("x after an overload warning.");
                }

                if (boost)
                {
                    info.Append("\nFFR 2x is forcing ").Append(AppState.FoveationBoostScale.ToString("0.00", inv))
                        .Append("x with fixed foveation High; the load guard is paused. Turning it off restores ")
                        .Append(selected.ToString("0.00", inv)).Append("x (").Append(auto ? "Auto" : "Manual")
                        .Append(").");
                }

                _scaleInfo.text = info.ToString();
            }

            if (_scaleWarning != null)
            {
                if (AppState.RenderScaleWarningActive)
                {
                    _scaleWarning.text = AppState.RenderScaleWarningText;
                    _scaleWarning.color = new Color(1f, 0.62f, 0.25f, 1f);
                }
                else if (boost)
                {
                    _scaleWarning.text = "FFR 2x active: 2.00x + foveation High (load guard paused; toggle off to restore).";
                    _scaleWarning.color = new Color(1f, 0.72f, 0.25f, 1f);
                }
                else
                {
                    _scaleWarning.text = "Guard ready: 95% real GPU load -> one step down (FPS fallback without OVR). STALE is informational.";
                    _scaleWarning.color = TextDim;
                }
            }
        }
    }
}
