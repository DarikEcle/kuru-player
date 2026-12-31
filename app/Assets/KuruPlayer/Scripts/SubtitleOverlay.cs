using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KuruPlayer
{
    /// <summary>
    /// Bottom-centre subtitle strip. A world-space canvas child of the video
    /// screen, sized from the frame mesh so the text keeps a readable angular
    /// size on any screen distance. The text itself is fed by
    /// VideoPlayerController from an embedded or sidecar subtitle track.
    /// </summary>
    public sealed class SubtitleOverlay : MonoBehaviour
    {
        private const float CanvasWidth = 960f;
        private const float CanvasHeight = 240f;
        private const float CanvasScale = 0.0013f;

        private RectTransform _rect;
        private CanvasGroup _group;
        private TextMeshProUGUI _text;
        private Image _background;
        private float _halfWidth;
        private float _frameHalfWidth;
        private float _frameWidth = 6f;
        private float _frameHeight = 3.4f;
        private float _viewDistance = 4.2f;
        private float _distance = 4.2f;
        private float _lastCurvature = -1f;
        private float _lastScale = 1f;
        private int _lastColor = -1;

        public void Build(Camera camera)
        {
            var canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = camera;
            canvas.sortingOrder = 41;

            _group = gameObject.AddComponent<CanvasGroup>();
            _group.blocksRaycasts = false;
            _group.interactable = false;

            _rect = (RectTransform)transform;
            _rect.sizeDelta = new Vector2(CanvasWidth, CanvasHeight);
            _rect.localScale = Vector3.one * CanvasScale;

            var backgroundGo = new GameObject("Background", typeof(RectTransform), typeof(Image));
            backgroundGo.transform.SetParent(transform, false);
            var backgroundRect = (RectTransform)backgroundGo.transform;
            backgroundRect.anchorMin = Vector2.zero;
            backgroundRect.anchorMax = Vector2.one;
            backgroundRect.offsetMin = Vector2.zero;
            backgroundRect.offsetMax = Vector2.zero;

            _background = backgroundGo.GetComponent<Image>();
            _background.color = new Color(0.02f, 0.025f, 0.03f, 0.42f);
            _background.raycastTarget = false;

            var textGo = new GameObject("Text", typeof(RectTransform));
            textGo.transform.SetParent(transform, false);
            var textRect = (RectTransform)textGo.transform;
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = new Vector2(26f, 12f);
            textRect.offsetMax = new Vector2(-26f, -12f);

            _text = textGo.AddComponent<TextMeshProUGUI>();
            if (TMP_Settings.defaultFontAsset != null)
                _text.font = TMP_Settings.defaultFontAsset;

            _text.fontSize = 54f;
            // Slightly open tracking keeps Cyrillic and long Latin lines
            // legible at a glance without changing the strip layout.
            _text.characterSpacing = 6f;
            _text.wordSpacing = 8f;
            _text.color = Color.white;
            _text.alignment = TextAlignmentOptions.Center;
            _text.raycastTarget = false;
            _text.textWrappingMode = TextWrappingModes.Normal;
            _text.overflowMode = TextOverflowModes.Overflow;
            _text.text = string.Empty;

            _group.alpha = 0f;
            _lastCurvature = AppState.CurvatureAmount;
            ApplyTint();
        }

        /// <summary>Called when the frame mesh is rebuilt, in metres.</summary>
        public void SetFrame(float width, float height, float viewDistance)
        {
            _frameWidth = Mathf.Max(0.2f, width);
            _frameHeight = Mathf.Max(0.2f, height);
            _viewDistance = Mathf.Max(0.1f, viewDistance);
            ApplyLayout();
        }

        private void ApplyLayout()
        {
            if (_rect == null)
                return;

            var userScale = Mathf.Clamp(AppState.SubtitleScale, AppState.SubtitleScaleMin, AppState.SubtitleScaleMax);
            _lastScale = userScale;

            // Keep the strip comfortably inside narrow (4:3) frames too, even
            // at the largest 3D scale setting.
            var available = Mathf.Max(0.4f, _frameWidth - 0.20f);
            var scale = Mathf.Min(CanvasScale * userScale, available / CanvasWidth);
            var worldHeight = CanvasHeight * scale;
            _halfWidth = CanvasWidth * scale * 0.5f;
            _frameHalfWidth = _frameWidth * 0.5f;
            _distance = Mathf.Max(0.1f, _viewDistance);

            _lastCurvature = AppState.CurvatureAmount;

            // Raised higher above the bottom edge and a little larger, so it
            // stays readable while sitting over the picture. z clears the
            // folded screen across the whole strip, not just its centre.
            _rect.localRotation = Quaternion.identity;
            _rect.localPosition = new Vector3(
                0f,
                -_frameHeight * 0.5f + worldHeight * 0.5f + 0.24f,
                CurvatureZ());
            _rect.localScale = Vector3.one * scale;
        }

        private void ApplyTint()
        {
            _lastColor = AppState.SubtitleColorIndex;
            if (_text != null)
                _text.color = AppState.SubtitleTint;
        }

        private void Update()
        {
            if (_rect == null)
                return;

            if (!Mathf.Approximately(_lastScale, AppState.SubtitleScale))
                ApplyLayout();

            if (_lastColor != AppState.SubtitleColorIndex)
                ApplyTint();

            if (Mathf.Approximately(_lastCurvature, AppState.CurvatureAmount))
                return;

            _lastCurvature = AppState.CurvatureAmount;

            var position = _rect.localPosition;
            position.z = CurvatureZ();
            _rect.localPosition = position;
        }

        private float CurvatureZ()
        {
            // The screen bends toward the viewer at the sides, so the strip
            // has to clear the surface under its far left/right ends rather
            // than only under its centre.
            return -AppState.CurvatureFold(_halfWidth, _frameHalfWidth, _distance) - 0.02f;
        }

        public void Show(string text)
        {
            if (_text == null)
                return;

            var hasText = !string.IsNullOrEmpty(text);

            if (hasText)
                _text.text = text;

            _group.alpha = hasText ? 1f : 0f;

            if (_background != null)
                _background.enabled = hasText;
        }

        public void Clear()
        {
            Show(null);
        }
    }
}
