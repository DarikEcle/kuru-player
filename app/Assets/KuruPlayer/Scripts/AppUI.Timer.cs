using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KuruPlayer
{
    public sealed partial class AppUI
    {
        // ------------------------------------------------------- sleep timer

        private const float TimerAlertSeconds = 20f;
        private const float TimerAlertLockSeconds = 3f;

        private static readonly Color TimerAccent = new Color(1f, 0.64f, 0.18f, 1f);
        private static readonly Color TimerAlertFill = new Color(0.36f, 0.18f, 0.035f, 0.98f);
        private static readonly Color TimerAlertTitle = new Color(1f, 0.80f, 0.42f, 1f);
        private static readonly Color TimerBoxFill = new Color(0.11f, 0.09f, 0.20f, 0.98f);
        private static readonly Color TimerBoxHover = new Color(0.17f, 0.14f, 0.31f, 0.98f);
        private static readonly Color TimerBoxEdit = new Color(0.44f, 0.22f, 0.04f, 0.98f);

        private GameObject _timerPanel;
        private RectTransform _timerHoursRect;
        private RectTransform _timerMinutesRect;
        private Image _timerHoursImage;
        private Image _timerMinutesImage;
        private TextMeshProUGUI _timerHoursValue;
        private TextMeshProUGUI _timerMinutesValue;
        private TextMeshProUGUI _timerHintLabel;
        private Button _timerCloseButton;
        private Button _timerOffButton;
        private TextMeshProUGUI _timerButtonLabel;

        private int _timerHoverBox = -1;
        private int _timerEditBox = -1;   // 0 = hours box, 1 = minutes box
        private float _timerDragStartY;
        private int _timerDragStartMinutes;

        private GameObject _timerAlertPanel;
        private Image _timerAlertRim;
        private TextMeshProUGUI _timerAlertTitle;
        private TextMeshProUGUI _timerAlertMessage;
        private bool _timerAlertOpen;
        private float _timerAlertTimer;
        private float _timerAlertOpenedAt;
        private int _timerAlertFrame;
        // 0 = sleep timer finished, 1 = USB overheat warning.
        private int _timerAlertKind;

        private void BuildTimerPanel(RectTransform root)
        {
            const float w = 400f;
            const float h = 246f;

            // Sits above the main interface (negative top-left y) so it never
            // covers the browser or the settings column. The canvas has no
            // mask, so children above y = 0 stay visible and raycastable.
            var panelImage = CreatePanel(root, "TimerPanel", (CanvasWidth - w) * 0.5f, -h - 14f,
                w, h, PanelFill, 20f, true);
            var panel = (RectTransform)panelImage.transform;

            var rim = panelImage.transform.Find("Rim").GetComponent<Image>();
            if (rim != null)
                rim.color = TimerAccent;

            var title = CreateText(panel, "TimerTitle", "Timer", 26,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(title.rectTransform, 24f, 16f, 190f, 36f);

            _timerOffButton = CreateButton(panel, "TimerOff", "Off", 204f, 16f, 74f, 36f,
                TurnTimerOff, RowFill, 16f);

            _timerCloseButton = CreateButton(panel, "TimerClose", "Close", 288f, 16f, 88f, 36f,
                () => SetTimerPanel(false), RowFill, 16f);

            // Two mini-windows: hours and minutes. Held trigger + moving the
            // ray up/down on either box changes its value (UpdateTimerRayDrag).
            _timerHoursRect = CreateTimerBox(panel, "TimerHours", 24f, "HOURS",
                out _timerHoursImage, out _timerHoursValue);
            _timerMinutesRect = CreateTimerBox(panel, "TimerMinutes", 208f, "MINUTES",
                out _timerMinutesImage, out _timerMinutesValue);

            _timerHintLabel = CreateText(panel, "TimerHint",
                "Hold trigger on box, drag ray up/down", 14.5f, TextAlignmentOptions.Center, Dim);
            CreateTimerHint(_timerHintLabel);

            _timerPanel = panelImage.gameObject;
            _timerPanel.SetActive(false);
        }

        private RectTransform CreateTimerBox(RectTransform panel, string name, float x, string caption,
            out Image fill, out TextMeshProUGUI value)
        {
            var box = CreateImage(panel, name, TimerBoxFill, x, 70f, 168f, 112f);
            fill = box;
            box.sprite = RoundedSprite(16);
            box.type = Image.Type.Sliced;
            box.raycastTarget = true;

            var outline = CreateImage(box.transform, "Rim",
                new Color(TimerAccent.r, TimerAccent.g, TimerAccent.b, 0.62f), -1f, -1f, 170f, 114f);
            outline.sprite = OutlineSprite(17);
            outline.type = Image.Type.Sliced;
            outline.raycastTarget = false;

            var cap = CreateText(box.transform, "Caption", caption, 13f,
                TextAlignmentOptions.Center, Dim);
            PlaceTopLeft(cap.rectTransform, 8f, 10f, 152f, 20f);

            value = CreateText(box.transform, "Value", "0", 46f,
                TextAlignmentOptions.Center, TextMain);
            PlaceTopLeft(value.rectTransform, 8f, 36f, 152f, 64f);

            return box.rectTransform;
        }

        private static void CreateTimerHint(TextMeshProUGUI hint)
        {
            hint.textWrappingMode = TextWrappingModes.NoWrap;
            hint.overflowMode = TextOverflowModes.Ellipsis;
            PlaceTopLeft(hint.rectTransform, 20f, 198f, 360f, 32f);
        }

        private void BuildTimerAlert()
        {
            const float w = 620f;
            const float h = 214f;
            const float distance = 1.0f;
            const float canvasScale = 0.00072f;

            // The notice lives on its own head-locked world-space canvas
            // parented to the camera: it stays centred in view in VR (also
            // inside 180/360 video), in front of the 3D sphere and the main
            // interface, and is shown even when the browser panel is hidden.
            // A high sorting order keeps it above every other canvas (exit
            // overlay is 90, diagnostics 70, toast 60, main UI 20).
            var canvasGo = new GameObject("TimerAlertCanvas", typeof(RectTransform), typeof(Canvas),
                typeof(GraphicRaycaster));
            var cam = _camera != null ? _camera.transform : transform;
            canvasGo.transform.SetParent(cam, false);

            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = _camera;
            canvas.sortingOrder = 120;

            var canvasRect = (RectTransform)canvasGo.transform;
            canvasRect.sizeDelta = new Vector2(w, h);
            var parentScale = cam.lossyScale.x;
            if (parentScale < 0.00001f)
                parentScale = 1f;
            canvasRect.localScale = Vector3.one * (canvasScale / parentScale);
            canvasRect.localRotation = Quaternion.identity;
            canvasRect.localPosition = new Vector3(0f, -0.03f, distance);

            var image = CreatePanel(canvasRect, "TimerAlert", 0f, 0f, w, h,
                TimerAlertFill, 22f, true);
            var panel = (RectTransform)image.transform;

            // Orange-neon frame and fill make the finished-timer notice stand
            // out from the regular dark panels. The frame blinks while open.
            var rim = image.transform.Find("Rim").GetComponent<Image>();
            if (rim != null)
                rim.color = new Color(1f, 0.58f, 0.05f, 1f);
            _timerAlertRim = rim;

            _timerAlertTitle = CreateText(panel, "TimerAlertTitle", "Timer finished", 28,
                TextAlignmentOptions.Left, TimerAlertTitle);
            PlaceTopLeft(_timerAlertTitle.rectTransform, 28f, 18f, 420f, 40f);

            CreateButton(panel, "TimerAlertClose", "Close", 480f, 18f, 112f, 40f,
                DismissTimerAlert, RowFill, 18f);

            _timerAlertMessage = CreateText(panel, "TimerAlertText",
                "Playback paused. The timer is now off.\nPress trigger or Close.",
                20f, TextAlignmentOptions.TopLeft, TextMain);
            _timerAlertMessage.textWrappingMode = TextWrappingModes.Normal;
            _timerAlertMessage.overflowMode = TextOverflowModes.Overflow;
            PlaceTopLeft(_timerAlertMessage.rectTransform, 28f, 72f, 564f, 118f);

            _timerAlertPanel = image.gameObject;
            _timerAlertPanel.SetActive(false);
        }

        private void ToggleTimerPanel()
        {
            if (_timerPanel == null)
                return;

            SetTimerPanel(!_timerPanel.activeSelf);
        }

        private void SetTimerPanel(bool open)
        {
            if (_timerPanel == null)
                return;

            if (!open)
            {
                EndTimerEdit();
                _timerHoverBox = -1;
                if (_timerPanel.activeSelf)
                    _timerPanel.SetActive(false);
                UpdateTimerBoxVisuals();
                RefreshTimerButtonState();
                return;
            }

            _timerPanel.SetActive(true);
            PlaceTimerPanelAtGaze();
            _timerHoverBox = -1;
            RaiseOverlays();
            RefreshTimerValues();
        }

        /// <summary>
        /// Centres the timer popup where the user is currently looking. The
        /// popup stays on the main canvas plane so it is flat (head-on) and
        /// the beam hits its mini-windows exactly.
        /// </summary>
        private void PlaceTimerPanelAtGaze()
        {
            if (_timerPanel == null || _camera == null)
                return;
            var root = transform as RectTransform;
            var panelRect = _timerPanel.transform as RectTransform;
            if (root == null || panelRect == null)
                return;

            var plane = new Plane(root.forward, root.position);
            var cam = _camera.transform;
            var ray = new Ray(cam.position, cam.forward);
            if (!plane.Raycast(ray, out var enter) || enter <= 0.05f)
                return;

            var local = root.InverseTransformPoint(ray.GetPoint(enter));
            var r = root.rect;
            var fromLeft = local.x - r.xMin;
            var fromTop = r.yMax - local.y;
            var w = panelRect.sizeDelta.x;
            var h = panelRect.sizeDelta.y;
            var x = Mathf.Clamp(fromLeft - w * 0.5f, 0f, Mathf.Max(0f, CanvasWidth - w));
            var y = Mathf.Clamp(fromTop - h * 0.5f, 0f, Mathf.Max(0f, CanvasHeight - h));
            panelRect.anchoredPosition = new Vector2(x, -y);
        }

        private void TurnTimerOff()
        {
            EndTimerEdit();
            SleepTimer.Cancel();
            RefreshTimerValues();
        }

        private void RefreshTimerValues()
        {
            var total = SleepTimer.SelectedMinutes;

            if (_timerHoursValue != null)
            {
                var text = (total / 60).ToString();
                if (_timerHoursValue.text != text)
                    _timerHoursValue.text = text;
            }

            if (_timerMinutesValue != null)
            {
                var text = (total % 60).ToString("00");
                if (_timerMinutesValue.text != text)
                    _timerMinutesValue.text = text;
            }

            var active = SleepTimer.Active;
            var valueColor = active ? TimerAccent : TextMain;
            if (_timerHoursValue != null && _timerHoursValue.color != valueColor)
                _timerHoursValue.color = valueColor;
            if (_timerMinutesValue != null && _timerMinutesValue.color != valueColor)
                _timerMinutesValue.color = valueColor;

            if (_timerHintLabel != null)
            {
                var hint = active
                    ? "Remaining " + SleepTimer.CountdownText
                    : "Hold trigger on box, drag ray up/down";
                var hintColor = active ? TimerAccent : Dim;
                if (_timerHintLabel.text != hint)
                    _timerHintLabel.text = hint;
                if (_timerHintLabel.color != hintColor)
                    _timerHintLabel.color = hintColor;
            }

            if (_timerOffButton != null)
            {
                var canTurnOff = active || total > 0;
                if (_timerOffButton.interactable != canTurnOff)
                    _timerOffButton.interactable = canTurnOff;
            }

            RefreshTimerButtonState();
            UpdateTimerBoxVisuals();
        }

        private void RefreshTimerButtonState()
        {
            if (_timerButtonLabel == null)
                return;

            if (_timerButtonLabel.text != "T")
                _timerButtonLabel.text = "T";

            var panelOpen = _timerPanel != null && _timerPanel.activeSelf;
            var active = SleepTimer.Active;

            var image = _timerButtonLabel.GetComponentInParent<Image>();
            if (image != null)
            {
                var fill = active ? TimerBoxEdit : (panelOpen ? ActiveFill : RowFill);
                if (image.color != fill)
                    image.color = fill;
            }

            var textColor = active || panelOpen ? Color.white : TextMain;
            if (_timerButtonLabel.color != textColor)
                _timerButtonLabel.color = textColor;
        }

        private void UpdateTimerBoxVisuals()
        {
            UpdateTimerBoxVisual(_timerHoursImage, 0);
            UpdateTimerBoxVisual(_timerMinutesImage, 1);
        }

        private void UpdateTimerBoxVisual(Image image, int box)
        {
            if (image == null)
                return;

            var color = _timerEditBox == box
                ? TimerBoxEdit
                : (_timerEditBox < 0 && _timerHoverBox == box ? TimerBoxHover : TimerBoxFill);
            if (image.color != color)
                image.color = color;
        }

        /// <summary>
        /// Pointer handling for the timer popup. Runs before scrollbars, text
        /// caret and normal buttons. Returns true when the popup owns the
        /// pointer; the Close/Off buttons are left to the normal button path.
        /// </summary>
        private bool HandleTimerPanelPointer(bool trigger, Button directButton = null)
        {
            if (_timerPanel == null || !_timerPanel.activeSelf || _hidden)
            {
                EndTimerEdit();
                if (_timerHoverBox != -1)
                {
                    _timerHoverBox = -1;
                    UpdateTimerBoxVisuals();
                }
                return false;
            }

            // While editing, the held trigger and the beam belong to the
            // timer: moving the ray up/down changes the value, and the release
            // ends the edit. Nothing behind the popup receives input meanwhile.
            if (_timerEditBox >= 0)
            {
                if (!_triggerHeld)
                {
                    EndTimerEdit();
                }
                else
                {
                    UpdateTimerRayDrag();
                    return true;
                }
            }

            if (IsOverlayOpen() || IsHelpOpen ||
                (_resumePanel != null && _resumePanel.activeSelf))
            {
                if (_timerHoverBox != -1)
                {
                    _timerHoverBox = -1;
                    UpdateTimerBoxVisuals();
                }
                return false;
            }

            var panelRect = (RectTransform)_timerPanel.transform;
            if (!PointerInRectangle(panelRect))
            {
                if (_timerHoverBox != -1)
                {
                    _timerHoverBox = -1;
                    UpdateTimerBoxVisuals();
                }
                return false;
            }

            var directTimerButton = directButton != null &&
                                    directButton.transform.IsChildOf(_timerPanel.transform);
            if (PointerOverTimerButton() || directTimerButton)
            {
                if (trigger)
                    CancelTimerFileHold();
                if (_timerHoverBox != -1)
                {
                    _timerHoverBox = -1;
                    UpdateTimerBoxVisuals();
                }
                return false;   // normal button hover/click path
            }

            var hover = PointerInRectangle(_timerHoursRect) ? 0 :
                        PointerInRectangle(_timerMinutesRect) ? 1 : -1;
            if (hover != _timerHoverBox)
            {
                _timerHoverBox = hover;
                UpdateTimerBoxVisuals();
            }

            if (trigger)
            {
                CancelTimerFileHold();
                if (hover >= 0)
                {
                    BeginTimerEdit(hover);
                    return true;
                }
            }

            // Panel fill, labels and mini-window backgrounds are opaque:
            // a click on them must never fall through to browser rows behind.
            return true;
        }

        private bool PointerOverTimerButton()
        {
            return (_timerCloseButton != null &&
                    PointerInRectangle((RectTransform)_timerCloseButton.transform)) ||
                   (_timerOffButton != null &&
                    PointerInRectangle((RectTransform)_timerOffButton.transform));
        }

        private void BeginTimerEdit(int box)
        {
            _timerEditBox = box;
            _timerHoverBox = box;
            _timerDragStartY = 0f;
            _timerDragStartMinutes = SleepTimer.SelectedMinutes;
            if (_timerPanel != null &&
                PointerToLocal((RectTransform)_timerPanel.transform, out var local))
                _timerDragStartY = local.y;
            UpdateTimerBoxVisuals();
        }

        private void EndTimerEdit()
        {
            if (_timerEditBox < 0)
                return;

            _timerEditBox = -1;
            UpdateTimerBoxVisuals();
        }

        /// <summary>
        /// While the trigger is held on a mini-window, moving the beam up or
        /// down changes the value relative to where the press started: drag up
        /// increases, drag down decreases. Minutes move 1 minute per step,
        /// hours move 1 hour per step. The result is computed from the value
        /// at press time, so dragging back to the start restores it exactly
        /// (even at the 0 / 3 h bounds).
        /// </summary>
        private void UpdateTimerRayDrag()
        {
            if (_timerEditBox < 0 || _timerPanel == null)
                return;

            if (!PointerToLocal((RectTransform)_timerPanel.transform, out var local))
                return;

            var stepPixels = _timerEditBox == 0 ? 30f : 6f;
            var steps = (int)Math.Truncate((local.y - _timerDragStartY) / (double)stepPixels);
            int target;
            if (_timerEditBox == 1)
            {
                target = Mathf.Clamp(_timerDragStartMinutes + steps, 0, SleepTimer.MaxMinutes);
            }
            else
            {
                var startHours = _timerDragStartMinutes / 60;
                var minutesPart = _timerDragStartMinutes % 60;
                var hours = Mathf.Clamp(startHours + steps, 0, SleepTimer.MaxMinutes / 60);
                target = Mathf.Min(SleepTimer.MaxMinutes, hours * 60 + minutesPart);
            }

            if (target == SleepTimer.SelectedMinutes)
                return;

            SleepTimer.SetMinutes(target);
            RefreshTimerValues();
        }

        private void CancelTimerFileHold()
        {
            _fileHoldActive = false;
            _fileHoldTarget = null;
            _fileHoldTrigger = null;
            _fileHoldTime = 0f;
            _fileHoldFired = false;
        }

        /// <summary>Counts down the sleep timer and the alert's 20 s lifetime.</summary>
        private void TickSleepTimer()
        {
            if (SleepTimer.Tick(Time.unscaledDeltaTime))
            {
                OnTimerExpired();
                return;
            }

            if (_timerAlertOpen)
            {
                UpdateTimerAlertBlink();
                // Sleep-timer notice stays until its Close button is pressed.
                // Only transient system notices (kind != 0, e.g. USB overheat)
                // still auto-dismiss.
                if (_timerAlertKind != 0)
                {
                    _timerAlertTimer -= Time.unscaledDeltaTime;
                    if (_timerAlertTimer <= 0f)
                        DismissTimerAlert();
                }
            }
        }

        /// <summary>Pulses the orange alert frame between a dim ember and bright amber.</summary>
        private void UpdateTimerAlertBlink()
        {
            if (_timerAlertRim == null)
                return;

            var pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * Mathf.PI * 2f * 1.7f);
            var dim = new Color(0.78f, 0.24f, 0.02f, 0.28f);
            var bright = new Color(1f, 0.82f, 0.30f, 1f);
            _timerAlertRim.color = Color.Lerp(dim, bright, pulse);
        }

        private void OnTimerExpired()
        {
            EndTimerEdit();
            _timerHoverBox = -1;
            if (_timerPanel != null && _timerPanel.activeSelf)
                _timerPanel.SetActive(false);

            CancelTimerFileHold();
            _seekDrag = false;
            _volumeDrag = false;
            _heightDrag = false;
            _activeFader = -1;
            _activePictureFader = -1;
            _stickVolumeActive = false;
            _stickPageLatched = false;
            _stickSeekLatched = false;

            var paused = false;
            if (_video != null && !_imageMode && _video.IsPlaying)
            {
                _video.Pause();
                paused = true;
            }

            RefreshTimerValues();
            ShowTimerAlert(paused);
        }

        private void ShowTimerAlert(bool paused)
        {
            var message = paused
                ? "Playback paused. The timer is now off.\nPress trigger or Close."
                : "Time is up. The timer is now off.\nPress trigger or Close.";
            ShowSystemAlert(0, "Timer finished", message, TimerAlertSeconds);
        }

        /// <summary>
        /// Shared orange notice window (timer finished / USB overheat). It is
        /// head-locked on its own camera canvas, so it stays visible even if
        /// the user had hidden the UI with B (the hidden state is left as is:
        /// closing the notice does not pop the browser back up).
        /// </summary>
        private void ShowSystemAlert(int kind, string title, string message, float seconds)
        {
            if (_timerAlertPanel == null)
                return;

            _timerAlertKind = kind;
            if (_timerAlertTitle != null)
                _timerAlertTitle.text = title ?? "";
            if (_timerAlertMessage != null)
                _timerAlertMessage.text = message ?? "";

            _timerAlertOpen = true;
            _timerAlertTimer = kind == 0 ? float.PositiveInfinity : Mathf.Max(1f, seconds);
            _timerAlertOpenedAt = Time.unscaledTime;
            _timerAlertFrame = Time.frameCount;
            _timerAlertPanel.SetActive(true);

            UpdateTimerAlertBlink();
            if (_hover != null)
                SetHover(null);
        }

        /// <summary>
        /// Pointer handler for the head-locked system notice (finished timer /
        /// USB overheat). While it is open nothing behind it reacts. The beam
        /// still tracks the controller so Close highlights under the beam, and
        /// a trigger press anywhere dismisses the notice: the user can never
        /// be trapped by a modal notice they cannot aim at (important in VR,
        /// where the main browser may be hidden).
        /// </summary>
        private void UpdateTimerAlertPointer(bool trigger)
        {
            if (_timerAlertPanel == null || !_timerAlertPanel.activeSelf || _camera == null)
                return;

            var hand = ActivePointerHand(out var isRightHand);
            Button hoverButton = null;

            if (hand.tracked)
            {
                if (hand.aim.sqrMagnitude > 0.000001f)
                    hand.aim = SmoothPointerAim(isRightHand, hand.aim);

                var aim = hand.aim;
                var ray = new Ray(hand.position, aim);
                var alertRect = (RectTransform)_timerAlertPanel.transform;
                var plane = new Plane(alertRect.forward, alertRect.position);

                var tip = hand.position + aim * 2f;
                if (plane.Raycast(ray, out var enter) && enter > 0.05f)
                {
                    tip = ray.GetPoint(enter);
                    if (_pointer != null)
                        _pointer.position = RectTransformUtility.WorldToScreenPoint(_camera, tip);
                }

                hoverButton = FindButtonByRay(ray, alertRect, 14f, 1.0f, out var snapPoint, out _);
                if (hoverButton != null)
                    tip = snapPoint;

                SetBeam(hand.position, tip);
            }
            else
            {
                SetBeamActive(false);
            }

            SetHover(hoverButton != null ? hoverButton.gameObject : null);

            if (trigger)
            {
                Debug.Log($"[KuruPlayer] System notice dismissed by trigger (kind={_timerAlertKind}).");
                if (_hover != null)
                    SetHover(null);
                DismissTimerAlert();
                if (_hidden)
                    SetBeamActive(false);
            }
        }

        /// <summary>
        /// Closes the orange notice. The sleep-timer notice closes from its
        /// own Close button or any trigger press / B tap (no lockout).
        /// </summary>
        private void DismissTimerAlert()
        {
            if (!_timerAlertOpen)
                return;

            var wasOpen = _timerAlertOpen;
            var kind = _timerAlertKind;
            _timerAlertOpen = false;
            _timerAlertTimer = 0f;
            _timerAlertKind = 0;
            if (_hover != null && _timerAlertPanel != null &&
                _hover.transform.IsChildOf(_timerAlertPanel.transform))
                SetHover(null);
            if (_timerAlertPanel != null && _timerAlertPanel.activeSelf)
                _timerAlertPanel.SetActive(false);

            if (kind != 0)
                return;

            SleepTimer.Cancel();
            if (wasOpen)
                RefreshTimerValues();
        }
    }
}
