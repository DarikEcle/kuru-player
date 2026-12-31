using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KuruPlayer
{
    public sealed partial class AppUI
    {
        private GameObject _visualizerPanel;
        private TextMeshProUGUI _visualizerButtonLabel;
        private TextMeshProUGUI _visualizerInfo;
        private TextMeshProUGUI _visualizerReplaceLabel;
        private TextMeshProUGUI _visualizerHueAutoLabel;
        private readonly List<(AudioVisualMode mode, TextMeshProUGUI label)> _visualizerModeLabels =
            new List<(AudioVisualMode, TextMeshProUGUI)>();
        private readonly List<(AudioVisualShape shape, TextMeshProUGUI label)> _visualizerShapeLabels =
            new List<(AudioVisualShape, TextMeshProUGUI)>();


        /// <summary>
        /// Audio visualizer window: mode (7 Castaneda-inspired scenes plus
        /// Sound Wave, and Off),
        /// frame shape (square / circle / 180 sphere), colour scheme, music
        /// reactivity and the "In video" switch that hides the picture while
        /// sound (and the visualizer) keep playing. Opened from the Audio wing.
        /// </summary>
        private void BuildVisualizerPanel(RectTransform root)
        {
            const float w = 620f;
            const float h = 622f;

            var go = new GameObject("VisualizerPanel", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(root, false);
            var panel = (RectTransform)go.transform;
            PlaceTopLeft(panel, (CanvasWidth - w) * 0.5f, (CanvasHeight - h) * 0.5f, w, h);
            StylePanel(go, PanelFill, 18f);
            var rim = go.transform.Find("Rim") != null
                ? go.transform.Find("Rim").GetComponent<Image>()
                : null;
            if (rim != null)
                rim.color = new Color(0.25f, 0.80f, 1f, 1f);

            var title = CreateText(panel, "VisualizerTitle", "AUDIO VISUALIZER", 24,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(title.rectTransform, 20f, 14f, 360f, 34f);

            CreateButton(panel, "VisualizerClose", "Close", 490f, 14f, 110f, 30f,
                () => SetVisualizer(false), RowFill, 14f);

            CreateGradientBar(panel, "VisualizerGlow", 20f, 50f, 580f, 2f);

            var modeHeader = CreateText(panel, "VisualizerModeHeader", "MODE", 13,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(modeHeader.rectTransform, 20f, 62f, 200f, 18f);

            var modes = new[]
            {
                AudioVisualMode.Off,
                AudioVisualMode.AssemblagePoint,
                AudioVisualMode.LuminousEgg,
                AudioVisualMode.Dreaming,
                AudioVisualMode.WindOfIntent,
                AudioVisualMode.SilentKnowledge,
                AudioVisualMode.Eagle,
                AudioVisualMode.FourDirections,
                AudioVisualMode.SoundWave
            };

            for (var i = 0; i < modes.Length; i++)
            {
                var mode = modes[i];
                // 9 modes (Off + 8 scenes) fit in 3 columns x 3 rows.
                var col = i % 3;
                var row = i / 3;
                var button = CreateButton(panel, "AVMode_" + (int)mode,
                    AudioVisualNames.Name(mode), 20f + col * 196f, 84f + row * 38f, 188f, 32f,
                    () => { AppState.SetAudioVisualMode(mode); RefreshVisualizerLabels(); },
                    RowFill, 13.5f);
                _visualizerModeLabels.Add((mode, button.GetComponentInChildren<TextMeshProUGUI>()));
            }

            var shapeHeader = CreateText(panel, "VisualizerShapeHeader", "FRAME", 13,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(shapeHeader.rectTransform, 20f, 204f, 200f, 18f);

            var shapes = new[]
            {
                AudioVisualShape.Square,
                AudioVisualShape.Circle,
                AudioVisualShape.Sphere180
            };
            for (var i = 0; i < shapes.Length; i++)
            {
                var shape = shapes[i];
                var button = CreateButton(panel, "AVShape_" + (int)shape,
                    AudioVisualNames.ShapeName(shape), 20f + i * 196f, 224f, 188f, 32f,
                    () => { AppState.SetAudioVisualShape(shape); RefreshVisualizerLabels(); },
                    RowFill, 14f);
                _visualizerShapeLabels.Add((shape, button.GetComponentInChildren<TextMeshProUGUI>()));
            }

            var hueHeader = CreateText(panel, "VisualizerHueHeader", "BASE HUE", 13,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(hueHeader.rectTransform, 20f, 260f, 200f, 18f);

            // Hue fader replaces the old Warm/Cold palette switch: 0.5 is the
            // scene's original palette, the rest rotates all base colours.
            // Auto next to it lets the music drift the hue and adds a little
            // extra contrast while it plays.
            var hue = EqFader.CreateHue(panel, "Hue", 61, 278f, 20f, 436f);
            hue.Set(AppState.AudioVisualHue);
            _pictureFaders.Add(hue);

            var hueAuto = CreateButton(panel, "AVHueAutoBtn", "Hue: Auto", 466f, 280f, 114f, 42f,
                () => { AppState.ToggleAudioVisualHueAuto(); RefreshVisualizerLabels(); }, RowFill, 13.5f);
            _visualizerHueAutoLabel = hueAuto.GetComponentInChildren<TextMeshProUGUI>();

            var replace = CreateButton(panel, "AVReplaceBtn", "In video: Video", 20f, 338f, 584f, 36f,
                () => { AppState.ToggleAudioVisualReplacesVideo(); RefreshVisualizerLabels(); },
                RowFill, 15f);
            _visualizerReplaceLabel = replace.GetComponentInChildren<TextMeshProUGUI>();

            var note = CreateText(panel, "VisualizerNote",
                "Audio tracks switch the visualizer on automatically. Video keeps playing (with its sound) " +
                "unless \"In video: Visualizer\" is on.",
                12.5f, TextAlignmentOptions.TopLeft, Dim);
            note.textWrappingMode = TextWrappingModes.Normal;
            note.overflowMode = TextOverflowModes.Ellipsis;
            PlaceTopLeft(note.rectTransform, 20f, 380f, 584f, 34f);

            var react = EqFader.Create(panel, "Reaction to music", 60, 422f, 0f, 1f, 20f, 480f);
            react.Set(AppState.AudioVisualReactivity);
            _pictureFaders.Add(react);

            _visualizerInfo = CreateText(panel, "VisualizerInfo", "", 14.5f,
                TextAlignmentOptions.TopLeft, TextMain);
            _visualizerInfo.textWrappingMode = TextWrappingModes.Normal;
            _visualizerInfo.overflowMode = TextOverflowModes.Overflow;
            PlaceTopLeft(_visualizerInfo.rectTransform, 20f, 478f, 584f, 132f);

            _visualizerPanel = go;
            go.SetActive(false);
            RefreshVisualizerLabels();
        }

        private void SetVisualizer(bool open)
        {
            if (_visualizerPanel == null)
                return;

            if (open)
            {
                if (_aboutPanel != null && _aboutPanel.activeSelf)
                {
                    _aboutPanel.SetActive(false);
                    StopAboutLogoAnimation();
                }

                if (_scalePanel != null && _scalePanel.activeSelf)
                    SetRenderScalePanel(false);

                _visualizerPanel.SetActive(true);
                _visualizerPanel.transform.SetAsLastSibling();
                RefreshVisualizerLabels();
            }
            else
            {
                _visualizerPanel.SetActive(false);
            }

            RefreshVisualizerLabels();
        }

        private void RefreshVisualizerLabels()
        {
            for (var i = 0; i < _visualizerModeLabels.Count; i++)
                SetToggleState(_visualizerModeLabels[i].label,
                    AppState.AudioVisualMode == _visualizerModeLabels[i].mode);

            for (var i = 0; i < _visualizerShapeLabels.Count; i++)
                SetToggleState(_visualizerShapeLabels[i].label,
                    AppState.AudioVisualShape == _visualizerShapeLabels[i].shape);

            FindPictureFader(61)?.Set(AppState.AudioVisualHue);
            var hueAuto = AppState.AudioVisualHueAuto;
            if (_visualizerHueAutoLabel != null)
            {
                _visualizerHueAutoLabel.text = hueAuto ? "Hue: Auto" : "Hue: Fixed";
                SetToggleState(_visualizerHueAutoLabel, hueAuto);
            }

            var replaces = AppState.AudioVisualReplacesVideo;
            if (_visualizerReplaceLabel != null)
            {
                _visualizerReplaceLabel.text = replaces ? "In video: Visualizer" : "In video: Video";
                SetToggleState(_visualizerReplaceLabel, replaces);
            }

            FindPictureFader(60)?.Set(AppState.AudioVisualReactivity);

            var mode = AppState.AudioVisualMode;
            if (_visualizerInfo != null)
            {
                _visualizerInfo.text = AudioVisualNames.Hint(mode) + "\n\n" +
                                       "Frame: " + AppState.AudioVisualShapeName +
                                       "   ·   Base hue: " +
                                       Mathf.RoundToInt(AppState.AudioVisualHue * 360f) + "\u00B0" +
                                       (AppState.AudioVisualHueAuto ? " (Auto)" : " (Fixed)") +
                                       "\nProcedural and endless; reacts only while on screen.";
                _visualizerInfo.color = mode == AudioVisualMode.Off ? Dim : TextMain;
            }

            if (_visualizerButtonLabel != null)
            {
                _visualizerButtonLabel.text = "Visualizer: " + AppState.AudioVisualModeName;
                SetToggleState(_visualizerButtonLabel,
                    _visualizerPanel != null && _visualizerPanel.activeSelf);
            }
        }
    }
}
