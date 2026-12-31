using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Networking;
using UnityEngine.Rendering;
using UnityEngine.UI;
using UnityEngine.XR;

namespace KuruPlayer
{
    /// <summary>
    /// World-space control panel driven by gaze + trigger (or mouse in the
    /// editor). Deliberately dependency-free: no XR Interaction Toolkit.
    /// </summary>
    [DefaultExecutionOrder(10000)]
    public sealed partial class AppUI : MonoBehaviour
    {
        private const float CanvasWidth = 1100f;
        private const float CanvasHeight = 720f;
        private const int RowsPerPage = 9;

        private Camera _camera;
        private VideoPlayerController _video;
        private VideoScreenController _screen;
        private Transform _rigRoot;

        private CanvasGroup _group;
        // Build tag, shown in the About window (the old header label is gone).
        public const string BuildTag = "v0.1.0-beta.1";

        private TextMeshProUGUI _status;
        private TextMeshProUGUI _hint;
        private TextMeshProUGUI _ambientLabel;
        private TextMeshProUGUI _threeDLabel;
        private TextMeshProUGUI _qualityLabel;
        private TextMeshProUGUI _projectionLabel;
        private TextMeshProUGUI _playLabel;
        private Image _playIcon;
        private Image _pauseIcon;
        private TextMeshProUGUI _repeatLabel;
        private TextMeshProUGUI _autoNextLabel;
        private GameObject _reticle;

        private readonly List<GameObject> _rows = new List<GameObject>();
        private readonly List<RaycastResult> _raycastResults = new List<RaycastResult>();
        private RectTransform ContentRoot => (RectTransform)transform;

        // Direct ray hit-test assist for buttons (world-space UI can be small,
        // tilted or close; GraphicRaycaster projection alone is easy to miss).
        private Button[] _rayButtonCache;
        private Transform _rayButtonCacheRoot;
        private float _rayButtonCacheAt;
        private Vector3 _smoothedAimRight;
        private Vector3 _smoothedAimLeft;
        private bool _smoothedAimRightValid;
        private bool _smoothedAimLeftValid;

        private List<MediaItem> _items = new List<MediaItem>();
        private string _cachedLocalFolder;
        private List<MediaItem> _cachedLocalItems;
        private readonly List<GameObject> _folderRows = new List<GameObject>();
        private List<string> _folders = new List<string>();
        private string _folderPath;
        private int _folderPage;
        private TextMeshProUGUI _folderPageLabel;
        private TextMeshProUGUI _pathLabel;
        private TextMeshProUGUI _filePageLabel;
        private Button _filesAccessButton;
        private PointerEventData _pointer;
        private GameObject _hover;
        private int _page;
        private bool _stickPageLatched;

        // Draggable scrollbars (wider than the old 10 px indicators so a beam
        // can grab them comfortably). Shared by the browser lists, the modal
        // lists and the free Help / text-viewer windows.
        private const float ScrollBarWidth = 18f;
        // Folder and file columns can afford a wider bar than the modal
        // lists; the extra width makes them much easier to hit with a beam.
        private const float BrowserScrollBarWidth = 24f;
        // Invisible trigger strip around the browser bars: the beam grabs them
        // from a few pixels either side instead of only on the 24 px track.
        private const float BrowserScrollBarHitWidth = 36f;
        private const float ScrollBarMinThumb = 40f;
        private const float ScrollBarRowInset = 26f;
        private UiScrollBar _folderScrollBar;
        private UiScrollBar _fileScrollBar;
        private bool _scrollDrag;
        private RectTransform _scrollDragTrack;
        private float _scrollDragTrackHeight;
        private float _scrollDragThumbHeight;
        private float _scrollDragGrabOffset;
        private float _scrollDragLastFraction;
        private Action<float> _scrollDragApply;
        private string _lastRowPath;
        private List<MediaItem> _playlist;

        private bool _hidden;
        private bool _triggerDown;
        private float _refreshTimer;
        private float _fps = 72f;

        private HandState _right;
        private HandState _left;
        // The beam follows the controller whose button was pressed last
        // (trigger, grip, A/X, B/Y or stick click). Right is the default.
        private bool _pointerRightHand = true;
        private bool _handButtonsRightDown;
        private bool _handButtonsLeftDown;
        private LineRenderer _beam;
        private LineRenderer _beamTip;

        private bool _gripDown;
        private Vector2 _gripAim;
        private bool _stickSeekLatched;
        private bool _primaryDown;
        private bool _secondaryDown;
        private bool _axisClickDown;
        private bool _triggerHeld;
        private GameObject _beamDot;

        private RectTransform _seekRoot;
        private RectTransform _seekFill;
        private RectTransform _seekHandle;
        private Image _seekHandleImage;
        private TextMeshProUGUI _seekTime;
        private TextMeshProUGUI _edgeFadeLabel;
        private TextMeshProUGUI _edgeFadeLevelLabel;
        private TextMeshProUGUI _curveLabel;
        private TextMeshProUGUI _clockLabel;
        private TextMeshProUGUI _fpsLabel;
        private TextMeshProUGUI _headLockLabel;
        private TextMeshProUGUI _ecoLabel;
        private TextMeshProUGUI _speedLabel;
        private GameObject _audioPanel;
        private GameObject _depthPanel;
        private GameObject _picturePanel;
        private GameObject _tracksPanel;
        private GameObject _nightPanel;
        private GameObject _visualsPanel;
        private readonly Dictionary<VrVideoMode, TextMeshProUGUI> _vrModeButtons =
            new Dictionary<VrVideoMode, TextMeshProUGUI>();
        private readonly Dictionary<float, TextMeshProUGUI> _speedButtons =
            new Dictionary<float, TextMeshProUGUI>();
        private TextMeshProUGUI _nightToggleLabel;
        private TextMeshProUGUI _nightFlashLabel;
        private TextMeshProUGUI _nightFlashDepthLabel;
        private TextMeshProUGUI _nightFlashSourceLabel;
        private TextMeshProUGUI _nightStyleLabel;
        private TextMeshProUGUI _tritoneLabel;
        private readonly List<TextMeshProUGUI> _nightStyleLabels = new List<TextMeshProUGUI>();

        // Encryption window: a head-panel modal with a 4-digit keypad. Codes
        // live in VaultSession for the current app run only.
        private GameObject _vaultPanel;
        private TextMeshProUGUI _vaultTargetLabel;
        private TextMeshProUGUI _vaultDestLabel;
        private TextMeshProUGUI _vaultCodeLabel;
        private TextMeshProUGUI _vaultStatusLabel;
        private TextMeshProUGUI _vaultNote;
        private GameObject _vaultProgressGroup;
        private GameObject _vaultAccessButton;
        private RectTransform _vaultProgressFill;
        private Button _vaultOkButton;
        private Image _vaultLiveButton;
        private Image _vaultPermanentButton;
        private Image _vaultHeaderModeButton;
        private Image _vaultFullModeButton;
        private MediaItem _vaultTarget;
        private string _vaultAction = string.Empty;
        private string _vaultDigits = string.Empty;
        private string _vaultFirstCode;
        private string _vaultDecryptMode = "temp";
        private string _vaultEncryptMode = "header";
        private bool _vaultJobActive;
        private float _vaultPollTimer;
        private int _vaultCloseToken;
        /// <summary>vault file path → temp copy already decrypted this session.</summary>
        private readonly Dictionary<string, string> _vaultTempPaths =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>loopback live-stream URL → encrypted source file path.</summary>
        private readonly Dictionary<string, string> _vaultLivePaths =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private TextMeshProUGUI _cropLabel;
        private TextMeshProUGUI _cropAutoLabel;
        private TextMeshProUGUI _vrModeLabel;
        private TextMeshProUGUI _vrFisheyeLabel;
        private TextMeshProUGUI _autoConvergenceLabel;
        private TextMeshProUGUI _refresh100Label;
        private TextMeshProUGUI _refresh120Label;
        private TextMeshProUGUI _passthroughLabel;
        private TextMeshProUGUI _videoTransparencyLabel;
        private TextMeshProUGUI _transparencyModeLabel;
        private TextMeshProUGUI _packedChannelLabel;
        private TextMeshProUGUI _packedInvertLabel;
        private TextMeshProUGUI _transparencyKeyLabel;
        private Button _transparencyKeyButton;
        private Image _transparencyKeyBackground;
        private EqFader _transparencyKeyFader;
        private TextMeshProUGUI _vrAutoLabel;
        private TextMeshProUGUI _diagnosticsLabel;
        private TextMeshProUGUI _depthModeLabel;
        private TextMeshProUGUI _preferencesLabel;
        private TextMeshProUGUI _nightButtonLabel;
        private TextMeshProUGUI _audioButtonLabel;
        private TextMeshProUGUI _tracksButtonLabel;
        private GameObject _aboutPanel;
        private GameObject _resumePanel;
        private TextMeshProUGUI _resumeTitle;
        private TextMeshProUGUI _resumeName;
        private TextMeshProUGUI _resumeTime;
        private MediaItem _resumeItem;
        private double _resumeSeconds;
        private RectTransform _tracksContent;
        private TextMeshProUGUI _tracksStatus;
        private readonly List<GameObject> _trackRows = new List<GameObject>();
        private bool _panelDrag;
        private Vector3 _panelDragStartHand;
        private Vector3 _panelDragStartPos;
        private readonly List<TextMeshProUGUI> _depthLabels = new List<TextMeshProUGUI>();
        private sealed class DepthRowInfo
        {
            public GameObject go;
            public int modeMask;
        }
        private readonly List<DepthRowInfo> _depthRows = new List<DepthRowInfo>();
        private TextMeshProUGUI _debandLabel;
        private TextMeshProUGUI _handsLabel;
        private TextMeshProUGUI _depthPreviewLabel;
        private TextMeshProUGUI _presetStatus;
        private EqFader _depthCutFarFader;
        private EqFader _depthCutNearFader;
        private EqFader _depthCutNoiseFader;
        private readonly List<EqFader> _faders = new List<EqFader>();
        private readonly List<EqFader> _pictureFaders = new List<EqFader>();
        private int _activeFader = -1;
        private int _activePictureFader = -1;
        private TextMeshProUGUI _spatialLabel;
        private TextMeshProUGUI _reverbLabel;
        private RectTransform _volumeRoot;
        private RectTransform _volumeFill;
        private RectTransform _volumeHandle;
        private TextMeshProUGUI _volumeLabel;
        private bool _volumeDrag;
        private bool _stickVolumeActive;
        private int _volumePercent = -1;
        private int _heightCentimetres = int.MinValue;
        private bool _seekDrag;
        private RectTransform _heightRoot;
        private RectTransform _heightFill;
        private RectTransform _heightHandle;
        private TextMeshProUGUI _heightLabel;
        private bool _heightDrag;
        private CanvasGroup _toastGroup;
        private TextMeshProUGUI _toastText;
        private float _toastTimer;
        private bool _seekHover;
        private float _lastSeekTime;

        // Still-image viewer. Videos keep using VideoPlayerController; an
        // image is decoded once and handed straight to the screen texture.
        private bool _imageMode;
        private string _imageName;
        private string _imagePath;
        private Texture2D _imageTexture;
        private UnityWebRequest _imageRequest;
        private Coroutine _imageRoutine;

        // Launch animation: thin neon lines fly in and settle on the chrome.
        private GameObject _introLayer;
        private CanvasGroup _introGroup;

        // Brand splash: camera-facing neon wordmark with a glitch burst before
        // the panel is revealed. Lives on the UI canvas, above every other
        // layer, and is destroyed when the animation ends.
        private GameObject _splashLayer;
        private CanvasGroup _splashGroup;
        private RawImage _splashLogo;
        private Material _splashLogoMaterial;
        private bool _splashHold;
        private readonly Image[] _splashDots = new Image[3];

        private GameObject _aboutMain;
        private GameObject _aboutLicenses;
        private TextMeshProUGUI _aboutLicenseBody;
        private TextMeshProUGUI _aboutLicensePageLabel;
        private int _aboutLicensePage;
        private RawImage _aboutLogo;
        private Material _aboutLogoMaterial;
        private Coroutine _aboutLogoAnim;

        private bool _dockRequested;
        private Coroutine _dockRoutine;

        // ---- file browser: long-press context menu + clipboard + keyboard ----
        private bool _fileHoldActive;
        private GameObject _fileHoldTarget;
        private LongPressTrigger _fileHoldTrigger;
        private float _fileHoldTime;
        private bool _fileHoldFired;
        private GameObject _fileMenu;
        private GameObject _fileMenuBackdrop;
        private Button _fileMenuPaste;
        private string _fileMenuTarget = "";

        private GameObject _deleteConfirm;
        private readonly List<string> _deleteTargets = new List<string>();

        private GameObject _keyboardPanel;
        private TextMeshProUGUI _keyboardTitle;
        private string _keyboardTitleCaption = "";
        private GameObject _keyboardKeys;
        private string _keyboardBuffer = "";
        private int _keyboardCaret;
        private Action<string> _keyboardOnAccept;
        private Action<string> _keyboardOnLive;
        private Action _keyboardOnCancel;
        private string _keyboardInitialBuffer = "";
        private int _keyboardInitialCaret;
        private bool _keyboardShift;
        private int _keyboardSelectionStart = -1;
        private int _keyboardSelectionEnd = -1;
        // Grip-drag of the on-screen keyboard (it can cover fields on tall
        // panels; once moved it stays where the user put it for this run).
        private bool _keyboardDrag;
        private Vector3 _keyboardDragStartHand;
        private Vector2 _keyboardDragStartPos;
        private bool _keyboardManualPosition;

        // ---- SMB network shares ----
        private GameObject _smbPanel;
        private TextMeshProUGUI _smbStatus;
        private GameObject _smbListRoot;
        private List<SmbFs.SmbDevice> _smbDevices = new List<SmbFs.SmbDevice>();
        private volatile bool _smbDiscovering;
        private volatile bool _smbDiscovered;

        private string _smbAddress = "";
        private TextMeshProUGUI _smbAddressText;
        private TextMeshProUGUI _smbUserText;
        private TextMeshProUGUI _smbPasswordText;
        private TextMeshProUGUI _smbDomainText;

        private readonly List<string> _smbShares = new List<string>();
        private string _smbSharesServer = "";
        private volatile bool _smbProbing;
        private volatile bool _smbProbed;
        private volatile string _smbProbeServer = "";
        private List<string> _smbProbedShares = new List<string>();
        private string _smbErrorText = "";
        private bool _smbOpening;   // an SMB open + share-copy is in progress
        private static readonly Color SmbErrorColor = new Color(1f, 0.72f, 0.32f, 1f);

        // ---- full-screen "Processing..." plaque ----
        private GameObject _processingPanel;
        private TextMeshProUGUI _processingText;
        // Keeps the plaque visible while the player prepares a stream
        // (including the Android MVC/ISO probe), then hides it on ready/error.
        private bool _playbackPreparing;
        private bool _playbackProcessingShown;
        private float _playbackPrepareStartedAt;

        private bool _eyedropperArmed;   // next click picks transparency key color

        // ---- root directory chooser (Current / SMB / UPnP / USB) ----
        private GameObject _rootPanel;
        private GameObject _usbPanel;
        private GameObject _usbListRoot;

        // Set when the All files access screen is opened, so returning to the
        // app refreshes a drive that was listed before the grant.
        private static bool _usbGrantPending;
        private static float _usbGrantOpenedAt;

        // Hold-B exit: short press still toggles the panel, a one-second hold
        // arms a 3-2-1 countdown that quits only while the button stays down.
        private GameObject _exitOverlay;
        private CanvasGroup _exitGroup;
        private TextMeshProUGUI _exitCount;
        private float _secondaryHoldTime;
        private bool _exitArmed;
        private float _exitCountdown;

        public static AppUI Create(Transform parent, Camera camera, VideoPlayerController video,
            VideoScreenController screen, Transform rigRoot)
        {
            var go = new GameObject("App UI", typeof(RectTransform), typeof(Canvas), typeof(CanvasGroup),
                typeof(GraphicRaycaster));
            go.transform.SetParent(parent, false);

            var ui = go.AddComponent<AppUI>();
            ui.Build(camera, video, screen, rigRoot);
            return ui;
        }

        private void Build(Camera camera, VideoPlayerController video, VideoScreenController screen, Transform rigRoot)
        {
            _camera = camera;
            _video = video;
            _screen = screen;
            _rigRoot = rigRoot;
            _folderPath = ResolveStartFolder();

            // The browser owns the folder order; the player asks it which
            // file follows when auto-next is on.
            _video.NextPathProvider = ResolveNextPath;
            _video.ExternalSubtitleProvider = ResolveServerSubtitles;
            MediaServer.InitClientId();
            SshFs.Prepare();

            var canvas = GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = camera;
            canvas.sortingOrder = 20;

            var rect = (RectTransform)transform;
            rect.sizeDelta = new Vector2(CanvasWidth, CanvasHeight);
            rect.localScale = Vector3.one * 0.0013f;
            // Docked just under the picture: at 1.65 m the panel spans ~47 x 32 deg
            // and its top edge stops at the bottom edge of a large frame, so
            // the video itself stays unobstructed. The position is restored
            // from the last grab, so a panel moved out of the way stays there.
            rect.localPosition = AppState.HasUiPanelPosition
                ? AppState.UiPanelPosition
                : new Vector3(0f, -0.47f, 1.65f);
            // World-space canvases are readable from their -Z side. Point +Z
            // away from the eye so the front face (and the text) faces us.
            rect.rotation = Quaternion.LookRotation(rect.position - camera.transform.position, Vector3.up);

            _group = GetComponent<CanvasGroup>();

            if (EventSystem.current == null)
                new GameObject("EventSystem", typeof(EventSystem));

            _pointer = new PointerEventData(EventSystem.current);

            // World-space UI + original AngleWing. When the interface is
            // visible the XR render scale follows AppState's UI supersampling
            // rules (SetInterfaceVisible -> ApplyRuntimeQuality).
            BuildChrome(rect);
            BuildToast();
            BuildExitOverlay();
            BuildBrowser(rect);
            BuildSettings(rect);
            BuildTransport(rect);
            BuildAudioTab(rect);
            BuildDepthTab(rect);
            BuildTracksTab(rect);
            BuildPictureTab(rect);
            BuildVisualsTab(rect);
            BuildNightTab(rect);

            // Preserve existing fixed indices [0..14]; append extra key fader.
            if (_transparencyKeyFader != null)
                _pictureFaders.Add(_transparencyKeyFader);

            BuildVaultPanel(rect);
            BuildAboutPanel(rect);
            BuildResetPanel(rect);
            BuildVisualizerPanel(rect);
            BuildRenderScalePanel(rect);
            BuildResumePrompt(rect);

            // File browser extras: long-press menu, delete confirmation,
            // on-screen keyboard, SMB shares.
            BuildFileMenu(rect);
            BuildDeleteConfirm(rect);
            BuildKeyboard(rect);
            BuildVoiceLanguagePanel(rect);
            BuildVoicePickerPanel(rect);
            BuildVoiceDownloadConfirm(rect);
            BuildSmbPanel(rect);
            BuildNfsPanel(rect);
            BuildWebDavPanel(rect);
            BuildSshPanels(rect);            // SSH / SFTP manager, editor, console, trust, confirm
            BuildUrlPanel(rect);
            BuildMediaServerPanel(rect);     // Plex / Jellyfin / Emby
            BuildSubtitlePickerPanel(rect);  // manual external subtitle files
            BuildTitlePickerPanel(rect);     // Blu-ray ISO titles / episodes
            BuildRootDirectoryPanel(rect);   // Current / SMB / UPnP / USB
            BuildExternalUsbPanel(rect);
            BuildUPnPPanel(rect);
            BuildHelpPanel(rect);
            BuildTextViewerPanel(rect);
            BuildProcessingPanel(rect);   // "Processing..." plaque, topmost
            BuildTimerPanel(rect);        // sleep timer popup (T in settings row)
            BuildTimerAlert();            // head-locked orange "timer finished" notice
            BuildIntro(rect);
            BuildSplash(rect);
            BuildReticle(camera);
            BuildBeam();

            _video.StatusChanged += OnStatus;
            _video.ToastRequested += OnToastRequested;
            _video.TracksChanged += RefreshTracksPanel;
            AppState.Changed += RefreshLabels;

            RefreshLabels();
            NavigateTo(_folderPath);
            ApplyUiDebugRequest();

            // Direct world-space UI rendering (proven path): the whole canvas
            // is drawn by the main camera in stereo at XR renderScale 1.5
            // while the interface is visible. Every window — main panel, wings,
            // Help, SSH/SMB/WebDAV dialogs, 3 free text viewers, keyboard —
            // lives in the same canvas hierarchy, so Canvas sibling order and
            // the normal GraphicRaycaster handle layering and hitting. No
            // offscreen RT, no layer split, no second composite pass.
            AppState.UiOffscreenActive = false;

            // Hide every other canvas child before the first rendered frame,
            // otherwise the file browser (folder/video icons from the last
            // folder) flashes before the launch card. PlaySplashThenIntro
            // restores them only after the intro, so the browser never shows
            // up ahead of the main interface on an external launch.
            HideUiForSplash();

            // (compositor removed; see direct-rendering note above)

            // A saved drag position wins; otherwise the panel is docked in
            // front of wherever the user is actually looking a couple of
            // frames later, once the head pose is valid. Without this the
            // panel could spawn in room-space +Z while the user faced
            // elsewhere, leaving it at the edge of vision.
            if (!AppState.HasUiPanelPosition)
                RequestUiDock();

            StartCoroutine(PlaySplashThenIntro());

            // One-time initial visibility flag; toggling it does not resize
            // the XR targets or change the render scale.
            AppState.SetInterfaceVisible(!_hidden);
        }

        /// <summary>Asks the next frames to dock the panel in front of the head.</summary>
        public void RequestUiDock()
        {
            _dockRequested = true;

            if (_dockRoutine == null)
                _dockRoutine = StartCoroutine(DockUiRoutine());
        }

        private IEnumerator DockUiRoutine()
        {
            // Wait until XrRig has applied at least one real head pose.
            yield return null;
            yield return null;

            if (_dockRequested)
                DockUiInFrontOfHead();

            _dockRequested = false;
            _dockRoutine = null;
        }

        private void DockUiInFrontOfHead()
        {
            if (_camera == null)
                return;

            var head = _camera.transform;
            var forward = head.forward;
            forward.y = 0f;

            if (forward.sqrMagnitude < 0.001f)
                forward = Vector3.forward;
            else
                forward.Normalize();

            // Same 1.65 m / 0.47 m geometry as the default placement, just in
            // the head's own yaw instead of room-space +Z.
            var position = head.position + forward * 1.65f + Vector3.down * 0.47f;

            transform.position = position;
            transform.rotation = Quaternion.LookRotation(position - head.position, Vector3.up);
        }

        /// <summary>
        /// Developer aid: when a workstation pushes a file named
        /// "ui-debug.txt" into the app's external files folder, the requested
        /// wing is opened at launch so it can be inspected over adb without a
        /// controller. Absent the file this does nothing.
        /// </summary>
        private void ApplyUiDebugRequest()
        {
            try
            {
                var path = System.IO.Path.Combine(Application.persistentDataPath, "ui-debug.txt");
                if (!System.IO.File.Exists(path))
                    return;

                var request = System.IO.File.ReadAllText(path).Trim().ToLowerInvariant();
                switch (request)
                {
                    case "preferences":
                    case "picture":
                        SetPreferences(true);
                        break;
                    case "depth":
                        SetDepthTab(true);
                        break;
                    case "audio":
                        SetAudioTab(true);
                        break;
                    case "tracks":
                        SetTracksTab(true);
                        break;
                    case "about":
                        SetAbout(true);
                        break;
                    case "licences":
                        SetAbout(true);
                        ShowAboutLicences(true);
                        break;
                    case "splash":
                        _splashHold = true;
                        break;
                    case "text":
                        StartCoroutine(DebugOpenTextViewersRoutine(false));
                        break;
                    case "keyboard":
                        StartCoroutine(DebugOpenTextViewersRoutine(true));
                        break;
                    case "help":
                        StartCoroutine(DebugOpenHelpRoutine());
                        break;
                }

                Debug.Log("[KuruPlayer] UI debug request: " + request);
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[KuruPlayer] UI debug request failed: " + exception.Message);
            }
        }

        /// <summary>
        /// Startup flourish: a few thin neon strips fly in from both sides and
        /// settle exactly on the top bar, seek bar and bottom bar. It is a
        /// short, non-blocking overlay in the panel's own colours, so the
        /// chrome appears to assemble itself instead of popping in.
        /// </summary>
        private void BuildIntro(RectTransform root)
        {
            var go = new GameObject("IntroLines", typeof(RectTransform), typeof(CanvasGroup));
            go.transform.SetParent(root, false);

            var rect = (RectTransform)go.transform;
            Stretch(rect);
            rect.SetAsLastSibling();

            _introGroup = go.GetComponent<CanvasGroup>();
            _introGroup.interactable = false;
            _introGroup.blocksRaycasts = false;

            _introLayer = go;
        }

        private IEnumerator PlayIntro()
        {
            if (_introLayer == null)
                yield break;

            // The intro layer is one of the canvas children hidden for the
            // splash; bring back just this overlay. The chrome and browser
            // stay hidden until PlaySplashThenIntro finishes, so file icons
            // never flash between the launch card and the main interface.
            _introLayer.SetActive(true);

            var root = (RectTransform)_introLayer.transform;

            var lines = new[]
            {
                new[] { 24f, 4f, 1052f, 3f },     // top bar
                new[] { 24f, 18f, 600f, 6f },     // seek bar
                new[] { 24f, 714f, 1052f, 2f }    // bottom bar
            };

            var colours = new[] { AccentCyan, AccentPurple, AccentMagenta };
            var strips = new List<(RectTransform rect, Vector2 from, Vector2 to, float spin, Image image, Color colour)>();

            for (var i = 0; i < lines.Length; i++)
            {
                var colour = colours[i];

                for (var side = 0; side < 2; side++)
                {
                    var image = CreateImage(root, $"Intro_{i}_{side}", Color.white,
                        lines[i][0], lines[i][1], lines[i][2], lines[i][3]);
                    image.sprite = NeonGradient();
                    image.type = Image.Type.Simple;
                    image.color = new Color(colour.r, colour.g, colour.b, 0f);

                    var target = image.rectTransform.anchoredPosition;
                    var direction = side == 0 ? -1f : 1f;
                    var start = new Vector2(target.x + direction * (lines[i][2] + 360f),
                        target.y + (side == 0 ? -26f : 26f));
                    var spin = side == 0 ? -7f : 7f;

                    image.rectTransform.anchoredPosition = start;
                    image.rectTransform.localRotation = Quaternion.Euler(0f, 0f, spin);

                    strips.Add((image.rectTransform, start, target, spin, image, colour));
                }
            }

            if (_introGroup != null)
                _introGroup.alpha = 1f;

            // Render one frame at the fully-open start positions. Unity's first
            // frame can report a large unscaled delta; realtime accumulation
            // below prevents a huge first tick from skipping the flourish.
            yield return null;

            const float enterSeconds = 0.9f;
            var startedAt = Time.realtimeSinceStartup;
            var t = 0f;

            while (t < 1f)
            {
                t = Mathf.Min(1f, (Time.realtimeSinceStartup - startedAt) / enterSeconds);
                var eased = 1f - Mathf.Pow(1f - t, 3f);

                foreach (var strip in strips)
                {
                    strip.rect.anchoredPosition = Vector2.Lerp(strip.from, strip.to, eased);
                    strip.rect.localRotation = Quaternion.Euler(0f, 0f,
                        Mathf.Lerp(strip.spin, 0f, eased));
                    strip.image.color = new Color(strip.colour.r, strip.colour.g, strip.colour.b, 0.9f * eased);
                }

                if (t < 1f)
                    yield return null;
            }

            yield return new WaitForSecondsRealtime(0.15f);

            var fadeStartedAt = Time.realtimeSinceStartup;
            const float fadeSeconds = 0.32f;

            while (fadeStartedAt + fadeSeconds > Time.realtimeSinceStartup)
            {
                var fade = Time.realtimeSinceStartup - fadeStartedAt;

                if (_introGroup != null)
                    _introGroup.alpha = 1f - Mathf.Clamp01(fade / fadeSeconds);

                yield return null;
            }

            if (_introGroup != null)
                _introGroup.alpha = 0f;

            if (_introLayer != null)
                Destroy(_introLayer);

            _introLayer = null;
            _introGroup = null;
        }


        private void BuildChrome(RectTransform root)
        {
            // Deep indigo sheet with rounded corners, a neon gradient rim and
            // cyan section labels. The old "AMBIENT 180" title and build tag
            // are gone; the About window carries the build number now.
            CreatePanel(root, "Background", 0f, 0f, CanvasWidth, CanvasHeight, PanelFill, 24f, false);
            CreateGradientBar(root, "TopGlow", 24f, 4f, 1052f, 3f);
            CreateGradientBar(root, "BottomGlow", 24f, 714f, 1052f, 2f);

            // Square hide button at the top-left, aligned with the transport
            // row it sits beside. "Х" (Cyrillic Kha) is the close glyph.
            CreateButton(root, "UiBtn", "\u0425", 24f, 56f, 46f, 46f, () => SetHidden(true), RowFill, 20f);

            _status = CreateText(root, "Status", "", 20, TextAlignmentOptions.Left, TextMain);
            PlaceTopLeft(_status.rectTransform, 24f, 110f, 788f, 26f);

            _hint = CreateText(root, "Hint", "", 16, TextAlignmentOptions.Left, TextDim);
            PlaceTopLeft(_hint.rectTransform, 24f, 136f, 788f, 22f);

            CreateImage(root, "Divider", new Color(1f, 1f, 1f, 0.06f), 24f, 158f, 1044f, 1);

            var foldersHeader = CreateText(root, "FoldersHeader", "FOLDERS", 18, TextAlignmentOptions.Left,
                HeaderColor);
            PlaceTopLeft(foldersHeader.rectTransform, 24f, 164f, 140f, 26f);

            _pathLabel = CreateText(root, "Path", "", 15, TextAlignmentOptions.Left, TextDim);
            PlaceTopLeft(_pathLabel.rectTransform, 24f, 192f, 300f, 20f);

            _folderPageLabel = CreateText(root, "FolderPage", "", 15, TextAlignmentOptions.Right, TextDim);
            PlaceTopLeft(_folderPageLabel.rectTransform, 304f, 192f, 56f, 20f);

            // Explorer buttons: Refresh icon, Directory chooser, then Up on
            // the right. Dir opens the same Directory window as Up at a root.
            var refresh = CreateButton(root, "RefreshBtn", "", 148f, 160f, 34f, 30f,
                () => NavigateTo(_folderPath), RowFill, 16f);
            AddGlyph(refresh.transform, RefreshGlyph(), AccentCyan, 9f, 7f, 16f, 16f);

            CreateButton(root, "DirBtn", "Dir", 188f, 160f, 64f, 30f, ShowRootDirectory, RowFill, 15f);

            CreateButton(root, "UpBtn", "\u25B2 Up", 258f, 160f, 88f, 30f, GoUp, RowFill, 16f);

            var filesHeader = CreateText(root, "FilesHeader", "VIDEOS", 18, TextAlignmentOptions.Left,
                HeaderColor);
            PlaceTopLeft(filesHeader.rectTransform, 364f, 164f, 140f, 26f);

            _filePageLabel = CreateText(root, "FilePage", "", 15, TextAlignmentOptions.Right, TextDim);
            PlaceTopLeft(_filePageLabel.rectTransform, 520f, 192f, 292f, 20f);

            // Android's scoped storage hides .txt/.md and encrypted (.a180)
            // files from the browser until All files access is granted. The
            // button sits beside the VIDEOS header and is shown only while
            // that access is missing for a local folder.
            _filesAccessButton = CreateButton(root, "FilesAccessBtn", "Allow files",
                700f, 160f, 112f, 30f, RequestExternalUsbPermissions, RowFill, 13.5f);

            // Persistent browser scrollbars: rows are rebuilt on every page
            // change, the bars stay and only their thumbs move.
            _folderScrollBar = CreateScrollBar(root, "FolderScrollBar",
                FolderX + FolderWidth + 1f, RowTop, BrowserScrollBarWidth, RowsPerPage * RowStep - 2f,
                BrowserScrollBarHitWidth);
            _fileScrollBar = CreateScrollBar(root, "FileScrollBar",
                FileX + FileWidth + 4f, RowTop, BrowserScrollBarWidth, RowsPerPage * RowStep - 2f,
                BrowserScrollBarHitWidth);

            // Up to three small buttons for recently opened text files, at the
            // bottom-right of the browser strip (just left of Exit).
            BuildRecentTextButtons(root);

            // "Select" toggle next to the VIDEOS header and the Copy/Cut/Cancel
            // action bar that shares the bottom-right strip in selection mode.
            BuildFileSelectUi(root);
        }

        /// <summary>
        /// Short-lived warning strip that follows the head. It lives on its
        /// own canvas so a thermal warning is still visible when the main
        /// panel is hidden.
        /// </summary>
        private void BuildToast()
        {
            var go = new GameObject("Toast", typeof(RectTransform));
            go.transform.SetParent(_camera != null ? _camera.transform : transform, false);

            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = _camera;
            canvas.sortingOrder = 60;

            var rect = (RectTransform)go.transform;
            rect.sizeDelta = new Vector2(720f, 116f);
            rect.localScale = Vector3.one * 0.0005f;
            rect.localPosition = new Vector3(0f, -0.13f, 0.55f);
            rect.localRotation = Quaternion.identity;

            _toastGroup = go.AddComponent<CanvasGroup>();
            _toastGroup.alpha = 0f;
            _toastGroup.blocksRaycasts = false;
            _toastGroup.interactable = false;

            var toastBg = CreateImage(rect, "ToastBg", new Color(0.055f, 0.043f, 0.10f, 0.96f), 0f, 0f, 720f, 116f);
            toastBg.sprite = RoundedSprite(18);
            toastBg.type = Image.Type.Sliced;
            CreateGradientBar(rect, "ToastGlow", 18f, 0f, 684f, 2f);
            _toastText = CreateText(rect, "ToastText", string.Empty, 30,
                TextAlignmentOptions.Center, TextMain);
            _toastText.textWrappingMode = TextWrappingModes.Normal;
            var labelRect = _toastText.rectTransform;
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = new Vector2(18f, 10f);
            labelRect.offsetMax = new Vector2(-18f, -10f);
        }

        /// <summary>
        /// Big head-locked EXIT card. It is shown only while B is held past
        /// one second; the countdown itself quits the app, releasing B hides
        /// the card and playback never pauses.
        /// </summary>
        private void BuildExitOverlay()
        {
            var go = new GameObject("ExitOverlay", typeof(RectTransform));
            go.transform.SetParent(_camera != null ? _camera.transform : transform, false);

            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = _camera;
            canvas.sortingOrder = 90;

            var rect = (RectTransform)go.transform;
            rect.sizeDelta = new Vector2(760f, 420f);
            rect.localScale = Vector3.one * 0.00055f;
            rect.localPosition = new Vector3(0f, 0f, 0.62f);
            rect.localRotation = Quaternion.identity;

            _exitGroup = go.AddComponent<CanvasGroup>();
            _exitGroup.alpha = 0f;
            _exitGroup.blocksRaycasts = false;
            _exitGroup.interactable = false;

            var bg = CreateImage(rect, "ExitBg", new Color(0.10f, 0.02f, 0.09f, 0.95f), 0f, 0f, 760f, 420f);
            bg.sprite = RoundedSprite(28);
            bg.type = Image.Type.Sliced;

            var topGlow = CreateImage(rect, "ExitGlowTop",
                new Color(1f, 0.28f, 0.78f, 0.85f), 24f, 0f, 712f, 3f);
            topGlow.raycastTarget = false;

            var bottomGlow = CreateImage(rect, "ExitGlowBottom",
                new Color(1f, 0.28f, 0.78f, 0.35f), 24f, 417f, 712f, 3f);
            bottomGlow.raycastTarget = false;

            var title = CreateText(rect, "ExitTitle", "EXIT", 74,
                TextAlignmentOptions.Center, AccentMagenta);
            var titleRect = title.rectTransform;
            titleRect.anchorMin = new Vector2(0f, 1f);
            titleRect.anchorMax = new Vector2(1f, 1f);
            titleRect.pivot = new Vector2(0.5f, 1f);
            titleRect.offsetMin = new Vector2(0f, -170f);
            titleRect.offsetMax = new Vector2(0f, -26f);

            _exitCount = CreateText(rect, "ExitCount", "3", 150,
                TextAlignmentOptions.Center, TextMain);
            var countRect = _exitCount.rectTransform;
            countRect.anchorMin = new Vector2(0f, 1f);
            countRect.anchorMax = new Vector2(1f, 1f);
            countRect.pivot = new Vector2(0.5f, 1f);
            countRect.offsetMin = new Vector2(0f, -340f);
            countRect.offsetMax = new Vector2(0f, -176f);

            var hint = CreateText(rect, "ExitHint", "Keep B or Y held - release to stay", 24,
                TextAlignmentOptions.Center, TextDim);
            var hintRect = hint.rectTransform;
            hintRect.anchorMin = new Vector2(0f, 0f);
            hintRect.anchorMax = new Vector2(1f, 0f);
            hintRect.pivot = new Vector2(0.5f, 0f);
            hintRect.offsetMin = new Vector2(0f, 24f);
            hintRect.offsetMax = new Vector2(0f, 62f);

            _exitOverlay = go;
        }

        private void ShowExitOverlay()
        {
            if (_exitGroup == null || _exitOverlay == null)
                return;

            _exitGroup.alpha = 1f;
            UpdateExitOverlay();
        }

        private void HideExitOverlay()
        {
            if (_exitGroup != null)
                _exitGroup.alpha = 0f;
        }

        private void UpdateExitOverlay()
        {
            if (_exitCount == null)
                return;

            _exitCount.text = Mathf.Max(1, Mathf.CeilToInt(_exitCountdown)).ToString();
        }

        /// <summary>Show a temporary warning (used by the thermal fuse).</summary>
        public void ShowToast(string message, float seconds = 2.5f)
        {
            if (_toastGroup == null || _toastText == null)
                return;

            _toastText.text = message;
            _toastGroup.alpha = 1f;
            _toastTimer = Mathf.Max(_toastTimer, seconds);
        }

        private void BuildSettings(RectTransform root)
        {
            const float x = 836f;
            const float w = 228f;
            const float half = 106f;
            const float step = 46f;
            const float top = 82f;
            const float height = 34f;
            const float font = 15.5f;

            // A distinct, taller rounded column instead of loose buttons.
            CreatePanel(root, "SettingsPanel", 824f, 24f, 252f, 680f,
                PanelFillSoft, 16f, true);

            // The app icon sits at the top of the column, centred over the
            // buttons (replaces the old wordmark). It is also a button that
            // opens the About card, like the About button in 2D-3D TWEAKS;
            // pressing it again while About is open closes it.
            const float iconSize = 40f;
            CreateAppIcon(root, "UiIcon", 930f, 32f, iconSize, () =>
            {
                SetAbout(_aboutPanel == null || !_aboutPanel.activeSelf);
            });

            // Ambient + Wrap share one row.
            var ambient = CreateButton(root, "AmbientBtn", "Ambient: ON", x, top, half, height, OnAmbientClicked, RowFill, font);
            _ambientLabel = ambient.GetComponentInChildren<TextMeshProUGUI>();

            var projection = CreateButton(root, "ProjectionBtn", "Wrap: flat", x + 122f, top, half, height, OnProjectionClicked, RowFill, font);
            _projectionLabel = projection.GetComponentInChildren<TextMeshProUGUI>();

            // 3D switch + mode share one row.
            var threeD = CreateButton(root, "ThreeDBtn", "3D: OFF", x, top + step, half, height, OnThreeDClicked, RowFill, font);
            _threeDLabel = threeD.GetComponentInChildren<TextMeshProUGUI>();

            var depthMode = CreateButton(root, "ThreeDModeBtn", "Neural", x + 122f, top + step, half, height,
                AppState.CycleDepthMode, RowFill, font);
            _depthModeLabel = depthMode.GetComponentInChildren<TextMeshProUGUI>();

            var quality = CreateButton(root, "QualityBtn", "Quality: Balanced", x, top + 2 * step, w, height, OnQualityClicked, RowFill, font);
            _qualityLabel = quality.GetComponentInChildren<TextMeshProUGUI>();

            // Edge fade and its width share one row. The toggle only changes
            // colour when active; the width button reads just "soft"/"wide".
            var edge = CreateButton(root, "EdgeFadeBtn", "Edge fade", x, top + 3 * step, half, height, AppState.ToggleEdgeFade, RowFill, font);
            _edgeFadeLabel = edge.GetComponentInChildren<TextMeshProUGUI>();

            var fadeWidth = CreateButton(root, "FadeWidthBtn", "soft", x + 122f, top + 3 * step, half, height, AppState.CycleEdgeFadeLevel, RowFill, font);
            _edgeFadeLevelLabel = fadeWidth.GetComponentInChildren<TextMeshProUGUI>();

            var curve = CreateButton(root, "CurveBtn", "Curve: flat", x, top + 4 * step, w, height, AppState.CycleCurvature, RowFill, font);
            _curveLabel = curve.GetComponentInChildren<TextMeshProUGUI>();

            var clock = CreateButton(root, "ClockBtn", "Clock", x, top + 5 * step, 84f, height, AppState.ToggleClockHud, RowFill, font);
            _clockLabel = clock.GetComponentInChildren<TextMeshProUGUI>();

            var fps = CreateButton(root, "FpsBtn", "FPS", x + 90f, top + 5 * step, 84f, height, AppState.ToggleFpsHud, RowFill, font);
            _fpsLabel = fps.GetComponentInChildren<TextMeshProUGUI>();

            // Sleep timer popup toggle, sharing the Clock/FPS row.
            var timer = CreateButton(root, "TimerBtn", "T", x + 180f, top + 5 * step, 48f, height,
                ToggleTimerPanel, RowFill, 16.5f);
            _timerButtonLabel = timer.GetComponentInChildren<TextMeshProUGUI>();

            var tracks = CreateButton(root, "TracksBtn", "Audio & Subtitles", x, top + 6 * step, w, height,
                () => SetTracksTab(_tracksPanel == null || !_tracksPanel.activeSelf), RowFill, font);
            _tracksButtonLabel = tracks.GetComponentInChildren<TextMeshProUGUI>();

            // Preferences opens Mods on the left and Depth tweaks on the
            // right at the same time. Audio opens the EQ/reverb/limiter wing.
            var prefs = CreateButton(root, "PrefsBtn", "Preferences/VR", x, top + 7 * step, w, height,
                () => SetPreferences(_picturePanel == null || !_picturePanel.activeSelf), RowFill, font);
            _preferencesLabel = prefs.GetComponentInChildren<TextMeshProUGUI>();

            // Encryption gets its own row; Visuals + Night share the next.
            // If the open/playing item came from an encrypted source, this
            // opens that encrypted file's decrypt dialog with Permanently
            // selected by default instead of trying to encrypt the temp/stream.
            CreateButton(root, "EncryptBtn", "Encrypt", x, top + 8 * step, w, height,
                () =>
                {
                    var candidate = CurrentVaultCandidate();
                    OpenVault(candidate, candidate != null && candidate.IsVault);
                }, RowFill, font);

            var visuals = CreateButton(root, "VisualsBtn", "Visuals", x, top + 9 * step, w, height,
                () => SetNightTab(_nightPanel == null || !_nightPanel.activeSelf), RowFill, font);
            _nightButtonLabel = visuals.GetComponentInChildren<TextMeshProUGUI>();

            var audio = CreateButton(root, "AudioBtn", "Audio", x, top + 10 * step, w, height,
                () => SetAudioTab(_audioPanel == null || !_audioPanel.activeSelf), RowFill, font);
            _audioButtonLabel = audio.GetComponentInChildren<TextMeshProUGUI>();

            // Render scale picker (Auto + 0.2x..4.0x presets) sits between
            // Audio and the bottom divider; the whole column uses 46 px rows.
            BuildRenderScaleButton(root, x, top + 11 * step, w, height, font);

            // Exit lives at the very bottom, behind a divider, in a magenta
            // danger tint so it cannot be hit by accident while browsing.
            CreateImage(root, "ExitDivider", new Color(1f, 1f, 1f, 0.10f), x, 640f, w, 1f);
            CreateButton(root, "ExitBtn", "Exit", x, 650f, w, height + 10f, OnExitClicked, DangerFill, 18f);
        }
        private void OnExitClicked()
        {
            // With open text documents that still have unsaved changes, ask
            // to save before quitting (ContinueExitAfterTextViewerSave resumes
            // the quit after every dirty window has been resolved).
            BeginExitWithTextViewerCheck();
        }

        private void PerformExit()
        {
            Debug.Log("[KuruPlayer] Exit requested from UI.");
            _video?.StopPlayback();

            // Android: finish the activity so the headset returns to the system
            // shell instead of leaving a paused Unity instance in memory.
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                {
                    activity.Call("finish");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[KuruPlayer] finish() failed: {ex.Message}");
            }
#endif

            Application.Quit();
        }

        private void SetVolumeVisual(float value)
        {
            var fraction = Mathf.Clamp01(value);

            if (_volumeFill != null)
                _volumeFill.sizeDelta = new Vector2(10f, Mathf.Max(2f, 330f * fraction));

            if (_volumeHandle != null)
                PlaceTopLeft(_volumeHandle, 6f, 26f + 330f * fraction, 38f, 16f);

            if (_volumeLabel != null)
            {
                var percent = Mathf.RoundToInt(fraction * 100f);

                // TMP rebuilds its mesh when the text changes. Updating the
                // label every frame while the stick moves was itself a visible
                // hitch, so only write when the integer percentage changes.
                if (percent != _volumePercent)
                {
                    _volumePercent = percent;
                    _volumeLabel.text = $"{percent}%";
                }
            }
        }

        private void ApplyVolumeFromPointer()
        {
            if (_volumeRoot == null)
                return;

            if (!PointerToLocal(_volumeRoot, out var local))
                return;

            var fraction = Mathf.Clamp01((-local.y - 28f) / 340f);
            AppState.SetMasterVolume(fraction, false);
            _video.SetVolume(fraction);
            SetVolumeVisual(fraction);
        }

        private void SetHeightVisual(float fraction)
        {
            fraction = Mathf.Clamp01(fraction);

            if (_heightFill != null)
                _heightFill.sizeDelta = new Vector2(Mathf.Max(2f, 260f * fraction), 8f);

            if (_heightHandle != null)
                PlaceTopLeft(_heightHandle, 14f + 260f * fraction - 8f, 4f, 16f, 22f);

            if (_heightLabel != null)
            {
                var centimetres = Mathf.RoundToInt(AppState.EyeHeightOffset * 100f);

                if (centimetres != _heightCentimetres)
                {
                    _heightCentimetres = centimetres;
                    _heightLabel.text = $"{centimetres:+0;-0;0} cm";
                }
            }
        }

        private void ApplyHeightFromPointer()
        {
            if (_heightRoot == null)
                return;

            if (!PointerToLocal(_heightRoot, out var local))
                return;

            var fraction = Mathf.Clamp01((local.x - 14f) / 260f);
            var metres = Mathf.Lerp(-AppState.EyeHeightLimit, AppState.EyeHeightLimit, fraction);
            AppState.SetEyeHeightOffset(metres, false);
            SetHeightVisual(fraction);
        }

        /// <summary>Closes every side wing. Called before opening another one.</summary>
        private void CloseWings()
        {
            if (_audioPanel != null)
                _audioPanel.SetActive(false);
            if (_depthPanel != null)
                _depthPanel.SetActive(false);
            if (_picturePanel != null)
                _picturePanel.SetActive(false);
            if (_nightPanel != null)
                _nightPanel.SetActive(false);
            if (_visualsPanel != null)
                _visualsPanel.SetActive(false);
            if (_tracksPanel != null)
                _tracksPanel.SetActive(false);
            if (_aboutPanel != null)
                _aboutPanel.SetActive(false);
            SetResetPanel(false);
            StopAboutLogoAnimation();
            if (_visualizerPanel != null && _visualizerPanel.activeSelf)
            {
                _visualizerPanel.SetActive(false);
                RefreshVisualizerLabels();
            }
            if (_scalePanel != null && _scalePanel.activeSelf)
                SetRenderScalePanel(false);

            if (_activeFader >= 0 && _activeFader < _faders.Count)
            {
                var openBand = _faders[_activeFader].band;
                if (openBand == 10)
                    AppState.FlushSubtitleScale();
                else if (openBand >= 50 && openBand <= 52)
                    DepthTuning.SaveCurrent();
            }

            _activeFader = -1;
            _activePictureFader = -1;
            _volumeDrag = false;
            _heightDrag = false;
            _seekDrag = false;
        }

        private void SetAudioTab(bool open)
        {
            CloseWings();

            if (open && _audioPanel != null)
                _audioPanel.SetActive(true);
        }

        private void SetNightTab(bool open)
        {
            CloseWings();

            if (open && _nightPanel != null)
            {
                _nightPanel.SetActive(true);
                RefreshNightLabels();
            }

            if (open && _visualsPanel != null)
            {
                _visualsPanel.SetActive(true);
                RefreshPictureLabels();
            }
        }

        /// <summary>
        /// Opens Picture/VR on the left and Depth tweaks on the right together.
        /// Pressing Preferences again (or the picture wing's Close button)
        /// closes both.
        /// </summary>
        private void SetPreferences(bool open)
        {
            CloseWings();

            if (!open)
                return;

            if (_picturePanel != null)
                _picturePanel.SetActive(true);
            if (_depthPanel != null)
                _depthPanel.SetActive(true);

            RefreshPictureLabels();
            RefreshDepthLabels();
        }

        private void SetAbout(bool open)
        {
            if (_aboutPanel == null)
                return;

            if (open)
                ShowAboutLicences(false);
            SetResetPanel(false);

            _aboutPanel.SetActive(open);

            if (open)
            {
                if (_visualizerPanel != null && _visualizerPanel.activeSelf)
                    SetVisualizer(false);
                if (_scalePanel != null && _scalePanel.activeSelf)
                    SetRenderScalePanel(false);
                _aboutPanel.transform.SetAsLastSibling();
                StartAboutLogoAnimation();
            }
            else StopAboutLogoAnimation();
        }

        /// <summary>
        /// Tilts a side wing toward the viewer like an open book page: the
        /// outer edge comes forward, the inner edge stays at the main panel.
        /// </summary>
        private static void AngleWing(RectTransform panel, bool rightWing)
        {
            const float angle = 13f;

            if (rightWing)
            {
                panel.localRotation = Quaternion.Euler(0f, angle, 0f);
                return;
            }

            // The left wing hinges on its inner (right) edge, so move the
            // pivot there without moving the rect itself.
            panel.pivot = new Vector2(1f, 1f);
            panel.anchoredPosition += new Vector2(panel.sizeDelta.x, 0f);
            panel.localRotation = Quaternion.Euler(0f, -angle, 0f);
        }

        private void BuildAudioTab(RectTransform root)
        {
            var go = new GameObject("AudioTab", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(root, false);

            var panel = (RectTransform)go.transform;

            // A wing to the RIGHT of the main panel, past CanvasWidth so it
            // never covers the folder/file lists.
            PlaceTopLeft(panel, CanvasWidth + 16f, 24f, 520f, 696f);
            StylePanel(go, PanelFill, 16f);
            AngleWing(panel, true);

            var title = CreateText(panel, "AudioTitle", "AUDIO", 24, TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(title.rectTransform, 20f, 14f, 300f, 34f);

            CreateGradientBar(panel, "AudioGlow", 20f, 52f, 480f, 2f);

            var spatial = CreateButton(panel, "SpatialBtn", "Sound: stereo", 20f, 62f, 480f, 42f,
                AppState.ToggleSpatialAudio, RowFill, 17f);
            _spatialLabel = spatial.GetComponentInChildren<TextMeshProUGUI>();

            CreateButton(panel, "ResetEq", "Reset EQ", 20f, 114f, 232f, 32f,
                AppState.ResetEq, RowFill, 15f);

            var reverb = CreateButton(panel, "ReverbMode", "Reverb: Off", 268f, 114f, 232f, 32f,
                AppState.CycleReverb, RowFill, 15f);
            _reverbLabel = reverb.GetComponentInChildren<TextMeshProUGUI>();

            // Vertical master volume on the left edge: quiet at the top,
            // loud at the bottom, like a mixing-desk fader.
            _volumeRoot = CreateImage(panel, "VolumeHit", new Color(0.09f, 0.075f, 0.16f, 0.96f),
                16f, 160f, 50f, 410f).rectTransform;
            _volumeRoot.GetComponent<Image>().raycastTarget = true;

            CreateImage(_volumeRoot, "VolumeTrack", new Color(1f, 1f, 1f, 0.14f), 20f, 28f, 10f, 330f)
                .raycastTarget = false;

            _volumeFill = CreateImage(_volumeRoot, "VolumeFill", AccentCyan,
                20f, 28f, 10f, 2f).rectTransform;
            _volumeFill.GetComponent<Image>().raycastTarget = false;

            _volumeHandle = CreateImage(_volumeRoot, "VolumeHandle", Color.white, 6f, 26f, 38f, 16f).rectTransform;
            _volumeHandle.GetComponent<Image>().raycastTarget = false;

            var volumeCaption = CreateText(_volumeRoot, "VolumeCaption", "VOLUME", 14,
                TextAlignmentOptions.Center, Dim);
            PlaceTopLeft(volumeCaption.rectTransform, 0f, 2f, 50f, 22f);

            _volumeLabel = CreateText(_volumeRoot, "VolumeValue", "", 14,
                TextAlignmentOptions.Center, Dim);
            PlaceTopLeft(_volumeLabel.rectTransform, 0f, 362f, 50f, 24f);

            var names = new[]
            {
                "LOW   250 Hz", "MID   1.2 kHz", "HIGH   3.5 kHz", "REVERB  mix",
                "REV sub", "REV bass", "REV high", "LIMITER  gain"
            };
            var values = new[]
            {
                AppState.EqLow, AppState.EqMid, AppState.EqHigh, AppState.ReverbMix,
                AppState.ReverbSub, AppState.ReverbBass, AppState.ReverbHigh, AppState.GainBoost
            };

            // The reverb bands sit in their own little block and the limiter
            // is separated by a header + divider, so the chain reads top-down.
            var rows = new[] { 156f, 206f, 256f, 306f, 356f, 406f, 456f, 532f };

            for (var i = 0; i < names.Length; i++)
            {
                var fader = i == 3
                    ? EqFader.Create(panel, names[i], 3, rows[i], 0f, 1f)
                    : i == 7
                        ? EqFader.Create(panel, names[i], 9, rows[i], 0f, 12f)
                        : EqFader.Create(panel, names[i], i, rows[i]);

                fader.Set(values[i]);
                _faders.Add(fader);
            }

            var limiterHeader = CreateText(panel, "LimiterHeader", "LIMITER", 13,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(limiterHeader.rectTransform, 76f, 504f, 200f, 20f);
            CreateImage(panel, "LimiterDivider", new Color(1f, 1f, 1f, 0.10f), 76f, 522f, 428f, 1f)
                .raycastTarget = false;

            var note = CreateText(panel, "AudioNote",
                "Limiter boosts quiet clips safely; reverb adds space.", 13,
                TextAlignmentOptions.Left, Dim);
            PlaceTopLeft(note.rectTransform, 20f, 604f, 480f, 22f);

            // Procedural music visualizer: modes, frame shape, colour and the
            // "replace video" switch live in their own centered window.
            var visualizerButton = CreateButton(panel, "VisualizerBtn", "Visualizer: Off",
                20f, 634f, 480f, 44f,
                () => SetVisualizer(_visualizerPanel == null || !_visualizerPanel.activeSelf),
                RowFill, 15f);
            _visualizerButtonLabel = visualizerButton.GetComponentInChildren<TextMeshProUGUI>();

            SetVolumeVisual(AppState.MasterVolume);

            _audioPanel = go;
            go.SetActive(false);
        }

        private void SetDepthTab(bool open)
        {
            CloseWings();

            if (open && _depthPanel != null)
            {
                _depthPanel.SetActive(true);
                RefreshDepthLabels();
            }
        }

        private readonly List<Func<string>> _depthGetters = new List<Func<string>>();

        private void RefreshDepthRowVisibility()
        {
            var depthMode = Mathf.Clamp(AppState.DepthMode, 0, 3);
            // The experimental Neural NPU mode shares the neural tuning rows.
            var bit = 1 << (depthMode == 3 ? 0 : depthMode);

            for (var i = 0; i < _depthRows.Count; i++)
            {
                var row = _depthRows[i];
                if (row.go != null)
                    row.go.SetActive((row.modeMask & bit) != 0);
            }
        }

        private void RefreshDepthLabels()
        {
            for (var i = 0; i < _depthLabels.Count && i < _depthGetters.Count; i++)
                _depthLabels[i].text = _depthGetters[i]();

            RefreshDepthRowVisibility();

            SetHeightVisual(Mathf.InverseLerp(-AppState.EyeHeightLimit, AppState.EyeHeightLimit,
                AppState.EyeHeightOffset));

            if (_depthPreviewLabel != null)
                _depthPreviewLabel.text = "Depth map on screen:  " + (AppState.DepthPreview ? "on" : "off");
            if (_depthCutFarFader != null)
                _depthCutFarFader.Set(DepthTuning.CutFar);
            if (_depthCutNearFader != null)
                _depthCutNearFader.Set(DepthTuning.CutNear);
            if (_depthCutNoiseFader != null)
                _depthCutNoiseFader.Set(DepthTuning.CutNoise);
            if (_presetStatus != null)
            {
                _presetStatus.text = "Saved: " +
                    (DepthTuning.HasPreset(0) ? "1 " : "\u2013 ") +
                    (DepthTuning.HasPreset(1) ? "2 " : "\u2013 ") +
                    (DepthTuning.HasPreset(2) ? "3" : "\u2013");
            }
        }

        private void AddDepthRow(RectTransform panel, string caption, float y,
            Action cycle, Func<string> getter, int modeMask = 7)
        {
            var button = CreateButton(panel, "Depth_" + caption, "", 20f, y, 480f, 32f,
                () => { cycle(); RefreshDepthLabels(); }, RowFill, 14.5f);
            _depthLabels.Add(button.GetComponentInChildren<TextMeshProUGUI>());
            _depthGetters.Add(() => caption + ":  " + getter());
            _depthRows.Add(new DepthRowInfo { go = button.gameObject, modeMask = modeMask });
        }

        private void BuildDepthTab(RectTransform root)
        {
            var go = new GameObject("DepthTab", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(root, false);
            var panel = (RectTransform)go.transform;
            // Same footprint as the Mods wing (left) so all three depth-cut
            // faders fit above the depth-map preview button without
            // squeezing the existing tuning rows.
            const float depthCutShift = 144f;
            PlaceTopLeft(panel, CanvasWidth + 16f, 24f, 520f, 840f);
            StylePanel(go, PanelFill, 16f);
            AngleWing(panel, true);

            var title = CreateText(panel, "DepthTitle", "     2D-3D TWEAKS", 24, TextAlignmentOptions.Left,
                HeaderColor);
            PlaceTopLeft(title.rectTransform, 20f, 14f, 320f, 34f);

            // This header button used to jump to Audio; it now flips the wing
            // to the About card.
            CreateButton(panel, "AboutBtn", "About", 390f, 14f, 110f, 30f,
                () => SetAbout(true), RowFill, 14f);

            CreateGradientBar(panel, "DepthGlow", 20f, 50f, 480f, 2f);

            // Depth cutout: remove far pixels first (far -> near), remove near
            // pixels first (near -> far), and smooth noisy depth edges.
            _depthCutFarFader = EqFader.Create(panel, "Cut far to near", 50, 55.1f, 0f, 1f, 20f, 480f);
            _depthCutFarFader.Set(DepthTuning.CutFar);

            _depthCutNearFader = EqFader.Create(panel, "Cut near to far", 51, 103.1f, 0f, 1f, 20f, 480f);
            _depthCutNearFader.Set(DepthTuning.CutNear);

            _depthCutNoiseFader = EqFader.Create(panel, "Noise filter", 52, 151.1f, 0f, 1f, 20f, 480f);
            _depthCutNoiseFader.Set(DepthTuning.CutNoise);

            // Row visibility follows the active depth mode: bit 0 = Neural,
            // bit 1 = Motion, bit 2 = Hybrid (flow). Controls that only feed
            // one backend are hidden in the other modes instead of sitting
            // there doing nothing. Neural-only and Hybrid-only rows share the
            // same slots because they are never visible together.
            var rowY = 85f + depthCutShift;

            AddDepthRow(panel, "Depth strength", rowY, DepthTuning.CycleStrength,
                () => DepthTuning.StrengthLabel, 7);
            AddDepthRow(panel, "Depth contrast", rowY += 32f, DepthTuning.CycleContrast,
                () => DepthTuning.ContrastLabel, 7);

            var rowSlot = rowY + 32f;
            AddDepthRow(panel, "Map smoothing", rowSlot, DepthTuning.CycleMapAlpha,
                () => DepthTuning.AlphaLabel + "  (1 = off)", 1);
            AddDepthRow(panel, "Key weight", rowSlot, DepthTuning.CycleFuseBaseWeight,
                () => DepthTuning.FuseWeightLabel, 4);

            rowSlot += 32f;
            AddDepthRow(panel, "Crossfade", rowSlot, DepthTuning.CycleBlend,
                () => DepthTuning.BlendLabel, 1);
            AddDepthRow(panel, "Flow confidence", rowSlot, DepthTuning.CycleFlowErrRange,
                () => DepthTuning.FlowErrLabel, 4);

            AddDepthRow(panel, "Skip small changes", rowSlot += 32f, DepthTuning.CycleThreshold,
                () => DepthTuning.ThresholdLabel, 1);
            AddDepthRow(panel, "Motion damping", rowSlot += 32f, DepthTuning.CycleDamping,
                () => DepthTuning.DampingLabel, 1);
            AddDepthRow(panel, "Damping speed", rowSlot += 32f, DepthTuning.CycleSpeed,
                () => DepthTuning.SpeedLabel, 1);
            AddDepthRow(panel, "Motion warp", rowSlot += 32f, DepthTuning.CycleWarp,
                () => DepthTuning.WarpLabel, 1);

            // Global runtime switch, useful in every mode.
            AddDepthRow(panel, "Low power", 85f + depthCutShift + 9f * 32f, AppState.ToggleLowPower,
                () => AppState.LowPowerMode ? "on" : "off", 7);

            // Three persistent tuning slots.
            _presetStatus = CreateText(panel, "PresetStatus", "Saved: \u2013 \u2013 \u2013", 12.5f,
                TextAlignmentOptions.Left, Dim);
            PlaceTopLeft(_presetStatus.rectTransform, 20f, 475f + depthCutShift, 300f, 16f);

            for (var slot = 0; slot < 3; slot++)
            {
                var index = slot;
                CreateButton(panel, "SavePreset_" + slot, $"Save {slot + 1}",
                    20f + slot * 165f, 491f + depthCutShift, 150f, 26f,
                    () => { DepthTuning.SavePreset(index); RefreshDepthLabels(); }, RowFill, 12.5f);
            }

            for (var slot = 0; slot < 3; slot++)
            {
                var index = slot;
                CreateButton(panel, "LoadPreset_" + slot, $"Load {slot + 1}",
                    20f + slot * 165f, 519f + depthCutShift, 150f, 26f,
                    () => { DepthTuning.LoadPreset(index); RefreshDepthLabels(); }, RowFill, 12.5f);
            }

            // Draw the depth texture itself instead of the video.
            var depthPreview = CreateButton(panel, "DepthPreviewBtn", "", 20f, 55.1f + depthCutShift, 480f, 26f,
                () => { AppState.DepthPreview = !AppState.DepthPreview; RefreshDepthLabels(); }, RowFill, 12.5f);
            _depthPreviewLabel = depthPreview.GetComponentInChildren<TextMeshProUGUI>();

            // Reset all sits directly under the settings it restores, so it is
            // found in context instead of at the far bottom of the wing.
            CreateButton(panel, "ResetDepth", "Reset all", 20f, 550f + depthCutShift, 480f, 26f,
                () => { DepthTuning.Reset(); AppState.ResetDepthOptions(); RefreshDepthLabels(); }, RowFill, 13f);

            // IPD moved here from the Audio wing: it changes 3D separation.
            var ipd = EqFader.Create(panel, "IPD  32 - 80 mm", 7, 586f + depthCutShift, 32f, 80f);
            ipd.Set(AppState.Ipd);
            _faders.Add(ipd);

            // Registered after IPD so the fixed indices [0..8] used by
            // RefreshLabels (EQ, reverb, gain, IPD) stay unchanged.
            _faders.Add(_depthCutFarFader);
            _faders.Add(_depthCutNearFader);
            _faders.Add(_depthCutNoiseFader);

            // Manual vertical calibration for the picture centre.
            var heightCaption = CreateText(panel, "EyeHeightCaption", "Eye height", 15,
                TextAlignmentOptions.Left, Dim);
            PlaceTopLeft(heightCaption.rectTransform, 34.6f, 652.7f + depthCutShift, 120f, 22f);

            _heightRoot = CreateImage(panel, "EyeHeightHit",
                new Color(0.09f, 0.075f, 0.16f, 0.96f), 158f, 649.7f + depthCutShift, 290f, 30f).rectTransform;
            _heightRoot.GetComponent<Image>().raycastTarget = true;

            CreateImage(_heightRoot, "HeightTrack", new Color(1f, 1f, 1f, 0.14f),
                14f, 11f, 260f, 8f).raycastTarget = false;

            _heightFill = CreateImage(_heightRoot, "HeightFill", AccentCyan,
                14f, 11f, 130f, 8f).rectTransform;
            _heightFill.GetComponent<Image>().raycastTarget = false;

            _heightHandle = CreateImage(_heightRoot, "HeightHandle", Color.white,
                6f, 4f, 16f, 22f).rectTransform;
            _heightHandle.GetComponent<Image>().raycastTarget = false;

            _heightLabel = CreateText(panel, "EyeHeightValue", "", 14,
                TextAlignmentOptions.Right, Dim);
            PlaceTopLeft(_heightLabel.rectTransform, 452f, 649.8f + depthCutShift, 60f, 30f);

            RefreshDepthLabels();
            _depthPanel = go;
            go.SetActive(false);
        }

        private void SetPictureTab(bool open)
        {
            SetPreferences(open);
        }

        private void BuildPictureTab(RectTransform root)
        {
            var go = new GameObject("ModsTab", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(root, false);
            var panel = (RectTransform)go.transform;

            // Left wing: opens to the LEFT of the main panel when Preferences
            // is pressed, so it never covers the browser. Taller than the other
            // wings to fit the alpha-packed matte and keying controls.
            PlaceTopLeft(panel, -536f, 24f, 520f, 840f);
            StylePanel(go, PanelFill, 16f);
            AngleWing(panel, false);

            var title = CreateText(panel, "PictureTitle", "Mods", 24, TextAlignmentOptions.Left,
                HeaderColor);
            PlaceTopLeft(title.rectTransform, 20f, 14f, 320f, 34f);

            CreateButton(panel, "ClosePicture", "Close", 390f, 14f, 110f, 30f,
                () => SetPreferences(false), RowFill, 14f);

            CreateGradientBar(panel, "PictureGlow", 20f, 50f, 480f, 2f);

            // Two controls per row: crop pair, then VR pair.
            var crop = CreateButton(panel, "CropBtn", "Crop black bars", 20f, 66f, 232f, 52f,
                AppState.ToggleCrop, RowFill, 15f);
            _cropLabel = crop.GetComponentInChildren<TextMeshProUGUI>();

            var cropAuto = CreateButton(panel, "CropAutoBtn", "Auto re-scan", 268f, 66f, 232f, 52f,
                AppState.ToggleCropAuto, RowFill, 15f);
            _cropAutoLabel = cropAuto.GetComponentInChildren<TextMeshProUGUI>();

            var cropHint = CreateText(panel, "CropAutoHint", "Auto mode may cause image stutter", 12.5f,
                TextAlignmentOptions.Center, Dim);
            PlaceTopLeft(cropHint.rectTransform, 20f, 120f, 480f, 18f);

            _vrModeLabel = CreateText(panel, "VrModeHeader", "VR video", 14,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(_vrModeLabel.rectTransform, 20f, 142f, 300f, 20f);

            var vrModes = new[]
            {
                VrVideoMode.Off,
                VrVideoMode.Mono180, VrVideoMode.Sbs180, VrVideoMode.OverUnder180,
                VrVideoMode.Mono360, VrVideoMode.Sbs360, VrVideoMode.OverUnder360,
                VrVideoMode.FlatSbs, VrVideoMode.FlatOverUnder
            };

            var vrNames = new[]
            {
                "off", "180 mono", "180 SBS", "180 OU", "360 mono", "360 SBS", "360 OU",
                "flat SBS", "flat OU"
            };

            const float vrGridWidth = 480f;
            const float vrButtonWidth = 152f;
            const float vrButtonHeight = 32f;
            const float vrStep = 34f;

            for (var i = 0; i < vrModes.Length; i++)
            {
                var mode = vrModes[i];
                var col = i % 3;
                var row = i / 3;
                var x = 20f + col * ((vrGridWidth - vrButtonWidth) / 2f);
                var y = 162f + row * vrStep;

                var button = CreateButton(panel, "VrMode_" + mode, vrNames[i], x, y,
                    vrButtonWidth, vrButtonHeight, () => AppState.SetVrMode(mode), RowFill, 14f);

                _vrModeButtons[mode] = button.GetComponentInChildren<TextMeshProUGUI>();
            }


            // Source format: per-eye equidistant 180 fisheye instead of
            // equirectangular; converted in the VR shader. Shares the third
            // VR row with auto-detect and diagnostics, which keeps every
            // downstream control at its existing height.
            var vrFisheye = CreateButton(panel, "VrFisheyeBtn", "Fisheye 180", 20f, 264f, 152f, 32f,
                AppState.ToggleVrFisheye, RowFill, 14f);
            _vrFisheyeLabel = vrFisheye.GetComponentInChildren<TextMeshProUGUI>();

            var vrAuto = CreateButton(panel, "VrAutoBtn", "VR auto-detect", 184f, 264f, 152f, 32f,
                AppState.ToggleVrAutoDetect, RowFill, 14f);
            _vrAutoLabel = vrAuto.GetComponentInChildren<TextMeshProUGUI>();

            var diag = CreateButton(panel, "DiagBtn", "Diagnostics", 348f, 264f, 152f, 32f,
                AppState.ToggleDiagnostics, RowFill, 14f);
            _diagnosticsLabel = diag.GetComponentInChildren<TextMeshProUGUI>();


            // Exact playback rates sit directly under the refresh row; there
            // is no Speed heading, which keeps the lower rows compact.
            const float speedGridWidth = 480f;
            const float speedButtonWidth = 152f;
            const float speedButtonHeight = 30f;
            const float speedStep = 34f;

            // Display + app frame rate boost where the headset offers 100/120;
            // otherwise closest available / highest available refresh.
            var refresh100 = CreateButton(panel, "Refresh100Btn", "100 Hz", 20f, 329f, 152f, 38f,
                () => AppState.ToggleRefreshRate(100), RowFill, 15f);
            _refresh100Label = refresh100.GetComponentInChildren<TextMeshProUGUI>();

            var refresh120 = CreateButton(panel, "Refresh120Btn", "120 Hz", 184f, 329f, 152f, 38f,
                () => AppState.ToggleRefreshRate(120), RowFill, 15f);
            _refresh120Label = refresh120.GetComponentInChildren<TextMeshProUGUI>();
            var speedY = 372f;

            for (var i = 0; i < PlaybackSpeeds.Length; i++)
            {
                var speedValue = PlaybackSpeeds[i];
                var col = i % 3;
                var row = i / 3;
                var x = 20f + col * ((speedGridWidth - speedButtonWidth) / 2f);
                var y = speedY + row * speedStep;

                var button = CreateButton(panel, "Speed_" + SpeedName(speedValue), SpeedName(speedValue),
                    x, y, speedButtonWidth, speedButtonHeight, () => SetSpeedDirect(speedValue), RowFill, 14f);

                _speedButtons[speedValue] = button.GetComponentInChildren<TextMeshProUGUI>();
            }

            // Passthrough + per-video transparency. Passthrough reveals the
            // real world; transparency cuts out empty/background pixels from
            // an alpha-packed matte channel (red by default), source alpha, or
            // a picked colour key so foreground objects composite over the
            // headset camera passthrough.
            var ptY = 476f;

            var passthrough = CreateButton(panel, "PassthroughBtn", "Passthrough", 20f, ptY, 232f, 38f,
                AppState.TogglePassthrough, RowFill, 14.5f);
            _passthroughLabel = passthrough.GetComponentInChildren<TextMeshProUGUI>();

            var transparency = CreateButton(panel, "VideoTransparencyBtn", "Alpha-packed VR", 268f, ptY, 232f, 38f,
                AppState.ToggleVideoTransparency, RowFill, 14.5f);
            _videoTransparencyLabel = transparency.GetComponentInChildren<TextMeshProUGUI>();

            // Mode selector: Alpha-packed -> Source alpha -> Picked color.
            // While the feature is off the first press turns on the default
            // alpha-packed mode instead of silently cycling.
            var modeBtn = CreateButton(panel, "TransparencyModeBtn", "Mode: Alpha-packed", 20f, 522f, 232f, 44f,
                OnTransparencyModeClicked, RowFill, 14f);
            _transparencyModeLabel = modeBtn.GetComponentInChildren<TextMeshProUGUI>();

            // Alpha-packed matte channel: red by convention, green/blue/luma
            // for other packings.
            var channelBtn = CreateButton(panel, "TransparencyChannelBtn", "Channel: Red", 268f, 522f, 232f, 44f,
                AppState.CyclePackedChannel, RowFill, 14f);
            _packedChannelLabel = channelBtn.GetComponentInChildren<TextMeshProUGUI>();

            // Polarity of the packed matte: off = dark empty background.
            var invertBtn = CreateButton(panel, "TransparencyInvertBtn", "Invert matte", 20f, 570f, 232f, 42f,
                AppState.TogglePackedInvert, RowFill, 14f);
            _packedInvertLabel = invertBtn.GetComponentInChildren<TextMeshProUGUI>();

            var keyPick = CreateButton(panel, "TransparencyPickColor", "Pick color", 268f, 570f, 232f, 42f,
                ToggleTransparencyEyedropper, RowFill, 14f);
            _transparencyKeyLabel = keyPick.GetComponentInChildren<TextMeshProUGUI>();
            _transparencyKeyButton = keyPick;
            _transparencyKeyBackground = keyPick.targetGraphic as Image;

            // Matte level / key strength sits on its own row above the faders.
            var keyTol = EqFader.CreateKeyStrength(panel, "Matte level", 41, 20f, 618f, 480f);
            keyTol.Set(AppState.VideoTransparencyKeyTolerance);
            _transparencyKeyFader = keyTol;      // register last; shared list has fixed indices

            // Edge softness — width of the key/matte transition band.
            var edgeSoft = EqFader.Create(panel, "Edge softness", 46, 664f, 0f, 1f, 20f, 480f);
            edgeSoft.Set(AppState.ChromaKeyEdgeSoftness);
            _pictureFaders.Add(edgeSoft);

            // Area priority — 8-connected area priority. 0 = off.
            var areaPrio = EqFader.Create(panel, "Area priority", 47, 710f, 0f, 1f, 20f, 480f);
            areaPrio.Set(AppState.ChromaKeyAreaPriority);
            _pictureFaders.Add(areaPrio);

            // Auto-Convergence toggle: the analyzer aligns the eyes when
            // the source is shifted, and the smoothed shift is applied by
            // the video shaders.
            var acY = 756f;
            var ac = CreateButton(panel, "AutoConvergenceBtn", "Auto-Convergence: OFF", 20f, acY, 480f, 38f,
                AppState.ToggleAutoConvergence, RowFill, 15f);
            _autoConvergenceLabel = ac.GetComponentInChildren<TextMeshProUGUI>();
            var acHint = CreateText(panel, "AutoConvergenceHint", "Aligns the eyes when the source is shifted", 12.5f,
                TextAlignmentOptions.Center, Dim);
            PlaceTopLeft(acHint.rectTransform, 20f, 800f, 480f, 18f);

            _picturePanel = go;
            go.SetActive(false);

            RefreshPictureLabels();
        }

        /// <summary>
        /// Visuals wing opened together with Night. Sharpness / saturation /
        /// contrast / gamma live here instead of in Mods.
        /// </summary>
        private void BuildVisualsTab(RectTransform root)
        {
            var go = new GameObject("VisualsTab", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(root, false);
            var panel = (RectTransform)go.transform;
            PlaceTopLeft(panel, -536f, 24f, 520f, 696f);
            StylePanel(go, PanelFill, 16f);
            AngleWing(panel, false);

            var title = CreateText(panel, "VisualsTitle", "VISUALS", 24,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(title.rectTransform, 20f, 14f, 320f, 34f);

            CreateButton(panel, "CloseVisuals", "Close", 390f, 14f, 110f, 30f,
                () => { if (_visualsPanel != null) _visualsPanel.SetActive(false); }, RowFill, 14f);

            CreateGradientBar(panel, "VisualsGlow", 20f, 50f, 480f, 2f);

            var sharp = EqFader.Create(panel, "Sharpening", 20, 66f, 0f, 1f);
            sharp.Set(AppState.Sharpness);
            _pictureFaders.Add(sharp);

            var sat = EqFader.Create(panel, "Saturation", 21, 118f, 0.5f, 1.5f);
            sat.Set(AppState.Saturation);
            _pictureFaders.Add(sat);

            var contrast = EqFader.Create(panel, "Contrast", 22, 170f, 0.5f, 1.5f);
            contrast.Set(AppState.Contrast);
            _pictureFaders.Add(contrast);

            var gamma = EqFader.Create(panel, "Gamma", 23, 222f, 0.5f, 1.5f);
            gamma.Set(AppState.Gamma);
            _pictureFaders.Add(gamma);

            // Kaleidoscope is created in BuildNightTab to preserve shared
            // fader ordering; it is rendered + operated here in Visuals.
            // KaleidoscopeFaderSlot = 282.

            var flipH = CreateButton(panel, "FlipHorizontalBtn", "Flip horizontal", 20f, 336f, 152f, 34f,
                AppState.ToggleFlipHorizontal, RowFill, 13f);
            var flipV = CreateButton(panel, "FlipVerticalBtn", "Flip vertical", 184f, 336f, 152f, 34f,
                AppState.ToggleFlipVertical, RowFill, 13f);
            var rotate90 = CreateButton(panel, "Rotate90CwBtn", "Rotate 90°", 348f, 336f, 132f, 34f,
                AppState.Rotate90Clockwise, RowFill, 13f);
            // Keep compiler happy that the returned handles are real buttons;
            // styling matches the rest of Visuals rows.
            StyleRow(flipH, TextAlignmentOptions.Center);
            StyleRow(flipV, TextAlignmentOptions.Center);
            StyleRow(rotate90, TextAlignmentOptions.Center);

            // Сolor Isolation color coverage width (replaces Halation).
            var colorIsolationWidth = EqFader.Create(panel, "Сolor Isolation width", 42, 388f, 0f, 1f);
            colorIsolationWidth.Set(AppState.ColorIsolationWidth);
            _pictureFaders.Add(colorIsolationWidth);

            // Сolor Isolation: 0% is off; any higher value walks the kept hue
            // around the rainbow track.
            var colorIsolation = EqFader.CreateHue(panel, "Сolor Isolation", 43, 440f);
            colorIsolation.Set(AppState.ColorIsolationHue);
            _pictureFaders.Add(colorIsolation);

            // Blend between the untouched source and the Сolor Isolation filter.
            var colorIsolationMix = EqFader.Create(panel, "Сolor Isolation blend", 44, 492f, 0f, 1f);
            colorIsolationMix.Set(AppState.ColorIsolationMix);
            _pictureFaders.Add(colorIsolationMix);

            var tritone = CreateButton(panel, "TritoneBtn", "Tritone: OFF", 20f, 546f, 480f, 34f,
                () => { AppState.CycleTritone(); RefreshPictureLabels(); }, RowFill, 15f);
            _tritoneLabel = tritone.GetComponentInChildren<TextMeshProUGUI>();

            // Deband is a picture/colour filter, not a depth control: it was
            // moved out of 2D-3D TWEAKS into Visuals where it belongs.
            var deband = CreateButton(panel, "DebandBtn", "Deband: off", 20f, 588f, 480f, 34f,
                () => { AppState.CycleDeband(); RefreshPictureLabels(); }, RowFill, 15f);
            _debandLabel = deband.GetComponentInChildren<TextMeshProUGUI>();

            CreateImage(panel, "ResetPictureDivider", new Color(1f, 1f, 1f, 0.10f), 20f, 638f, 480f, 1f);

            // Controller hand visuals share the last row with Reset picture:
            // each press cycles Off -> Mittens -> Claws (input stays on the
            // controllers; this is purely what is drawn around them).
            var hands = CreateButton(panel, "HandsBtn", "Hands: Mittens", 20f, 648f, 236f, 40f,
                OnHandsClicked, RowFill, 14.5f);
            _handsLabel = hands.GetComponentInChildren<TextMeshProUGUI>();

            CreateButton(panel, "ResetPicture", "Reset picture", 264f, 648f, 236f, 40f,
                AppState.ResetPicture, RowFill, 14.5f);

            _visualsPanel = go;
            go.SetActive(false);
        }
        /// <summary>
        /// Night-filter wing. It shares the picture fader plumbing: every
        /// slider is an EqFader with band 30+, and ApplyPictureFader maps the
        /// bands to the night setters, so dragging/beam targeting already
        /// works exactly like the picture sliders.
        /// </summary>
        /// <summary>
        /// Visuals + Night wing. The original four picture controls live in
        /// Visuals; Night adds darkening, colour, flashlight and combinable
        /// Neon / IR / HDR styles with their own hue/contrast controls.
        /// </summary>
        private void BuildNightTab(RectTransform root)
        {
            var go = new GameObject("NightTab", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(root, false);
            var panel = (RectTransform)go.transform;
            PlaceTopLeft(panel, CanvasWidth + 16f, 24f, 520f, 696f);
            StylePanel(go, PanelFill, 16f);
            AngleWing(panel, true);

            var title = CreateText(panel, "NightTitle", "FILTERS", 24,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(title.rectTransform, 20f, 14f, 320f, 34f);

            CreateButton(panel, "CloseNight", "Close", 390f, 14f, 110f, 30f,
                () => SetNightTab(false), RowFill, 14f);

            CreateGradientBar(panel, "NightGlowBar", 20f, 50f, 480f, 2f);

            var toggle = CreateButton(panel, "NightToggle", "Filter: OFF", 20f, 54f, 148f, 30f,
                AppState.ToggleNightFilter, RowFill, 15.5f);
            _nightToggleLabel = toggle.GetComponentInChildren<TextMeshProUGUI>();

            // Flashlight itself is a separate switch so Neon / IR / HDR can
            // be used without the cone (and without its depth cost).
            var flashToggle = CreateButton(panel, "NightFlashToggle", "Flashlight: ON", 174f, 54f, 158f, 30f,
                () => { AppState.ToggleNightFlashlight(); RefreshNightLabels(); }, RowFill, 13.5f);
            _nightFlashLabel = flashToggle.GetComponentInChildren<TextMeshProUGUI>();

            // Depth tracking for the flashlight runs the depth neural network
            // even with 3D off, so it has its own opt-in switch.
            var flashDepth = CreateButton(panel, "NightFlashDepth", "Flash depth: OFF", 338f, 54f, 162f, 30f,
                () => { AppState.ToggleNightFlashDepth(); RefreshNightLabels(); }, RowFill, 13.5f);
            _nightFlashDepthLabel = flashDepth.GetComponentInChildren<TextMeshProUGUI>();

            var styleNames = new[] { "Neon", "IR", "HDR" };
            var styleFlags = new[] { AppState.NightStyleNeon, AppState.NightStyleIr, AppState.NightStyleHdr };

            for (var i = 0; i < styleNames.Length; i++)
            {
                var flag = styleFlags[i];
                var button = CreateButton(panel, "NightStyle" + i, styleNames[i],
                    20f + i * 98f, 92f, 90f, 30f,
                    () => { AppState.ToggleNightStyle(flag); RefreshNightLabels(); },
                    RowFill, 14.5f);

                _nightStyleLabels.Add(button.GetComponentInChildren<TextMeshProUGUI>());
            }

            // Separate switch for the flashlight origin: glasses (head) or
            // the pointing ray of the right Touch controller.
            var flashSource = CreateButton(panel, "NightFlashSource", "Source: Head", 316f, 92f, 184f, 30f,
                () => { AppState.ToggleNightFlashSource(); RefreshNightLabels(); }, RowFill, 13.5f);
            _nightFlashSourceLabel = flashSource.GetComponentInChildren<TextMeshProUGUI>();

            var names = new[]
            {
                "Darkness", "Colour", "Brightness", "Beam diameter", "Look mix", "Kaleidoscope",
                "Neon fill hue", "Neon line hue", "IR fill hue", "IR contrast", "Flashlight height"
            };
            var bands = new[] { 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40 };
            var mins = new[] { 0f, 0f, 0.2f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f };
            var maxes = new[] { 1f, 1f, 2f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f };
            var values = new[]
            {
                AppState.NightDarken, AppState.NightTint, AppState.NightBrightness,
                AppState.NightBeam, AppState.NightMix, AppState.NightGlow,
                AppState.NightNeonFillHue, AppState.NightNeonLineHue,
                AppState.NightIrHue, AppState.NightIrContrast, AppState.NightFlashHeight
            };

            // Beam diameter and Flashlight height share row 292; the remaining
            // rows stay compact, and Hue sits below a separator near the bottom.
            var nightYs = new[] { 142f, 192f, 242f, 292f, 342f, 392f, 392.6f, 442.6f, 492.6f, 542.6f, 292f };

            for (var i = 0; i < names.Length; i++)
            {
                var compact = bands[i] == 33 || bands[i] == 40;
                var faderX = bands[i] == 40 ? 265.6f : 45.6f;
                var fader = EqFader.Create(panel, names[i], bands[i], nightYs[i], mins[i], maxes[i],
                    faderX, compact ? 208f : 428f);
                fader.Set(values[i]);
                _pictureFaders.Add(fader);

                if (names[i] == "Kaleidoscope" && _visualsPanel != null)
                {
                    // Render in Visuals while keeping _pictureFaders order.
                    var visualsRoot = (RectTransform)_visualsPanel.transform;
                    fader.root.SetParent(visualsRoot, false);
                    PlaceTopLeft(fader.root, 20f, 282f, 428f, 46f);
                }
            }

            // Visual separation before the final global Hue fader, which is
            // raised slightly to keep the panel bottom compact.
            CreateImage(panel, "HueDivider", new Color(1f, 1f, 1f, 0.10f), 45.6f, 596f, 428f, 1f);

            // Global Hue is the final grade: it runs after every other
            // filter in both video shaders, regardless of panel order.
            var globalHue = EqFader.CreateHue(panel, "Hue", 45, 604f, 45.6f);
            globalHue.Set(AppState.GlobalHue);
            _pictureFaders.Add(globalHue);

            _nightPanel = go;
            go.SetActive(false);

            RefreshNightLabels();
        }



        private void RefreshNightLabels()
        {
            if (_nightButtonLabel != null)
            {
                _nightButtonLabel.text = "Visuals";
                SetToggleState(_nightButtonLabel, _visualsPanel != null && _visualsPanel.activeSelf);
            }

            if (_nightToggleLabel != null)
            {
                _nightToggleLabel.text = "Filter: " + (AppState.NightFilterEnabled ? "ON" : "OFF");
                SetToggleState(_nightToggleLabel, AppState.NightFilterEnabled);
            }

            if (_nightFlashLabel != null)
            {
                _nightFlashLabel.text = "Flashlight: " + (AppState.NightFlashlightEnabled ? "ON" : "OFF");
                SetToggleState(_nightFlashLabel, AppState.NightFlashlightEnabled);
            }

            if (_nightFlashDepthLabel != null)
            {
                _nightFlashDepthLabel.text = "Flash depth: " +
                    (AppState.NightFlashlightDepthEnabled ? "ON" : "OFF");
                SetToggleState(_nightFlashDepthLabel, AppState.NightFlashlightDepthEnabled);
            }

            if (_nightFlashSourceLabel != null)
            {
                _nightFlashSourceLabel.text = "Source: " + AppState.NightFlashSourceName;
                SetToggleState(_nightFlashSourceLabel, AppState.NightFlashSource == 1);
            }

            if (_nightStyleLabel != null)
                _nightStyleLabel.text = "LOOK: " + AppState.NightStyleName.ToUpperInvariant();

            var styleFlags = new[] { AppState.NightStyleNeon, AppState.NightStyleIr, AppState.NightStyleHdr };

            for (var i = 0; i < _nightStyleLabels.Count; i++)
            {
                var flag = i < styleFlags.Length ? styleFlags[i] : 0;
                SetToggleState(_nightStyleLabels[i], (AppState.NightStyle & flag) != 0);
            }

            // Look faders up by band, never by list index: Visuals adds new
            // sliders before the Night wing is built, so indices shift.
            FindPictureFader(30)?.Set(AppState.NightDarken);
            FindPictureFader(31)?.Set(AppState.NightTint);
            FindPictureFader(32)?.Set(AppState.NightBrightness);
            FindPictureFader(33)?.Set(AppState.NightBeam);
            FindPictureFader(34)?.Set(AppState.NightMix);
            FindPictureFader(35)?.Set(AppState.NightGlow);
            FindPictureFader(36)?.Set(AppState.NightNeonFillHue);
            FindPictureFader(37)?.Set(AppState.NightNeonLineHue);
            FindPictureFader(38)?.Set(AppState.NightIrHue);
            FindPictureFader(39)?.Set(AppState.NightIrContrast);
            FindPictureFader(40)?.Set(AppState.NightFlashHeight);
        }

        private EqFader FindPictureFader(int band)
        {
            for (var i = 0; i < _pictureFaders.Count; i++)
            {
                if (_pictureFaders[i].band == band)
                    return _pictureFaders[i];
            }

            return null;
        }

        // Key strength is stored in shader units 0..1 (linear from the slider).
        // No pow(1.5) gamma curve: tolerance maps 1:1 to shader chroma-distance units.
        // 100% on the fader maps to 0.7 in the shader: full tolerance is too
        // aggressive for most sources, so the fader tops out at a sane cut.
        private const float KeyStrengthMax = 0.7f;

        private static float KeyStrengthValueFromFraction(float fraction)
        {
            fraction = Mathf.Clamp01(fraction);
            return KeyStrengthMax * fraction;
        }

        private static float KeyStrengthFractionFromValue(float value)
        {
            value = Mathf.Clamp01(value / KeyStrengthMax);
            return value;
        }

        // ---------------------------------------------------------------
        // Encryption window
        //
        // The vault is a modal card rather than a wing: the folder column on
        // the left stays usable, so the destination folder is picked with the
        // ordinary browser (system folders cannot be reached because
        // NavigateTo already clamps everything to shared storage).
        // ---------------------------------------------------------------

        private void BuildVaultPanel(RectTransform root)
        {
            // Decrypted previews from a previous run are removed at launch.
            VaultSession.CleanTemp();

            var image = CreatePanel(root, "VaultPanel", 400f, 10f, 600f, 700f, PanelFill, 20f, true);
            var go = image.gameObject;
            var panel = (RectTransform)go.transform;
            panel.SetAsLastSibling();

            // Same orange-neon frame as the other protected/secure panels.
            var vaultRim = image.transform.Find("Rim").GetComponent<Image>();
            if (vaultRim != null) vaultRim.color = new Color(1f, 0.58f, 0.05f, 1f);

            var title = CreateText(panel, "VaultTitle", "ENCRYPTION", 24,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(title.rectTransform, 20f, 14f, 300f, 32f);

            CreateButton(panel, "VaultClose", "Close", 464f, 12f, 116f, 32f,
                () => SetVaultVisible(false), RowFill, 14f);

            _vaultTargetLabel = CreateText(panel, "VaultTarget", "No file selected", 18,
                TextAlignmentOptions.Left, TextMain);
            _vaultTargetLabel.overflowMode = TextOverflowModes.Ellipsis;
            PlaceTopLeft(_vaultTargetLabel.rectTransform, 20f, 52f, 560f, 22f);

            _vaultDestLabel = CreateText(panel, "VaultDest", "", 17,
                TextAlignmentOptions.Left, Dim);
            _vaultDestLabel.overflowMode = TextOverflowModes.Ellipsis;
            PlaceTopLeft(_vaultDestLabel.rectTransform, 20f, 76f, 560f, 20f);

            _vaultCodeLabel = CreateText(panel, "VaultCode", "_  _  _  _", 32,
                TextAlignmentOptions.Center, Color.white);
            PlaceTopLeft(_vaultCodeLabel.rectTransform, 20f, 98f, 560f, 44f);

            var keypad = new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "Clear", "0", "<" };

            for (var i = 0; i < keypad.Length; i++)
            {
                var key = keypad[i];
                var col = i % 3;
                var row = i / 3;
                CreateButton(panel, "VaultKey_" + key, key,
                    20f + col * 190f, 150f + row * 52f, 178f, 46f,
                    () => VaultKey(key), RowFill, key.Length > 1 ? 17f : 24f);
            }

            _vaultStatusLabel = CreateText(panel, "VaultStatus", "", 20,
                TextAlignmentOptions.TopLeft, TextDim);
            _vaultStatusLabel.textWrappingMode = TextWrappingModes.Normal;
            _vaultStatusLabel.overflowMode = TextOverflowModes.Overflow;
            PlaceTopLeft(_vaultStatusLabel.rectTransform, 20f, 358f, 560f, 50f);

            _vaultLiveButton = CreateButton(panel, "VaultModeLive", "Live",
                20f, 414f, 272f, 36f,
                () => SetVaultDecryptMode("temp"), RowFill, 15f).GetComponent<Image>();
            _vaultPermanentButton = CreateButton(panel, "VaultModePermanent", "Permanently",
                308f, 414f, 272f, 36f,
                () => SetVaultDecryptMode("full"), RowFill, 15f).GetComponent<Image>();

            _vaultHeaderModeButton = CreateButton(panel, "VaultModeHeader", "Fast",
                20f, 414f, 272f, 36f,
                () => SetVaultEncryptMode("header"), RowFill, 14.5f).GetComponent<Image>();
            _vaultFullModeButton = CreateButton(panel, "VaultModeFull", "Full Encryption",
                308f, 414f, 272f, 36f,
                () => SetVaultEncryptMode("full"), RowFill, 14.5f).GetComponent<Image>();

            _vaultOkButton = CreateButton(panel, "VaultOk", "OK",
                20f, 460f, 560f, 46f, VaultSubmit, ActiveFillBlue, 18f);
            _vaultOkButton.interactable = false;

            var progressBg = CreateImage(panel, "VaultProgressBg",
                new Color(1f, 1f, 1f, 0.10f), 20f, 516f, 560f, 8f);
            var progressFill = CreateImage(progressBg.rectTransform, "VaultProgressFill",
                AccentCyan, 0f, 0f, 0f, 8f);
            _vaultProgressFill = progressFill.rectTransform;
            _vaultProgressGroup = progressBg.gameObject;
            _vaultProgressGroup.SetActive(false);

            _vaultNote = CreateText(panel, "VaultNote",
                "Encrypting removes the original. Losing the 4-digit code means the file cannot be recovered.",
                18f, TextAlignmentOptions.TopLeft, Dim);
            _vaultNote.textWrappingMode = TextWrappingModes.Normal;
            _vaultNote.overflowMode = TextOverflowModes.Overflow;
            PlaceTopLeft(_vaultNote.rectTransform, 20f, 530f, 560f, 80f);

            var access = CreateButton(panel, "VaultAccess", "Allow storage access",
                20f, 628f, 560f, 34f, RequestVaultAccess, RowFill, 16f);
            _vaultAccessButton = access.gameObject;

            _vaultPanel = go;
            go.SetActive(false);
        }

        private void SetVaultVisible(bool visible)
        {
            if (_vaultPanel == null)
                return;

            // A running job owns the card: closing it would leave the poll
            // half-way through and the finished file would play unasked.
            if (!visible && _vaultJobActive)
            {
                VaultStatus("A job is running. Wait for it to finish.");
                return;
            }

            _vaultPanel.SetActive(visible);

            if (visible)
                _vaultPanel.transform.SetAsLastSibling();
        }

        /// <summary>Opens the vault card for a specific file (or clears it).</summary>
        private void OpenVault(MediaItem target, bool preferPermanent = false)
        {
            if (_vaultPanel == null)
                return;

            // Opening the card again while a job runs must not wipe the
            // pending action that the completion handler needs.
            if (_vaultJobActive)
            {
                SetVaultVisible(true);
                VaultStatus("A job is still running. Wait for it to finish.");
                return;
            }

            _vaultCloseToken++;

            _vaultTarget = target;
            _vaultAction = string.Empty;
            _vaultFirstCode = null;
            _vaultDigits = string.Empty;
            _vaultDecryptMode = preferPermanent && target != null && target.IsVault ? "full" : "temp";
            _vaultEncryptMode = "header";

            UpdateVaultCode();
            UpdateVaultTargetLabel();

            if (_vaultAccessButton != null)
                _vaultAccessButton.SetActive(!VaultBridge.HasAllFilesAccess());

            if (!VaultBridge.HasAllFilesAccess())
                VaultStatus("Storage access is off. Press Allow storage access below, grant it, then come back.");
            else
                SetVaultPrompt();

            UpdateVaultControls();
            SetVaultVisible(true);
        }

        private string ActiveVaultSource(string playbackPath)
        {
            if (string.IsNullOrEmpty(playbackPath))
                return null;

            if (_vaultLivePaths.TryGetValue(playbackPath, out var liveSource))
                return liveSource;

            foreach (var pair in _vaultTempPaths)
            {
                if (string.Equals(pair.Value, playbackPath, StringComparison.OrdinalIgnoreCase))
                    return pair.Key;
            }

            return null;
        }

        private MediaItem CurrentVaultCandidate()
        {
            var path = _imageMode ? _imagePath : (_video != null ? _video.CurrentPath : null);

            // Map a Live loopback stream URL or a temp decrypted copy back to
            // the encrypted original so Encrypt targets that file.
            var vaultSource = ActiveVaultSource(path);
            if (!string.IsNullOrEmpty(vaultSource) && File.Exists(vaultSource))
            {
                return new MediaItem
                {
                    Path = vaultSource,
                    DisplayName = Path.GetFileNameWithoutExtension(vaultSource),
                    IsImage = _imageMode,
                    IsVault = true
                };
            }

            // A temp decrypted copy is not a file the user may encrypt again;
            // the Encrypt button targets the original picked in the browser.
            if (string.IsNullOrEmpty(path) || VaultSession.IsTempPath(path) || !File.Exists(path))
                return null;

            return new MediaItem
            {
                Path = path,
                DisplayName = Path.GetFileNameWithoutExtension(path),
                IsImage = _imageMode,
                IsVault = path.EndsWith(".a180", StringComparison.OrdinalIgnoreCase) ||
                          path.EndsWith(".a180h", StringComparison.OrdinalIgnoreCase)
            };
        }

        private void UpdateVaultTargetLabel()
        {
            if (_vaultTargetLabel != null)
            {
                _vaultTargetLabel.text = _vaultTarget == null
                    ? "No file selected"
                    : Truncate((_vaultTarget.IsVault ? "Encrypted: " : "File: ") +
                               _vaultTarget.DisplayName, 56);
            }

            if (_vaultDestLabel != null)
                _vaultDestLabel.text = "Destination: " + _folderPath;
        }

        private void UpdateVaultCode()
        {
            if (_vaultCodeLabel != null)
            {
                var text = string.Empty;

                for (var i = 0; i < 4; i++)
                {
                    text += i < _vaultDigits.Length ? "*" : "_";

                    if (i < 3)
                        text += "  ";
                }

                _vaultCodeLabel.text = text;
            }

            UpdateVaultControls();
        }

        /// <summary>Updates OK / mode buttons; does not touch the message.</summary>
        private void UpdateVaultControls()
        {
            var ready = VaultSession.IsCode(_vaultDigits);
            var encrypted = _vaultTarget != null && _vaultTarget.IsVault;

            if (_vaultOkButton != null)
                _vaultOkButton.interactable = ready && !_vaultJobActive && _vaultTarget != null;

            if (_vaultLiveButton != null)
            {
                _vaultLiveButton.gameObject.SetActive(encrypted);
                _vaultLiveButton.color = _vaultDecryptMode == "temp" ? ActiveFillBlue : RowFill;
            }

            if (_vaultPermanentButton != null)
            {
                _vaultPermanentButton.gameObject.SetActive(encrypted);
                _vaultPermanentButton.color = _vaultDecryptMode == "full" ? ActiveFillBlue : RowFill;
            }

            if (_vaultHeaderModeButton != null)
            {
                _vaultHeaderModeButton.gameObject.SetActive(!encrypted);
                _vaultHeaderModeButton.color = _vaultEncryptMode == "header" ? ActiveFillBlue : RowFill;
            }

            if (_vaultFullModeButton != null)
            {
                _vaultFullModeButton.gameObject.SetActive(!encrypted);
                _vaultFullModeButton.color = _vaultEncryptMode == "full" ? ActiveFillBlue : RowFill;
            }

            if (_vaultNote != null)
            {
                _vaultNote.text = encrypted
                    ? "Live plays this file straight from the encrypted original, without copying it; " +
                      "large films start at once. Permanently restores the file and removes the encrypted copy."
                    : (_vaultEncryptMode == "full"
                        ? "Full Encryption: slower but total. "
                        : "Fast. ") +
                      "Encrypting removes the original. Losing the 4-digit code means the file cannot " +
                      "be recovered. Four digits keep files away from casual eyes, not a determined attacker.";
            }
        }

        private void SetVaultEncryptMode(string mode)
        {
            if (_vaultJobActive)
                return;

            _vaultEncryptMode = mode == "full" ? "full" : "header";
            UpdateVaultControls();
        }

        private void SetVaultPrompt()
        {
            if (_vaultJobActive)
                return;

            string prompt;

            if (_vaultTarget == null)
                prompt = "Choose a file in the browser, or start a video first.";
            else if (_vaultTarget.IsVault)
                prompt = "Enter a 4-digit code to decrypt. Choose Live or Permanently.";
            else if (_vaultFirstCode == null)
                prompt = "Enter a 4-digit code to encrypt this file.";
            else
                prompt = "Enter the same code again to confirm.";

            VaultStatus(prompt);
        }

        private void VaultStatus(string message)
        {
            if (_vaultStatusLabel != null)
                _vaultStatusLabel.text = message;
        }

        private void VaultKey(string key)
        {
            if (_vaultJobActive)
                return;

            if (key == "Clear")
            {
                _vaultDigits = string.Empty;
                UpdateVaultCode();
                SetVaultPrompt();
                return;
            }

            if (key == "<")
            {
                if (_vaultDigits.Length > 0)
                    _vaultDigits = _vaultDigits.Substring(0, _vaultDigits.Length - 1);

                UpdateVaultCode();
                SetVaultPrompt();
                return;
            }

            if (_vaultDigits.Length >= 4)
                return;

            _vaultDigits += key;
            UpdateVaultCode();
            SetVaultPrompt();
        }

        private void SetVaultDecryptMode(string mode)
        {
            if (_vaultJobActive)
                return;

            _vaultDecryptMode = mode == "full" ? "full" : "temp";
            UpdateVaultControls();
        }

        /// <summary>The single OK button: encrypt confirmation, or Live / Permanently.</summary>
        private void VaultSubmit()
        {
            if (_vaultJobActive || !VaultSession.IsCode(_vaultDigits))
                return;

            if (!VaultBridge.IsAvailable)
            {
                VaultFailure("Encryption is unavailable in this build.");
                return;
            }

            if (_vaultTarget == null || !File.Exists(_vaultTarget.Path))
            {
                VaultFailure("The file no longer exists.");
                return;
            }

            if (_vaultTarget.IsVault)
            {
                _vaultAction = _vaultDecryptMode == "full" ? "full" : "temp";
                RunVaultDecrypt(_vaultAction == "full");
                return;
            }

            if (_vaultFirstCode == null)
            {
                _vaultFirstCode = _vaultDigits;
                _vaultDigits = string.Empty;
                UpdateVaultCode();
                SetVaultPrompt();
                return;
            }

            if (_vaultFirstCode != _vaultDigits)
            {
                VaultFailure("Encryption failed. The codes differ. Start again.");
                return;
            }

            var code = _vaultFirstCode;
            _vaultAction = "encrypt";

            if (!VaultSession.IsSafeDestination(_folderPath))
            {
                VaultFailure("Encryption failed. Pick a normal folder on the left as the destination first.");
                return;
            }

            if (!VaultBridge.HasAllFilesAccess())
                VaultStatus("If the write fails, press Allow storage access and try again.");

            StartVaultJob(VaultBridge.StartEncrypt(_vaultTarget.Path, _folderPath, code,
                _vaultEncryptMode == "full"));
        }

        private void RunVaultDecrypt(bool deleteSource)
        {
            if (_vaultTarget == null || !_vaultTarget.IsVault)
            {
                VaultFailure("Open an encrypted file from the browser first.");
                return;
            }

            if (!VaultSession.IsCode(_vaultDigits))
            {
                VaultFailure("Enter a 4-digit code on the keypad.");
                return;
            }

            var code = _vaultDigits;
            var sourceFolder = !string.IsNullOrEmpty(_folderPath)
                ? _folderPath
                : Path.GetDirectoryName(_vaultTarget.Path);

            if (!deleteSource && !_vaultTarget.IsImage)
            {
                // Live: keep the file encrypted and stream it through the
                // content provider. Nothing is copied, so even a multi-
                // gigabyte film starts instantly. (.a180 full encryption is
                // decrypted on the fly as well; seeking in a Live stream is
                // limited by the forward pipe.)
                VaultSession.Unlock(code, sourceFolder);

                // Refresh the vault rows so they leave the locked state and
                // show the restored names when the UI comes back.
                var folder = !string.IsNullOrEmpty(_folderPath) ? _folderPath : sourceFolder;

                if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
                    NavigateTo(folder);

                UpdateVaultTargetLabel();
                SetVaultVisible(false);

                var streamItem = _vaultTarget;

                _vaultAction = string.Empty;
                _vaultFirstCode = null;
                _vaultDigits = string.Empty;
                UpdateVaultCode();
                UpdateVaultControls();
                PlayVaultItem(streamItem);
                return;
            }

            var destination = deleteSource
                ? Path.GetDirectoryName(_vaultTarget.Path)
                : VaultSession.TempFolder;

            if (deleteSource && !VaultSession.IsSafeDestination(destination))
            {
                VaultFailure("Decryption failed. This folder cannot be written to.");
                return;
            }

            if (!deleteSource)
            {
                try
                {
                    Directory.CreateDirectory(VaultSession.TempFolder);
                }
                catch (Exception ex)
                {
                    VaultFailure("Decryption failed. Cannot create the temporary folder: " + ex.Message);
                    return;
                }

                // Live: unlock every matching file in this folder, but decrypt
                // only the file the user opened right now. Other matching rows
                // are ready and will be streamed/decrypted on demand, never
                // preloaded into RAM or disk in one batch.
                VaultSession.Unlock(code, sourceFolder);

                var folder = !string.IsNullOrEmpty(_folderPath) ? _folderPath : sourceFolder;

                if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
                    NavigateTo(folder);

                UpdateVaultTargetLabel();
            }

            StartVaultJob(VaultBridge.StartDecrypt(_vaultTarget.Path, code,
                destination, deleteSource));
        }

        private void VaultFailure(string message)
        {
            VaultStatus(message);
            _vaultDigits = string.Empty;
            _vaultFirstCode = null;
            _vaultAction = string.Empty;
            UpdateVaultCode();
            UpdateVaultControls();
            ScheduleVaultClose(2f);
        }

        private void ScheduleVaultClose(float seconds)
        {
            _vaultCloseToken++;
            var token = _vaultCloseToken;
            StartCoroutine(CloseVaultAfter(seconds, token));
        }

        private IEnumerator CloseVaultAfter(float seconds, int token)
        {
            yield return new WaitForSecondsRealtime(seconds);

            if (token == _vaultCloseToken && !_vaultJobActive)
                SetVaultVisible(false);
        }

        private void StartVaultJob(string result)
        {
            var operation = _vaultAction == "encrypt" ? "Encryption" : "Decryption";

            if (result == "started")
            {
                _vaultJobActive = true;
                _vaultCloseToken++;
                _vaultPollTimer = 0.15f;
                _vaultDigits = string.Empty;
                _vaultFirstCode = null;
                UpdateVaultCode();
                UpdateVaultControls();
                SetVaultProgress(0f);

                if (_vaultProgressGroup != null)
                    _vaultProgressGroup.SetActive(true);

                VaultStatus("Working… large files can take a while and keep the app responsive.");
                return;
            }

            // Anything that refused to start is a finished attempt: show why
            // briefly, then close the card just like a failed job would.
            string reason;

            switch (result)
            {
                case "bad-code": reason = "wrong code for this file."; break;
                case "busy": reason = "another encryption job is still running."; break;
                case "missing": reason = "the file no longer exists."; break;
                case "missing-dest": reason = "the destination folder is not writable."; break;
                case "not-vault": reason = "this file is not an encrypted vault file."; break;
                case "unavailable": reason = "encryption is unavailable in this build."; break;
                default: reason = result; break;
            }

            _vaultJobActive = false;
            _vaultAction = string.Empty;
            _vaultFirstCode = null;
            _vaultDigits = string.Empty;
            UpdateVaultCode();
            UpdateVaultControls();
            VaultStatus(operation + " failed: " + reason);
            ScheduleVaultClose(2f);
        }

        private void UpdateVaultJob()
        {
            if (!_vaultJobActive)
                return;

            _vaultPollTimer -= Time.unscaledDeltaTime;

            if (_vaultPollTimer > 0f)
                return;

            _vaultPollTimer = 0.2f;

            var fields = VaultBridge.JobStatus().Split('\u001f');

            if (fields.Length < 3)
                return;

            float.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture,
                out var progress);

            switch (fields[0])
            {
                case "running":
                    SetVaultProgress(progress);
                    VaultStatus($"Working: {Mathf.RoundToInt(progress * 100f)}%. The app stays usable.");
                    return;
                case "done":
                    FinishVaultJob(fields[2], fields.Length > 3 ? fields[3] : string.Empty);
                    return;
                case "error":
                    goto Failed; // shared cleanup + message
            }

            Failed:
            _vaultJobActive = false;

            if (_vaultProgressGroup != null)
                _vaultProgressGroup.SetActive(false);

            var operation = _vaultAction == "encrypt" ? "Encryption" : "Decryption";
            var failure = fields[2];
            _vaultAction = string.Empty;
            _vaultFirstCode = null;
            _vaultDigits = string.Empty;
            UpdateVaultCode();
            UpdateVaultControls();
            VaultStatus(operation + " failed: " + (string.IsNullOrEmpty(failure)
                ? "unknown error"
                : failure));
            ScheduleVaultClose(2f);
        }

        private void FinishVaultJob(string output, string note)
        {
            var action = _vaultAction;

            _vaultJobActive = false;

            if (_vaultProgressGroup != null)
                _vaultProgressGroup.SetActive(false);

            if (!string.IsNullOrEmpty(note))
                ShowToast("Note: " + note, 6f);

            if (action == "temp")
            {
                var tempSource = _vaultTarget != null ? _vaultTarget.Path : null;
                if (!string.IsNullOrEmpty(tempSource))
                    _vaultTempPaths[tempSource] = output;

                VaultStatus("Decryption succeeded.");
                PlayDecrypted(output, tempSource);
            }
            else
            {
                var wasEncrypt = action == "encrypt";
                var folder = string.IsNullOrEmpty(output) ? null : Path.GetDirectoryName(output);

                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                    folder = _folderPath;

                _vaultTarget = null;
                NavigateTo(folder);
                UpdateVaultTargetLabel();
                VaultStatus(wasEncrypt ? "Encryption succeeded." : "Decryption succeeded.");
                ShowToast(wasEncrypt ? "Encryption succeeded" : "Decryption succeeded", 2f);
                ScheduleVaultClose(2f);
            }

            _vaultAction = string.Empty;
            _vaultFirstCode = null;
            _vaultDigits = string.Empty;
            UpdateVaultCode();
            UpdateVaultControls();
        }

        private void PlayDecrypted(string path, string vaultSource = null)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return;

            if (!string.IsNullOrEmpty(vaultSource))
                _vaultTempPaths[vaultSource] = path;

            var item = new MediaItem
            {
                Path = path,
                DisplayName = Path.GetFileNameWithoutExtension(path),
                IsImage = MediaLibrary.IsImagePath(path)
            };

            SetVaultVisible(false);

            if (item.IsImage)
            {
                ShowImage(item);
            }
            else
            {
                ClearImage();
                _video.AudioOnlyHint = false;
                _playlist = new List<MediaItem>();
                _video.PlayFileAt(path, 0.0);
            }

            SetHidden(true);
            ShowToast("Decrypted preview: " + item.DisplayName, 4f);
        }

        private void SetVaultProgress(float fraction)
        {
            if (_vaultProgressFill == null)
                return;

            _vaultProgressFill.sizeDelta = new Vector2(560f * Mathf.Clamp01(fraction), 8f);
        }

        private void RequestVaultAccess()
        {
            var started = VaultBridge.RequestAccess();
            VaultStatus(started
                ? "Allow all-files access for this app, then come back and try again."
                : "Could not open the Android permission screen.");
        }

        private void RefreshPictureLabels()
        {
            if (_cropLabel != null)
            {
                _cropLabel.text = "Crop black bars";
                SetToggleState(_cropLabel, AppState.CropEnabled);
            }

            if (_cropAutoLabel != null)
            {
                _cropAutoLabel.text = "Auto re-scan";
                SetToggleState(_cropAutoLabel, AppState.CropAuto && AppState.CropEnabled);
            }

            foreach (var pair in _vrModeButtons)
            {
                SetToggleState(pair.Value, AppState.VrMode == pair.Key);
            }

            RefreshSpeedLabels();

            if (_vrFisheyeLabel != null)
            {
                _vrFisheyeLabel.text = "Fisheye 180";
                SetToggleState(_vrFisheyeLabel, AppState.VrFisheye);
            }

            if (_refresh100Label != null)
            {
                _refresh100Label.text = "100 Hz";
                SetToggleState(_refresh100Label, AppState.RefreshRate100);
            }

            if (_refresh120Label != null)
            {
                _refresh120Label.text = "120 Hz";
                SetToggleState(_refresh120Label, AppState.RefreshRate120);
            }

            if (_passthroughLabel != null)
            {
                _passthroughLabel.text = "Passthrough";
                SetToggleState(_passthroughLabel, AppState.Passthrough);
            }

            if (_videoTransparencyLabel != null)
            {
                _videoTransparencyLabel.text = AppState.VideoTransparencyKeyMode == AppState.TransparencyKeyAlphaPacked
                    ? "Alpha-packed VR" : "Transparency";
                SetToggleState(_videoTransparencyLabel, AppState.VideoTransparency);
            }

            var packedMode = AppState.VideoTransparencyKeyMode == AppState.TransparencyKeyAlphaPacked;

            if (_transparencyModeLabel != null)
            {
                _transparencyModeLabel.text = "Mode: " + AppState.VideoTransparencyKeyModeName;
                SetToggleState(_transparencyModeLabel, packedMode);
            }

            if (_packedChannelLabel != null)
            {
                _packedChannelLabel.text = "Channel: " + AppState.PackedChannelName;
                SetToggleState(_packedChannelLabel, packedMode);
            }

            if (_packedInvertLabel != null)
            {
                _packedInvertLabel.text = AppState.PackedInvert ? "Invert matte: ON" : "Invert matte";
                SetToggleState(_packedInvertLabel, packedMode && AppState.PackedInvert);
            }

            if (_autoConvergenceLabel != null)
            {
                _autoConvergenceLabel.text = AppState.AutoConvergence ? "Auto-Convergence: ON" : "Auto-Convergence: OFF";
                SetToggleState(_autoConvergenceLabel, AppState.AutoConvergence);
            }

            if (_transparencyKeyLabel != null)
            {
                _transparencyKeyLabel.text = "Pick color";
                RefreshTransparencyKeySwatch();
            }

            for (var i = 0; i < _pictureFaders.Count; i++)
            {
                if (_pictureFaders[i].band == 41)
                    _pictureFaders[i].Set(AppState.VideoTransparencyKeyTolerance);
            }

            if (_vrAutoLabel != null)
            {
                _vrAutoLabel.text = "VR auto-detect";
                SetToggleState(_vrAutoLabel, AppState.VrAutoDetect);
            }

            if (_diagnosticsLabel != null)
            {
                _diagnosticsLabel.text = "Diagnostics";
                SetToggleState(_diagnosticsLabel, AppState.DiagnosticsVisible);
            }

            if (_depthModeLabel != null)
            {
                _depthModeLabel.text = AppState.DepthModeName;
                // Highlight the selected mode (including Neural, mode 0) while
                // 3D is enabled; previously Neural was the only unhighlighted
                // mode because the old condition tested DepthMode != 0.
                SetToggleState(_depthModeLabel, AppState.ThreeDEnabled);
            }

            FindPictureFader(20)?.Set(AppState.Sharpness);
            FindPictureFader(21)?.Set(AppState.Saturation);
            FindPictureFader(22)?.Set(AppState.Contrast);
            FindPictureFader(23)?.Set(AppState.Gamma);
            FindPictureFader(42)?.Set(AppState.ColorIsolationWidth);
            FindPictureFader(43)?.Set(AppState.ColorIsolationHue);
            FindPictureFader(44)?.Set(AppState.ColorIsolationMix);
            FindPictureFader(45)?.Set(AppState.GlobalHue);
            FindPictureFader(61)?.Set(AppState.AudioVisualHue);

            if (_tritoneLabel != null)
            {
                var name = AppState.TritoneMode switch
                {
                    1 => "NEON CYAN",
                    2 => "EMERALD",
                    3 => "PEACH",
                    _ => "OFF"
                };
                _tritoneLabel.text = "Tritone: " + name;
                SetToggleState(_tritoneLabel, AppState.TritoneMode != 0);
            }

            if (_debandLabel != null)
            {
                _debandLabel.text = "Deband: " +
                    (AppState.Deband < 0.25f ? "off" : AppState.Deband < 0.75f ? "subtle" : "strong");
                SetToggleState(_debandLabel, AppState.Deband >= 0.25f);
            }

            if (_handsLabel != null)
            {
                _handsLabel.text = "Hands: " + AppState.HandVisualName;
                SetToggleState(_handsLabel, AppState.HandVisual != HandVisualMode.Off);
            }

            RefreshDepthRowVisibility();

            RefreshNightLabels();

            FindPictureFader(41)?.SetLabel(packedMode ? "Matte level" : "Key strength");
            FindPictureFader(46)?.Set(AppState.ChromaKeyEdgeSoftness);
            FindPictureFader(47)?.Set(AppState.ChromaKeyAreaPriority);
        }

        /// <summary>
        /// Shows the active transparency key colour as the key button's own
        /// swatch while picked-colour mode is active. Other modes keep the
        /// ordinary row styling so the button reads as a plain eyedropper.
        /// </summary>
        private void RefreshTransparencyKeySwatch()
        {
            var picked = AppState.TransparencyKeyColor;
            picked.a = 1f;
            var pickedMode = AppState.VideoTransparencyKeyMode == AppState.TransparencyKeyPickedColor;

            if (_transparencyKeyBackground != null)
                _transparencyKeyBackground.color = pickedMode ? picked : RowFill;

            if (_transparencyKeyButton != null)
            {
                var colors = _transparencyKeyButton.colors;
                colors.normalColor = Color.white;
                colors.highlightedColor = pickedMode ? Color.white : new Color(1.28f, 1.38f, 1.62f, 1f);
                colors.pressedColor = pickedMode ? Color.white : new Color(0.72f, 0.82f, 1f, 1f);
                colors.selectedColor = Color.white;
                colors.disabledColor = pickedMode ? Color.white : new Color(0.78f, 0.78f, 0.78f, 0.5f);
                colors.colorMultiplier = 1f;
                colors.fadeDuration = 0.08f;
                _transparencyKeyButton.colors = colors;
            }

            var ink = pickedMode ? (picked.grayscale > 0.55f ? Color.black : Color.white) : TextMain;

            if (_transparencyKeyLabel != null)
                _transparencyKeyLabel.color = ink;

            if (_transparencyKeyButton != null)
            {
                var graphics = _transparencyKeyButton.GetComponentsInChildren<Image>(true);
                for (var i = 0; i < graphics.Length; i++)
                {
                    var graphic = graphics[i];
                    if (graphic == null || graphic == _transparencyKeyBackground ||
                        graphic.name == "Rim")
                        continue;
                    if (graphic.name == "Icon" || graphic.name == "Glyph")
                        graphic.color = ink;
                }
            }
        }

        private static string LabelPercent(float value) =>
            value < 0.01f ? "off" : $"{value * 100f:0}%";

        /// <summary>
        /// Compact modal shown when a long film has a stored position. It is
        /// a child of the main panel so it scales and moves with it.
        /// </summary>
        private void BuildResumePrompt(RectTransform root)
        {
            var image = CreatePanel(root, "ResumePrompt", 280f, 212f, 540f, 268f, PanelFill, 18f, true);
            var go = image.gameObject;
            var panel = (RectTransform)go.transform;
            panel.SetAsLastSibling();

            // Orange-neon frame, matching the Directory / protected windows.
            var resumeRim = image.transform.Find("Rim").GetComponent<Image>();
            if (resumeRim != null) resumeRim.color = new Color(1f, 0.58f, 0.05f, 1f);

            _resumeTitle = CreateText(panel, "ResumeTitle", "CONTINUE WATCHING", 20,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(_resumeTitle.rectTransform, 22f, 22f, 490f, 30f);

            _resumeName = CreateText(panel, "ResumeName", "", 18, TextAlignmentOptions.Left, TextMain);
            _resumeName.overflowMode = TextOverflowModes.Ellipsis;
            PlaceTopLeft(_resumeName.rectTransform, 22f, 60f, 496f, 28f);

            _resumeTime = CreateText(panel, "ResumeTime", "", 22, TextAlignmentOptions.Left,
                Color.white);
            PlaceTopLeft(_resumeTime.rectTransform, 22f, 94f, 496f, 34f);

            CreateButton(panel, "ResumeYes", "Resume", 22f, 152f, 230f, 50f,
                () => PlayResumeChoice(true), ActiveFillBlue, 18f);

            CreateButton(panel, "ResumeNo", "Start over", 288f, 152f, 230f, 50f,
                () => PlayResumeChoice(false), RowFill, 18f);

            CreateButton(panel, "ResumeCancel", "Cancel", 22f, 212f, 496f, 32f,
                HideResumePrompt, RowFill, 15f);

            _resumePanel = go;
            go.SetActive(false);
        }

        private void ShowResumePrompt(MediaItem item, double seconds)
        {
            if (_resumePanel == null)
            {
                PlayWithResume(item, seconds);
                return;
            }

            _resumeItem = item;
            _resumeSeconds = seconds;
            _resumeName.text = item.DisplayName;
            _resumeTime.text = $"Resume at {Clock(seconds)}?";

            _resumePanel.SetActive(true);
            _resumePanel.transform.SetAsLastSibling();
        }

        private void HideResumePrompt()
        {
            if (_resumePanel != null)
                _resumePanel.SetActive(false);

            _resumeItem = null;
            _resumeSeconds = 0.0;
        }

        private void PlayResumeChoice(bool resume)
        {
            var item = _resumeItem;
            var seconds = resume ? _resumeSeconds : 0.0;

            if (!resume && item != null)
            {
                var key = AppState.ProgressKeyFor(item.Path, item.SizeBytes);
                if (!string.IsNullOrEmpty(key))
                    AppState.ClearProgress(key);
                AppState.ClearProgress(item.Path);
            }

            HideResumePrompt();

            if (item != null)
                PlayWithResume(item, seconds);
        }

        /// <summary>
        /// Starts an item after the resume prompt (or from the start) through
        /// the same source handler Play() uses, so remote sources get their
        /// stream URL and resume seek instead of a raw smb:// / webdav:// path.
        /// </summary>
        private void PlayWithResume(MediaItem item, double seconds)
        {
            if (item == null)
                return;

            if (MediaServer.IsVirtual(item.Path))
            {
                PlayMediaServer(item);
                return;
            }

            if (SshFs.IsSftp(item.Path))
            {
                PlaySftp(item, seconds);
                return;
            }

            if (SmbFs.IsSmb(item.Path))
            {
                PlaySmb(item, seconds);
                return;
            }

            if (NfsFs.IsNfs(item.Path))
            {
                PlayNfs(item, seconds);
                return;
            }

            if (WebDavFs.IsWebDav(item.Path) || HttpFs.IsHttp(item.Path))
            {
                PlayRemote(item, seconds, false);
                return;
            }

            StartPlayback(item, seconds);
        }

        private void SetTracksTab(bool open)
        {
            CloseWings();

            if (!open)
                return;

            if (_tracksPanel != null)
                _tracksPanel.SetActive(true);

            RefreshTracksPanel();
        }

        private void BuildTracksTab(RectTransform root)
        {
            var go = new GameObject("TracksTab", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(root, false);
            var panel = (RectTransform)go.transform;
            PlaceTopLeft(panel, CanvasWidth + 16f, 24f, 520f, 840f);
            StylePanel(go, PanelFill, 16f);
            AngleWing(panel, true);

            var title = CreateText(panel, "TracksTitle", "TRACKS", 24, TextAlignmentOptions.Left,
                HeaderColor);
            PlaceTopLeft(title.rectTransform, 20f, 14f, 300f, 34f);

            CreateButton(panel, "BackFromTracks", "< Audio", 390f, 14f, 110f, 30f,
                () => SetAudioTab(true), RowFill, 14f);

            // Blu-ray ISO title / episode picker (also explains the limit for
            // other containers, which have a single title).
            CreateButton(panel, "TracksTitles", "Titles", 300f, 14f, 84f, 30f,
                ShowTitlePicker, RowFill, 14f);

            CreateGradientBar(panel, "TracksGlow", 20f, 50f, 480f, 2f);

            var audioHeader = CreateText(panel, "AudioHeader", "AUDIO", 16, TextAlignmentOptions.Left,
                HeaderColor);
            PlaceTopLeft(audioHeader.rectTransform, 20f, 58f, 200f, 24f);

            var subtitleHeader = CreateText(panel, "SubtitleHeader", "SUBTITLES", 16, TextAlignmentOptions.Left,
                HeaderColor);
            PlaceTopLeft(subtitleHeader.rectTransform, 20f, 317f, 300f, 20f);

            BuildAudioDelayControls(panel);
            BuildSubtitleControls(panel);
            BuildAutoSubsControls(panel);

            _tracksStatus = CreateText(panel, "TracksStatus", "", 12.5f, TextAlignmentOptions.TopLeft, Dim);
            PlaceTopLeft(_tracksStatus.rectTransform, 20f, 784f, 480f, 50f);

            _tracksContent = panel;
            _tracksPanel = go;
            go.SetActive(false);
        }

        /// <summary>
        /// Rebuilds the audio and subtitle rows. Called when a file finishes
        /// probing and whenever the tab is opened, so the highlighted track is
        /// always the one actually decoding.
        /// </summary>
        private void RefreshTracksPanel()
        {
            if (_tracksPanel == null || _tracksContent == null)
                return;

            foreach (var row in _trackRows)
            {
                if (row != null)
                    Destroy(row);
            }

            _trackRows.Clear();

            var audio = _video != null ? _video.AudioTracks : null;
            var subtitles = _video != null ? _video.SubtitleTracks : null;

            var audioCount = audio != null ? audio.Count : 0;
            var subtitleCount = subtitles != null ? subtitles.Count : 0;

            for (var i = 0; i < audioCount && i < 6; i++)
            {
                var index = i;
                var selected = _video.SelectedAudioOrdinal == index;
                var button = CreateButton(_tracksContent, "AudioTrack_" + i, audio[i].Label,
                    20f, 82f + i * 33f, 480f, 30f,
                    () => _video.SelectAudioTrack(index),
                    selected ? ActiveFillBlue : RowFill, 14.5f);

                _trackRows.Add(button.gameObject);
            }

            if (audioCount == 0)
            {
                var none = CreateText(_tracksContent, "NoAudio", "no separate audio tracks reported",
                    14.5f, TextAlignmentOptions.Left, Dim);
                PlaceTopLeft(none.rectTransform, 22f, 86f, 460f, 28f);
                _trackRows.Add(none.gameObject);
            }

            var off = CreateButton(_tracksContent, "SubtitleOff", "Off",
                20f, 339f, 480f, 28f,
                () => _video.SelectSubtitle(-1),
                _video != null && _video.SelectedSubtitleIndex < 0
                    ? ActiveFillBlue
                    : RowFill, 14.5f);
            _trackRows.Add(off.gameObject);

            const int maxVisibleSubtitles = 6;
            var visible = new List<int>();
            for (var i = 0; i < subtitleCount && visible.Count < maxVisibleSubtitles; i++)
                visible.Add(i);

            var selectedSubtitle = _video != null ? _video.SelectedSubtitleIndex : -1;
            if (selectedSubtitle >= maxVisibleSubtitles && selectedSubtitle < subtitleCount)
                visible[visible.Count - 1] = selectedSubtitle;

            for (var k = 0; k < visible.Count; k++)
            {
                var index = visible[k];
                var selected = selectedSubtitle == index;
                var column = k % 2;
                var row = k / 2;
                var button = CreateButton(_tracksContent, "SubtitleTrack_" + index, subtitles[index].Label,
                    20f + column * 244f, 371f + row * 28f, 236f, 25f,
                    () => _video.SelectSubtitle(index),
                    selected ? ActiveFillBlue : RowFill, 13.5f);

                _trackRows.Add(button.gameObject);
            }

            if (subtitleCount == 0)
            {
                var none = CreateText(_tracksContent, "NoSubs",
                    "no embedded or sidecar subtitles found",
                    14.5f, TextAlignmentOptions.Left, Dim);
                PlaceTopLeft(none.rectTransform, 22f, 375f, 460f, 26f);
                _trackRows.Add(none.gameObject);
            }

            if (_tracksStatus != null)
            {
                var direct = _video != null && _video.UsesExternalAudio;
                var more = audioCount > 6 ? $"\n{audioCount - 6} more audio track(s) not shown." : string.Empty;
                var hiddenSubs = subtitleCount - visible.Count;
                var moreSubs = hiddenSubs > 0 ? $"  ({hiddenSubs} more subtitle track(s) not shown)" : string.Empty;
                var note = direct
                    ? "AC-3 / E-AC-3: direct decode, DSP EQ/reverb/limiter."
                    : "Audio: Unity player.";
                var error = MediaBridge.IsAvailable ? MediaBridge.LastError : "media bridge unavailable";

                _tracksStatus.text = $"{audioCount} audio, {subtitleCount} subtitle track(s).{moreSubs}\n" +
                                     note + more +
                                     (string.IsNullOrEmpty(error) ? string.Empty : "\n" + error);
            }

            RefreshSubtitleControls();
            RefreshAutoSubsLabels();
        }

        private int FaderIndex(GameObject hit)
        {
            var audioOpen = _audioPanel != null && _audioPanel.activeSelf;
            var depthOpen = _depthPanel != null && _depthPanel.activeSelf;
            var tracksOpen = _tracksPanel != null && _tracksPanel.activeSelf;

            if ((!audioOpen && !depthOpen && !tracksOpen) || hit == null)
                return -1;

            for (var i = 0; i < _faders.Count; i++)
            {
                if (hit.transform.IsChildOf(_faders[i].root))
                    return i;
            }

            return -1;
        }

        private int PictureFaderIndex(GameObject hit)
        {
            var pictureOpen = _picturePanel != null && _picturePanel.activeSelf;
            var visualsOpen = _visualsPanel != null && _visualsPanel.activeSelf;
            var nightOpen = _nightPanel != null && _nightPanel.activeSelf;
            var visualizerOpen = _visualizerPanel != null && _visualizerPanel.activeSelf;

            if ((!pictureOpen && !visualsOpen && !nightOpen && !visualizerOpen) || hit == null)
                return -1;

            for (var i = 0; i < _pictureFaders.Count; i++)
            {
                if (hit.transform.IsChildOf(_pictureFaders[i].root))
                    return i;
            }

            return -1;
        }

        private void ApplyPictureFader(int index)
        {
            if (index < 0 || index >= _pictureFaders.Count)
                return;

            var fader = _pictureFaders[index];

            if (!PointerToLocal(fader.track, out var local))
                return;

            var fraction = Mathf.Clamp01(local.x / Mathf.Max(1f, fader.track.rect.width));
            var value = fader.KeyStrength
                ? KeyStrengthValueFromFraction(fraction)
                : Mathf.Lerp(fader.Min, fader.Max, fraction);

            switch (fader.band)
            {
                case 20: AppState.SetSharpness(value, false); break;
                case 21: AppState.SetSaturation(value, false); break;
                case 22: AppState.SetContrast(value, false); break;
                case 23: AppState.SetGamma(value, false); break;
                case 30: AppState.SetNightDarken(value, false); break;
                case 31: AppState.SetNightTint(value, false); break;
                case 32: AppState.SetNightBrightness(value, false); break;
                case 33: AppState.SetNightBeam(value, false); break;
                case 34: AppState.SetNightMix(value, false); break;
                case 35: AppState.SetNightGlow(value, false); break;
                case 36: AppState.SetNightNeonFillHue(value, false); break;
                case 37: AppState.SetNightNeonLineHue(value, false); break;
                case 38: AppState.SetNightIrHue(value, false); break;
                case 39: AppState.SetNightIrContrast(value, false); break;
                case 40: AppState.SetNightFlashHeight(value, false); break;
                case 41: AppState.SetVideoTransparencyKeyTolerance(value, false); break;
                case 46: AppState.SetChromaKeyEdgeSoftness(value, false); break;
                case 47: AppState.SetChromaKeyAreaPriority(value, false); break;
                case 42: AppState.SetColorIsolationWidth(value, false); break;
                case 43: AppState.SetColorIsolationHue(value, false); break;
                case 44: AppState.SetColorIsolationMix(value, false); break;
                case 45: AppState.SetGlobalHue(value, false); break;
                case 60: AppState.SetAudioVisualReactivity(value, false); break;
                case 61: AppState.SetAudioVisualHue(value, false); break;
                default: AppState.SetGamma(value, false); break;
            }

            fader.Set(value);
        }

        private void ApplyFader(int index)
        {
            if (index < 0 || index >= _faders.Count)
                return;

            var fader = _faders[index];

            if (!PointerToLocal(fader.track, out var local))
                return;

            var fraction = Mathf.Clamp01(local.x / Mathf.Max(1f, fader.track.rect.width));
            var value = Mathf.Lerp(fader.Min, fader.Max, fraction);

            switch (fader.band)
            {
                case 3: AppState.SetReverbMix(value); break;
                case 4:
                case 5:
                case 6: AppState.SetReverbTone(fader.band - 4, value); break;
                case 7: AppState.SetIpd(value); break;

                case 9: AppState.SetGainBoost(value); break;
                case 10: AppState.SetSubtitleScale(value, false); break;
                case 50: DepthTuning.SetCutFar(value, false); break;
                case 51: DepthTuning.SetCutNear(value, false); break;
                case 52: DepthTuning.SetCutNoise(value, false); break;
                default: AppState.SetEq(fader.band, value); break;
            }

            fader.Set(value);
        }

        private sealed class EqFader
        {
            public readonly RectTransform root;
            public readonly RectTransform track;
            public readonly int band;
            public readonly float Min;
            public readonly float Max;
            public bool KeyStrength;

            private readonly RectTransform _fill;
            private readonly RectTransform _handle;
            private readonly TextMeshProUGUI _label;
            private readonly TextMeshProUGUI _value;

            private EqFader(RectTransform root, RectTransform track, RectTransform fill,
                RectTransform handle, TextMeshProUGUI label, TextMeshProUGUI value, int band, float min, float max)
            {
                this.root = root;
                this.track = track;
                this.band = band;
                Min = min;
                Max = max;
                _fill = fill;
                _handle = handle;
                _label = label;
                _value = value;
            }

            /// <summary>Renames the fader caption (e.g. Key strength vs Matte level).</summary>
            public void SetLabel(string text)
            {
                if (_label != null)
                    _label.text = text;
            }

            public static EqFader Create(Transform parent, string name, int band, float y,
                float min = -12f, float max = 12f, float x = 76f, float width = 428f)
            {
                var go = new GameObject("Eq_" + name, typeof(RectTransform), typeof(Image));
                go.transform.SetParent(parent, false);
                ApplyUiLayer(go, parent);

                var root = (RectTransform)go.transform;
                PlaceTopLeft(root, x, y, width, 46f);

                var image = go.GetComponent<Image>();
                image.color = RowFill;
                image.sprite = RoundedSprite(10);
                image.type = Image.Type.Sliced;
                image.raycastTarget = true;

                var compact = width < 400f;
                var labelX = compact ? 8f : 12f;
                var labelWidth = compact ? width * 0.62f - 8f : 190f;
                var valueX = compact ? width * 0.62f : 250f;
                var valueWidth = compact ? width * 0.38f - 8f : 166f;
                var trackX = compact ? 12f : 14f;
                var trackWidth = compact ? Mathf.Max(48f, width - 24f) : 400f;
                var handleX = compact ? 6f : 8f;

                var label = CreateText(root, "Band", name, compact ? 12f : 14.5f,
                    TextAlignmentOptions.Left, TextMain);
                PlaceTopLeft(label.rectTransform, labelX, 3f, labelWidth, 22f);

                var value = CreateText(root, "Value", "", compact ? 11f : 13.5f,
                    TextAlignmentOptions.Right, TextDim);
                PlaceTopLeft(value.rectTransform, valueX, 3f, valueWidth, 22f);

                CreateImage(root, "TrackBg", new Color(1f, 1f, 1f, 0.13f), trackX, 33f, trackWidth, 5f)
                    .raycastTarget = false;

                var fill = CreateImage(root, "Fill", AccentCyan, trackX, 33f, 2f, 5f);
                fill.sprite = RoundedSprite(3);
                fill.type = Image.Type.Sliced;
                fill.raycastTarget = false;

                var handle = CreateImage(root, "Handle", Color.white, handleX, 27f, 14f, 17f);
                handle.sprite = RoundedSprite(6);
                handle.type = Image.Type.Sliced;
                handle.raycastTarget = false;

                // Invisible hit strip: the fader is dragged by pointing at the
                // whole row, not by hitting the 5 px line precisely.
                var track = CreateImage(root, "Hit", new Color(0f, 0f, 0f, 0f), trackX, 24f, trackWidth, 20f);
                track.raycastTarget = true;

                return new EqFader(root, track.rectTransform, fill.rectTransform, handle.rectTransform,
                    label, value, band, min, max);
            }

            /// <summary>
            /// Hue selector: identical drag plumbing to an ordinary fader but
            /// the track paints the full rainbow, so the handle position
            /// directly shows the selected hue; 0 is off.
            /// </summary>
            public static EqFader CreateHue(Transform parent, string name, int band, float y, float x = 76f,
                float width = 428f)
            {
                var fader = Create(parent, name, band, y, 0f, 1f, x, width);

                var trackBg = rootFind(fader.root, "TrackBg").GetComponent<Image>();
                if (trackBg != null)
                {
                    trackBg.sprite = HueGradient();
                    trackBg.type = Image.Type.Simple;
                    trackBg.color = Color.white;
                }

                // Hide the cyan fill: it would cover the rainbow. The handle
                // alone marks the selected hue.
                var fill = rootFind(fader.root, "Fill").GetComponent<Image>();
                if (fill != null)
                    fill.color = new Color(1f, 1f, 1f, 0f);

                return fader;
            }

            // Narrow (half-width) slider. Travel is normalized 0..1 and mapped
            // directly to shader strength 0..1 (linear, no pow(1.5) curve).
            public static EqFader CreateKeyStrength(Transform parent, string name, int band, float x, float y, float width)
            {
                var fader = Create(parent, name, band, y, 0f, KeyStrengthMax);
                fader.KeyStrength = true;

                PlaceTopLeft(fader.root, x, y, width, 46f);

                float trackWidth = Mathf.Max(48f, width - 24f);
                var label = rootFind(fader.root, "Band").GetComponent<TextMeshProUGUI>();
                var value = rootFind(fader.root, "Value").GetComponent<TextMeshProUGUI>();

                PlaceTopLeft(label.rectTransform, 8f, 3f, width * 0.45f - 8f, 22f);
                PlaceTopLeft(value.rectTransform, width * 0.48f, 3f, width * 0.48f, 22f);
                label.fontSize = 12f;
                value.fontSize = 11f;
                value.alignment = TextAlignmentOptions.Right;

                PlaceTopLeft(fader.track, 12f, 24f, trackWidth, 20f);
                PlaceTopLeft(rootFind(fader.root, "TrackBg").GetComponent<RectTransform>(), 12f, 33f, trackWidth, 5f);
                PlaceTopLeft(rootFind(fader.root, "Fill").GetComponent<RectTransform>(), 12f, 33f, 2f, 5f);
                PlaceTopLeft(rootFind(fader.root, "Handle").GetComponent<RectTransform>(), 6f, 27f, 14f, 17f);

                return fader;
            }

            private static Transform rootFind(Transform root, string name) => root.Find(name);

            public void Set(float value)
            {
                var fraction = KeyStrength
                    ? KeyStrengthFractionFromValue(value)
                    : Mathf.Clamp01((value - Min) / Mathf.Max(0.001f, Max - Min));
                var trackWidth = Mathf.Max(1f, track.rect.width > 0.001f ? track.rect.width : 400f);
                var width = Mathf.Max(2f, trackWidth * fraction);
                var trackLeft = _fill.anchoredPosition.x;

                _fill.sizeDelta = new Vector2(width, 5f);
                PlaceTopLeft(_handle, trackLeft - 6f + width, 27f, 14f, 17f);

                if (KeyStrength)
                {
                    _value.text = $"{KeyStrengthFractionFromValue(value) * 100f:0}%";
                    return;
                }

                _value.text = band switch
                {
                    20 => value < 0.01f ? "off" : $"{value * 100f:0}%",
                    21 or 22 or 23 or 46 or 47 => $"{value * 100f:0}%",
                    42 => value < 0.005f ? "off" : $"{value * 100f:0}%",
                    43 => value < 0.005f ? "off" : $"Hue {value * 100f:0}%",
                    30 or 31 or 33 or 34 or 35 or 36 or 37 or 40 => $"{value * 100f:0}%",
                    32 => $"{value:0.00}x",
                    10 => $"{value:0.00}x",
                    38 or 39 => $"{value:0.00}",
                    50 or 51 or 52 => value < 0.005f ? "off" : $"{value * 100f:0}%",
                    60 => $"{value * 100f:0}%",
                    3 or 8 => $"{value * 100f:0}%",
                    7 => $"{value:0} mm",
                    _ => $"{(value >= 0f ? "+" : string.Empty)}{value:0.0} dB"
                };
            }
        }

        private void BuildTransport(RectTransform root)
        {
            // Transport sits directly under the seek bar. Icons are drawn from
            // plain Images because the headset TMP font has no media glyphs.
            var play = CreateButton(root, "PlayBtn", "", 78f, 56f, 64f, 46f, OnPlayClicked);
            _playLabel = play.GetComponentInChildren<TextMeshProUGUI>();
            _playLabel.gameObject.SetActive(false);

            var pauseRoot = CreateImage(play.transform, "PauseIcon", new Color(1f, 1f, 1f, 0f), 22f, 9f, 20f, 28f);
            CreateImage(pauseRoot.transform, "BarA", Color.white, 0f, 0f, 6f, 28f);
            CreateImage(pauseRoot.transform, "BarB", Color.white, 14f, 0f, 6f, 28f);
            _pauseIcon = pauseRoot;

            _playIcon = CreateImage(play.transform, "PlayIcon", Color.white, 20f, 9f, 24f, 28f);
            _playIcon.sprite = PlayGlyph();
            _playIcon.preserveAspect = true;

            var repeat = CreateButton(root, "RepeatBtn", "LOOP", 150f, 56f, 88f, 46f, OnLoopClicked, RowFill, 17f);
            _repeatLabel = repeat.GetComponentInChildren<TextMeshProUGUI>();

            // Previous sits first, then next. The bar is pulled away from the
            // triangle so the two shapes never read as one glyph.
            var prev = CreateButton(root, "PrevBtn", "", 246f, 56f, 64f, 46f, OnPrevClicked, RowFill);
            CreateImage(prev.transform, "Bar", Color.white, 16f, 13f, 4f, 20f);
            var prevIcon = CreateImage(prev.transform, "Icon", Color.white, 48f, 13f, 20f, 20f);
            prevIcon.sprite = PlayGlyph();
            prevIcon.preserveAspect = true;
            prevIcon.rectTransform.localScale = new Vector3(-1f, 1f, 1f);

            var next = CreateButton(root, "NextBtn", "", 318f, 56f, 64f, 46f, OnNextClicked, RowFill);
            var nextIcon = CreateImage(next.transform, "Icon", Color.white, 16f, 13f, 20f, 20f);
            nextIcon.sprite = PlayGlyph();
            nextIcon.preserveAspect = true;
            CreateImage(next.transform, "Bar", Color.white, 44f, 13f, 4f, 20f);

            var autoNext = CreateButton(root, "AutoNextBtn", "A.Play", 390f, 56f, 106f, 46f,
                OnAutoNextClicked, RowFill, 16f);
            _autoNextLabel = autoNext.GetComponentInChildren<TextMeshProUGUI>();

            var headLock = CreateButton(root, "HeadLockBtn", "Follow head: OFF",
                504f, 56f, 150f, 46f, AppState.ToggleHeadLock, RowFill, 16f);
            _headLockLabel = headLock.GetComponentInChildren<TextMeshProUGUI>();

            // Eco: strip rendering/DSP extras; playback + controls stay;
            // restore snapshot when off. One row with Follow head.
            var eco = CreateButton(root, "EcoBtn", "Eco", 703f, 56f, 64f, 46f,
                AppState.ToggleEco, RowFill, 15f);
            _ecoLabel = eco.GetComponentInChildren<TextMeshProUGUI>();

            // Square Help button with a "?" glyph, in the gap between Follow
            // head and Eco.
            CreateButton(root, "HelpBtn", "?", 658f, 58f, 42f, 42f, ShowHelp, RowFill, 24f);

            // Save a PNG of the current video frame into the folder open in
            // the explorer, right next to Eco.
            CreateButton(root, "ShotBtn", "Shot", 770f, 58f, 42f, 42f,
                CaptureVideoFrame, RowFill, 13f);

            BuildSeekBar(root);
        }

        // ---------------------------------------------------- frame screenshot

        /// <summary>
        /// Grabs the current video frame from the player's RenderTexture and
        /// saves it as a PNG into the folder currently open in the explorer.
        /// Name: first 4 characters of the media file name + "_" + playback
        /// position (m-ss or h-mm-ss).
        /// </summary>
        private void CaptureVideoFrame()
        {
            if (_imageMode)
            {
                ShowToast("No video frame: still image is shown.", 2.5f);
                return;
            }

            if (_video == null || _video.VideoTexture == null)
            {
                ShowToast("No video frame to capture.", 2.5f);
                return;
            }

            if (string.IsNullOrEmpty(_folderPath))
            {
                ShowToast("Open a folder in Explorer first.", 2.5f);
                return;
            }

            var source = _video.VideoTexture;
            var width = source.width;
            var height = source.height;
            if (width <= 0 || height <= 0)
            {
                ShowToast("No video frame to capture.", 2.5f);
                return;
            }

            byte[] png = null;
            var previous = RenderTexture.active;
            Texture2D readable = null;
            try
            {
                RenderTexture.active = source;
                readable = new Texture2D(width, height, TextureFormat.RGBA32, false, false);
                readable.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                readable.Apply(false, false);
                png = readable.EncodeToPNG();
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] Screenshot capture failed: " + ex);
                ShowToast("Screenshot failed: " + ex.Message, 3f);
                return;
            }
            finally
            {
                RenderTexture.active = previous;
                if (readable != null)
                    Destroy(readable);
            }

            if (png == null || png.Length == 0)
            {
                ShowToast("Screenshot failed.", 2.5f);
                return;
            }

            var mediaPath = _video.CurrentPath ?? "";
            var resolved = ResolveSourcePath(mediaPath);
            if (!string.IsNullOrEmpty(resolved))
                mediaPath = resolved;
            var fileName = BuildScreenshotFileName(mediaPath, _video.CurrentTime);
            SaveVideoScreenshot(png, fileName, _folderPath);
        }

        private static string BuildScreenshotFileName(string mediaPath, double seconds)
        {
            var name = "";
            try
            {
                var clean = (mediaPath ?? "").Replace('\\', '/');
                var cut = clean.IndexOfAny(new[] { '?', '#' });
                if (cut >= 0) clean = clean.Substring(0, cut);
                var slash = clean.LastIndexOf('/');
                if (slash >= 0) clean = clean.Substring(slash + 1);
                try { clean = Uri.UnescapeDataString(clean); } catch { }
                name = Path.GetFileNameWithoutExtension(clean) ?? "";
            }
            catch { name = ""; }

            var raw = name.Length <= 4 ? name : name.Substring(0, 4);
            var prefix = new System.Text.StringBuilder(4);
            for (var i = 0; i < raw.Length; i++)
            {
                var c = raw[i];
                prefix.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            }
            if (prefix.Length == 0)
                prefix.Append("video");

            var position = Clock(Math.Max(0.0, seconds)).Replace(':', '-');
            return prefix + "_" + position + ".png";
        }

        private static string UniqueLocalPath(string folder, string fileName, Func<string, bool> exists)
        {
            var path = Path.Combine(folder, fileName);
            if (!exists(path))
                return path;

            var stem = Path.GetFileNameWithoutExtension(fileName);
            var ext = Path.GetExtension(fileName);
            for (var i = 2; i < 1000; i++)
            {
                var candidate = Path.Combine(folder, stem + "_" + i + ext);
                if (!exists(candidate))
                    return candidate;
            }
            return Path.Combine(folder, stem + "_" + DateTime.Now.Ticks + ext);
        }

        private void SaveVideoScreenshot(byte[] png, string fileName, string folder)
        {
            folder = folder ?? "";
            var isSmb = SmbFs.IsSmb(folder);
            var isNfs = NfsFs.IsNfs(folder);
            var isWebDav = WebDavFs.IsWebDav(folder);
            var isSftp = SshFs.IsSftp(folder);

            if (isSmb || isNfs || isWebDav || isSftp)
            {
                var remotePath = isWebDav
                    ? WebDavFs.Combine(folder, fileName)
                    : isSftp
                        ? FileOps.Combine(folder, fileName)
                        : folder.TrimEnd('/') + "/" + fileName;
                StartCoroutine(UploadScreenshotRoutine(png, fileName, remotePath, folder, isSmb, isNfs, isSftp));
                return;
            }

            if (HttpFs.IsHttp(folder) || MediaServer.IsVirtual(folder))
            {
                ShowToast("Cannot save screenshots into this server folder.", 3f);
                return;
            }

            if (!VaultBridge.HasAllFilesAccess())
            {
                ShowToast("Grant All files access first (Encrypt button, then Allow storage access).", 3f);
                return;
            }

            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                ShowToast("Destination folder is unavailable.", 2.5f);
                return;
            }

            try
            {
                var path = UniqueLocalPath(folder, fileName, File.Exists);
                File.WriteAllBytes(path, png);
                ShowToast("Saved " + Path.GetFileName(path), 2.5f);
                if (string.Equals(_folderPath, folder, StringComparison.OrdinalIgnoreCase))
                    NavigateTo(_folderPath);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] Screenshot save failed: " + ex);
                ShowToast("Screenshot save failed: " + ex.Message, 3f);
            }
        }

        private IEnumerator UploadScreenshotRoutine(byte[] png, string fileName, string remotePath,
            string folderAtSave, bool isSmb, bool isNfs, bool isSftp = false)
        {
            var localPath = "";
            try
            {
                var tempDir = Path.Combine(Application.temporaryCachePath, "screenshots");
                Directory.CreateDirectory(tempDir);
                localPath = Path.Combine(tempDir, Guid.NewGuid().ToString("N") + "_" + fileName);
                File.WriteAllBytes(localPath, png);
            }
            catch (Exception ex)
            {
                ShowToast("Screenshot save failed: " + ex.Message, 3f);
                yield break;
            }

            ShowProcessing("Uploading screenshot...");

            if (isSmb) SmbFs.Prepare();
            if (isNfs) NfsFs.Prepare();

            var op = new RemoteOp();
            var localCapture = localPath;
            var remoteCapture = remotePath;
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
                        SmbFs.UploadFromLocal(localCapture, remoteCapture);
                    }
                    else if (isNfs)
                    {
                        attached = AndroidJNI.AttachCurrentThread() == 0;
                        if (!attached)
                            throw new InvalidOperationException("Could not attach NFS upload thread to JVM");
                        NfsFs.UploadFromLocal(localCapture, remoteCapture);
                    }
                    else if (isSftp)
                    {
                        SshFs.TryParse(remoteCapture, out var sftpPid, out var sftpRemote);
                        var up = SshFs.Upload(sftpPid, localCapture, sftpRemote);
                        if (!up.ok) throw new IOException(string.IsNullOrEmpty(up.error) ? "SFTP upload failed" : up.error);
                    }
                    else
                    {
                        WebDavFs.UploadFromLocal(localCapture, remoteCapture);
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
            { IsBackground = true, Name = "KuruScreenshotUpload" };
            thread.Start();

            while (!op.Done)
                yield return null;

            HideProcessing();
            try { File.Delete(localPath); } catch { }

            if (op.Error != null)
            {
                Debug.LogWarning("[KuruPlayer] Screenshot upload failed: " + op.Error);
                ShowToast("Screenshot upload failed: " + op.Error.Message, 3.5f);
                yield break;
            }

            ShowToast("Saved " + fileName, 2.5f);
            if (string.Equals(_folderPath, folderAtSave, StringComparison.OrdinalIgnoreCase))
                NavigateTo(_folderPath);
        }

        /// <summary>
        /// Progress bar. uGUI's Slider needs PointerEventData.pressEventCamera,
        /// which is read-only in this Unity version, so a world-space canvas
        /// cannot drive it from a custom pointer. The bar is therefore built by
        /// hand: the ray is intersected with the track rectangle and the
        /// fraction becomes the playback position.
        /// </summary>
        private void BuildSeekBar(RectTransform root)
        {
            var go = new GameObject("Seek", typeof(RectTransform));
            go.transform.SetParent(root, false);

            _seekRoot = (RectTransform)go.transform;

            // Strip at the top of the panel, ending before the settings
            // column (x = 824) so its frame never crosses the time readout.
            PlaceTopLeft(_seekRoot, 24f, 8f, 600f, 26f);

            var hitBox = CreateImage(go.transform, "Hit", new Color(0f, 0f, 0f, 0f), 0f, 0f, 600f, 26f);
            hitBox.raycastTarget = true;

            var track = CreateImage(go.transform, "Track", new Color(1f, 1f, 1f, 0.14f), 0f, 10f, 600f, 6f);
            track.sprite = RoundedSprite(4);
            track.type = Image.Type.Sliced;
            track.raycastTarget = false;

            _seekFill = CreateImage(go.transform, "Fill", Color.white, 0f, 10f, 0f, 6f)
                .rectTransform;
            var fillImage = _seekFill.GetComponent<Image>();
            fillImage.sprite = NeonGradient();
            fillImage.type = Image.Type.Simple;
            _seekFill.anchorMin = new Vector2(0f, 1f);
            _seekFill.anchorMax = new Vector2(0f, 1f);
            _seekFill.pivot = new Vector2(0f, 0.5f);
            _seekFill.anchoredPosition = new Vector2(0f, -13f);
            _seekFill.sizeDelta = new Vector2(0f, 6f);

            _seekHandle = CreateImage(go.transform, "Handle", new Color(0.82f, 0.9f, 0.98f, 1f), 0f, 7f, 16f, 24f)
                .rectTransform;
            _seekHandleImage = _seekHandle.GetComponent<Image>();
            _seekHandleImage.sprite = RoundedSprite(8);
            _seekHandleImage.type = Image.Type.Sliced;
            _seekHandle.anchorMin = new Vector2(0f, 1f);
            _seekHandle.anchorMax = new Vector2(0f, 1f);
            _seekHandle.pivot = new Vector2(0.5f, 0.5f);
            _seekHandle.anchoredPosition = new Vector2(0f, -13f);
            _seekHandle.sizeDelta = new Vector2(16f, 24f);

            _seekTime = CreateText(root, "SeekTime", "0:00 / 0:00", 18, TextAlignmentOptions.Right,
                TextDim);
            // Sits left of the settings column, so the column's top rim line
            // can never run through the numbers.
            PlaceTopLeft(_seekTime.rectTransform, 640f, 8f, 180f, 26f);
        }

        private bool IsOverSeekBar(GameObject hit)
        {
            return hit != null && _seekRoot != null && hit.transform.IsChildOf(_seekRoot);
        }

        /// <summary>Maps the beam position on the bar to a playback position.</summary>
        private void ApplySeekFromPointer()
        {
            if (_video == null || _video.Duration <= 0.1 || _seekRoot == null)
                return;

            if (!PointerToLocal(_seekRoot, out var local))
            {
                return;
            }

            var width = Mathf.Max(1f, _seekRoot.rect.width);

            // Releasing the trigger outside the bar must not snap the video to
            // an edge, so a grossly out-of-range pointer is ignored.
            if (local.x < -2f || local.x > width + 2f || local.y > 2f || local.y < -_seekRoot.rect.height - 2f)
                return;

            var fraction = Mathf.Clamp01(local.x / width);

            // Scrubbing sends a lot of seek requests; the decoder cannot service
            // one per frame, so throttle and always land the last position.
            var now = Time.unscaledTime;

            if (now - _lastSeekTime < 0.12f && !Mathf.Approximately(fraction, 1f))
            {
                SetSeekVisual(fraction);
                return;
            }

            _lastSeekTime = now;
            _video.SeekTo(fraction * _video.Duration);
            SetSeekVisual(fraction);
        }

        private void SetSeekVisual(float fraction)
        {
            var width = _seekRoot != null ? Mathf.Max(1f, _seekRoot.rect.width) : 530f;

            if (_seekFill != null)
                _seekFill.sizeDelta = new Vector2(width * Mathf.Clamp01(fraction), 6f);

            if (_seekHandle != null)
                _seekHandle.anchoredPosition = new Vector2(width * Mathf.Clamp01(fraction), -13f);

            if (_seekTime != null && _video != null)
                _seekTime.text = $"{Clock(_video.Duration * fraction)} / {Clock(_video.Duration)}";
        }

        private void UpdateSeek()
        {
            if (_seekRoot == null)
                return;

            // A still image has no timeline; keep the bar at rest instead of
            // showing a misleading "0:00 / 0:00".
            if (_imageMode)
            {
                if (!_seekDrag)
                {
                    SetSeekVisual(0f);

                    if (_seekTime != null)
                        _seekTime.text = "Image";
                }

                return;
            }

            var duration = _video != null ? _video.Duration : 0.0;

            if (_seekDrag)
                return;

            var fraction = duration > 0.1 ? (float)((_video != null ? _video.CurrentTime : 0.0) / duration) : 0f;
            SetSeekVisual(Mathf.Clamp01(fraction));

            if (_seekTime != null)
                _seekTime.text = $"{Clock(_video != null ? _video.CurrentTime : 0.0)} / {Clock(duration)}";
        }

        private const float RowTop = 214f;
        private const float RowStep = 46f;
        private const float RowHeight = 44f;
        private const float FolderX = 24f;
        // Columns leave a 22 px gutter on the right for the draggable scrollbar.
        private const float FolderWidth = 314f;
        private const float FileX = 364f;
        private const float FileWidth = 426f;

        // Neon purple/blue palette taken from the v4 reference: deep indigo
        // panels, cyan headings, violet active states and a magenta danger
        // accent. Kept as a handful of constants so every panel matches.
        private static readonly Color RowFill = new Color(0.085f, 0.070f, 0.150f, 0.96f);
        private static readonly Color RowFillAlt = new Color(0.105f, 0.085f, 0.180f, 0.96f);
        private static readonly Color ActiveFill = new Color(0.30f, 0.16f, 0.66f, 0.98f);
        private static readonly Color ActiveFillBlue = new Color(0.10f, 0.30f, 0.66f, 0.98f);
        private static readonly Color DangerFill = new Color(0.34f, 0.07f, 0.20f, 0.98f);
        private static readonly Color PanelFill = new Color(0.043f, 0.031f, 0.080f, 0.97f);
        private static readonly Color PanelFillSoft = new Color(0.060f, 0.044f, 0.110f, 0.97f);
        private static readonly Color TextMain = new Color(0.90f, 0.92f, 1f);
        private static readonly Color TextDim = new Color(0.58f, 0.58f, 0.78f);
        private static readonly Color HeaderColor = new Color(0.55f, 0.82f, 1f);
        private static readonly Color AccentCyan = new Color(0.25f, 0.80f, 1f);
        private static readonly Color AccentPurple = new Color(0.62f, 0.35f, 1f);
        private static readonly Color AccentMagenta = new Color(1f, 0.28f, 0.78f);
        private static readonly Color OutlineColor = new Color(0.48f, 0.32f, 0.95f, 0.38f);
        private static readonly Color Dim = TextDim;

        private void BuildBrowser(RectTransform root)
        {
            // Selection only applies to the folder where it was started.
            CancelFileSelectOnFolderChange();

            BuildFolderList(root);
            BuildFileList(root);

            if (_fileSelectToggle != null)
                _fileSelectToggle.gameObject.SetActive(CanMultiSelectFolder());
            UpdateFileSelectUi();

            if (_filesAccessButton != null)
            {
                var remote = SmbFs.IsSmb(_folderPath) || SshFs.IsSftp(_folderPath) || NfsFs.IsNfs(_folderPath) ||
                             WebDavFs.IsWebDav(_folderPath) ||
                             HttpFs.IsHttp(_folderPath) || MediaServer.IsVirtual(_folderPath);
                _filesAccessButton.gameObject.SetActive(!remote && !IsAllFilesAccess());
            }

            // WebDAV folder paths carry inline credentials; never log them.
            Debug.Log($"[KuruPlayer] Browse '{WebDavFs.ScrubCredentials(_folderPath)}': {_folders.Count} folder(s), {_items.Count} video(s).");
            RaiseOverlays();
        }

        private void NavigateTo(string path)
        {
            if (string.IsNullOrEmpty(path))
                return;

            // Any explicit navigation (including Refresh) re-reads folder
            // listings; only page flips reuse the cached local listing.
            _cachedLocalFolder = null;
            _cachedLocalItems = null;
            _fileDateCache.Clear();

            // The browser is hidden under the launch card + intro; rebuilding
            // it now would create new active rows (file icons) that skip the
            // splash hide list and flash before the rest of the interface.
            // Remember the destination and apply it when the UI is restored.
            if (_splashUiHidden)
            {
                _splashPendingPath = path;
                return;
            }

            // Remember visited folders for the Directory window's recent row.
            AppState.AddRecentFolder(path, FolderHistoryName(path));

            if (MediaServer.IsVirtual(path))
            {
                NavigateMediaServer(path);
                return;
            }

            if (SshFs.IsSftp(path))
            {
                NavigateSftp(path);
                return;
            }

            if (SmbFs.IsSmb(path))
            {
                NavigateSmb(path);
                return;
            }

            if (NfsFs.IsNfs(path))
            {
                NavigateNfs(path);
                return;
            }

            if (WebDavFs.IsWebDav(path))
            {
                NavigateWebDav(path);
                return;
            }

            if (HttpFs.IsHttp(path))
            {
                NavigateHttp(path);
                return;
            }

            // Removable volumes used to be blocked here unless All files
            // access was granted. That gate was wrong: READ_MEDIA_VIDEO /
            // IMAGES / AUDIO already let the app list a volume and open its
            // media through the FUSE layer, so a USB drive only looked empty
            // because the browser refused to enter it. Open it and let the
            // listing decide; an unreadable folder shows the grant hint.
            if (MediaLibrary.IsExternalRootPath(path) && !IsAllFilesAccess())
                Debug.Log($"[KuruPlayer] opening external volume without All files access: {path}");

            // Never browse outside shared storage: "/", "/storage/emulated"
            // and similar locations either list nothing or cannot be left
            // with "Up". A stale persisted folder falls back to the root.
            if (!MediaLibrary.IsInsideStorage(path))
            {
                Debug.Log($"[KuruPlayer] outside storage, using root instead: {path}");
                path = MediaLibrary.RootPath;
            }

            _folderPath = path;
            AppState.LastFolder = path;
            _folderPage = 0;
            _page = 0;
            BuildBrowser(ContentRoot);

            if (_hint != null)
                _hint.text = _folderPath;

            // The vault card stays open while the user picks a destination in
            // the folder column, so keep its destination line in sync.
            if (_vaultPanel != null && _vaultPanel.activeSelf)
                UpdateVaultTargetLabel();
        }

        private void NavigateSmb(string path)
        {
            var target = SmbFs.NormalizeDir(path);

            _folderPath = target;
            _folderPage = 0;
            _page = 0;
            BuildBrowser(ContentRoot);

            if (_hint != null)
                _hint.text = _folderPath;

            if (_vaultPanel != null && _vaultPanel.activeSelf)
                UpdateVaultTargetLabel();

        }

        /// <summary>Open a folder supplied by an external "open with" intent.</summary>
        public void SetDirectory(string path)
        {
            if (!string.IsNullOrEmpty(path))
                NavigateTo(path);
        }

        private static string ResolveStartFolder()
        {
            var saved = AppState.LastFolder;

            // A saved folder from an earlier session can point above the
            // shared-storage root ("/" from older builds); that list is empty
            // and "Up" cannot escape it.
            if (!string.IsNullOrEmpty(saved) && MediaLibrary.IsInsideStorage(saved) && Directory.Exists(saved))
                return saved;

            var movies = Path.Combine(MediaLibrary.RootPath, "Movies");
            return Directory.Exists(movies) ? movies : MediaLibrary.RootPath;
        }

        private void GoUp()
        {
            if (MediaServer.IsVirtual(_folderPath))
            {
                string serverId, tail;
                if (MediaServer.TryParseVirtual(_folderPath, out serverId, out tail) &&
                    !string.IsNullOrEmpty(tail) &&
                    !string.Equals(tail, "home", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(tail, "plex/sections", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(tail, "jf/views", StringComparison.OrdinalIgnoreCase))
                {
                    NavigateTo(MediaServer.BuildVirtual(serverId, "home"));
                    return;
                }
                NavigateTo(MediaLibrary.RootPath);
                return;
            }

            if (SshFs.IsSftp(_folderPath))
            {
                var localRoot = MediaLibrary.RootPath;

                // Up climbs the remote filesystem; Up at "/" returns to local storage.
                if (SshFs.IsRoot(_folderPath))
                {
                    NavigateTo(localRoot);
                    return;
                }

                var sftpParent = SshFs.ParentOf(_folderPath);
                if (string.Equals(sftpParent, _folderPath, StringComparison.Ordinal))
                {
                    NavigateTo(localRoot);
                    return;
                }

                NavigateTo(sftpParent);
                return;
            }

            if (SmbFs.IsSmb(_folderPath))
            {
                var localRoot = MediaLibrary.RootPath;

                // Up inside a share climbs to the share root, then to the
                // host's share list (smb://host/), then out to local storage.
                if (SmbFs.IsHostRoot(_folderPath) ||
                    !SmbFs.TryParse(_folderPath, out _, out _, out _, out _))
                {
                    NavigateTo(localRoot);
                    return;
                }

                var smbParent = SmbFs.ParentOf(_folderPath);
                if (string.Equals(smbParent, _folderPath, StringComparison.Ordinal))
                {
                    NavigateTo(localRoot);
                    return;
                }

                NavigateTo(smbParent);
                return;
            }

            if (NfsFs.IsNfs(_folderPath))
            {
                var localRoot = MediaLibrary.RootPath;

                // Up climbing NFS folders reaches the host root (exports list);
                // Up there leaves NFS and returns to local storage.
                if (NfsFs.IsHostRoot(_folderPath))
                {
                    NavigateTo(localRoot);
                    return;
                }

                var nfsParent = NfsFs.ParentOf(_folderPath);
                if (string.Equals(nfsParent, _folderPath, StringComparison.Ordinal))
                {
                    NavigateTo(localRoot);
                    return;
                }

                NavigateTo(nfsParent);
                return;
            }

            if (WebDavFs.IsWebDav(_folderPath))
            {
                // Up inside a WebDAV tree climbs to the server root; Up at
                // the root leaves WebDAV and returns to local storage.
                if (WebDavFs.IsAtServerRoot(_folderPath))
                {
                    NavigateTo(MediaLibrary.RootPath);
                    return;
                }

                var davParent = WebDavFs.ParentOf(_folderPath);
                if (string.Equals(davParent, _folderPath, StringComparison.Ordinal))
                {
                    NavigateTo(MediaLibrary.RootPath);
                    return;
                }

                NavigateTo(davParent);
                return;
            }

            // A plain URL has no folder tree: Up returns to local storage.
            if (HttpFs.IsHttp(_folderPath))
            {
                NavigateTo(MediaLibrary.RootPath);
                return;
            }

            // At the local root, Up opens the directory chooser:
            // Current / SMB / Home media server (UPnP) / External USB.
            // MediaLibrary.ParentOf(root) returns the parent *above* root,
            // so check root explicitly before rejecting an outside-storage parent.
            if (IsLocalRootPath(_folderPath) || MediaLibrary.IsExternalRoot(_folderPath))
            {
                ShowRootDirectory();
                return;
            }

            var parent = MediaLibrary.ParentOf(_folderPath);

            if (string.Equals(parent, _folderPath, StringComparison.Ordinal))
            {
                ShowRootDirectory();
                return;
            }

            // Never climb above the shared-storage root: the list there is
            // empty and the old "Up" left no way back. A stale/deleted path
            // is ignored as well.
            if (!MediaLibrary.IsInsideStorage(parent) || !Directory.Exists(parent))
                return;

            NavigateTo(parent);
        }

        private static bool IsLocalRootPath(string path)
        {
            var current = NormalizePathForCompare(path);
            var root = NormalizePathForCompare(MediaLibrary.RootPath);
            if (current.Length == 0 || root.Length == 0) return false;
            if (string.Equals(current, root, StringComparison.OrdinalIgnoreCase)) return true;
            // Android exposes /sdcard and /storage/emulated/0 for the same tree.
            if (string.Equals(root, "/storage/emulated/0", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(current, "/sdcard", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(root, "/sdcard", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(current, "/storage/emulated/0", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static string NormalizePathForCompare(string path)
        {
            return (path ?? "").Replace('\\', '/').TrimEnd('/');
        }

        private void BuildFolderList(RectTransform root)
        {
            if (_splashUiHidden)
            {
                _splashPendingRelist = true;
                return;
            }

            foreach (var row in _folderRows)
            {
                if (row != null)
                    Destroy(row);
            }

            _folderRows.Clear();
            _folders = SshFs.IsSftp(_folderPath)
                ? new List<string>(_sftpFolders)
                : SmbFs.IsSmb(_folderPath)
                ? SmbFs.ListDirectories(_folderPath)
                : NfsFs.IsNfs(_folderPath)
                    ? NfsFs.ListDirectories(_folderPath)
                    : WebDavFs.IsWebDav(_folderPath)
                        ? new List<string>(_webDavFolders)
                        : MediaServer.IsVirtual(_folderPath)
                            ? new List<string>(_msFolders)
                            : MediaLibrary.ListDirectories(_folderPath);

            var shownPath = _folderPath;
            if (WebDavFs.IsWebDav(shownPath)) shownPath = WebDavFs.ScrubCredentials(shownPath);
            else if (HttpFs.IsHttp(shownPath)) shownPath = HttpFs.ScrubCredentials(shownPath);
            else if (MediaServer.IsVirtual(shownPath))
                shownPath = string.IsNullOrEmpty(_msBrowseTitle) ? "Media server" : _msBrowseTitle;

            if (_pathLabel != null)
                _pathLabel.text = Truncate(ShortPath(shownPath), 26);

            var pages = Mathf.Max(1, Mathf.CeilToInt(_folders.Count / (float)RowsPerPage));
            _folderPage = Mathf.Clamp(_folderPage, 0, pages - 1);

            if (_folderPageLabel != null)
                _folderPageLabel.text = pages > 1 ? $"{_folderPage + 1}/{pages}" : $"{_folders.Count}";

            var start = _folderPage * RowsPerPage;

            for (var i = 0; i < RowsPerPage; i++)
            {
                var index = start + i;
                if (index >= _folders.Count)
                    break;

                var dir = _folders[index];
                var dirLabel = FileOps.NameOf(dir);
                if (MediaServer.IsVirtual(_folderPath))
                {
                    string msTitle;
                    if (_msFolderTitles.TryGetValue(dir, out msTitle) && !string.IsNullOrEmpty(msTitle))
                        dirLabel = msTitle;
                }
                var button = CreateButton(root, $"Dir_{index}", ">  " + Truncate(dirLabel, 28),
                    FolderX, RowTop + i * RowStep, FolderWidth, RowHeight, () => NavigateTo(dir), RowFill, 17.5f);
                StyleRow(button, TextAlignmentOptions.Left);
                _folderRows.Add(button.gameObject);
            }

            if (_folders.Count == 0)
            {
                var empty = CreateText(root, "NoFolders", "no sub-folders", 18, TextAlignmentOptions.TopLeft, Dim);
                PlaceTopLeft(empty.rectTransform, FolderX + 8, RowTop + 8, FolderWidth, 24);
                _folderRows.Add(empty.gameObject);
            }

            UpdateScrollBar(_folderScrollBar, _folderPage, pages);
            RaiseOverlays();
        }

        private void BuildFileList(RectTransform root)
        {
            if (_splashUiHidden)
            {
                _splashPendingRelist = true;
                return;
            }

            foreach (var row in _rows)
            {
                if (row != null)
                    Destroy(row);
            }

            _rows.Clear();
            var localListing = !SshFs.IsSftp(_folderPath) &&
                               !SmbFs.IsSmb(_folderPath) && !NfsFs.IsNfs(_folderPath) &&
                               !WebDavFs.IsWebDav(_folderPath) && !MediaServer.IsVirtual(_folderPath);
            if (localListing && _cachedLocalFolder == _folderPath && _cachedLocalItems != null)
            {
                // Paging through a big clip folder must not re-stat every file.
                _items = new List<MediaItem>(_cachedLocalItems);
            }
            else
            {
                _items = SshFs.IsSftp(_folderPath)
                    ? new List<MediaItem>(_sftpItems)
                    : SmbFs.IsSmb(_folderPath)
                    ? SmbFs.ListVideos(_folderPath)
                    : NfsFs.IsNfs(_folderPath)
                        ? NfsFs.ListVideos(_folderPath)
                        : WebDavFs.IsWebDav(_folderPath)
                            ? new List<MediaItem>(_webDavItems)
                            : MediaServer.IsVirtual(_folderPath)
                                ? new List<MediaItem>(_msItems)
                                : MediaLibrary.ListVideos(_folderPath);
                if (localListing)
                {
                    _cachedLocalFolder = _folderPath;
                    _cachedLocalItems = new List<MediaItem>(_items);
                }
            }
            SortFileItems(_items);

            // Long-press on empty space inside the file area offers Paste.
            var emptyArea = CreateImage(root, "FileEmptyArea", Color.clear,
                FileX, RowTop, FileWidth, RowsPerPage * RowStep);
            emptyArea.raycastTarget = true;
            var emptyAreaButton = emptyArea.gameObject.AddComponent<Button>();
            emptyAreaButton.transition = Selectable.Transition.None;
            if (!MediaServer.IsVirtual(_folderPath) && !_fileSelectMode)
            {
                var emptyAreaTrigger = emptyArea.gameObject.AddComponent<LongPressTrigger>();
                emptyAreaTrigger.HoldTime = 0.75f;
                emptyAreaTrigger.OnLongPress = () => ShowFolderMenu(FileX + FileWidth * 0.5f, RowTop + 24f);
            }
            _rows.Add(emptyArea.gameObject);

            var pages = Mathf.Max(1, Mathf.CeilToInt(_items.Count / (float)RowsPerPage));
            _page = Mathf.Clamp(_page, 0, pages - 1);

            if (_filePageLabel != null)
                _filePageLabel.text = _items.Count == 0
                    ? "no videos here"
                    : $"{_page + 1}/{pages}   {_items.Count} files";

            if (_items.Count == 0)
            {
                UpdateScrollBar(_fileScrollBar, 0, 1);

                // A USB volume can be listed while its media stays readable;
                // if the listing was refused, say so instead of claiming the
                // folder is empty. Non-media files (.txt/.md/.a180) need All
                // files access on Android, so an empty local folder says that
                // and offers the grant button.
                var external = MediaLibrary.IsExternalRootPath(_folderPath);
                var remote = SmbFs.IsSmb(_folderPath) || SshFs.IsSftp(_folderPath) || NfsFs.IsNfs(_folderPath) ||
                             WebDavFs.IsWebDav(_folderPath) ||
                             HttpFs.IsHttp(_folderPath) || MediaServer.IsVirtual(_folderPath);
                var readable = external && MediaLibrary.CanListDirectory(_folderPath);
                var accessMissing = !IsAllFilesAccess() && !remote &&
                                    (external ? !readable : MediaLibrary.IsInsideStorage(_folderPath));
                var message = MediaServer.IsVirtual(_folderPath)
                    ? "Nothing here. Pick another library on the left, or use Search in Media servers."
                    : external
                        ? readable
                            ? "No playable video or image files in this folder. Sub-folders are on the left."
                            : "This drive cannot be read. Grant All files access, then open it again."
                        : accessMissing
                            ? "No videos here. Text, markdown and encrypted files stay hidden until All files access is granted."
                            : "No videos in this folder. Pick another one on the left.";

                var empty = CreateText(root, "Empty", message, 19,
                    TextAlignmentOptions.TopLeft, Dim);
                empty.textWrappingMode = TextWrappingModes.Normal;
                PlaceTopLeft(empty.rectTransform, FileX + 8, RowTop + 8, FileWidth, 60);
                _rows.Add(empty.gameObject);

                if (accessMissing)
                {
                    var grant = CreateButton(root, "EmptyGrant", "Grant All files access",
                        FileX, RowTop + 74, 280, 40, RequestExternalUsbPermissions, RowFill, 17f);
                    StyleRow(grant, TextAlignmentOptions.Center);
                    _rows.Add(grant.gameObject);
                }

                RaiseOverlays();
                return;
            }

            var start = _page * RowsPerPage;

            for (var i = 0; i < RowsPerPage; i++)
            {
                var index = start + i;
                if (index >= _items.Count)
                    break;

                var item = _items[index];
                var playing = (_video != null && !string.IsNullOrEmpty(_video.CurrentPath) &&
                               string.Equals(ResolveSourcePath(_video.CurrentPath), item.Path, StringComparison.OrdinalIgnoreCase)) ||
                              (_imageMode && string.Equals(_imagePath, item.Path, StringComparison.OrdinalIgnoreCase));

                var captured = item;
                var anchorY = RowTop + i * RowStep;
                var selected = IsFileSelected(captured.Path);
                var rowFill = playing ? ActiveFillBlue : (selected ? FileSelectFill : RowFill);

                var button = CreateButton(root, $"Video_{index}", BuildRowLabel(item, FileWidth - 180f),
                    FileX, anchorY, FileWidth, RowHeight, () => OnFileRowClicked(captured),
                    rowFill, 17f);
                StyleRow(button, TextAlignmentOptions.Left);
                AddRowThumbnail(button, item);
                _rows.Add(button.gameObject);

                // Long press (about two seconds) opens Cut / Paste / Copy /
                // Rename / Delete beside the row. AppUI streams hold timing
                // and replays the short click on release. Media-server items
                // are virtual paths with no local file operations. In
                // selection mode a click toggles the row instead.
                if (!MediaServer.IsVirtual(captured.Path) && !_fileSelectMode)
                {
                    var trigger = button.gameObject.AddComponent<LongPressTrigger>();
                    trigger.HoldTime = 0.75f;
                    trigger.OnLongPress = () => ShowFileMenu(captured.Path, FileX, anchorY);
                }
            }

            UpdateScrollBar(_fileScrollBar, _page, pages);
            RaiseOverlays();
        }

        /// <summary>
        /// Small 16:9 thumbnail at the left edge of a video row; the label
        /// shifts right. The texture arrives later and is ignored if the row
        /// has already been rebuilt or destroyed.
        /// </summary>
        private void AddRowThumbnail(Button button, MediaItem item)
        {
            // Media-server rows load a resized poster from the server, lazily
            // and only for the rows of the current page.
            if (MediaServer.IsVirtual(item.Path))
            {
                AddServerRowThumbnail(button, item);
                return;
            }

            // An encrypted file has no meaningful thumbnail and probing it
            // would only stall the extractor pool; remote files are probed
            // over the network, so they stay text-only as well.
            if (item.IsVault || SmbFs.IsSmb(item.Path) || SshFs.IsSftp(item.Path) || NfsFs.IsNfs(item.Path) ||
                WebDavFs.IsWebDav(item.Path) || HttpFs.IsHttp(item.Path))
                return;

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

            var label = button.GetComponentInChildren<TextMeshProUGUI>();

            if (label != null)
                label.margin = new Vector4(88f, 0f, 10f, 0f);

            // Duration on the thumbnail itself.
            var durationGo = new GameObject("Duration", typeof(RectTransform));
            durationGo.transform.SetParent(thumbGo.transform, false);
            durationGo.layer = 0;
            var durationRect = (RectTransform)durationGo.transform;
            durationRect.anchorMin = new Vector2(0f, 0f);
            durationRect.anchorMax = new Vector2(1f, 0f);
            durationRect.pivot = new Vector2(0.5f, 0f);
            durationRect.anchoredPosition = new Vector2(0f, 2f);
            durationRect.sizeDelta = new Vector2(0f, 26f);

            var durationText = durationGo.AddComponent<TextMeshProUGUI>();
            if (TMP_Settings.defaultFontAsset != null)
                durationText.font = TMP_Settings.defaultFontAsset;
            durationText.fontSize = 22f;
            durationText.enableAutoSizing = true;
            durationText.fontSizeMin = 13f;
            durationText.fontSizeMax = 22f;
            durationText.overflowMode = TextOverflowModes.Overflow;
            durationText.color = Color.white;
            durationText.alignment = TextAlignmentOptions.Center;
            durationText.raycastTarget = false;
            durationText.text = string.Empty;

            // Outline so it reads over a busy thumbnail.
            durationText.fontStyle = FontStyles.Bold;
            var shadow = durationGo.AddComponent<UnityEngine.UI.Shadow>();
            shadow.effectColor = new Color(0f, 0f, 0f, 0.85f);
            shadow.effectDistance = new Vector2(1f, -1f);

            var duration = item.DurationLabel;
            durationText.text = duration;

            if (string.IsNullOrEmpty(duration) && !item.IsImage && !item.IsText)
            {
                // Never probe the container on the main thread here: opening a
                // MediaMetadataRetriever per row is what froze the browser for
                // seconds when entering a folder. The duration arrives on a
                // Java worker and fills in when (and if) it is known.
                MediaThumbnails.RequestDuration(this, item.Path, (path, seconds) =>
                {
                    if (durationText == null || durationText.gameObject == null || seconds <= 0.0)
                        return;

                    item.DurationSeconds = seconds;
                    durationText.text = item.DurationLabel;
                });
            }

            MediaThumbnails.Request(this, item.Path, (path, texture) =>
            {
                if (raw == null || raw.gameObject == null)
                    return;

                if (texture != null)
                {
                    raw.texture = texture;
                    raw.enabled = true;
                }
            });
        }

        private static void StyleRow(Button button, TextAlignmentOptions alignment)
        {
            var label = button.GetComponentInChildren<TextMeshProUGUI>();

            if (label == null)
                return;

            label.alignment = alignment;
            label.margin = new Vector4(12f, 0f, 10f, 0f);
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.textWrappingMode = TextWrappingModes.NoWrap;
        }

        private static string ShortPath(string path)
        {
            const string media = "/storage/emulated/0";
            return path != null && path.StartsWith(media, StringComparison.Ordinal)
                ? "~" + path.Substring(media.Length)
                : path;
        }

        private void SetFolderPage(int page)
        {
            var pages = Mathf.Max(1, Mathf.CeilToInt(_folders.Count / (float)RowsPerPage));
            page = Mathf.Clamp(page, 0, pages - 1);
            if (page == _folderPage)
                return;

            _folderPage = page;
            BuildFolderList(ContentRoot);
        }

        private void ChangeFolderPage(int delta)
        {
            SetFolderPage(_folderPage + delta);
        }

        private int PageCount => Mathf.Max(1, Mathf.CeilToInt(_items.Count / (float)RowsPerPage));

        private void SetFilePage(int page)
        {
            if (_items.Count == 0)
                return;

            page = Mathf.Clamp(page, 0, PageCount - 1);
            if (page == _page)
                return;

            _page = page;
            BuildFileList(ContentRoot);
        }

        private void ChangePage(int delta)
        {
            SetFilePage(_page + delta);
        }

        // ---------------------------------------------- draggable scrollbars

        private sealed class UiScrollBar
        {
            public RectTransform Track;
            public RectTransform Hit;
            public RectTransform Thumb;
            public Image ThumbImage;
            public float Width;
            public float TrackHeight;
        }

        /// <summary>
        /// Builds a vertical scrollbar: a rounded track with a wider thumb.
        /// Hit testing is geometric (see UpdateScrollBarDrag), so the bar works
        /// with the beam without depending on uGUI's Slider component.
        /// </summary>
        private UiScrollBar CreateScrollBar(Transform parent, string name, float x, float y, float width,
            float height, float hitWidth = 0f)
        {
            var track = CreateImage(parent, name + "Track", new Color(1f, 1f, 1f, 0.16f), x, y, width, height);
            track.sprite = RoundedSprite(Mathf.RoundToInt(width * 0.5f));
            track.type = Image.Type.Sliced;
            track.raycastTarget = true;

            var thumb = CreateImage(track.transform, name + "Thumb", new Color(0.45f, 0.75f, 1f, 0.85f),
                0f, 0f, width, ScrollBarMinThumb);
            thumb.sprite = RoundedSprite(Mathf.RoundToInt(width * 0.5f));
            thumb.type = Image.Type.Sliced;
            thumb.raycastTarget = true;

            // Wider invisible trigger zone, centered on the visual track. It
            // is geometric-only (raycastTarget off), so it does not steal
            // clicks from the rows that flank the gap.
            var hit = track.rectTransform;
            if (hitWidth > width)
            {
                var hitImage = CreateImage(track.transform, name + "Hit", new Color(0f, 0f, 0f, 0f),
                    0f, 0f, hitWidth, height);
                hitImage.raycastTarget = false;
                hit = hitImage.rectTransform;
                hit.anchorMin = hit.anchorMax = new Vector2(0f, 1f);
                hit.pivot = new Vector2(0f, 1f);
                hit.anchoredPosition = new Vector2(-(hitWidth - width) * 0.5f, 0f);
                hit.sizeDelta = new Vector2(hitWidth, height);
            }

            var bar = new UiScrollBar
            {
                Track = track.rectTransform,
                Hit = hit,
                Thumb = thumb.rectTransform,
                ThumbImage = thumb,
                Width = width,
                TrackHeight = height
            };

            thumb.rectTransform.anchorMin = new Vector2(0f, 1f);
            thumb.rectTransform.anchorMax = new Vector2(0f, 1f);
            thumb.rectTransform.pivot = new Vector2(0f, 1f);
            thumb.rectTransform.anchoredPosition = Vector2.zero;
            thumb.rectTransform.sizeDelta = new Vector2(width, ScrollBarMinThumb);

            track.gameObject.SetActive(false);
            return bar;
        }

        private static bool IsScrollBarActive(UiScrollBar bar)
        {
            return bar != null && bar.Track != null && bar.Track.gameObject.activeInHierarchy;
        }

        /// <summary>
        /// Positions the thumb for a paged list: the thumb covers one page and
        /// travels from top (page 0) to bottom (last page). Returns thumb height.
        /// </summary>
        private static float UpdateScrollBar(UiScrollBar bar, int page, int pages)
        {
            if (bar == null || bar.Track == null)
                return 0f;

            if (pages <= 1)
            {
                if (bar.Track.gameObject.activeSelf)
                    bar.Track.gameObject.SetActive(false);
                return 0f;
            }

            if (!bar.Track.gameObject.activeSelf)
                bar.Track.gameObject.SetActive(true);

            var trackH = bar.TrackHeight;
            var thumbH = Mathf.Min(trackH, Mathf.Max(ScrollBarMinThumb, trackH / pages));
            bar.Thumb.sizeDelta = new Vector2(bar.Width, thumbH);

            var travel = Mathf.Max(1f, trackH - thumbH);
            var fraction = Mathf.Clamp01(page / (float)(pages - 1));
            bar.Thumb.anchoredPosition = new Vector2(0f, -travel * fraction);
            return thumbH;
        }

        /// <summary>Floats the thumb of a continuous (pixel-scroll) bar.</summary>
        private static float UpdateContinuousScrollBar(RectTransform track, RectTransform thumb, float width,
            float trackHeight, float thumbHeight, float maxScroll, float scroll)
        {
            if (track != null)
            {
                var scrollable = maxScroll > 1f;
                if (track.gameObject.activeSelf != scrollable)
                    track.gameObject.SetActive(scrollable);
                if (!scrollable)
                    return 0f;

                if (thumb != null)
                {
                    thumb.sizeDelta = new Vector2(width, thumbHeight);
                    var travel = Mathf.Max(1f, trackHeight - thumbHeight);
                    var fraction = maxScroll > 0f ? Mathf.Clamp01(scroll / maxScroll) : 0f;
                    thumb.anchoredPosition = new Vector2(0f, -travel * fraction);
                }
            }

            return thumbHeight;
        }

        private bool BeginScrollDragAtPointer(RectTransform track, float trackHeight, float thumbHeight,
            float thumbFraction, Action<float> apply, RectTransform hitRect = null)
        {
            // ScreenPointToLocalPointInRectangle succeeds anywhere on the
            // canvas plane, so the hit bounds must be checked explicitly:
            // without this every press anywhere on the UI started a scroll
            // drag and was swallowed before buttons could receive their click.
            var hit = hitRect != null ? hitRect : track;
            if (track == null || apply == null || !PointerInRectangle(hit) ||
                !PointerToLocal(track, out var local))
                return false;

            var fromTop = -local.y;
            var travel = Mathf.Max(1f, trackHeight - thumbHeight);
            var thumbTop = Mathf.Clamp01(thumbFraction) * travel;
            var insideThumb = fromTop >= thumbTop - 6f && fromTop <= thumbTop + thumbHeight + 6f;

            _scrollDrag = true;
            _scrollDragTrack = track;
            _scrollDragTrackHeight = trackHeight;
            _scrollDragThumbHeight = thumbHeight;
            _scrollDragGrabOffset = insideThumb ? fromTop - thumbTop : thumbHeight * 0.5f;
            _scrollDragLastFraction = insideThumb ? Mathf.Clamp01(thumbFraction) : -1f;
            _scrollDragApply = apply;

            // A press on the empty track jumps the thumb centre to the beam.
            if (!insideThumb)
                ApplyScrollDragFromPointer();

            return true;
        }

        private void ApplyScrollDragFromPointer()
        {
            if (!_scrollDrag || _scrollDragTrack == null || _scrollDragApply == null)
            {
                EndScrollDrag();
                return;
            }

            if (!PointerToLocal(_scrollDragTrack, out var local))
                return;

            var travel = Mathf.Max(1f, _scrollDragTrackHeight - _scrollDragThumbHeight);
            var top = Mathf.Clamp(-local.y - _scrollDragGrabOffset, 0f, travel);
            var fraction = Mathf.Clamp01(top / travel);
            if (Mathf.Abs(fraction - _scrollDragLastFraction) < 0.0002f)
                return;

            _scrollDragLastFraction = fraction;
            _scrollDragApply(fraction);
        }

        private void EndScrollDrag()
        {
            _scrollDrag = false;
            _scrollDragTrack = null;
            _scrollDragApply = null;
        }

        private bool BeginPagedScrollDrag(UiScrollBar bar, int currentPage, int pages, Action<int> applyPage)
        {
            if (!IsScrollBarActive(bar) || pages <= 1)
                return false;

            var thumbH = bar.Thumb.rect.height;
            var fraction = Mathf.Clamp01(currentPage / (float)(pages - 1));
            var applied = currentPage;

            return BeginScrollDragAtPointer(bar.Track, bar.TrackHeight, thumbH, fraction, f =>
            {
                var page = Mathf.Clamp(Mathf.RoundToInt(f * (pages - 1)), 0, pages - 1);
                if (page == applied)
                    return;

                applied = page;
                applyPage(page);
            }, bar.Hit);
        }

        private bool UpdateScrollBarDrag(bool triggerPressed)
        {
            if (_scrollDrag)
            {
                if (_triggerHeld)
                    ApplyScrollDragFromPointer();
                else
                    EndScrollDrag();
                return true;
            }

            return triggerPressed && TryBeginScrollBarPress();
        }

        /// <summary>True while a modal that should keep the free windows inert is open.</summary>
        private bool ExclusiveModalOpen()
        {
            var overlay = ModalOverlay();
            return overlay != null &&
                   (overlay == _processingPanel || overlay == _deleteConfirm ||
                    overlay == _textViewerSaveConfirm || overlay == _fileMenu ||
                    overlay == _aboutPanel || overlay == _resetPanel || overlay == _visualizerPanel ||
                    overlay == _scalePanel);
        }

        /// <summary>An open overlay either takes the whole pointer or covers it geometrically.</summary>
        private bool ModalBlocksFreeWindow()
        {
            var overlay = ModalOverlay();
            if (overlay == null)
                return false;

            if (overlay == _processingPanel || overlay == _deleteConfirm ||
                overlay == _textViewerSaveConfirm || overlay == _fileMenu ||
                overlay == _aboutPanel || overlay == _resetPanel || overlay == _visualizerPanel ||
                overlay == _scalePanel)
                return true;

            return PointerInRectangle((RectTransform)overlay.transform);
        }

        private bool TryBeginScrollBarPress()
        {
            var modal = ModalOverlay();
            var pointerOverText = IsTextViewerOpen && TopTextViewerAtScreen(_pointer.position, false) != null;

            // Modal list windows: only their own bar while they are on top and
            // no free text window covers the pointer.
            if (modal == _UPnPPanel && !pointerOverText && TryBeginUPnPScrollDrag())
                return true;
            if (modal == _mediaServerPanel && !pointerOverText && TryBeginMsScrollDrag())
                return true;
            if (modal == _subtitlePickerPanel && !pointerOverText && TryBeginSubtitleScrollDrag())
                return true;
            if (modal == _titlePickerPanel && !pointerOverText && TryBeginTitleScrollDrag())
                return true;

            // Browser bars (never while an overlay or the modal Help covers them).
            if (modal == null && !_hidden && !IsHelpOpen && !pointerOverText)
            {
                if (TryBeginFolderScrollDrag())
                    return true;
                if (TryBeginFileScrollDrag())
                    return true;
            }

            // Free windows sit above the browser and below exclusive modals.
            if (IsTextViewerOpen && !ModalBlocksFreeWindow() && TryBeginTextViewerScrollDrag())
                return true;

            if (IsHelpOpen && !_hidden && !pointerOverText && !ModalBlocksFreeWindow() &&
                TryBeginHelpScrollDrag())
                return true;

            return false;
        }

        private bool TryBeginFolderScrollDrag()
        {
            var pages = Mathf.Max(1, Mathf.CeilToInt(_folders.Count / (float)RowsPerPage));
            return BeginPagedScrollDrag(_folderScrollBar, _folderPage, pages, SetFolderPage);
        }

        private bool TryBeginFileScrollDrag()
        {
            return BeginPagedScrollDrag(_fileScrollBar, _page, PageCount, SetFilePage);
        }

        private static string BuildRowLabel(MediaItem item, float width)
        {
            var max = Mathf.RoundToInt(width / 9.4f);
            var name = Truncate(item.DisplayName, max);
            var badge = item.BadgeLabel;
            var meta = string.Join("  \u00b7  ", new[]
            {
                item.DurationLabel,
                item.SizeLabel
            }.Where(part => !string.IsNullOrEmpty(part)));

            var prefix = string.IsNullOrEmpty(badge) ? string.Empty : badge + "  ";
            return string.IsNullOrEmpty(meta) ? prefix + name : $"{prefix}{name}    {meta}";
        }

        private void Play(MediaItem item)
        {
            if (item == null)
                return;

            if (MediaServer.IsVirtual(item.Path))
            {
                // Media servers decide resume themselves: server-side
                // PlaybackPositionTicks first, then the local name + size key.
                PlayMediaServer(item);
                return;
            }

            if (SshFs.IsSftp(item.Path))
            {
                if (!item.IsText && !MediaLibrary.IsTextPath(item.Path) &&
                    !item.IsImage && !MediaLibrary.IsImagePath(item.Path) &&
                    AppState.TryGetResumeFor(item.Path, item.SizeBytes, out var sftpSeconds))
                {
                    ShowResumePrompt(item, sftpSeconds);
                    return;
                }
                PlaySftp(item, 0.0);
                return;
            }

            if (SmbFs.IsSmb(item.Path))
            {
                if (!item.IsText && !MediaLibrary.IsTextPath(item.Path) &&
                    !item.IsImage && !MediaLibrary.IsImagePath(item.Path) &&
                    AppState.TryGetResumeFor(item.Path, item.SizeBytes, out var smbSeconds))
                {
                    ShowResumePrompt(item, smbSeconds);
                    return;
                }
                PlaySmb(item, 0.0);
                return;
            }

            if (NfsFs.IsNfs(item.Path))
            {
                if (!item.IsText && !MediaLibrary.IsTextPath(item.Path) &&
                    !item.IsImage && !MediaLibrary.IsImagePath(item.Path) &&
                    AppState.TryGetResumeFor(item.Path, item.SizeBytes, out var nfsSeconds))
                {
                    ShowResumePrompt(item, nfsSeconds);
                    return;
                }
                PlayNfs(item, 0.0);
                return;
            }

            if (WebDavFs.IsWebDav(item.Path) || HttpFs.IsHttp(item.Path))
            {
                // WebDAV / URL resume is checked after the stream size is known
                // (PlayRemoteStreamRoutine), so the name + size key is exact.
                PlayRemote(item);
                return;
            }

            if (MediaLibrary.IsTextPath(item.Path))
            {
                ShowTextViewer(item.Path);
                return;
            }

            Debug.Log($"[KuruPlayer] UI select '{item.DisplayName}' -> {item.Path}");

            // Vault files cannot be decoded in place: their name and payload
            // are encrypted. A locked one opens the code card; one whose code
            // was already entered decrypts to the temp folder and plays.
            if (item.IsVault)
            {
                PlayVaultItem(item);
                return;
            }

            if (item.IsImage || MediaLibrary.IsImagePath(item.Path))
            {
                ShowImage(item);
                return;
            }

            // Only films longer than ten minutes and already past the opening
            // credits offer a resume, so a short clip always starts at zero.
            // The key is file name + size, so the same file resumes from any
            // source (local, USB, SMB, WebDAV, URL, media server).
            if (AppState.TryGetResumeFor(item.Path, item.SizeBytes, out var seconds))
            {
                ShowResumePrompt(item, seconds);
                return;
            }

            StartPlayback(item, 0.0);
        }

        /// <summary>
        /// SMB has no streaming pipeline in the player; fetch a local copy in
        /// the transfer cache and play that. The original share is untouched.
        /// </summary>
        private void PlaySmb(MediaItem item, double startSeconds = 0.0)
        {
            if (_smbOpening)
            {
                ShowToast("Still processing...", 2f);
                return;
            }

            Debug.Log($"[KuruPlayer] SMB open '{item.DisplayName}' -> {item.Path}");

            // Sound + video stream through a loopback seekable HTTP proxy;
            // stills and text documents need a local copy first.
            if (item.IsText || MediaLibrary.IsTextPath(item.Path) ||
                item.IsImage || MediaLibrary.IsImagePath(item.Path))
                StartCoroutine(PlaySmbCoroutine(item));
            else
                PlaySmbStream(item, startSeconds);
        }

        /// <summary>
        /// SMB media streaming: register a random token; ExoPlayer reads
        /// arbitrary HTTP ranges, which map to SMBJ random reads. No full-file
        /// temp copy. Original share is untouched.
        /// </summary>
        private void PlaySmbStream(MediaItem item, double startSeconds = 0.0)
        {
            _smbOpening = true;
            ShowProcessing("Processing...");
            try
            {
                var streamUrl = SmbFs.GetStreamUrl(item.Path);
                if (string.IsNullOrEmpty(streamUrl))
                    throw new InvalidOperationException("No SMB streaming URL");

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
                // The Processing plaque stays up through player preparation;
                // TickPlaybackProcessing hides it once the stream is ready.
            }
            catch (Exception ex)
            {
                FinishPlaybackProcessing();
                HideProcessing();
                ShowToast("SMB open failed: " + ex.Message, 3f);
                Debug.LogWarning("[KuruPlayer] SMB streaming failed: " + ex);
            }
            finally { _smbOpening = false; }
        }

        private void StartPlaybackStreaming(MediaItem item, bool audioOnly, string autoDetectSource = null,
            double startSeconds = 0.0, string progressName = null, long progressSize = 0)
        {
            ClearImage();
            // A loopback stream URL carries no file extension, so an audio
            // flag can be missing when the source listing did not set it.
            // Derive it from the original remote path as well: sending an
            // audio-only file through Media3's video branch leaves a dead
            // render texture on screen (a stale still frame).
            audioOnly = audioOnly || item.IsAudio ||
                        MediaLibrary.IsAudioPath(autoDetectSource ?? "") ||
                        MediaLibrary.IsAudioPath(item.Path);
            _video.AudioOnlyHint = audioOnly;
            _playlist = new List<MediaItem>(_items);

            // The previous remote stream is done: drop its mapping and free
            // the proxy source so long sessions do not accumulate clients.
            ReleasePreviousRemoteStream();

            // Remember which original remote path this (possibly loopback)
            // stream URL belongs to, so prev/next and auto-next can find it.
            if (!string.IsNullOrEmpty(autoDetectSource) &&
                !string.Equals(autoDetectSource, item.Path, StringComparison.Ordinal))
            {
                _streamSourceByUrl[item.Path] = autoDetectSource;
                if (LoopbackStreamProxy.IsProxyUrl(item.Path))
                    _lastStreamUrl = item.Path;
            }

            // Resume key is file name + size, independent of the random
            // loopback URL, so the same file resumes from any source.
            var keyName = !string.IsNullOrEmpty(progressName)
                ? progressName
                : (!string.IsNullOrEmpty(autoDetectSource) ? autoDetectSource : item.Path);
            var keySize = progressSize > 0 ? progressSize : item.SizeBytes;
            _video.ProgressKey = AppState.ProgressKeyFor(keyName, keySize);

            BeginPlaybackProcessing();
            _video.PlayFileAt(item.Path, startSeconds > 0 ? startSeconds : 0.0);
            // The player receives a random loopback URL; auto-detect needs the
            // original media name / extension, not token-less HTTP.
            AppState.AutoDetectVr(!string.IsNullOrEmpty(autoDetectSource)
                ? autoDetectSource : item.DisplayName ?? "");
        }

        /// <summary>
        /// SMB has no streaming pipeline in the player; fetch a local copy in
        /// the transfer cache and play that. The share copy runs on a worker
        /// thread so the UI keeps rendering; a "Processing..." plaque is shown
        /// meanwhile. The original share is untouched.
        /// </summary>
        private IEnumerator PlaySmbCoroutine(MediaItem item)
        {
            _smbOpening = true;
            ShowProcessing("Processing...");

            // FileOps.TempDir reads Unity state: resolve on the main thread.
            var tempRoot = "";
            try { tempRoot = FileOps.TempDir(); } catch { }

            var sourcePath = item.Path;
            string localPath = null;
            Exception error = null;

            // All JNI calls stay on Unity's main thread. Java owns only the
            // actual share copy; we pump frames while polling it.
            SmbFs.SmbDownloadJob job = null;
            try { job = SmbFs.StartDownloadToCache(sourcePath, tempRoot); }
            catch (Exception ex) { error = ex; }

            while (error == null)
            {
                var done = false;
                try { done = SmbFs.PollDownloadToCache(job); }
                catch (Exception ex) { error = ex; break; }

                if (done)
                {
                    localPath = job.LocalPath;
                    break;
                }
                ShowProcessing(string.IsNullOrEmpty(SmbFs.DownloadProgressText)
                    ? "Processing..." : SmbFs.DownloadProgressText);
                yield return null;
            }

            _smbOpening = false;
            HideProcessing();

            if (error != null)
            {
                ShowToast("SMB open failed: " + error.Message, 3f);
                Debug.LogWarning("[KuruPlayer] SMB download failed: " + error);
                yield break;
            }

            if (string.IsNullOrEmpty(localPath))
            {
                ShowToast("SMB open failed: no local copy was created.", 3f);
                yield break;
            }

            if (!File.Exists(localPath))
            {
                ShowToast("SMB open failed: local copy is missing.", 3f);
                yield break;
            }

            if (MediaLibrary.IsTextPath(sourcePath))
            {
                ShowTextViewer(localPath, sourcePath, item.DisplayName);
                yield break;
            }

            var local = new MediaItem
            {
                Path = localPath,
                DisplayName = item.DisplayName,
                SizeBytes = item.SizeBytes,
                DurationSeconds = item.DurationSeconds,
                IsImage = item.IsImage || MediaLibrary.IsImagePath(localPath),
                IsAudio = item.IsAudio
            };

            try { Play(local); }
            catch (Exception ex)
            {
                ShowToast("Open failed: " + ex.Message, 3f);
                Debug.LogWarning("[KuruPlayer] SMB local open failed: " + ex);
            }
        }

        private void StartPlayback(MediaItem item, double seconds)
        {
            if (item == null)
                return;

            ClearImage();
            _video.AudioOnlyHint = false;

            // Snapshot the folder so reordering it later, or browsing away,
            // does not change what "next" means for this playback.
            _playlist = new List<MediaItem>(_items);

            _video.ProgressKey = AppState.ProgressKeyFor(item.Path, item.SizeBytes);
            BeginPlaybackProcessing();
            _video.PlayFileAt(item.Path, seconds);
        }

        /// <summary>
        /// Opens an encrypted row. If one of the session codes already opened
        /// it, the file is decrypted into the temp folder and played at once;
        /// otherwise the code card asks for the four digits.
        /// </summary>
        private void PlayVaultItem(MediaItem item)
        {
            if (item == null)
                return;

            if (_vaultJobActive)
            {
                ShowToast("Wait for the current encryption job to finish.", 2.5f);
                return;
            }

            _video.AudioOnlyHint = false;

            var code = VaultSession.CodeFor(item.Path);

            if (string.IsNullOrEmpty(code))
            {
                OpenVault(item);
                return;
            }

            // Vault videos stream in place: .a180h decrypts only its first
            // MiB, .a180 decrypts on the fly. No temp copy in either case and
            // the original stays encrypted.
            if (!item.IsImage &&
                (item.Path.EndsWith(".a180h", StringComparison.OrdinalIgnoreCase) ||
                 item.Path.EndsWith(".a180", StringComparison.OrdinalIgnoreCase)))
            {
                var streamUri = VaultBridge.HeaderContentUri(item.Path);
                var displayName = item.DisplayName;

                if (string.IsNullOrEmpty(streamUri))
                {
                    ShowToast("Cannot open encrypted stream. " + VaultBridge.LastError, 3f);
                    return;
                }

                SetVaultVisible(false);
                ClearImage();
                _playlist = new List<MediaItem>();
                _video.AudioOnlyHint = item.IsAudio;
                // Remember which encrypted source this loopback stream URL
                // belongs to so Encrypt can reopen the decrypt dialog for it.
                _vaultLivePaths[streamUri] = item.Path;
                _video.ProgressKey = AppState.ProgressKeyFor(item.Path, item.SizeBytes);
                _video.PlayFileAt(streamUri, 0.0);
                SetHidden(true);
                ShowToast("Streaming: " + displayName, 3f);
                return;
            }

            // Pressing play twice should not write a second multi-gigabyte
            // copy: reuse the temp file made earlier in this run.
            if (_vaultTempPaths.TryGetValue(item.Path, out var cached) && File.Exists(cached))
            {
                PlayDecrypted(cached, item.Path);
                return;
            }

            try
            {
                Directory.CreateDirectory(VaultSession.TempFolder);
            }
            catch (Exception ex)
            {
                OpenVault(item);
                VaultStatus("Cannot create the temporary folder: " + ex.Message);
                return;
            }

            OpenVault(item);
            _vaultAction = "temp";
            UpdateVaultControls();
            StartVaultJob(VaultBridge.StartDecrypt(item.Path, code,
                VaultSession.TempFolder, false));
        }

        /// <summary>Debug smoke test + any caller already holding a session code.</summary>
        public void PlayVaultContentPath(string source, string code)
        {
            if (string.IsNullOrEmpty(source) || !VaultSession.IsCode(code))
                return;

            var folder = Path.GetDirectoryName(source);

            if (!string.IsNullOrEmpty(folder))
                VaultSession.Unlock(code, folder);

            PlayVaultItem(new MediaItem
            {
                Path = source,
                DisplayName = Path.GetFileNameWithoutExtension(source),
                IsVault = true
            });
        }

        /// <summary>
        /// Still image instead of a clip: stop the video pipeline so its
        /// paused frame cannot overwrite the picture, then hand the decoded
        /// texture to the screen (the VR sphere picks it up automatically).
        /// </summary>
        private void ShowImage(MediaItem item)
        {
            if (item == null)
                return;

            if (HttpFs.IsHttp(item.Path))
            {
                ShowHttpImage(item);
                return;
            }

            if (SshFs.IsSftp(item.Path))
            {
                StartCoroutine(PlaySftpDownloadCoroutine(item));
                return;
            }

            if (NfsFs.IsNfs(item.Path))
            {
                StartCoroutine(PlayNfsCoroutine(item));
                return;
            }

            if (WebDavFs.IsWebDav(item.Path))
            {
                // Buffer into the temp cache first (progress bar), then show.
                StartCoroutine(ShowRemoteImageRoutine(item));
                return;
            }

            ShowLocalImageFromPath(item, item.Path);
        }

        private void ShowLocalImageFromPath(MediaItem item, string displayPath)
        {
            _video.StopPlayback();

            if (_imageRoutine != null)
            {
                StopCoroutine(_imageRoutine);
                _imageRoutine = null;
            }

            _screen?.SetVideo(null);
            ClearImageTexture();

            _imageMode = true;
            _imageName = item.DisplayName;
            _imagePath = item.Path;

            // Keep the request alive while the texture is on screen: the
            // DownloadHandler owns the native texture, so disposing it early
            // would blank the picture. It is released by ClearImageTexture.
            // Escape the path properly: film folders often contain spaces and
            // other URL-hostile characters, and a malformed file:// URL made
            // the loader fail only for those names.
            var imageUri = new UriBuilder
            {
                Scheme = Uri.UriSchemeFile,
                Host = string.Empty,
                Path = displayPath
            }.Uri.AbsoluteUri;

            _imageRequest = UnityWebRequestTexture.GetTexture(imageUri, true);
            _imageRoutine = StartCoroutine(LoadImageRoutine(item));

            if (_status != null)
                _status.text = Truncate(item.DisplayName, 42);

            if (_hint != null)
                _hint.text = "Image";

            // The 0.25 s label refresh repaints the row highlight; rebuilding
            // the list from inside the row's click handler would destroy the
            // button that is still dispatching the event.
        }

        private IEnumerator LoadImageRoutine(MediaItem item, string streamUrl = null)
        {
            var request = _imageRequest;

            if (request == null)
            {
                _imageRoutine = null;
                yield break;
            }

            yield return request.SendWebRequest();

            // A proxy-backed image request is one-shot: release the remote
            // source either way once the response has been received.
            if (!string.IsNullOrEmpty(streamUrl) && LoopbackStreamProxy.IsProxyUrl(streamUrl))
            {
                _imageProxyUrl = "";
                try { LoopbackStreamProxy.Instance.ReleaseUrl(streamUrl); } catch { }
            }

            if (request.result != UnityWebRequest.Result.Success ||
                request.downloadHandler == null)
            {
                OnStatus("Image error: " + request.error);
                _imageMode = false;
                _imageRoutine = null;
                ClearImageTexture();
                yield break;
            }

            var texture = DownloadHandlerTexture.GetContent(request);

            if (!_imageMode || texture == null || !ReferenceEquals(request, _imageRequest))
            {
                _imageRoutine = null;
                yield break;
            }

            _imageTexture = texture;
            _screen?.SetVideo(texture);
            AppState.SetVideoSourceResolution(texture.width, texture.height);

            if (_hint != null)
                _hint.text = $"{texture.width} x {texture.height}   Image";

            _imageRoutine = null;
        }

        private void ClearImageTexture()
        {
            if (_imageTexture != null)
            {
                Destroy(_imageTexture);
                _imageTexture = null;
            }

            if (_imageRequest != null)
            {
                _imageRequest.Dispose();
                _imageRequest = null;
            }

            ReleaseImageProxy();
        }

        private void ClearImage()
        {
            if (!_imageMode && _imageTexture == null && _imageRoutine == null && _imageRequest == null)
                return;

            if (_imageRoutine != null)
            {
                StopCoroutine(_imageRoutine);
                _imageRoutine = null;
            }

            _imageMode = false;
            _imagePath = null;
            _imageName = null;
            _screen?.SetVideo(null);
            ClearImageTexture();
            ClearRemoteImageTemp();
        }

        /// <summary>
        /// Plays the most recent unfinished film from any folder. Shown as a
        /// "Continue" button next to the file-list pager.
        /// </summary>
        private void PlayLastWatched()
        {
            var path = AppState.LastWatchedPath;
            if (string.IsNullOrEmpty(path))
            {
                OnStatus("Nothing to continue.");
                return;
            }

            MediaItem item = null;
            double seconds = 0.0;

            if (File.Exists(path) && AppState.TryGetResume(path, out seconds))
            {
                item = new MediaItem
                {
                    Path = path,
                    DisplayName = Path.GetFileNameWithoutExtension(path),
                    SizeBytes = 0
                };
            }
            else if (_items != null)
            {
                // Remote sources store the name + size key as "last watched";
                // resolve it against the folder currently on screen.
                foreach (var candidate in _items)
                {
                    if (candidate == null || candidate.IsImage || candidate.IsText || candidate.IsVault)
                        continue;

                    var keySource = candidate.Path;
                    var keySize = candidate.SizeBytes;
                    if (MediaServer.IsVirtual(keySource))
                    {
                        // Media-server rows identify the file by item id; the
                        // resume key uses the original file name + size.
                        PreparedServerStream prepared = null;
                        lock (_serverPreparedLock) { _serverPrepared.TryGetValue(keySource, out prepared); }
                        if (prepared != null)
                        {
                            if (!string.IsNullOrEmpty(prepared.OriginalName))
                                keySource = prepared.OriginalName;
                            if (prepared.ContentLength > 0)
                                keySize = prepared.ContentLength;
                        }
                        else if (_serverItems.TryGetValue(keySource, out var serverItem) &&
                                 serverItem != null && !string.IsNullOrEmpty(serverItem.OriginalName))
                        {
                            keySource = serverItem.OriginalName;
                            if (keySize <= 0 && serverItem.SizeBytes > 0)
                                keySize = serverItem.SizeBytes;
                        }
                    }

                    var key = AppState.ProgressKeyFor(keySource, keySize);
                    if (!string.Equals(key, path, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (AppState.TryGetResumeFor(keySource, keySize, out seconds))
                    {
                        item = candidate;
                        break;
                    }
                }
            }

            if (item == null)
            {
                OnStatus("Nothing to continue.");
                return;
            }

            ShowResumePrompt(item, seconds);
        }

        private void OnPlayClicked()
        {
            if (_imageMode)
            {
                OnStatus("Still image");
                return;
            }

            _video.TogglePlay();
        }

        private void OnLoopClicked()
        {
            AppState.ToggleLoop();
        }

        private void OnAutoNextClicked()
        {
            AppState.ToggleAutoNext();
        }

        private static readonly float[] PlaybackSpeeds =
        {
            0.25f, 0.5f, 0.75f, 1f, 1.25f, 1.5f, 2f, 3f, 4f
        };

        /// <summary>
        /// Pick an exact speed in one click (no cycling). Lives in Mods next
        /// to the VR mode buttons; pitch stays unchanged, speed resets to
        /// 1x for every new file.
        /// </summary>
        private void SetSpeedDirect(float speed)
        {
            AppState.PlaybackSpeed = speed;
            _video.ApplySpeed(AppState.PlaybackSpeed);
            RefreshSpeedLabels();
        }

        private static string SpeedName(float speed) => $"{speed:0.00}x";

        private void RefreshSpeedLabels()
        {
            if (_speedLabel != null)
                _speedLabel.text = SpeedName(AppState.PlaybackSpeed);

            foreach (var pair in _speedButtons)
                SetToggleState(pair.Value, Mathf.Approximately(pair.Key, AppState.PlaybackSpeed));
        }

        /// <summary>
        /// Folder order used for auto-next and the PREV/NEXT buttons. Prefers
        /// the snapshot taken when playback started; falls back to listing
        /// the file's own folder (e.g. an "open with" launch) when the
        /// snapshot does not contain it.
        /// </summary>
        private List<MediaItem> PlaylistFor(string current)
        {
            if (string.IsNullOrEmpty(current))
                return _playlist;

            if (_playlist != null && _playlist.Exists(item =>
                    string.Equals(item.Path, current, StringComparison.OrdinalIgnoreCase)))
            {
                return _playlist;
            }

            // Remote paths have no local directory to re-list; the snapshot
            // taken when playback started is the playlist.
            if (FileOps.IsRemote(current))
                return _playlist;

            var folder = Path.GetDirectoryName(current);
            return string.IsNullOrEmpty(folder) ? _playlist : MediaLibrary.ListVideos(folder);
        }

        private void OnPrevClicked()
        {
            StepTrack(-1);
        }

        private void OnNextClicked()
        {
            StepTrack(1);
        }

        private void StepTrack(int delta)
        {
            var current = _imageMode ? _imagePath : (_video != null ? _video.CurrentPath : null);

            if (string.IsNullOrEmpty(current))
                return;

            // A playing remote file shows as a loopback stream URL; map it
            // back to the original browser path first.
            var lookup = ResolveSourcePath(current);
            var list = PlaylistFor(lookup);
            if (list == null || list.Count == 0)
                return;

            var index = list.FindIndex(item =>
                string.Equals(item.Path, lookup, StringComparison.OrdinalIgnoreCase));

            if (index < 0)
                return;

            var target = index + delta;

            if (target < 0 || target >= list.Count)
            {
                OnStatus(delta < 0 ? "First item in the folder." : "Last item in the folder.");
                return;
            }

            // Keep the snapshot so repeated presses walk the same list even
            // if the browser was navigated to another folder meanwhile.
            _playlist = list;

            if (list[target].IsVault)
            {
                PlayVaultItem(list[target]);
                return;
            }

            if (MediaServer.IsVirtual(list[target].Path))
            {
                PlayMediaServer(list[target]);
                return;
            }

            if (SshFs.IsSftp(list[target].Path))
            {
                PlaySftp(list[target]);
                return;
            }

            if (SmbFs.IsSmb(list[target].Path))
            {
                PlaySmb(list[target]);
                return;
            }

            if (NfsFs.IsNfs(list[target].Path))
            {
                PlayNfs(list[target]);
                return;
            }

            if (WebDavFs.IsWebDav(list[target].Path) || HttpFs.IsHttp(list[target].Path))
            {
                PlayRemote(list[target], 0.0, false);
                return;
            }

            if (list[target].IsImage)
            {
                ShowImage(list[target]);
            }
            else
            {
                // Leaving a still behind: clear the image state so the label,
                // highlight and seek bar follow the video that is loading.
                ClearImage();
                _video.AudioOnlyHint = false;
                _video.PlayFileExternal(list[target].Path);
            }
        }

        /// <summary>
        /// Next video after <paramref name="current"/> in alphabetical browser
        /// order. Falls back to the file's own folder when playback did not
        /// start from a row (e.g. an "open with" intent).
        /// </summary>
        private string ResolveNextPath(string current)
        {
            if (string.IsNullOrEmpty(current))
                return null;

            var source = ResolveSourcePath(current);
            var list = PlaylistFor(source);
            var index = list != null
                ? list.FindIndex(item => string.Equals(item.Path, source, StringComparison.OrdinalIgnoreCase))
                : -1;

            if (list == null || index < 0)
            {
                Debug.Log("[KuruPlayer] auto-next: end of the folder list.");
                return null;
            }

            // Auto-next is driven by the video player, so it can only hand it
            // a real clip. Stills in the folder are skipped, not failed.
            for (var i = index + 1; i < list.Count; i++)
            {
                if (list[i].IsImage || list[i].IsVault)
                    continue;

                var nextPath = list[i].Path;

                // Media-server items are prepared in the background when the
                // current item starts; auto-next only uses a ready stream.
                if (MediaServer.IsVirtual(nextPath))
                {
                    PreparedServerStream prepared = null;
                    lock (_serverPreparedLock) { _serverPrepared.TryGetValue(nextPath, out prepared); }
                    if (prepared == null || !prepared.Ok || string.IsNullOrEmpty(prepared.StreamUrl))
                    {
                        Debug.Log("[KuruPlayer] auto-next: media server item is not ready yet.");
                        return null;
                    }
                    ReleasePreviousRemoteStream();
                    _streamSourceByUrl[prepared.StreamUrl] = nextPath;
                    _lastStreamUrl = prepared.StreamUrl;
                    if (_video != null)
                    {
                        _video.VrHint = prepared.VrHint ?? "";
                        _video.AutoDetectPathHint = prepared.OriginalName ?? "";
                        long keySize = prepared.ContentLength;
                        if (keySize <= 0 && _serverItems.TryGetValue(nextPath, out var nextServerItem) &&
                            nextServerItem != null)
                            keySize = nextServerItem.SizeBytes;
                        _video.ProgressKey = AppState.ProgressKeyFor(
                            string.IsNullOrEmpty(prepared.OriginalName) ? nextPath : prepared.OriginalName,
                            keySize > 0 ? keySize : 0);
                    }
                    return prepared.StreamUrl;
                }

                // The video player cannot open a remote path directly: hand
                // it a playable stream URL instead and remember the mapping
                // so the following auto-next can map back again.
                if (SshFs.IsSftp(nextPath))
                {
                    try
                    {
                        if (!SshFs.TryParse(nextPath, out var sftpProfileId, out var sftpRemote))
                            return null;
                        var sr = SshFs.StreamUrl(sftpProfileId, sftpRemote);
                        if (!sr.ok || string.IsNullOrEmpty(sr.url))
                        {
                            Debug.LogWarning("[KuruPlayer] auto-next: SFTP open failed: " + SshFirstLine(sr.error ?? ""));
                            return null;
                        }
                        _streamSourceByUrl[sr.url] = nextPath;
                        if (_video != null)
                            _video.ProgressKey = AppState.ProgressKeyFor(nextPath, list[i].SizeBytes);
                        return sr.url;
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning("[KuruPlayer] auto-next: SFTP open failed: " + ex.Message);
                        return null;
                    }
                }

                if (NfsFs.IsNfs(nextPath))
                {
                    try
                    {
                        var streamUrl = NfsFs.GetStreamUrl(nextPath);
                        _streamSourceByUrl[streamUrl] = nextPath;
                        if (_video != null)
                            _video.ProgressKey = AppState.ProgressKeyFor(nextPath, list[i].SizeBytes);
                        return streamUrl;
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning("[KuruPlayer] auto-next: NFS open failed: " + ex.Message);
                        return null;
                    }
                }

                if (WebDavFs.IsWebDav(nextPath))
                {
                    try
                    {
                        var streamUrl = WebDavFs.GetStreamUrl(nextPath);
                        _streamSourceByUrl[streamUrl] = nextPath;
                        if (_video != null)
                            _video.ProgressKey = AppState.ProgressKeyFor(nextPath, list[i].SizeBytes);
                        return streamUrl;
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning("[KuruPlayer] auto-next: WebDAV open failed: " + WebDavFs.CleanError(ex));
                        return null;
                    }
                }

                if (HttpFs.IsHttp(nextPath))
                {
                    try
                    {
                        var streamUrl = HttpFs.GetStreamUrl(nextPath);
                        _streamSourceByUrl[streamUrl] = nextPath;
                        if (_video != null)
                            _video.ProgressKey = AppState.ProgressKeyFor(nextPath, list[i].SizeBytes);
                        return streamUrl;
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning("[KuruPlayer] auto-next: URL open failed: " +
                                         HttpFs.ScrubCredentials(ex.Message));
                        return null;
                    }
                }

                if (_video != null)
                    _video.ProgressKey = AppState.ProgressKeyFor(nextPath, list[i].SizeBytes);
                return nextPath;
            }

            Debug.Log("[KuruPlayer] auto-next: no later video in the folder list.");
            return null;
        }

        private void OnAmbientClicked()
        {
            AppState.ToggleAmbient();
        }

        private void OnHandsClicked()
        {
            AppState.CycleHandVisual();
            RefreshPictureLabels();
        }

        private void OnThreeDClicked()
        {
            AppState.ToggleThreeD();
        }

        private void OnQualityClicked()
        {
            AppState.CycleQuality();
        }

        private void OnProjectionClicked()
        {
            AppState.CycleProjection();
        }

        private void OnToastRequested(string message)
        {
            if (!string.IsNullOrEmpty(message))
                ShowToast(message, 5f);
        }

        private void OnStatus(string message)
        {
            // The header already shows the file name; keep the status line for
            // the state itself so the name is not printed twice.
            if (message.StartsWith("Playing: ", StringComparison.Ordinal))
                message = "Playing";
            else if (message.StartsWith("Paused: ", StringComparison.Ordinal))
                message = "Paused";
            else if (message.StartsWith("Finished: ", StringComparison.Ordinal))
                message = "Finished";
            else if (message.StartsWith("Preparing ", StringComparison.Ordinal))
                // The bold header already carries the file name; repeating it
                // in the grey hint read as a duplicate line.
                message = "Preparing\u2026";

            if (_hint != null)
                _hint.text = message;

            // A failed decoder must be visible even when the panel is hidden:
            // the old behaviour was a black screen with only a logcat line.
            if (!string.IsNullOrEmpty(message) &&
                (message.StartsWith("Cannot prepare", StringComparison.Ordinal) ||
                 message.StartsWith("Video error", StringComparison.Ordinal) ||
                 message.Contains("decoder failed")))
            {
                ShowToast(message, 5f);
            }
        }

        public void RescanLibrary()
        {
            if (!isActiveAndEnabled)
                return;

            NavigateTo(_folderPath);
        }

        /// <summary>adb helper: page the file list to a specific row.</summary>
        public void SetDebugSelect(int index)
        {
            if (_items == null || _items.Count == 0)
                return;

            index = Mathf.Clamp(index, 0, _items.Count - 1);
            _page = index / RowsPerPage;
            BuildFileList(ContentRoot);
        }

        private void Update()
        {
            UpdateHidKeyboard();
            UpdateSystemKeyboardInput();
            UpdateVoiceInput();
            UpdateTextViewerSystemTextPending();
            TickTextViewerAutoSave();
            TickSleepTimer();
            TickUsbThermal();
            TickVoiceModels();
            TickAutoSubs();

            if (_smbDiscovered)
            {
                _smbDiscovered = false;
                RebuildSmbList();
                var count = _smbDevices.Count;
                if (count > 0)
                    SetSmbStatus(count + " device(s) found. Pick one, or type smb://host/share. Connect needs a share.");
                else if (!_smbProbing)
                    SetSmbStatus(string.IsNullOrEmpty(SmbFs.LastError)
                        ? "0 SMB hosts found (mDNS + TCP 445 scan). Type smb://PC-NAME/share or smb://192.168.1.x/share."
                        : SmbFs.LastError);
            }

            TickNfs();
            TickSsh();

            if (_smbProbed)
            {
                _smbProbed = false;
                _smbShares.Clear();
                _smbSharesServer = _smbProbeServer ?? "";

                if (_smbProbedShares != null && _smbProbedShares.Count > 0)
                {
                    foreach (var s in _smbProbedShares) _smbShares.Add(s);
                    var more = _smbShares.Count > 9 ? " First 9 shown." : "";
                    SetSmbStatus(_smbShares.Count + " shared folder(s) found on " + _smbSharesServer +
                        ". Pick one." + more);
                    RebuildSmbList();
                }
                else if (SmbFs.LastAuthRequired)
                {
                    var detail = (SmbFs.LastError ?? "").Split('\n')[0];
                    SetSmbStatus("Login required. Enter the user name and password (if any) in the SMB fields above, then press Connect." +
                        (string.IsNullOrEmpty(detail) ? "" : "\n" + detail));
                }
                else if (!string.IsNullOrEmpty(SmbFs.LastError))
                {
                    SetSmbStatus(SmbFs.LastError);
                }
                else
                {
                    SetSmbStatus("No shared folders found on " + _smbSharesServer +
                        ". Check that File and printer sharing is enabled and the account has access.");
                }
            }

            if (_webDavListDone)
            {
                _webDavListDone = false;
                HideProcessing();

                var listing = _webDavListingResult;
                _webDavListingResult = null;
                var target = _webDavListingTarget;

                if (listing != null && string.Equals(_folderPath, target, StringComparison.Ordinal))
                {
                    _webDavFolders.Clear();
                    _webDavItems.Clear();
                    if (listing.Directories != null) _webDavFolders.AddRange(listing.Directories);
                    if (listing.Videos != null) _webDavItems.AddRange(listing.Videos);

                    var listingError = listing.Error ?? "";
                    BuildBrowser(ContentRoot);

                    if (!string.IsNullOrEmpty(listingError))
                    {
                        Debug.LogWarning("[KuruPlayer] WebDAV listing failed: " + FirstDisplayLine(listingError));
                        // Return to the address panel with the full reason and
                        // address hints instead of leaving an empty browser.
                        ShowWebDavPanel();
                        SetWebDavStatus(listingError);
                    }
                }
            }

            if (_urlProbeDone)
            {
                _urlProbeDone = false;
                HandleUrlProbeFinished();
            }

            var head = _camera != null ? _camera.transform.position : Vector3.zero;
            _right = XrHandInput.Read(XRNode.RightHand, _rigRoot, head);
            _left = XrHandInput.Read(XRNode.LeftHand, _rigRoot, head);
            if (!_right.tracked) _smoothedAimRightValid = false;
            if (!_left.tracked) _smoothedAimLeftValid = false;

            UpdateScreenDrag();
            UpdateSticks();
            UpdateButtons();
            UpdateVaultJob();
            TickUPnP();
            TickMediaServers();
            TickMediaServerPlayback();
            TickTitlePicker();
            TickPlaybackProcessing();

            // Returning from the All files access screen: refresh the browser
            // so a grant takes effect without hunting for Rescan. This also
            // reveals .txt/.md and encrypted files that scoped storage hid.
            if (_usbGrantPending && Application.isFocused &&
                Time.unscaledTime - _usbGrantOpenedAt > 1.5f)
            {
                _usbGrantPending = false;
                if (_usbPanel != null && _usbPanel.activeSelf)
                    PopulateExternalUsb();
                if (_voicePickerPanel != null && _voicePickerPanel.activeSelf)
                    RefreshVoicePicker();
                BuildBrowser(ContentRoot);
            }

            var trigger = ReadTriggerDown();

            _triggerHeld = XRSettings.isDeviceActive
                ? _right.trigger || _left.trigger
                : Input.GetMouseButton(0) || Input.GetKey(KeyCode.Space);

            UpdateSeek();

            // Toast fades out independently of the panel's visibility.
            if (_toastTimer > 0f)
            {
                _toastTimer -= Time.deltaTime;

                if (_toastTimer <= 0f && _toastGroup != null)
                    _toastGroup.alpha = 0f;
            }

            if (_hidden)
            {
                // A system notice (finished timer / overheat) lives on its own
                // head-locked camera canvas, so it stays usable while the
                // browser is hidden; a trigger press closes the notice instead
                // of reopening the interface.
                if (_timerAlertOpen)
                {
                    UpdateTimerAlertPointer(trigger);
                    return;
                }

                if (trigger)
                    SetHidden(false);

                SetBeamActive(false);
                return;
            }

            _refreshTimer += Time.deltaTime;
            if (_refreshTimer >= 0.25f)
            {
                _refreshTimer = 0f;
                RefreshLabels();
            }

            UpdatePointer(trigger);

            UpdateKbdBackspaceRepeat();

            if (_reticle != null)
                _reticle.SetActive(!ActivePointerHand(out _).tracked);
        }

        /// <summary>
        /// Holding grip and sweeping the controller drags the video frame
        /// across the sphere, the same way desktop players pan a floating
        /// window. The delta is taken from the pointing ray so the frame
        /// tracks the hand 1:1 in angle.
        /// </summary>
        private void UpdateScreenDrag()
        {
            var hand = _right.grip ? _right
                : _left.grip ? _left
                : _right.tracked ? _right : _left;

            if (!hand.tracked || !hand.grip)
            {
                if (_gripDown && _panelDrag)
                {
                    AppState.SetUiPanelPosition(transform.localPosition);
                    _panelDrag = false;
                }

                if (_textViewerDrag)
                {
                    _textViewerDrag = false;
                    if (_textViewerDragWindow != null && _textViewerDragWindow.WindowRect != null)
                        AppState.SetTextViewerPosition(_textViewerDragWindow.WindowRect.localPosition);
                    _textViewerDragWindow = null;
                }

                _gripDown = false;
                _helpDrag = false;
                _keyboardDrag = false;
                return;
            }

            var aim = XrHandInput.YawPitch(hand.aim);

            if (!_gripDown)
            {
                _gripDown = true;
                _gripAim = aim;

                // The on-screen keyboard sits on top of every panel: grabbing
                // it with the beam moves the keyboard itself out of the way of
                // the fields underneath instead of moving the whole UI.
                if (_keyboardPanel != null && _keyboardPanel.activeSelf && IsHandOverKeyboard(hand))
                {
                    _panelDrag = false;
                    _helpDrag = false;
                    _textViewerDrag = false;
                    _textViewerDragWindow = null;
                    _keyboardDrag = true;
                    _keyboardDragStartHand = hand.position;
                    _keyboardDragStartPos = ((RectTransform)_keyboardPanel.transform).anchoredPosition;
                    return;
                }
                _keyboardDrag = false;

                // The text viewer is a free window: grip over it drags the
                // window itself, grip anywhere else still works normally.
                var textWindow = TextViewerUnderHand(hand);
                if (textWindow != null)
                {
                    _panelDrag = false;
                    _helpDrag = false;
                    _textViewerDrag = true;
                    _textViewerDragWindow = textWindow;
                    _textViewerActive = textWindow;
                    textWindow.DragStartHand = hand.position;
                    textWindow.DragStartPos = textWindow.WindowRect.localPosition;
                    return;
                }

                _textViewerDrag = false;
                _textViewerDragWindow = null;

                // Help is modal: while it is open, grip only drags the Help
                // window itself, never the main panel underneath it.
                if (IsHelpOpen && !_hidden)
                {
                    _panelDrag = false;
                    _helpDrag = IsHandOverHelp(hand);

                    if (_helpDrag)
                    {
                        _helpDragStartHand = hand.position;
                        _helpDragStartPos = _helpWindowRect.localPosition;
                    }

                    return;
                }

                _helpDrag = false;

                // Grip while the beam is on the panel grabs the panel; grip
                // anywhere else keeps the original behaviour and orbits the
                // video frame. One gesture, two targets, no mode switch.
                _panelDrag = !_hidden && IsPointerOverPanel();

                if (_panelDrag)
                {
                    _panelDragStartHand = hand.position;
                    _panelDragStartPos = transform.localPosition;
                }

                return;
            }

            if (_keyboardDrag)
            {
                DragKeyboard(hand.position);
                return;
            }

            if (_helpDrag)
            {
                DragHelp(hand.position);
                return;
            }

            if (_textViewerDrag)
            {
                DragTextViewer(hand.position);
                return;
            }

            if (_panelDrag)
            {
                DragPanel(hand.position);
                return;
            }

            if (IsHelpOpen && !_hidden)
                return;

            var delta = aim - _gripAim;

            if (delta.x > 180f)
                delta.x -= 360f;
            else if (delta.x < -180f)
                delta.x += 360f;

            _gripAim = aim;

            if (_screen == null)
                return;

            if (Mathf.Abs(delta.x) > 0.01f || Mathf.Abs(delta.y) > 0.01f)
            {
                // VR-video sphere: drag on the "sphere" to recenter it,
                // including 180° clips, instead of moving a hidden screen.
                if (AppState.IsVrVideo && _screen.VrSphere != null)
                    _screen.VrSphere.Orbit(delta.x, delta.y);
                else
                    _screen.Orbit(delta.x, delta.y);
            }
        }

        private bool IsPointerOverPanel()
        {
            if (_pointer == null || _camera == null)
                return false;

            var rect = (RectTransform)transform;

            if (RectTransformUtility.RectangleContainsScreenPoint(rect, _pointer.position, _camera))
                return true;

            return _hover != null && _hover.transform.IsChildOf(transform);
        }

        // Panel drag sensitivity: hand motion -> panel motion. Higher = the
        // panel moves faster than the hand (was 1.35; raised so left/right/
        // up/down repositioning isn't sluggish).
        private const float PanelDragGain = 2.6f;

        private void DragPanel(Vector3 handPosition)
        {
            var delta = handPosition - _panelDragStartHand;

            // The panel lives in rig-local space, so a world-space hand delta
            // has to be expressed in the rig's axes before it is added.
            if (transform.parent != null)
                delta = transform.parent.InverseTransformVector(delta);

            var target = _panelDragStartPos + delta * PanelDragGain;

            var camera = _camera != null ? _camera.transform : null;

            if (camera != null)
            {
                var world = transform.parent != null
                    ? transform.parent.TransformPoint(target)
                    : target;
                var offset = world - camera.position;
                var distance = offset.magnitude;

                if (distance < 0.65f)
                    offset = offset.normalized * 0.65f;
                else if (distance > 4.0f)
                    offset = offset.normalized * 4.0f;

                offset.y = Mathf.Clamp(offset.y, -1.5f, 1.2f);
                world = camera.position + offset;

                target = transform.parent != null
                    ? transform.parent.InverseTransformPoint(world)
                    : world;

                transform.rotation = Quaternion.LookRotation(world - camera.position, Vector3.up);
            }

            transform.localPosition = target;
        }

        private void UpdateSticks()
        {
            // The finished-timer notice consumes all input, and while the
            // trigger is held inside a timer mini-window the same stick edits
            // the timer instead of changing volume or seeking.
            if (_timerAlertOpen || _timerEditBox >= 0)
                return;

            var axis = _right.valid ? _right.axis : Vector2.zero;

            // Only the document under the beam owns stick scrolling. An open
            // free window must not steal browser paging when the beam is elsewhere.
            var stickHand = ActivePointerHand(out _);
            var overTextDocument = IsTextViewerOpen && !_hidden &&
                                   TextViewerUnderHand(stickHand, true) != null;
            if (overTextDocument)
            {
                if (_stickVolumeActive)
                {
                    _stickVolumeActive = false;
                    AppState.FlushMasterVolume();
                }

                if (Mathf.Abs(axis.y) > 0.14f)
                    ScrollTextViewer(-axis.y * HelpScrollSpeed * Time.unscaledDeltaTime);

                return;
            }

            // Help is modal: the vertical stick scrolls the guide and the
            // stick must not change volume or seek the video behind it.
            if (IsHelpOpen && !_hidden)
            {
                if (_stickVolumeActive)
                {
                    _stickVolumeActive = false;
                    AppState.FlushMasterVolume();
                }

                if (Mathf.Abs(axis.y) > 0.14f)
                    ScrollHelp(-axis.y * HelpScrollSpeed * Time.unscaledDeltaTime);

                return;
            }

            // Right stick is volume, but only while the beam is NOT on a
            // browser list. Pointing at the folder/video column keeps the
            // scroll behaviour; anywhere else (panel closed, pointing at a
            // button, looking at the film) the same stick changes volume.
            var overFolder = !_hidden && !IsOverlayOpen() && PointerOverFolderList();
            var overFiles = !_hidden && !IsOverlayOpen() && PointerOverFileList();

            // UPnP is itself a modal overlay, so the explorer checks above are
            // false while it is open. Mirror the browser: pointing at the UPnP
            // row list and pushing the right stick vertically pages the list
            // instead of changing volume.
            var overUPnP = !_hidden && _UPnPPanel != null &&
                           ModalOverlay() == _UPnPPanel && PointerInRectangle(_UPnPListRoot);
            var browsing = overFolder || overFiles || overUPnP;

            if (!_gripDown && !browsing && StickIsVertical(axis, 0.18f))
            {
                var next = Mathf.Clamp01(AppState.MasterVolume +
                                         axis.y * Time.unscaledDeltaTime * 0.9f);

                // Live value only: no PlayerPrefs write and no UI rebuild per
                // frame. That write was what dropped FPS and pushed depth from
                // ~88 ms to ~100 ms for a moment while the stick moved.
                AppState.SetMasterVolume(next, false);
                _video.SetVolume(next);
                SetVolumeVisual(next);
                _stickVolumeActive = true;
            }
            else if (_stickVolumeActive)
            {
                _stickVolumeActive = false;

                // Persist and refresh the labels once, on release. A toast
                // (and a PlayerPrefs write) every 0.4 s while the stick was
                // held was itself causing the short FPS/depth stall.
                AppState.FlushMasterVolume();
                ShowToast($"Volume {AppState.MasterVolume * 100f:0}%", 0.8f);
            }

            if (_screen != null && _gripDown)
            {
                if (AppState.IsVrVideo && _screen.VrSphere != null)
                {
                    // Side button + stick: vertical changes the view-distance
                    // / FOV pull-back (stick up forward, down pull back),
                    // horizontal keeps the in-source focal zoom. No pitch or
                    // tilt; plain sticks stay on volume / comfort turn.
                    if (Mathf.Abs(axis.y) > 0.2f)
                        _screen.VrSphere.DistanceBy(-axis.y * 0.9f * Time.unscaledDeltaTime);

                    if (Mathf.Abs(axis.x) > 0.2f)
                        _screen.VrSphere.ZoomBy(axis.x * 1.1f * Time.unscaledDeltaTime);
                }
                else if (Mathf.Abs(axis.y) > 0.2f)
                {
                    _screen.Zoom(axis.y * 3f * Time.deltaTime);
                }
            }

            // Vertical paging only while the beam is over the column it is
            // meant to scroll. Off the list the same axis is volume.
            if (!_hidden && !_gripDown && browsing && Mathf.Abs(axis.y) > 0.7f)
            {
                if (!_stickPageLatched)
                {
                    _stickPageLatched = true;
                    var delta = axis.y > 0f ? -1 : 1;

                    if (overFolder)
                        ChangeFolderPage(delta);
                    else if (overUPnP)
                        UPnPChangePage(delta);
                    else
                        ChangePage(delta);
                }
            }
            else if (Mathf.Abs(axis.y) < 0.4f)
            {
                _stickPageLatched = false;
            }

            if (!_gripDown && Mathf.Abs(axis.x) > 0.7f)
            {
                if (!_stickSeekLatched)
                {
                    _stickSeekLatched = true;

                    // 360/180 video: right stick left/right snaps the view in
                    // fixed steps (comfort turning) instead of seeking. The
                    // sign is chosen so pushing right turns the view right.
                    if (AppState.IsVrVideo && _screen != null && _screen.VrSphere != null)
                        _screen.VrSphere.SnapYaw(axis.x > 0f ? 30f : -30f);
                    else
                        _video.SeekRelative(axis.x > 0f ? 10 : -10);
                }
            }
            else
            {
                _stickSeekLatched = false;
            }
        }

        /// <summary>
        /// Volume needs a deliberate vertical push. A cone about 30 degrees
        /// around up/down stops diagonal 360/180 turning from also changing
        /// volume; horizontal-only scrolling can never trigger it anyway.
        /// </summary>
        private static bool StickIsVertical(Vector2 axis, float threshold)
        {
            var horizontal = Mathf.Abs(axis.x);
            var vertical = Mathf.Abs(axis.y);

            return vertical > threshold && vertical >= horizontal * 1.7320508f;
        }

        private bool PointerToLocal(RectTransform rect, out Vector2 localPoint)
        {
            localPoint = Vector2.zero;

            if (rect == null || _pointer == null || _camera == null)
                return false;

            return RectTransformUtility.ScreenPointToLocalPointInRectangle(
                rect, _pointer.position, _camera, out localPoint);
        }

        private bool PointerInRectangle(RectTransform rect)
        {
            return rect != null && _pointer != null && _camera != null &&
                   RectTransformUtility.RectangleContainsScreenPoint(rect, _pointer.position, _camera);
        }

        /// <summary>
        /// True when the beam is over the video column. Together with
        /// <see cref="PointerOverFolderList"/> this decides whether the stick
        /// scrolls a list or controls volume.
        /// </summary>
        private bool PointerOverFileList()
        {
            if (_pointer == null || _camera == null)
                return false;

            var rect = (RectTransform)transform;

            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    rect, _pointer.position, _camera, out var local))
                return false;

            var x = local.x + rect.pivot.x * rect.rect.width;
            var y = rect.pivot.y * rect.rect.height - local.y;

            return x >= FileX - 8f && x <= FileX + FileWidth + 8f &&
                   y >= RowTop - 8f && y <= 664f;
        }

        /// <summary>
        /// True when the beam is over the folder column. The stick then pages
        /// the folder list instead of the video list, so either column can be
        /// scrolled while pointing at it.
        /// </summary>
        private bool PointerOverFolderList()
        {
            if (_pointer == null || _camera == null)
                return false;

            var rect = (RectTransform)transform;

            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    rect, _pointer.position, _camera, out var local))
                return false;

            // ScreenPointToLocalPointInRectangle is pivot-relative; the rows
            // are placed from the canvas top-left corner.
            var x = local.x + rect.pivot.x * rect.rect.width;
            var y = rect.pivot.y * rect.rect.height - local.y;

            return x >= FolderX - 8f && x <= FolderX + FolderWidth + 8f &&
                   y >= RowTop - 8f && y <= 700f;
        }

        /// <summary>
        /// Controller that currently owns the beam: whichever controller had
        /// any button pressed most recently, falling back to the other one if
        /// it is not tracked (so before the first button press this is the
        /// right controller whenever it is tracked, as before).
        /// </summary>
        private HandState ActivePointerHand(out bool isRightHand)
        {
            var right = _pointerRightHand;
            if (right && !_right.tracked)
                right = false;
            else if (!right && !_left.tracked)
                right = true;
            isRightHand = right;
            return right ? _right : _left;
        }

        private void UpdateButtons()
        {
            // Remember which controller last had ANY button pressed; the beam
            // stays attached to that controller until the other one is used.
            var rightAny = _right.valid &&
                           (_right.trigger || _right.grip || _right.primary ||
                            _right.secondary || _right.axisClick);
            var leftAny = _left.valid &&
                          (_left.trigger || _left.grip || _left.primary ||
                           _left.secondary || _left.axisClick);
            var rightPressedEdge = rightAny && !_handButtonsRightDown;
            var leftPressedEdge = leftAny && !_handButtonsLeftDown;
            if (rightPressedEdge != leftPressedEdge)
                _pointerRightHand = rightPressedEdge;
            _handButtonsRightDown = rightAny;
            _handButtonsLeftDown = leftAny;

            var primary = (_right.valid && _right.primary) || (_left.valid && _left.primary);
            // B on the right controller and Y on the left controller do the
            // same thing: tap toggles the UI, holding arms the exit countdown.
            var secondary = (_right.valid && _right.secondary) || (_left.valid && _left.secondary);
            var axisClick = (_right.valid && _right.axisClick) || (_left.valid && _left.axisClick);

            if (primary && !_primaryDown && !_timerAlertOpen)
                _video.TogglePlay();

            // B (right) / Y (left): a tap still shows/hides the UI, but
            // holding it for a second arms the 3-2-1 exit countdown. The
            // countdown only runs while the button stays down; releasing it
            // hides the card and the clip keeps playing untouched.
            var exitHeld = secondary;

            if (exitHeld)
            {
                _secondaryHoldTime += Time.unscaledDeltaTime;

                if (!_exitArmed && _secondaryHoldTime >= 1f)
                {
                    _exitArmed = true;
                    _exitCountdown = 3f;
                    ShowExitOverlay();
                }

                if (_exitArmed)
                {
                    _exitCountdown -= Time.unscaledDeltaTime;

                    if (_exitCountdown <= 0f)
                    {
                        _exitArmed = false;
                        HideExitOverlay();
                        OnExitClicked();
                        return;
                    }

                    UpdateExitOverlay();
                }
            }
            else
            {
                if (_exitArmed)
                {
                    _exitArmed = false;
                    HideExitOverlay();
                }
                else if (_secondaryDown && _secondaryHoldTime < 1f)
                {
                    // While a system notice is open, a B tap closes the notice
                    // instead of toggling the interface (so it can always be
                    // dismissed even if the controller cannot aim at Close).
                    if (_timerAlertOpen)
                        DismissTimerAlert();
                    else
                        SetHidden(!_hidden);
                }

                _secondaryHoldTime = 0f;
            }

            if (axisClick && !_axisClickDown && _screen != null && !_timerAlertOpen)
            {
                // In VR the sphere is the picture; a short stick click puts
                // its centre back in front of the viewer. On the flat screen
                // the same click keeps resetting the frame placement.
                if (AppState.IsVrVideo && _screen.VrSphere != null)
                    _screen.VrSphere.Recenter();
                else
                    _screen.ResetPlacement();
            }

            _primaryDown = primary;
            _secondaryDown = secondary;
            _axisClickDown = axisClick;

            // Keep the fallback warning off the panel-but-hidden edge case:
            // if the overlay somehow survived a focus loss, drop it when the
            // button state is gone for a frame.
            if (!exitHeld && !_exitArmed && _exitGroup != null && _exitGroup.alpha > 0f)
                HideExitOverlay();
        }

        /// <summary>
        /// Mode button: while transparency is off the first press switches on
        /// the default alpha-packed mode; afterwards it cycles through
        /// Alpha-packed -> Source alpha -> Picked color.
        /// </summary>
        private void OnTransparencyModeClicked()
        {
            if (!AppState.VideoTransparency)
            {
                AppState.SetTransparencyKeyMode(AppState.TransparencyKeyAlphaPacked);
                AppState.SetVideoTransparency(true);
                return;
            }
            AppState.CycleVideoTransparencyKeyMode();
        }

        private void ToggleTransparencyEyedropper()
        {
            _eyedropperArmed = !_eyedropperArmed;
            if (_screen != null)
                _screen.SetPickCollider(_eyedropperArmed);
            if (_eyedropperArmed)
            {
                AppState.SetTransparencyKeyMode(AppState.TransparencyKeyPickedColor);
                AppState.SetVideoTransparency(true);
                ShowToast("Click a color on the video frame.", 3f);
            }
            else ShowToast("Eyedropper cancelled.", 1.5f);
            RefreshPictureLabels();
        }

        private void TryPickTransparencyColor()
        {
            if (_screen == null || _pointer == null)
            { ShowToast("Eyedropper unavailable.", 2f); return; }

            var picked = false;
            var color = Color.white;

            // Headset: cast the controller's aim ray directly at the active
            // picture collider (flat frame or 180/360 sphere). The panel
            // pointer is only a projected point and would not reproduce the
            // hand ray in 3D. The trigger hand selects its matching stereo eye.
            if (_right.tracked || _left.tracked)
            {
                HandState hand;
                var eyeIndex = 0;

                if (_right.trigger || (!_left.trigger && _right.tracked))
                { hand = _right; eyeIndex = 1; }
                else
                { hand = _left; eyeIndex = 0; }

                if (hand.tracked && hand.aim.sqrMagnitude > 0.000001f)
                    picked = _screen.PickColorAtRay(
                        new Ray(hand.position, hand.aim.normalized), eyeIndex, out color);
            }
            else
            {
                // Desktop/editor: click-gaze position through the camera.
                picked = _screen.PickColorAtScreenPoint(_pointer.position, out color);
            }

            if (!picked)
            { ShowToast("No frame color found. Click on the video, not UI.", 3f); return; }

            AppState.SetTransparencyKeyColor(color);
            ShowToast("Picked color #" + ColorUtility.ToHtmlStringRGB(color), 3f);
            RefreshPictureLabels();
        }

        /// <summary>
        /// Side wings are rotated ±13° off the canvas plane. Casting the hand
        /// ray only at the canvas plane and then converting that point through
        /// the head camera makes the pointer land on the wrong spot of a tilted
        /// wing (very visible when the panel is close). Test the plane of every
        /// active wing the ray actually enters and keep the nearest surface;
        /// the camera ray through that exact world point then hits the same
        /// button in GraphicRaycaster.
        /// </summary>
        private static void CheckUiPanelPlane(RectTransform panel, Ray ray,
            ref Vector3 bestPoint, ref float bestEnter)
        {
            if (panel == null || !panel.gameObject.activeInHierarchy)
                return;

            var panelPlane = new Plane(panel.forward, panel.position);
            if (!panelPlane.Raycast(ray, out var enter) || enter <= 0.0001f || enter >= bestEnter)
                return;

            var point = ray.GetPoint(enter);
            var local = panel.InverseTransformPoint(point);
            if (!panel.rect.Contains(new Vector2(local.x, local.y)))
                return;

            bestPoint = point;
            bestEnter = enter;
        }

        /// <summary>Direct hand-ray test against buttons of a free-floating panel.</summary>
        private static Button HitPanelButtonByRay(Ray ray, GameObject panel, float margin)
        {
            if (panel == null || !panel.activeInHierarchy)
                return null;
            var root = panel.transform as RectTransform;
            if (root == null)
                return null;
            var plane = new Plane(root.forward, root.position);
            if (!plane.Raycast(ray, out var enter) || enter <= 0.0001f)
                return null;
            var point = ray.GetPoint(enter);
            var local = root.InverseTransformPoint(point);
            if (!root.rect.Contains(new Vector2(local.x, local.y)))
                return null;

            var buttons = panel.GetComponentsInChildren<Button>(true);
            for (var i = 0; i < buttons.Length; i++)
            {
                var button = buttons[i];
                if (button == null || !button.gameObject.activeInHierarchy || !button.interactable)
                    continue;
                var rect = button.transform as RectTransform;
                if (rect == null)
                    continue;
                var p = rect.InverseTransformPoint(point);
                var r = rect.rect;
                if (p.x >= r.xMin - margin && p.x <= r.xMax + margin &&
                    p.y >= r.yMin - margin && p.y <= r.yMax + margin)
                    return button;
            }
            return null;
        }

        /// <summary>Low-pass filter on the hand aim direction for UI pointing only.</summary>
        private Vector3 SmoothPointerAim(bool rightHand, Vector3 rawAim)
        {
            if (rawAim.sqrMagnitude < 0.000001f)
                return rawAim;
            rawAim.Normalize();
            var t = 1f - Mathf.Exp(-Mathf.Max(0.001f, Time.unscaledDeltaTime) / 0.032f);
            if (rightHand)
            {
                if (!_smoothedAimRightValid)
                {
                    _smoothedAimRight = rawAim;
                    _smoothedAimRightValid = true;
                }
                else
                {
                    _smoothedAimRight = Vector3.Slerp(_smoothedAimRight, rawAim, t).normalized;
                }
                return _smoothedAimRight;
            }
            if (!_smoothedAimLeftValid)
            {
                _smoothedAimLeft = rawAim;
                _smoothedAimLeftValid = true;
            }
            else
            {
                _smoothedAimLeft = Vector3.Slerp(_smoothedAimLeft, rawAim, t).normalized;
            }
            return _smoothedAimLeft;
        }

        private static bool TryRayHitRect(Ray ray, RectTransform rect, out Vector3 point)
        {
            point = default;
            if (rect == null || !rect.gameObject.activeInHierarchy)
                return false;
            var plane = new Plane(rect.forward, rect.position);
            if (!plane.Raycast(ray, out var enter) || enter <= 0.0001f)
                return false;
            point = ray.GetPoint(enter);
            var local = rect.InverseTransformPoint(point);
            return rect.rect.Contains(new Vector2(local.x, local.y));
        }

        /// <summary>Topmost open text window whose rectangle the hand ray crosses.</summary>
        private bool TryTextViewerWindowByRay(Ray ray, out TextViewerWindow window, out Vector3 point)
        {
            window = null;
            point = default;
            var bestSibling = -1;
            for (var i = 0; i < _textViewerWindows.Count; i++)
            {
                var candidate = _textViewerWindows[i];
                if (candidate == null || !candidate.IsOpen || candidate.WindowRect == null)
                    continue;
                if (!TryRayHitRect(ray, candidate.WindowRect, out var hitPoint))
                    continue;
                var sibling = candidate.Panel.transform.GetSiblingIndex();
                if (sibling >= bestSibling)
                {
                    bestSibling = sibling;
                    window = candidate;
                    point = hitPoint;
                }
            }
            return window != null;
        }

        private Button[] GetRayButtonCache(Transform scope)
        {
            var now = Time.unscaledTime;
            if (_rayButtonCache == null || _rayButtonCacheRoot != scope ||
                now >= _rayButtonCacheAt || now + 1f < _rayButtonCacheAt)
            {
                _rayButtonCache = scope != null
                    ? scope.GetComponentsInChildren<Button>(true)
                    : GetComponentsInChildren<Button>(true);
                _rayButtonCacheRoot = scope;
                _rayButtonCacheAt = now + 0.25f;
            }
            return _rayButtonCache;
        }

        /// <summary>
        /// True when the button is active, interactable and inside the given
        /// ray-test scope (null scope means the whole canvas).
        /// </summary>
        private static bool IsRayButtonCandidate(Button button, Transform scope)
        {
            if (button == null || !button.gameObject.activeInHierarchy || !button.IsInteractable())
                return false;
            return scope == null || button.transform.IsChildOf(scope);
        }

        /// <summary>
        /// uGUI draws graphics in hierarchy order inside one canvas: later
        /// siblings, and descendants of a graphic, render on top. Returns a
        /// positive number when a is drawn above b, negative when below and 0
        /// for the same transform.
        /// </summary>
        private static int CompareDrawOrder(Transform a, Transform b)
        {
            if (a == b)
                return 0;
            if (a == null)
                return -1;
            if (b == null)
                return 1;

            var depthA = 0;
            var depthB = 0;
            for (var t = a; t.parent != null; t = t.parent)
                depthA++;
            for (var t = b; t.parent != null; t = t.parent)
                depthB++;

            var originalA = depthA;
            var originalB = depthB;
            while (depthA > depthB)
            {
                a = a.parent;
                depthA--;
            }
            while (depthB > depthA)
            {
                b = b.parent;
                depthB--;
            }

            if (a == b)
                return originalA > originalB ? 1 : -1;   // descendant renders above its ancestor

            while (a.parent != b.parent)
            {
                a = a.parent;
                b = b.parent;
            }

            return a.GetSiblingIndex() > b.GetSiblingIndex() ? 1 : -1;
        }

        /// <summary>
        /// Distance along the ray to the plane of the given rect, or +inf
        /// when the plane cannot be intersected.
        /// </summary>
        private static float RayHitAlong(Ray ray, Transform target)
        {
            var rt = target as RectTransform;
            if (rt == null)
                return float.PositiveInfinity;
            var plane = new Plane(rt.forward, rt.position);
            return plane.Raycast(ray, out var enter) && enter > 0f ? enter : float.PositiveInfinity;
        }

        /// <summary>True when the ray crosses the rect strictly inside it.</summary>
        private static bool IsStrictRayHit(Transform target, Ray ray)
        {
            var rt = target as RectTransform;
            if (rt == null)
                return false;
            var plane = new Plane(rt.forward, rt.position);
            if (!plane.Raycast(ray, out var enter) || enter <= 0.02f)
                return false;
            var local = rt.InverseTransformPoint(ray.GetPoint(enter));
            var r = rt.rect;
            return local.x >= r.xMin && local.x <= r.xMax &&
                   local.y >= r.yMin && local.y <= r.yMax;
        }

        /// <summary>
        /// Direct geometric ray hit test against active buttons. The ray is
        /// intersected with each button's actual plane, with a small rect
        /// margin and an angular snap cone, so small or tilted buttons stay
        /// easy to hit without relying on camera projection.
        /// Ranking: nearest surface wins (2 cm counts as the same surface);
        /// on that surface a strict rect containment beats a margin snap, and
        /// overlapping coplanar buttons are resolved by uGUI draw order
        /// (topmost wins), never by button size or centre distance.
        /// </summary>
        private Button FindButtonByRay(Ray ray, Transform scope, float marginPx, float coneDegrees,
            out Vector3 hitPoint, out float hitAlong)
        {
            hitPoint = default;
            hitAlong = 0f;
            var buttons = GetRayButtonCache(scope);
            var nearestEnter = float.MaxValue;

            for (var i = 0; i < buttons.Length; i++)
            {
                var button = buttons[i];
                if (!IsRayButtonCandidate(button, scope))
                    continue;
                var rt = button.transform as RectTransform;
                if (rt == null)
                    continue;
                var plane = new Plane(rt.forward, rt.position);
                if (!plane.Raycast(ray, out var enter) || enter <= 0.02f)
                    continue;
                var local = rt.InverseTransformPoint(ray.GetPoint(enter));
                var r = rt.rect;
                if (local.x < r.xMin - marginPx || local.x > r.xMax + marginPx ||
                    local.y < r.yMin - marginPx || local.y > r.yMax + marginPx)
                    continue;
                if (enter < nearestEnter)
                    nearestEnter = enter;
            }

            if (nearestEnter < float.MaxValue)
            {
                Button best = null;
                var bestInside = false;
                var bestOvershoot = float.MaxValue;
                var bestScore = float.MaxValue;
                var bestEnter = 0f;

                for (var i = 0; i < buttons.Length; i++)
                {
                    var button = buttons[i];
                    if (!IsRayButtonCandidate(button, scope))
                        continue;
                    var rt = button.transform as RectTransform;
                    if (rt == null)
                        continue;
                    var plane = new Plane(rt.forward, rt.position);
                    if (!plane.Raycast(ray, out var enter) || enter <= 0.02f ||
                        enter > nearestEnter + 0.02f)
                        continue;
                    var local = rt.InverseTransformPoint(ray.GetPoint(enter));
                    var r = rt.rect;
                    var overX = Mathf.Max(0f, Mathf.Max(r.xMin - local.x, local.x - r.xMax));
                    var overY = Mathf.Max(0f, Mathf.Max(r.yMin - local.y, local.y - r.yMax));
                    var overshoot = Mathf.Max(overX, overY);
                    if (overshoot > marginPx)
                        continue;

                    var inside = overshoot <= 0f;
                    var nx = Mathf.Abs(local.x - r.center.x) / Mathf.Max(1f, r.width * 0.5f);
                    var ny = Mathf.Abs(local.y - r.center.y) / Mathf.Max(1f, r.height * 0.5f);
                    var score = Mathf.Max(nx, ny);

                    bool better;
                    if (best == null)
                        better = true;
                    else if (inside != bestInside)
                        better = inside;   // a real hit on a button beats a margin snap to its neighbour
                    else if (inside)
                    {
                        var order = CompareDrawOrder(button.transform, best.transform);
                        better = order > 0 || (order == 0 && score < bestScore - 0.0001f);
                    }
                    else
                    {
                        better = overshoot < bestOvershoot - 0.01f;
                        if (!better && Mathf.Abs(overshoot - bestOvershoot) <= 0.01f)
                        {
                            var order = CompareDrawOrder(button.transform, best.transform);
                            better = order > 0 || (order == 0 && score < bestScore - 0.0001f);
                        }
                    }

                    if (!better)
                        continue;
                    best = button;
                    bestInside = inside;
                    bestOvershoot = overshoot;
                    bestScore = score;
                    bestEnter = enter;
                }

                if (best != null)
                {
                    hitPoint = ray.GetPoint(bestEnter);
                    hitAlong = bestEnter;
                    return best;
                }
            }

            if (coneDegrees <= 0f)
                return null;

            // Small angular snap around buttons: helps when the beam passes
            // just outside a tiny button at a distance. The gap is measured to
            // the actual rect (clamped plane point), not to its circumscribed
            // circle, so a big neighbouring button cannot swallow small ones.
            Button coneBest = null;
            var coneBestAngle = float.MaxValue;
            var coneBestAlong = 0f;
            var coneBestPoint = default(Vector3);
            for (var i = 0; i < buttons.Length; i++)
            {
                var button = buttons[i];
                if (!IsRayButtonCandidate(button, scope))
                    continue;
                var rt = button.transform as RectTransform;
                if (rt == null)
                    continue;
                var r = rt.rect;
                if (r.width <= 0f || r.height <= 0f)
                    continue;
                var plane = new Plane(rt.forward, rt.position);
                if (!plane.Raycast(ray, out var planeEnter) || planeEnter <= 0.02f)
                    continue;
                var local = rt.InverseTransformPoint(ray.GetPoint(planeEnter));
                var clamped = new Vector3(
                    Mathf.Clamp(local.x, r.xMin, r.xMax),
                    Mathf.Clamp(local.y, r.yMin, r.yMax), 0f);
                var worldPoint = rt.TransformPoint(clamped);
                var to = worldPoint - ray.origin;
                var along = Vector3.Dot(to, ray.direction);
                if (along <= 0.02f)
                    continue;
                var perp = (to - ray.direction * along).magnitude;
                var gapDegrees = Mathf.Atan2(perp, along) * Mathf.Rad2Deg;
                if (gapDegrees > coneDegrees)
                    continue;

                bool better;
                if (coneBest == null)
                    better = true;
                else if (Mathf.Abs(gapDegrees - coneBestAngle) > 0.02f)
                    better = gapDegrees < coneBestAngle;
                else if (Mathf.Abs(along - coneBestAlong) > 0.01f)
                    better = along < coneBestAlong;
                else
                    better = CompareDrawOrder(button.transform, coneBest.transform) > 0;

                if (!better)
                    continue;
                coneBest = button;
                coneBestAngle = gapDegrees;
                coneBestAlong = along;
                coneBestPoint = ray.GetPoint(planeEnter);
            }

            if (coneBest != null)
            {
                hitPoint = coneBestPoint;
                hitAlong = coneBestAlong;
            }
            return coneBest;
        }

        private void UpdatePointer(bool trigger)
        {
            // System notices (finished timer / USB overheat) are modal and
            // live head-locked on their own camera canvas. They consume the
            // pointer exclusively: beam + Close highlight, and any trigger
            // press dismisses the notice; nothing behind it can react.
            if (_timerAlertOpen)
            {
                UpdateTimerAlertPointer(trigger);
                return;
            }

            // Eyedropper: next click anywhere picks rendered-frame color.
            if (_eyedropperArmed && trigger)
            {
                _eyedropperArmed = false;
                if (_screen != null)
                    _screen.SetPickCollider(false);
                TryPickTransparencyColor();
                return;
            }

            if (UpdateFileRowPress(trigger))
                return;

            if (EventSystem.current == null || _pointer == null)
                return;

            var rect = (RectTransform)transform;
            var hand = ActivePointerHand(out var isRightHand);
            var hasPointerRay = false;
            var pointerRay = new Ray();
            Button directSnap = null;
            var directSnapPoint = default(Vector3);
            var wallOnly = false;

            if (hand.tracked)
            {
                if (hand.aim.sqrMagnitude > 0.000001f)
                    hand.aim = SmoothPointerAim(isRightHand, hand.aim);
                var pointerAim = hand.aim;
                var ray = new Ray(hand.position, pointerAim);
                pointerRay = ray;
                hasPointerRay = true;
                var plane = new Plane(rect.forward, rect.position);

                if (!plane.Raycast(ray, out var enter) || enter <= 0f)
                {
                    SetHover(null);
                    SetBeam(hand.position, hand.position + pointerAim * 2.5f);
                    return;
                }

                var world = ray.GetPoint(enter);

                // Prefer the nearest tilted wing surface over the flat canvas
                // plane behind/beside it (see CheckUiPanelPlane).
                CheckUiPanelPlane(_aboutPanel != null ? (RectTransform)_aboutPanel.transform : null,
                    ray, ref world, ref enter);
                CheckUiPanelPlane(_audioPanel != null ? (RectTransform)_audioPanel.transform : null,
                    ray, ref world, ref enter);
                CheckUiPanelPlane(_depthPanel != null ? (RectTransform)_depthPanel.transform : null,
                    ray, ref world, ref enter);
                CheckUiPanelPlane(_picturePanel != null ? (RectTransform)_picturePanel.transform : null,
                    ray, ref world, ref enter);
                CheckUiPanelPlane(_tracksPanel != null ? (RectTransform)_tracksPanel.transform : null,
                    ray, ref world, ref enter);
                CheckUiPanelPlane(_nightPanel != null ? (RectTransform)_nightPanel.transform : null,
                    ray, ref world, ref enter);
                CheckUiPanelPlane(_visualsPanel != null ? (RectTransform)_visualsPanel.transform : null,
                    ray, ref world, ref enter);

                _pointer.position = RectTransformUtility.WorldToScreenPoint(_camera, world);

                _raycastResults.Clear();
                if (EventSystem.current != null)
                    EventSystem.current.RaycastAll(_pointer, _raycastResults);

                // The beam tip slides on the nearest surface the ray actually
                // crosses (a window, the keyboard, a button) instead of
                // piercing through to the canvas plane behind it. The canvas
                // plane intersection stays the fallback when nothing is hit.
                var tip = world;
                var nearestEnter = enter;
                var handPos = hand.position;
                var aimDir = pointerAim;
                for (var i = 0; i < _raycastResults.Count; i++)
                {
                    var result = _raycastResults[i];
                    var hitPoint = result.worldPosition;
                    if (hitPoint.sqrMagnitude < 0.0001f && _camera != null)
                    {
                        // Some raycasters leave worldPosition empty; rebuild
                        // it from the screen point along the camera ray.
                        var camRay = _camera.ScreenPointToRay(result.screenPosition);
                        hitPoint = camRay.origin + camRay.direction * Mathf.Max(0.01f, result.distance);
                    }
                    var along = Vector3.Dot(hitPoint - handPos, aimDir);
                    if (along > 0.001f && along < nearestEnter)
                    {
                        nearestEnter = along;
                        tip = handPos + aimDir * along;
                    }
                }

                // The text viewer sits on the canvas plane: pull the beam tip
                // a touch toward the hand over the window so it reads as
                // resting on the surface instead of piercing through it.
                if (IsTextViewerOpen && IsPointerOverTextViewer(_pointer.position))
                {
                    tip -= (tip - handPos).normalized * 0.012f;
                }

                // Direct button assist: test the real hand ray against button
                // planes. Scope is limited to the modal / Help / text window
                // when one of them owns the pointer so nothing behind is hit.
                var modalForPointer = ModalOverlay();
                if (modalForPointer != null)
                {
                    var snapMargin = modalForPointer == _timerAlertPanel ? 14f : 10f;
                    directSnap = FindButtonByRay(pointerRay, modalForPointer.transform, snapMargin, 1.0f,
                        out directSnapPoint, out _);
                }
                else if (IsHelpOpen && _helpWindowRect != null &&
                         TryRayHitRect(pointerRay, _helpWindowRect, out _))
                {
                    wallOnly = true;
                    directSnap = FindButtonByRay(pointerRay, _helpWindowRect, 10f, 1.0f,
                        out directSnapPoint, out _);
                }
                else if (IsTextViewerOpen && TryTextViewerWindowByRay(pointerRay, out _, out _))
                {
                    wallOnly = true;
                    directSnap = HitTextViewerButtonByRay(pointerRay);
                    if (directSnap != null && directSnap.transform is RectTransform snapRect)
                    {
                        var snapPlane = new Plane(snapRect.forward, snapRect.position);
                        if (snapPlane.Raycast(pointerRay, out var snapEnter) && snapEnter > 0f)
                            directSnapPoint = pointerRay.GetPoint(snapEnter);
                    }
                }
                else
                {
                    directSnap = FindButtonByRay(pointerRay, null, 10f, 1.0f,
                        out directSnapPoint, out _);
                }

                if (directSnap != null && directSnapPoint.sqrMagnitude > 0.000001f)
                {
                    var snapAlong = Vector3.Dot(directSnapPoint - handPos, aimDir);
                    if (snapAlong > 0.001f && snapAlong <= nearestEnter + 0.06f)
                        tip = directSnapPoint;
                }

                SetBeam(hand.position, tip);
            }
            else
            {
                _pointer.position = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
                SetBeamActive(false);
            }

            // Sleep timer popup: its mini-windows own the press before any
            // scrollbar, text caret or button behind the panel can see it.
            if (HandleTimerPanelPointer(trigger, directSnap))
            {
                if (_hover != null)
                    SetHover(null);
                return;
            }

            // Draggable scrollbars own the press while held, before any row or
            // caret handler below can treat it as a click.
            if (UpdateScrollBarDrag(trigger))
            {
                if (_hover != null)
                    SetHover(null);
                return;
            }

            // Free text viewer: the beam on the document sets the caret /
            // extends the selection and never clicks rows behind the window.
            // The raycast list is consulted first so a panel above the text
            // (notably the on-screen keyboard) receives its clicks.
            if (IsTextViewerOpen && UpdateTextViewerTextPointer(trigger, _raycastResults))
            {
                if (_hover != null)
                    SetHover(null);
                return;
            }

            // Nearest relevant target wins: a selectable, an EQ fader or the
            // seek bar. (Bars are plain Images with no Selectable ancestor and
            // used to be skipped by the hover search.)
            var modalOpen = IsOverlayOpen();
            GameObject hit = null;
            var hitSeek = false;
            var hitFader = -1;
            var hitPictureFader = -1;
            var hitVolume = false;
            var hitHeight = false;

            for (var i = 0; !wallOnly && hit == null && i < _raycastResults.Count; i++)
            {
                var candidate = _raycastResults[i].gameObject;

                if (candidate == null)
                    continue;

                // An overlay window is modal. Raycasts against browser rows
                // that sit behind it are ignored, and the panel fill itself
                // stops the search so a click on the backdrop never reaches
                // the file list underneath.
                if (modalOpen && !HitInsideModal(candidate.transform))
                    continue;

                // Timer popup: its buttons (Close/Off) use the normal click
                // path; every other part of the popup is a wall so clicks
                // cannot reach browser rows behind it.
                if (_timerPanel != null && _timerPanel.activeSelf &&
                    candidate.transform.IsChildOf(_timerPanel.transform))
                {
                    var timerSelectable = candidate.GetComponentInParent<Selectable>();
                    if (timerSelectable != null &&
                        timerSelectable.transform.IsChildOf(_timerPanel.transform))
                    {
                        hit = timerSelectable.gameObject;
                        hitSeek = false;
                    }
                    break;
                }

                if (_audioPanel != null && _audioPanel.activeSelf && _volumeRoot != null &&
                    candidate.transform.IsChildOf(_volumeRoot))
                {
                    hit = candidate;
                    hitSeek = false;
                    hitVolume = true;
                    break;
                }

                if (_depthPanel != null && _depthPanel.activeSelf && _heightRoot != null &&
                    candidate.transform.IsChildOf(_heightRoot))
                {
                    hit = candidate;
                    hitSeek = false;
                    hitHeight = true;
                    break;
                }

                var fader = FaderIndex(candidate);

                if (fader >= 0)
                {
                    hit = candidate;
                    hitSeek = false;
                    hitFader = fader;
                    break;
                }

                var pictureFader = PictureFaderIndex(candidate);

                if (pictureFader >= 0)
                {
                    hit = candidate;
                    hitSeek = false;
                    hitPictureFader = pictureFader;
                    break;
                }

                var selectable = candidate.GetComponentInParent<Selectable>();

                if (selectable != null)
                {
                    hit = selectable.gameObject;
                    hitSeek = false;
                    break;
                }

                if (IsOverSeekBar(candidate))
                {
                    hit = candidate;
                    hitSeek = true;
                    break;
                }

                if (modalOpen)
                {
                    // A non-interactive part of the topmost overlay (panel
                    // fill, label, rim) is a wall: nothing behind it may be
                    // hovered, pressed or scrolled.
                    break;
                }
            }

            if (!wallOnly && !hitSeek && hit == null && !modalOpen &&
                _seekRoot != null && PointerInRectangle(_seekRoot))
            {
                // Direct geometric fallback: a transparent Image is raycastable,
                // but a world-space canvas and a hand-driven pointer can still
                // disagree, and a dead seek bar is worse than two hit tests.
                hit = _seekRoot.gameObject;
                hitSeek = true;
            }

            // Direct button snap wins over panel fills and mis-projected
            // raycasts, but never steals a drag from a fader, volume slider or
            // the seek bar. A raycast Selectable that already owns the pointer
            // is kept when it sits physically in front (e.g. a tilted wing) or,
            // at the same depth, is drawn above the snap or is strictly under
            // the ray while the snap is only a margin/cone candidate.
            if (directSnap != null && !hitSeek && hitFader < 0 && hitPictureFader < 0 &&
                !hitVolume && !hitHeight)
            {
                var useSnap = true;
                if (hit != null && hit != directSnap.gameObject)
                {
                    var hitSelectable = hit.GetComponent<Selectable>();
                    if (hitSelectable != null && hitSelectable.IsInteractable())
                    {
                        var snapAlong = Vector3.Dot(directSnapPoint - pointerRay.origin, pointerRay.direction);
                        var hitAlong = RayHitAlong(pointerRay, hit.transform);
                        if (hitAlong < snapAlong - 0.01f)
                            useSnap = false;
                        else if (hitAlong <= snapAlong + 0.01f)
                            useSnap = IsStrictRayHit(directSnap.transform, pointerRay) &&
                                      CompareDrawOrder(directSnap.transform, hit.transform) > 0;
                    }
                }

                if (useSnap)
                {
                    hit = directSnap.gameObject;
                    hitSeek = false;
                }
            }

            SetSeekHover(hitSeek || _seekDrag);
            SetHover(hitSeek || hitFader >= 0 || hitPictureFader >= 0 || hitVolume || hitHeight ? null : hit);

            // Vertical volume fader.
            if (_volumeDrag)
            {
                if (_triggerHeld)
                    ApplyVolumeFromPointer();
                else
                {
                    _volumeDrag = false;
                    AppState.FlushMasterVolume();
                }

                return;
            }

            if (trigger && hitVolume)
            {
                _volumeDrag = true;
                ApplyVolumeFromPointer();
                return;
            }

            // Eye-height slider in the depth tab.
            if (_heightDrag)
            {
                if (_triggerHeld)
                    ApplyHeightFromPointer();
                else
                {
                    _heightDrag = false;
                    AppState.FlushEyeHeightOffset();
                }

                return;
            }

            if (trigger && hitHeight)
            {
                _heightDrag = true;
                ApplyHeightFromPointer();
                return;
            }

            // Picture sliders in the left wing.
            if (_activePictureFader >= 0)
            {
                if (_triggerHeld)
                    ApplyPictureFader(_activePictureFader);
                else
                {
                    _activePictureFader = -1;
                    AppState.FlushPicture();
                    AppState.FlushNight();
                }

                return;
            }

            if (trigger && hitPictureFader >= 0)
            {
                _activePictureFader = hitPictureFader;
                ApplyPictureFader(hitPictureFader);
                return;
            }

            // EQ faders: press a row and keep following the beam while held.
            if (_activeFader >= 0)
            {
                if (_triggerHeld)
                    ApplyFader(_activeFader);
                else
                {
                    var wasBand = _activeFader < _faders.Count ? _faders[_activeFader].band : -1;
                    _activeFader = -1;
                    if (wasBand == 10)
                        AppState.FlushSubtitleScale();
                    else if (wasBand >= 50 && wasBand <= 52)
                        DepthTuning.SaveCurrent();
                }

                return;
            }

            if (trigger && hitFader >= 0)
            {
                _activeFader = hitFader;
                ApplyFader(hitFader);
                return;
            }

            // Seek bar: press anywhere on it, then keep following the beam while
            // the trigger is held so the bar can be dragged.
            if (_seekDrag)
            {
                if (_triggerHeld)
                {
                    ApplySeekFromPointer();
                }
                else
                {
                    _seekDrag = false;
                    ApplySeekFromPointer();
                }

                return;
            }

            if (trigger && hitSeek)
            {
                _seekDrag = true;
                ApplySeekFromPointer();
                return;
            }

            if (!trigger || _hover == null)
                return;

            ExecuteEvents.Execute(_hover, _pointer, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.Execute(_hover, _pointer, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(_hover, _pointer, ExecuteEvents.pointerClickHandler);

            if (EventSystem.current != null)
                EventSystem.current.SetSelectedGameObject(_hover);
        }

        /// <summary>
        /// The bar has no uGUI Selectable, so it gets its own feedback: the
        /// handle brightens and grows while the beam is on it, which also makes
        /// it obvious that the bar is interactive and not just a progress line.
        /// </summary>
        private void SetSeekHover(bool hover)
        {
            if (_seekHover == hover)
                return;

            _seekHover = hover;

            if (_seekHandle != null)
                _seekHandle.sizeDelta = hover ? new Vector2(20f, 28f) : new Vector2(16f, 24f);

            if (_seekHandleImage != null)
                _seekHandleImage.color = hover ? Color.white : new Color(0.82f, 0.9f, 0.98f, 1f);
        }

        private void SetHover(GameObject hit)
        {
            if (hit == _hover)
                return;

            if (_hover != null)
                ExecuteEvents.Execute(_hover, _pointer, ExecuteEvents.pointerExitHandler);

            _hover = hit;

            if (_hover != null)
                ExecuteEvents.Execute(_hover, _pointer, ExecuteEvents.pointerEnterHandler);
        }

        private void RefreshLabels()
        {
            // The render scale button / window and overload toasts must stay
            // live even while no video controller is present yet.
            RefreshRenderScaleStatus();

            if (_video == null)
                return;

            _fps = Mathf.Lerp(_fps, 1f / Mathf.Max(0.0001f, Time.smoothDeltaTime), 0.15f);

            // Repaint the list when the playing file changes so the blue
            // highlight always points at what is actually playing.
            if (!string.IsNullOrEmpty(_video.CurrentPath) && _video.CurrentPath != _lastRowPath)
            {
                _lastRowPath = _video.CurrentPath;

                if (_items.Count > 0)
                    BuildFileList(ContentRoot);
            }
            else if (_imageMode && _imagePath != _lastRowPath)
            {
                _lastRowPath = _imagePath;

                if (_items.Count > 0)
                    BuildFileList(ContentRoot);
            }

            var profile = AppState.Profile;

            if (_imageMode)
            {
                var imageName = Truncate(_imageName, 42);
                var imageSize = _imageTexture != null
                    ? $"{_imageTexture.width}x{_imageTexture.height}"
                    : "image";

                if (_status != null)
                    _status.text = $"{imageName}    {imageSize}";
            }
            else
            {
                var name = Truncate(_video.CurrentName, 42);
                var size = _video.VideoWidth > 0 ? $"{_video.VideoWidth}x{_video.VideoHeight}" : "--";

                if (_status != null)
                    _status.text = $"{name}    {size}";
            }

            if (_ambientLabel != null)
            {
                _ambientLabel.text = $"Ambient: {(AppState.AmbientEnabled ? "ON" : "OFF")}";
                SetToggleState(_ambientLabel, AppState.AmbientEnabled);
            }

            if (_threeDLabel != null)
            {
                _threeDLabel.text = AppState.ThreeDEnabled ? "3D: ON" : "3D: OFF";
                SetToggleState(_threeDLabel, AppState.ThreeDEnabled);
            }

            if (_qualityLabel != null)
                _qualityLabel.text = $"Quality: {profile.displayName}";

            if (_projectionLabel != null)
            {
                _projectionLabel.text = AppState.Projection switch
                {
                    ProjectionMode.Vr180Equirect => "Wrap: 180 equirect",
                    ProjectionMode.Vr180Fisheye => "Wrap: 180 fisheye",
                    _ => "Wrap: flat"
                };
            }

            if (_playLabel != null)
                _playLabel.text = _video.IsPlaying ? "||" : "\u25B6";

            if (_pauseIcon != null)
                _pauseIcon.gameObject.SetActive(_video.IsPlaying);

            if (_playIcon != null)
                _playIcon.gameObject.SetActive(!_video.IsPlaying);

            if (_repeatLabel != null)
                SetToggleState(_repeatLabel, AppState.LoopEnabled);

            RefreshPictureLabels();
            RefreshVisualizerLabels();

            if (_autoNextLabel != null)
                SetToggleState(_autoNextLabel, AppState.AutoNextEnabled);

            if (_edgeFadeLabel != null)
            {
                _edgeFadeLabel.text = "Edge fade";
                SetToggleState(_edgeFadeLabel, AppState.EdgeFadeEnabled);
            }

            if (_edgeFadeLevelLabel != null)
            {
                _edgeFadeLevelLabel.text = AppState.EdgeFadeLevelName;

                var levelImage = _edgeFadeLevelLabel.GetComponentInParent<Image>();
                if (levelImage != null)
                    levelImage.color = AppState.EdgeFadeEnabled ? RowFill : new Color(0.05f, 0.045f, 0.09f, 0.9f);

                _edgeFadeLevelLabel.color = AppState.EdgeFadeEnabled ? TextMain : TextDim;
            }

            if (_curveLabel != null)
                _curveLabel.text = $"Curve: {AppState.CurvatureName}";

            if (_clockLabel != null)
            {
                _clockLabel.text = "Clock";
                SetToggleState(_clockLabel, AppState.ClockHudVisible);
            }

            if (_fpsLabel != null)
            {
                _fpsLabel.text = "FPS";
                SetToggleState(_fpsLabel, AppState.FpsHudVisible);
            }

            RefreshTimerValues();

            if (_headLockLabel != null)
            {
                _headLockLabel.text = $"Follow head: {(AppState.HeadLocked ? "ON" : "OFF")}";
                SetToggleState(_headLockLabel, AppState.HeadLocked);
            }

            if (_ecoLabel != null)
            {
                _ecoLabel.text = "Eco";
                SetToggleState(_ecoLabel, AppState.EcoMode);
            }

            RefreshSpeedLabels();

            var prefsOpen = _picturePanel != null && _picturePanel.activeSelf &&
                            _depthPanel != null && _depthPanel.activeSelf;
            SetToggleState(_preferencesLabel, prefsOpen);
            SetToggleState(_audioButtonLabel, _audioPanel != null && _audioPanel.activeSelf);
            SetToggleState(_tracksButtonLabel, _tracksPanel != null && _tracksPanel.activeSelf);

            if (_spatialLabel != null)
            {
                _spatialLabel.text = AppState.SpatialAudio ? "Sound: from picture" : "Sound: stereo";
                SetToggleState(_spatialLabel, AppState.SpatialAudio);
            }

            if (_reverbLabel != null)
            {
                var names = new[] { "Off", "Plate", "Hall", "Large room" };
                _reverbLabel.text = "Reverb: " + names[AppState.ReverbMode];
            }

            SetVolumeVisual(AppState.MasterVolume);

            if (_faders.Count >= 9)
            {
                var values = new[]
                {
                    AppState.EqLow, AppState.EqMid, AppState.EqHigh, AppState.ReverbMix,
                    AppState.ReverbSub, AppState.ReverbBass, AppState.ReverbHigh,
                    AppState.GainBoost, AppState.Ipd
                };

                for (var i = 0; i < values.Length && i < _faders.Count; i++)
                    _faders[i].Set(values[i]);
            }

            RefreshSubtitleControls();
        }

        /// <summary>
        /// Paints a toggle button from its active state: violet fill + white
        /// text when on, dark fill + lavender text when off. The fill Image is
        /// found through the label, so no per-button reference is needed.
        /// </summary>
        private static void SetToggleState(TextMeshProUGUI label, bool on)
        {
            if (label == null)
                return;

            var image = label.GetComponentInParent<Image>();

            if (image != null)
                image.color = on ? ActiveFill : RowFill;

            label.color = on ? Color.white : TextMain;
        }

        public void SetHidden(bool hidden)
        {
            _hidden = hidden;
            AppState.SetInterfaceVisible(!hidden);

            // Visibility now drives the UI supersampling via
            // SetInterfaceVisible -> ApplyRuntimeQuality.

            if (hidden)
            {
                _seekDrag = false;
                _panelDrag = false;
                _helpDrag = false;

                // The eyedropper cannot pick while the panel is hidden (the
                // next trigger reopens the panel), so cancel and drop the
                // temporary VR pick collider.
                if (_eyedropperArmed)
                {
                    _eyedropperArmed = false;
                    if (_screen != null)
                        _screen.SetPickCollider(false);
                }
                if (_activeFader >= 0 && _activeFader < _faders.Count &&
                    _faders[_activeFader].band >= 50 && _faders[_activeFader].band <= 52)
                    DepthTuning.SaveCurrent();

                _activeFader = -1;
                _activePictureFader = -1;
                _volumeDrag = false;
                _heightDrag = false;
                SetSeekHover(false);

                // Wings stay active on purpose: hiding the UI is only a fade,
                // so the exact same panels are still open when it comes back.
            }

            if (_group != null)
            {
                _group.alpha = hidden ? 0f : 1f;
                _group.blocksRaycasts = !hidden;
                _group.interactable = !hidden;
            }

            if (_reticle != null)
                _reticle.SetActive(!hidden);

            if (hidden)
                SetBeamActive(false);

            if (hidden && _hover != null)
            {
                if (_pointer != null)
                    ExecuteEvents.Execute(_hover, _pointer, ExecuteEvents.pointerExitHandler);

                _hover = null;
            }
        }

        private bool ReadTriggerDown()
        {
            var down = XRSettings.isDeviceActive
                ? _right.trigger || _left.trigger
                : Input.GetMouseButton(0) || Input.GetKey(KeyCode.Space);

            var edge = down && !_triggerDown;
            _triggerDown = down;
            return edge;
        }

        private void BuildReticle(Camera camera)
        {
            _reticle = GameObject.CreatePrimitive(PrimitiveType.Quad);
            _reticle.name = "GazeReticle";
            Destroy(_reticle.GetComponent<Collider>());

            _reticle.transform.SetParent(camera.transform, false);
            _reticle.transform.localPosition = new Vector3(0f, 0f, 0.9f);
            _reticle.transform.localRotation = Quaternion.identity;
            _reticle.transform.localScale = Vector3.one * 0.01f;

            var renderer = _reticle.GetComponent<MeshRenderer>();
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;

            var material = new Material(Shader.Find("KuruPlayer/UnlitColor")) { name = "Reticle" };
            material.SetColor("_Color", new Color(0.7f, 0.9f, 1f, 0.45f));
            renderer.sharedMaterial = material;
        }

        private void BuildBeam()
        {
            var go = new GameObject("Pointer Beam");
            go.transform.SetParent(transform, false);

            _beam = go.AddComponent<LineRenderer>();
            _beam.useWorldSpace = true;
            _beam.positionCount = 2;
            _beam.widthMultiplier = 0.004f;
            _beam.numCapVertices = 8;
            _beam.numCornerVertices = 4;
            _beam.shadowCastingMode = ShadowCastingMode.Off;
            _beam.receiveShadows = false;
            _beam.alignment = LineAlignment.View;

            // Independent visible endpoint fallback on a renderer known to be
            // active: a short rounded terminal swelling at the very end.
            var endpointCurve = new AnimationCurve();
            endpointCurve.AddKey(0f, 0.65f);
            endpointCurve.AddKey(0.88f, 0.65f);
            endpointCurve.AddKey(1f, 2.8f);
            _beam.widthCurve = endpointCurve;

            var material = new Material(Shader.Find("KuruPlayer/BeamColor")) { name = "Beam" };
            material.SetColor("_Color", new Color(0.55f, 0.85f, 1f, 0.5f));
            _beam.sharedMaterial = material;
            material.renderQueue = 4000;
            _beam.sortingOrder = 100;

            _beam.enabled = false;

            // Orange tip at the very end of the beam. Its own LineRenderer so
            // the body keeps its current blue colour while the last
            // centimetres read as the bright orange nib touching the surface.
            var tipGo = new GameObject("Pointer Beam Tip");
            tipGo.transform.SetParent(transform, false);

            _beamTip = tipGo.AddComponent<LineRenderer>();
            _beamTip.useWorldSpace = true;
            _beamTip.positionCount = 2;
            _beamTip.widthMultiplier = 0.006f;
            _beamTip.numCapVertices = 8;
            _beamTip.numCornerVertices = 4;
            _beamTip.shadowCastingMode = ShadowCastingMode.Off;
            _beamTip.receiveShadows = false;
            _beamTip.alignment = LineAlignment.View;

            var tipWidth = new AnimationCurve();
            tipWidth.AddKey(0f, 0.9f);
            tipWidth.AddKey(1f, 2.2f);
            _beamTip.widthCurve = tipWidth;

            var tipMaterial = new Material(Shader.Find("KuruPlayer/BeamColor")) { name = "BeamTip" };
            tipMaterial.SetColor("_Color", new Color(1f, 0.52f, 0.1f, 1f));
            _beamTip.sharedMaterial = tipMaterial;
            tipMaterial.renderQueue = 4100;
            _beamTip.sortingOrder = 101;

            _beamTip.enabled = false;

            // Small end marker at exactly where the controller ray lands (or
            // reaches when it hits nothing), orange like the tip so the end
            // of the beam reads as one bright point on the surface.
            _beamDot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _beamDot.name = "Pointer Beam End";
            _beamDot.transform.SetParent(transform, false);
            _beamDot.transform.localScale = Vector3.one * 0.032f;

            var dotCollider = _beamDot.GetComponent<Collider>();

            if (dotCollider != null)
                Destroy(dotCollider);

            var dotRenderer = _beamDot.GetComponent<MeshRenderer>();
            dotRenderer.shadowCastingMode = ShadowCastingMode.Off;
            dotRenderer.receiveShadows = false;
            dotRenderer.sortingOrder = 101;

            var dotMaterial = new Material(Shader.Find("KuruPlayer/BeamColor")) { name = "BeamEnd" };
            dotMaterial.SetColor("_Color", new Color(1f, 0.52f, 0.1f, 1f));
            dotMaterial.renderQueue = 4999;
            dotRenderer.sharedMaterial = dotMaterial;
            _beamDot.SetActive(false);
        }

        private void SetBeam(Vector3 from, Vector3 to)
        {
            if (_beam == null)
                return;

            // The tip covers the last 5 cm so the beam never visually ends
            // inside a window: the orange nib stops exactly on the surface.
            var dir = to - from;
            var reach = dir.magnitude;
            var tip = Mathf.Min(0.05f, reach * 0.5f);
            var bodyEnd = reach > 0.001f ? to - dir / reach * tip : to;

            _beam.SetPosition(0, from);
            _beam.SetPosition(1, bodyEnd);
            _beam.enabled = true;

            if (_beamTip != null)
            {
                _beamTip.SetPosition(0, bodyEnd);
                _beamTip.SetPosition(1, to);
                _beamTip.enabled = reach > 0.001f;
            }

            if (_beamDot != null)
            {
                _beamDot.transform.position = to;

                if (_camera != null)
                    _beamDot.transform.rotation = Quaternion.LookRotation(_camera.transform.position - to);

                _beamDot.SetActive(true);
            }
        }

        private void SetBeamActive(bool active)
        {
            if (_beam != null)
                _beam.enabled = active;

            if (_beamTip != null)
                _beamTip.enabled = active;

            if (_beamDot != null)
                _beamDot.SetActive(active);
        }

        private void OnDestroy()
        {
            CleanupUiCompositor();
            AppState.UiOffscreenActive = false;
            VoiceInputBridge.Cancel();

            if (_video != null)
            {
                _video.StatusChanged -= OnStatus;
                _video.ToastRequested -= OnToastRequested;
                _video.TracksChanged -= RefreshTracksPanel;
                _video.NextPathProvider = null;
                _video.ExternalSubtitleProvider = null;
            }

            AppState.Changed -= RefreshLabels;

            // A temp-decrypted preview belongs to this run only.
            VaultSession.CleanTemp();

            // Report the final media-server position and free prepared streams.
            ShutdownMediaServers();

            // Buffered remote images and loopback stream sources too.
            ClearRemoteImageTemp();
            LoopbackStreamProxy.Shutdown();

            // SSH: close shell and SFTP sessions (the Java side also reaps idle ones).
            try
            {
                if (!string.IsNullOrEmpty(_sshConsoleProfileId)) SshFs.ShellClose(_sshConsoleProfileId);
                SshFs.DisconnectAll();
            }
            catch { }
        }

        private static Button CreateButton(Transform parent, string name, string text, float x, float y, float width,
            float height, Action onClick, Color? fill = null, float fontSize = 24f)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            ApplyUiLayer(go, parent);

            var radius = Mathf.RoundToInt(Mathf.Clamp(height * 0.32f, 6f, 18f));

            var image = go.AddComponent<Image>();
            image.color = fill ?? RowFill;
            image.sprite = RoundedSprite(radius);
            image.type = Image.Type.Sliced;
            image.raycastTarget = true;

            var button = go.AddComponent<Button>();
            button.targetGraphic = image;

            var colors = button.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(1.28f, 1.38f, 1.62f, 1f);
            colors.pressedColor = new Color(0.72f, 0.82f, 1f, 1f);
            colors.selectedColor = Color.white;
            colors.fadeDuration = 0.08f;
            button.colors = colors;

            button.onClick.AddListener(() => onClick());

            PlaceTopLeft((RectTransform)go.transform, x, y, width, height);

            // One shared neon rim on every control, drawn as a sliced ring so
            // corners stay crisp at any size.
            var rim = CreateImage(go.transform, "Rim", new Color(OutlineColor.r, OutlineColor.g,
                OutlineColor.b, 0.55f), -1f, -1f, width + 2f, height + 2f);
            rim.sprite = OutlineSprite(radius + 1);
            rim.type = Image.Type.Sliced;

            var label = CreateText(go.transform, "Label", text, fontSize, TextAlignmentOptions.Center,
                TextMain);
            Stretch(label.rectTransform);

            return button;
        }

        private static TextMeshProUGUI CreateText(Transform parent, string name, string text, float size,
            TextAlignmentOptions alignment, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            ApplyUiLayer(go, parent);

            var label = go.AddComponent<TextMeshProUGUI>();

            if (TMP_Settings.defaultFontAsset != null)
                label.font = TMP_Settings.defaultFontAsset;

            label.text = text;
            label.fontSize = size;
            label.color = color;
            label.alignment = alignment;
            label.raycastTarget = false;
            label.overflowMode = TextOverflowModes.Ellipsis;

            return label;
        }

        private static Sprite _playGlyph;

        /// <summary>
        /// White play triangle generated at runtime. The default TMP font has
        /// no media glyphs on this device, so characters like ▶ and ↻ came out
        /// as empty squares.
        /// </summary>
        private static Sprite PlayGlyph()
        {
            if (_playGlyph != null)
                return _playGlyph;

            const int size = 32;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "PlayGlyph",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            var pixels = new Color32[size * size];
            var clear = new Color32(255, 255, 255, 0);
            var solid = new Color32(255, 255, 255, 255);

            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var half = (1f - x / (size - 1f)) * 15f;
                    var inside = Mathf.Abs(y - (size - 1) * 0.5f) <= half;
                    pixels[y * size + x] = inside ? solid : clear;
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply();

            _playGlyph = Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f);
            return _playGlyph;
        }

        private static Image CreateImage(Transform parent, string name, Color color, float x, float y, float width,
            float height)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            ApplyUiLayer(go, parent);

            var image = go.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false;

            // Thin solid quads are the worst aliasing offenders: a 1-unit
            // divider is about 1 screen pixel tall, so its hard edge jumps
            // between rows while the head moves. Give them one-pixel analytic
            // edge coverage instead of MSAA or supersampling.
            if (Mathf.Min(width, height) <= 6f)
                ApplyLineAntialiasing(image);

            PlaceTopLeft(image.rectTransform, x, y, width, height);
            return image;
        }

        private static Material _uiLineMaterial;

        // Logo material: one instance shared by every place the wordmark is
        // drawn. The SDF texture is sampled separately from the colour plate.
        private static Material _logoMaterial;

        /// <summary>
        /// Draws the custom app icon (the SVG master rasterized at 512x512 and
        /// stored as Resources/Icon/app_icon.png) as a square RawImage. The
        /// main column uses it in place of the old KURU wordmark.
        /// </summary>
        private static RawImage CreateAppIcon(RectTransform parent, string name, float x, float y, float size,
            Action onClick)
        {
            var texture = Resources.Load<Texture2D>("Icon/app_icon");
            if (texture == null)
            {
                Debug.LogWarning("[KuruPlayer] app_icon texture missing");
                return null;
            }

            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);

            var image = go.AddComponent<RawImage>();
            image.texture = texture;
            image.raycastTarget = true;
            image.color = Color.white;

            var button = go.AddComponent<Button>();
            button.targetGraphic = image;
            var colors = button.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(1.28f, 1.38f, 1.62f, 1f);
            colors.pressedColor = new Color(0.72f, 0.82f, 1f, 1f);
            colors.selectedColor = Color.white;
            colors.fadeDuration = 0.08f;
            button.colors = colors;
            button.onClick.AddListener(() => onClick());

            PlaceTopLeft(image.rectTransform, x, y, size, size);
            return image;
        }

        /// <summary>
        /// Drops the KURU wordmark into a panel. The alpha edge comes from a
        /// signed distance field, so the outline stays crisp at any size and
        /// under head motion without MSAA or extra render passes.
        /// </summary>
        private static RawImage CreateLogo(RectTransform parent, string name, float x, float y, float height)
        {
            var sdf = Resources.Load<Texture2D>("Logo/kury_sdf");
            var plate = Resources.Load<Texture2D>("Logo/kury_color");
            if (sdf == null || plate == null)
            {
                Debug.LogWarning("[KuruPlayer] KURU logo textures missing");
                return null;
            }

            if (_logoMaterial == null)
            {
                var shader = Shader.Find("KuruPlayer/KuryLogo");
                if (shader == null)
                {
                    Debug.LogWarning("[KuruPlayer] KuryLogo shader missing");
                    return null;
                }

                _logoMaterial = new Material(shader)
                {
                    name = "KuryLogo",
                    hideFlags = HideFlags.DontSave
                };
                _logoMaterial.SetTexture("_SdfTex", sdf);
                _logoMaterial.SetFloat("_SdfWidth", sdf.width);
                _logoMaterial.SetFloat("_SdfHeight", sdf.height);
                // Chrome and About use the flat wordmark: the neon halo is
                // reserved for the startup splash, which gets its own
                // material from CreateGlowLogoMaterial().
                _logoMaterial.SetFloat("_GlowStrength", 0f);
                // No rim on the small chrome wordmark: it floods thin strokes.
                _logoMaterial.SetFloat("_RimStrength", 0f);
                _logoMaterial.SetFloat("_RimPixels", 0.8f);
                // Erode a bit more so small strokes stay thin and crisp.
                _logoMaterial.SetFloat("_EdgeBias", 0.24f);
                _logoMaterial.SetFloat("_Boost", 1.45f);
                _logoMaterial.SetFloat("_Floor", 0.55f);
                _logoMaterial.SetFloat("_Glitch", 0.539f);
                // A frozen VHS frame on the interface wordmark: static grain,
                // scanlines and a slight aberration, but no animation — the
                // seed never advances, so every frame renders identically.
                _logoMaterial.SetFloat("_Vhs", 0.32f);
                _logoMaterial.SetFloat("_VhsSeed", 2.37f);
                // The shader samples _MainTex for the baked colour plate, so
                // bind the plate explicitly; otherwise it stays white.
                _logoMaterial.SetTexture("_MainTex", plate);
            }

            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);

            var image = go.AddComponent<RawImage>();
            image.texture = plate;
            image.material = _logoMaterial;
            image.raycastTarget = false;
            image.color = Color.white;

            var rect = image.rectTransform;
            var size = new Vector2(height * plate.width / plate.height, height);
            PlaceTopLeft(rect, x, y, size.x, size.y);
            return image;
        }

        /// <summary>
        /// Startup-only wordmark material: same SDF setup as the chrome logo,
        /// but with the neon halo kept. The interface copies switch the halo
        /// off; the splash must not share their material or its animation
        /// would also pulse the panel and About logos.
        /// </summary>
        private static Material CreateGlowLogoMaterial()
        {
            var shader = Shader.Find("KuruPlayer/KuryLogo");
            var sdf = Resources.Load<Texture2D>("Logo/kury_sdf");
            var plate = Resources.Load<Texture2D>("Logo/kury_color");
            if (shader == null || sdf == null || plate == null)
            {
                Debug.LogWarning("[KuruPlayer] KURU glow logo material unavailable");
                return null;
            }

            var material = new Material(shader)
            {
                name = "KuryLogoGlow",
                hideFlags = HideFlags.DontSave
            };

            material.SetTexture("_SdfTex", sdf);
            material.SetTexture("_MainTex", plate);
            material.SetFloat("_SdfWidth", sdf.width);
            material.SetFloat("_SdfHeight", sdf.height);
            material.SetFloat("_GlowStrength", 0.55f);
            return material;
        }

        private static void ApplyLineAntialiasing(Image image)
        {
            if (image == null)
                return;

            if (_uiLineMaterial == null)
            {
                var shader = Shader.Find("KuruPlayer/UILine");
                if (shader == null)
                {
                    Debug.LogWarning("[KuruPlayer] UILine shader missing; thin lines keep hard edges");
                    return;
                }

                _uiLineMaterial = new Material(shader)
                {
                    name = "UILine",
                    hideFlags = HideFlags.DontSave
                };
            }

            image.material = _uiLineMaterial;
        }

        // ------------------------------------------------------------------
        // Style kit. Everything is generated at runtime so the panel keeps its
        // neon look without shipping textures or a custom shader.
        // ------------------------------------------------------------------

        private static readonly Dictionary<int, Sprite> RoundedSprites = new Dictionary<int, Sprite>();
        private static readonly Dictionary<int, Sprite> OutlineSprites = new Dictionary<int, Sprite>();
        private static Sprite _gradientSprite;
        private static Sprite _hueSprite;
        private static Sprite _refreshGlyph;

        /// <summary>Rounded-rectangle sprite with a 9-slice border for any size.</summary>
        private static Sprite RoundedSprite(int radius)
        {
            radius = Mathf.Clamp(radius, 2, 48);

            if (RoundedSprites.TryGetValue(radius, out var cached) && cached != null)
                return cached;

            var size = radius * 2 + 6;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "Rounded" + radius,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            var pixels = new Color32[size * size];
            var half = size * 0.5f;
            var inner = half - radius;

            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var px = x + 0.5f - half;
                    var py = y + 0.5f - half;
                    var qx = Mathf.Abs(px) - inner;
                    var qy = Mathf.Abs(py) - inner;
                    var outside = Mathf.Sqrt(Mathf.Max(qx, 0f) * Mathf.Max(qx, 0f) +
                                             Mathf.Max(qy, 0f) * Mathf.Max(qy, 0f));
                    var inside = Mathf.Min(Mathf.Max(qx, qy), 0f);
                    var distance = outside + inside - radius;
                    var alpha = Mathf.Clamp01(0.5f - distance);
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)(alpha * 255f));
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply();

            var border = new Vector4(radius + 1, radius + 1, radius + 1, radius + 1);
            var sprite = Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f, 0,
                SpriteMeshType.FullRect, border);
            RoundedSprites[radius] = sprite;
            return sprite;
        }

        /// <summary>Two-pixel ring that follows the same rounded outline.</summary>
        private static Sprite OutlineSprite(int radius)
        {
            radius = Mathf.Clamp(radius, 2, 48);

            if (OutlineSprites.TryGetValue(radius, out var cached) && cached != null)
                return cached;

            var size = radius * 2 + 10;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "Outline" + radius,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            var pixels = new Color32[size * size];
            var half = size * 0.5f;
            var inner = half - radius;

            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var px = x + 0.5f - half;
                    var py = y + 0.5f - half;
                    var qx = Mathf.Abs(px) - inner;
                    var qy = Mathf.Abs(py) - inner;
                    var outside = Mathf.Sqrt(Mathf.Max(qx, 0f) * Mathf.Max(qx, 0f) +
                                             Mathf.Max(qy, 0f) * Mathf.Max(qy, 0f));
                    var inside = Mathf.Min(Mathf.Max(qx, qy), 0f);
                    var distance = outside + inside - radius;
                    var alpha = Mathf.Clamp01(1.1f - Mathf.Abs(distance + 1.1f));
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)(alpha * 255f));
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply();

            var border = new Vector4(radius + 2, radius + 2, radius + 2, radius + 2);
            var sprite = Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f, 0,
                SpriteMeshType.FullRect, border);
            OutlineSprites[radius] = sprite;
            return sprite;
        }

        /// <summary>Cyan to violet to magenta strip used for the seek bar.</summary>
        private static Sprite NeonGradient()
        {
            if (_gradientSprite != null)
                return _gradientSprite;

            const int width = 256;
            const int height = 8;
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                name = "NeonGradient",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            var pixels = new Color32[width * height];

            for (var x = 0; x < width; x++)
            {
                var t = x / (width - 1f);
                var color = t < 0.5f
                    ? Color.Lerp(AccentCyan, AccentPurple, t * 2f)
                    : Color.Lerp(AccentPurple, AccentMagenta, (t - 0.5f) * 2f);

                for (var y = 0; y < height; y++)
                    pixels[y * width + x] = color;
            }

            texture.SetPixels32(pixels);
            texture.Apply();

            _gradientSprite = Sprite.Create(texture, new Rect(0f, 0f, width, height),
                new Vector2(0.5f, 0.5f), 100f);
            return _gradientSprite;
        }

        /// <summary>Full-spectrum strip for the Сolor Isolation hue selector.</summary>
        private static Sprite HueGradient()
        {
            if (_hueSprite != null)
                return _hueSprite;

            const int width = 256;
            const int height = 6;
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                name = "HueGradient",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            var pixels = new Color32[width * height];

            for (var x = 0; x < width; x++)
            {
                var color = Color.HSVToRGB(x / (width - 1f), 1f, 1f);
                for (var y = 0; y < height; y++)
                    pixels[y * width + x] = color;
            }

            texture.SetPixels32(pixels);
            texture.Apply();

            _hueSprite = Sprite.Create(texture, new Rect(0f, 0f, width, height),
                new Vector2(0.5f, 0.5f), 100f);
            return _hueSprite;
        }

        /// <summary>Thin gradient strip used as a glow above panels.</summary>
        private static Image CreateGradientBar(Transform parent, string name, float x, float y, float width,
            float height)
        {
            var image = CreateImage(parent, name, Color.white, x, y, width, height);
            image.sprite = NeonGradient();
            image.type = Image.Type.Simple;
            return image;
        }

        /// <summary>Rounded panel with a neon rim; used for the sheet and wings.</summary>
        private static Image CreatePanel(Transform parent, string name, float x, float y, float width, float height,
            Color fill, float radius, bool rim)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            ApplyUiLayer(go, parent);

            var image = go.AddComponent<Image>();
            image.color = fill;
            image.sprite = RoundedSprite(Mathf.RoundToInt(radius));
            image.type = Image.Type.Sliced;
            image.raycastTarget = true;

            PlaceTopLeft((RectTransform)go.transform, x, y, width, height);

            if (rim)
            {
                var outline = CreateImage(go.transform, "Rim", new Color(OutlineColor.r, OutlineColor.g,
                    OutlineColor.b, 0.65f), -1f, -1f, width + 2f, height + 2f);
                outline.sprite = OutlineSprite(Mathf.RoundToInt(radius) + 1);
                outline.type = Image.Type.Sliced;
            }

            return image;
        }

        /// <summary>Applies the shared rounded fill + rim to an existing Image.</summary>
        private static void StylePanel(GameObject go, Color fill, float radius)
        {
            var image = go.GetComponent<Image>();

            if (image == null)
                return;

            image.color = fill;
            image.sprite = RoundedSprite(Mathf.RoundToInt(radius));
            image.type = Image.Type.Sliced;
            image.raycastTarget = true;

            var rect = (RectTransform)go.transform;
            var outline = CreateImage(go.transform, "Rim", new Color(OutlineColor.r, OutlineColor.g,
                OutlineColor.b, 0.65f), -1f, -1f, rect.sizeDelta.x + 2f, rect.sizeDelta.y + 2f);
            outline.sprite = OutlineSprite(Mathf.RoundToInt(radius) + 1);
            outline.type = Image.Type.Sliced;
        }

        private static Image AddGlyph(Transform parent, Sprite sprite, Color color, float x, float y,
            float width, float height)
        {
            var image = CreateImage(parent, "Glyph", color, x, y, width, height);
            image.sprite = sprite;
            image.preserveAspect = true;
            return image;
        }

        /// <summary>Play-triangle sprite reused as a page/step arrow.</summary>
        private static void AddArrow(Button button, bool right, float x, float y, float size)
        {
            var image = CreateImage(button.transform, "Arrow", Color.white, x, y, size, size);
            image.sprite = PlayGlyph();
            image.preserveAspect = true;

            if (!right)
                image.rectTransform.localScale = new Vector3(-1f, 1f, 1f);
        }

        /// <summary>Circular reload arrow drawn as pixels (no font glyph).</summary>
        private static Sprite RefreshGlyph()
        {
            if (_refreshGlyph != null)
                return _refreshGlyph;

            const int size = 32;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "RefreshGlyph",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            var pixels = new Color32[size * size];
            var clear = new Color32(255, 255, 255, 0);
            var solid = new Color32(255, 255, 255, 255);
            var center = (size - 1) * 0.5f;
            const float degrees = Mathf.Deg2Rad;

            // Arrow head: a wedge just clockwise of the arc opening.
            var tip = new Vector2(center + Mathf.Cos(6f * degrees) * 14.2f,
                center + Mathf.Sin(6f * degrees) * 14.2f);
            var baseA = new Vector2(center + Mathf.Cos(42f * degrees) * 7.6f,
                center + Mathf.Sin(42f * degrees) * 7.6f);
            var baseB = new Vector2(center + Mathf.Cos(36f * degrees) * 15.4f,
                center + Mathf.Sin(36f * degrees) * 15.4f);

            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var px = x + 0.5f;
                    var py = y + 0.5f;
                    var dx = px - center;
                    var dy = py - center;
                    var distance = Mathf.Sqrt(dx * dx + dy * dy);
                    var angle = Mathf.Atan2(dy, dx) / degrees;

                    // Open the ring between 6 and 44 degrees.
                    var arc = distance >= 8.6f && distance <= 12.2f && (angle < 6f || angle > 44f);
                    var head = PointInTriangle(new Vector2(px, py), tip, baseA, baseB);
                    pixels[y * size + x] = arc || head ? solid : clear;
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply();

            _refreshGlyph = Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f);
            return _refreshGlyph;
        }

        private static bool PointInTriangle(Vector2 point, Vector2 a, Vector2 b, Vector2 c)
        {
            var d1 = Sign(point, a, b);
            var d2 = Sign(point, b, c);
            var d3 = Sign(point, c, a);
            var hasNegative = d1 < 0f || d2 < 0f || d3 < 0f;
            var hasPositive = d1 > 0f || d2 > 0f || d3 > 0f;
            return !(hasNegative && hasPositive);
        }

        private static float Sign(Vector2 p1, Vector2 p2, Vector2 p3)
        {
            return (p1.x - p3.x) * (p2.y - p3.y) - (p2.x - p3.x) * (p1.y - p3.y);
        }

        private static void PlaceTopLeft(RectTransform rect, float x, float y, float width, float height)
        {
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(width, height);
        }

        private static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }

        private static string Truncate(string value, int max)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= max)
                return value ?? string.Empty;

            return value.Substring(0, Mathf.Max(0, max - 1)) + "\u2026";
        }

        private static string Clock(double seconds)
        {
            if (seconds < 0 || double.IsNaN(seconds))
                seconds = 0;

            var time = TimeSpan.FromSeconds(seconds);
            return time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");
        }
    }
}






