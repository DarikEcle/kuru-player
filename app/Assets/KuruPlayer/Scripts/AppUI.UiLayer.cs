using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

namespace KuruPlayer
{
    /// <summary>Marks a UI subtree rendered by the overlay pass above the main UI and wings.</summary>
    public sealed class KuruUiOverlayRoot : MonoBehaviour
    {
    }

    /// <summary>
    /// Marks the independent world-space canvas used for freely draggable
    /// text windows and the on-screen keyboard. It is rendered directly by
    /// the main camera (no UI RT bounds), so windows can be placed anywhere.
    /// </summary>
    public sealed class KuruFreeUiLayer : MonoBehaviour
    {
    }

    /// <summary>
    /// Renders the world-space UI canvas (main panel, both side wings and the
    /// timer area) into its own RenderTexture and composites that texture over
    /// the scene on a quad that follows the canvas transform.
    ///
    /// Why: supersampling the whole stereo eye buffer at 1.5x only for the UI
    /// was expensive (it scaled video, ambient and hands too) and still left
    /// sub-pixel edges on tiny text and 1-2 px rims. Here only the UI is
    /// supersampled, once (mono instead of twice for both eyes), while the 3D
    /// scene runs at native 1.0x. The RT carries a full mip chain sampled
    /// trilinearly, so minification on the headset display no longer aliases
    /// text, icons and thin rims.
    /// </summary>
    public sealed partial class AppUI
    {
        public const int UiLayer = 5;
        // Free text windows and the keyboard now live in the SAME UI RT as
        // the main panel (unified single-quad compositor); this alias is kept
        // only for the diagnostic layer checks.
        public const int UiOverlayLayer = UiLayer;
        public const int FreeUiLayer = 7;
        private GameObject _freeUiCanvas;
        private CanvasGroup _freeUiGroup;
        private const int UiOverlayRenderWidth = 2715;   // 2172 * 1.25
        private const int UiOverlayRenderHeight = 1405;  // 1124 * 1.25
        // The UI camera must frame the main panel AND both side wings plus
        // the timer panel above it. Design-space bounds (relative to the
        // 1100x720 canvas centre, +Y up):
        //   left wings  x -536..-16   (canvas x -1086..-566)
        //   main panel  x    0..1100  (canvas x  -550.. 550)
        //   right wings x 1116..1636  (canvas x   566..1086)
        //   wings y 24..864 (canvas y -504..336), timer y -260..-14 (..620)
        private const float UiContentMinX = -1086f;
        private const float UiContentMaxX = 1086f;
        private const float UiContentMinY = -504f;
        private const float UiContentMaxY = 620f;
        private const float UiContentWidth = UiContentMaxX - UiContentMinX;   // 2172
        private const float UiContentHeight = UiContentMaxY - UiContentMinY;  // 1124
        private const float UiContentCenterX = (UiContentMinX + UiContentMaxX) * 0.5f;
        private const float UiContentCenterY = (UiContentMinY + UiContentMaxY) * 0.5f;
        // 1.5x of the full UI content gives ~2x more source pixels than the
        // headset actually samples per eye; mipmaps + trilinear filtering
        // then remove the minification aliasing of the composite quad.
        private const int UiRenderWidth = 3258;   // 2172 * 1.5
        private const int UiRenderHeight = 1686;  // 1124 * 1.5
        private const float UiCompositeSortingOrder = 20f;
        // Wing geometry mirrored from AngleWing/PlaceTopLeft so the composite
        // mesh sits exactly on the real angled panels (matching raycast hits).
        private const float UiWingAngle = 13f;
        private const float UiWingWidth = 520f;
        private const float UiWingHeight = 840f;
        private const float UiMainMinX = -550f;
        private const float UiMainMaxX = 550f;
        private const float UiMainMinY = -360f;
        private const float UiMainMaxY = 360f;
        private const float UiTimerMinX = -200f;
        private const float UiTimerMaxX = 200f;
        private const float UiTimerMinY = 374f;
        private const float UiTimerMaxY = 620f;
        private const float UiWingPivotX = 566f;   // 1116 - 550 (right hinge), mirrored left
        private const float UiWingTopY = 336f;     // 360 - 24
        private const float UiWingBottomY = -504f; // 360 - 864

        private RenderTexture _uiRenderTexture;
        private Camera _uiRenderCamera;
        private GameObject _uiCompositeGo;
        private MeshRenderer _uiCompositeRenderer;
        private Material _uiCompositeMaterial;
        private Mesh _uiCompositeMesh;
        private RenderTexture _uiOverlayRenderTexture;
        private Camera _uiOverlayRenderCamera;
        private GameObject _uiOverlayCompositeGo;
        private MeshRenderer _uiOverlayRenderer;
        private Material _uiOverlayMaterial;
        private Mesh _uiOverlayMesh;
        private bool _uiCompositorReady;

        /// <summary>True when the UI is rendered through its own RT and scene renderScale no longer needs UI supersampling.</summary>
        public bool UiCompositorReady => _uiCompositorReady;

        /// <summary>
        /// Assigns the new UI layer only to objects created under this AppUI
        /// canvas; camera-space overlays (toast, exit, timer alert) keep their
        /// normal layer and stay direct children of the main camera.
        /// </summary>
        private static void ApplyUiLayer(GameObject go, Transform parent)
        {
            // Direct world-space UI: all graphics stay on the default layer.
        }

        /// <summary>
        /// Moves the free text-viewer windows, their save confirmation and the
        /// on-screen keyboard onto an independent world-space Canvas rendered
        /// directly by the main camera. They keep their canvas-local layout and
        /// can be dragged arbitrarily far (three windows in a row beside the
        /// main panel, SSH console etc.) without any RT bounds clipping them.
        /// </summary>
        private void SetupFreeUiCanvas()
        {
            if (_freeUiCanvas != null)
                return;

            var go = new GameObject("Free UI Canvas", typeof(RectTransform), typeof(Canvas),
                typeof(CanvasGroup), typeof(KuruFreeUiLayer));
            go.transform.SetParent(transform, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            rt.localScale = Vector3.one;
            rt.localRotation = Quaternion.identity;
            rt.anchoredPosition = Vector2.zero;

            var canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = _camera;
            // A nested Canvas only uses its own sortingOrder when overrideSorting
            // is enabled; otherwise main composite (order 20) can draw over it.
            canvas.overrideSorting = true;
            canvas.sortingOrder = 40;
            if (go.GetComponent<GraphicRaycaster>() == null)
                go.AddComponent<GraphicRaycaster>();
            _freeUiGroup = go.GetComponent<CanvasGroup>();
            _freeUiGroup.alpha = 1f;
            _freeUiGroup.interactable = true;
            _freeUiGroup.blocksRaycasts = true;
            _freeUiCanvas = go;

            // Reparent in the original sibling order (windows, save confirm,
            // keyboard), preserving local coordinates inside the 1100x720 rect.
            for (var i = 0; i < _textViewerWindows.Count; i++)
            {
                var w = _textViewerWindows[i];
                if (w != null && w.Panel != null)
                    w.Panel.transform.SetParent(go.transform, false);
            }
            if (_textViewerSaveConfirm != null)
                _textViewerSaveConfirm.transform.SetParent(go.transform, false);
            if (_keyboardPanel != null)
                _keyboardPanel.transform.SetParent(go.transform, false);

            SetUiLayerRecursively(go, FreeUiLayer);
        }

        private static void MarkUiOverlay(GameObject root)
        {
            // Unified compositor: text windows, save confirmation and keyboard
            // are ordinary UI children on UiLayer, rendered in the same UI RT
            // and drawn by the single full-content composite quad (canvas
            // sibling order keeps them above the main panel/wings).
        }

        /// <summary>Keeps a free text window completely inside the overlay RT bounds.</summary>
        private static Vector3 ClampTextViewerPosition(Vector3 position)
        {
            position.x = Mathf.Clamp(position.x, UiContentMinX, UiContentMaxX - TextViewerWidth);
            position.y = Mathf.Clamp(position.y, UiContentMinY + TextViewerHeight, UiContentMaxY);
            position.z = 0f;
            return position;
        }

        private static void SetUiLayerRecursively(GameObject go, int layer)
        {
            if (go == null)
                return;
            go.layer = layer;
            var t = go.transform;
            for (var i = 0; i < t.childCount; i++)
                SetUiLayerRecursively(t.GetChild(i).gameObject, layer);
        }

        /// <summary>
        /// Makes Unity's default UI/Default material write proper coverage
        /// alpha while the canvas is rendered into the transparent RT. Camera
        /// overlays that stay in the normal eye buffer are unaffected visually
        /// (RGB blending is identical; the main framebuffer ignores alpha).
        /// </summary>
        private static void ApplyPremultipliedUiMaterial()
        {
            // Direct rendering uses Unity's stock UI/Default material.
        }

        private void SetupUiCompositor(Camera mainCamera)
        {
            if (mainCamera == null || _uiCompositorReady)
                return;

            var compositeShader = Shader.Find("KuruPlayer/UIComposite");
            if (compositeShader == null)
            {
                Debug.LogWarning("[KuruPlayer] UIComposite shader missing; UI stays in the main camera");
                return;
            }

            try
            {
                _uiRenderTexture = new RenderTexture(UiRenderWidth, UiRenderHeight, 24,
                    RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default)
                {
                    name = "UiRenderTexture",
                    filterMode = FilterMode.Trilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    useMipMap = true,
                    autoGenerateMips = true,
                    anisoLevel = 8,
                    antiAliasing = 1
                };
                _uiRenderTexture.Create();

                var camGo = new GameObject("UI Render Camera");
                camGo.layer = 0;
                camGo.transform.SetParent(transform.parent, false);
                var uiCam = camGo.AddComponent<Camera>();
                uiCam.clearFlags = CameraClearFlags.SolidColor;
                uiCam.backgroundColor = new Color(0f, 0f, 0f, 0f);
                uiCam.cullingMask = 1 << UiLayer;
                uiCam.depth = mainCamera.depth - 10f;
                // Orthographic view that frames the complete UI content
                // (main panel + both wings + timer area). The main camera then
                // renders the composite quad at the canvas world transform.
                uiCam.orthographic = true;
                uiCam.orthographicSize = UiContentHeight * 0.5f;
                uiCam.aspect = (float)UiRenderWidth / UiRenderHeight;
                uiCam.nearClipPlane = 0.05f;
                uiCam.farClipPlane = 100f;
                uiCam.allowHDR = false;
                uiCam.allowMSAA = false;
                uiCam.useOcclusionCulling = false;
                uiCam.targetTexture = _uiRenderTexture;
                uiCam.cameraType = CameraType.Game;

                var uiData = uiCam.GetUniversalAdditionalCameraData();
                if (uiData != null)
                {
                    uiData.renderType = CameraRenderType.Base;
                    uiData.allowXRRendering = false;
                    uiData.renderPostProcessing = false;
                    uiData.renderShadows = false;
                    uiData.antialiasing = AntialiasingMode.None;
                    uiData.requiresDepthOption = CameraOverrideOption.Off;
                    uiData.requiresColorOption = CameraOverrideOption.Off;
                    uiData.dithering = false;
                    uiData.stopNaN = false;
                }

                _uiRenderCamera = uiCam;

                // Composite quad: a normal world-space sibling of the canvas
                // (not a child of it), synced to the canvas transform every
                // LateUpdate. Keeping it outside the Canvas hierarchy avoids
                // any Canvas/CanvasGroup interaction with a MeshRenderer.
                _uiCompositeGo = new GameObject("UI Composite Quad");
                _uiCompositeGo.layer = 0;
                var host = transform.parent != null ? transform.parent : transform;
                _uiCompositeGo.transform.SetParent(host, false);
                SyncUiCompositeQuad();

                _uiCompositeMesh = BuildUiCompositeMesh();
                var filter = _uiCompositeGo.AddComponent<MeshFilter>();
                filter.sharedMesh = _uiCompositeMesh;

                _uiCompositeMaterial = new Material(compositeShader) { name = "UIComposite" };
                _uiCompositeMaterial.SetTexture("_MainTex", _uiRenderTexture);
                _uiCompositeMaterial.renderQueue = 3000;

                _uiCompositeRenderer = _uiCompositeGo.AddComponent<MeshRenderer>();
                _uiCompositeRenderer.sharedMaterial = _uiCompositeMaterial;
                _uiCompositeRenderer.shadowCastingMode = ShadowCastingMode.Off;
                _uiCompositeRenderer.receiveShadows = false;
                _uiCompositeRenderer.lightProbeUsage = LightProbeUsage.Off;
                _uiCompositeRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
                _uiCompositeRenderer.sortingOrder = Mathf.RoundToInt(UiCompositeSortingOrder);

                // Overlay pass retired: all free windows/keyboard now render in
                // the main UI pass. The old code is kept disabled below for
                // reference until the unified compositor is field-tested.
                if (false)
                {
                _uiOverlayRenderTexture = new RenderTexture(UiOverlayRenderWidth, UiOverlayRenderHeight, 24,
                    RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default)
                {
                    name = "UiOverlayRenderTexture",
                    filterMode = FilterMode.Trilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    useMipMap = true,
                    autoGenerateMips = true,
                    anisoLevel = 8,
                    antiAliasing = 1
                };
                _uiOverlayRenderTexture.Create();

                var overlayCamGo = new GameObject("UI Overlay Render Camera");
                overlayCamGo.layer = 0;
                overlayCamGo.transform.SetParent(transform.parent, false);
                var overlayCam = overlayCamGo.AddComponent<Camera>();
                overlayCam.clearFlags = CameraClearFlags.SolidColor;
                overlayCam.backgroundColor = new Color(0f, 0f, 0f, 0f);
                overlayCam.cullingMask = 1 << UiOverlayLayer;
                overlayCam.depth = mainCamera.depth - 9f;
                overlayCam.orthographic = true;
                overlayCam.orthographicSize = UiContentHeight * 0.5f;
                overlayCam.aspect = (float)UiOverlayRenderWidth / UiOverlayRenderHeight;
                overlayCam.nearClipPlane = 0.05f;
                overlayCam.farClipPlane = 100f;
                overlayCam.allowHDR = false;
                overlayCam.allowMSAA = false;
                overlayCam.useOcclusionCulling = false;
                overlayCam.targetTexture = _uiOverlayRenderTexture;
                overlayCam.cameraType = CameraType.Game;
                overlayCam.enabled = false;
                var overlayData = overlayCam.GetUniversalAdditionalCameraData();
                if (overlayData != null)
                {
                    overlayData.renderType = CameraRenderType.Base;
                    overlayData.allowXRRendering = false;
                    overlayData.renderPostProcessing = false;
                    overlayData.renderShadows = false;
                    overlayData.antialiasing = AntialiasingMode.None;
                    overlayData.requiresDepthOption = CameraOverrideOption.Off;
                    overlayData.requiresColorOption = CameraOverrideOption.Off;
                    overlayData.dithering = false;
                    overlayData.stopNaN = false;
                }
                _uiOverlayRenderCamera = overlayCam;

                _uiOverlayCompositeGo = new GameObject("UI Overlay Composite");
                _uiOverlayCompositeGo.layer = 0;
                _uiOverlayCompositeGo.transform.SetParent(host, false);
                _uiOverlayMesh = BuildUiOverlayMesh();
                var overlayFilter = _uiOverlayCompositeGo.AddComponent<MeshFilter>();
                overlayFilter.sharedMesh = _uiOverlayMesh;
                _uiOverlayMaterial = new Material(compositeShader) { name = "UIOverlayComposite" };
                _uiOverlayMaterial.SetTexture("_MainTex", _uiOverlayRenderTexture);
                _uiOverlayMaterial.renderQueue = 3001;
                _uiOverlayRenderer = _uiOverlayCompositeGo.AddComponent<MeshRenderer>();
                _uiOverlayRenderer.sharedMaterial = _uiOverlayMaterial;
                _uiOverlayRenderer.shadowCastingMode = ShadowCastingMode.Off;
                _uiOverlayRenderer.receiveShadows = false;
                _uiOverlayRenderer.lightProbeUsage = LightProbeUsage.Off;
                _uiOverlayRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
                _uiOverlayRenderer.sortingOrder = Mathf.RoundToInt(UiCompositeSortingOrder) + 1;
                _uiOverlayRenderer.enabled = false;
                }

                // The main camera must not also draw the UI objects.
                mainCamera.cullingMask &= ~(1 << UiLayer);
                mainCamera.cullingMask &= ~(1 << UiOverlayLayer);
                _uiCompositorReady = true;
                AppState.UiOffscreenActive = true;
                AppState.ApplyRuntimeQuality();
                Debug.Log($"[KuruPlayer] UI compositor: {UiRenderWidth}x{UiRenderHeight} RT (content " +
                          $"{UiContentWidth:0}x{UiContentHeight:0}), layer {UiLayer}, " +
                          $"scene renderScale={AppState.NativeRenderScale:0.00}");
                if (System.IO.File.Exists(System.IO.Path.Combine(Application.persistentDataPath, "ui-debug.txt")))
                    StartCoroutine(DebugUiCompositorProbe());
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] UI compositor setup failed, keeping direct UI rendering: " +
                                 ex.Message);
                CleanupUiCompositor();
                AppState.UiOffscreenActive = false;
                if (mainCamera != null)
                {
                    mainCamera.cullingMask |= 1 << UiLayer;
                    mainCamera.cullingMask |= 1 << UiOverlayLayer;
                }
            }
        }

        private static float UiContentU(float localX) =>
            (localX - UiContentMinX) / UiContentWidth;

        private static float UiContentV(float localY) =>
            (localY - UiContentMinY) / UiContentHeight;

        private static void AddCompositeQuad(List<Vector3> vertices, List<Vector2> uvs,
            List<int> triangles, Vector3 bottomLeft, Vector3 bottomRight,
            Vector3 topLeft, Vector3 topRight,
            float u0, float v0, float u1, float v1)
        {
            var i = vertices.Count;
            vertices.Add(bottomLeft);
            vertices.Add(bottomRight);
            vertices.Add(topLeft);
            vertices.Add(topRight);
            uvs.Add(new Vector2(u0, v0));
            uvs.Add(new Vector2(u1, v0));
            uvs.Add(new Vector2(u0, v1));
            uvs.Add(new Vector2(u1, v1));
            triangles.Add(i);
            triangles.Add(i + 2);
            triangles.Add(i + 1);
            triangles.Add(i + 1);
            triangles.Add(i + 2);
            triangles.Add(i + 3);
        }

        /// <summary>
        /// Composite mesh in canvas-local design units. It has one flat quad
        /// for the main panel, one for the timer strip above it, and two wing
        /// quads rotated exactly like AngleWing's panels. The wings sample only
        /// the foreshortened slice the orthographic UI camera actually wrote.
        /// </summary>
        private static Mesh BuildUiCompositeMesh()
        {
            // Unified compositor: one flat quad covering the full UI content
            // rectangle (main panel + wings + timer + free text windows +
            // keyboard). The main UI camera renders every canvas child into
            // the same RT in canvas sibling order, so the composite is a
            // single textured quad and nothing can be clipped by a second
            // pass or by a wing sub-quad.
            var vertices = new List<Vector3>(4);
            var uvs = new List<Vector2>(4);
            var triangles = new List<int>(6);
            AddCompositeQuad(vertices, uvs, triangles,
                new Vector3(UiContentMinX, UiContentMinY, 0f),
                new Vector3(UiContentMaxX, UiContentMinY, 0f),
                new Vector3(UiContentMinX, UiContentMaxY, 0f),
                new Vector3(UiContentMaxX, UiContentMaxY, 0f),
                0f, 0f, 1f, 1f);
            var mesh = new Mesh { name = "UiCompositeMesh" };
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>Full-content flat quad used to composite the free-overlay RT.</summary>
        private static Mesh BuildUiOverlayMesh()
        {
            var vertices = new List<Vector3>(4);
            var uvs = new List<Vector2>(4);
            var triangles = new List<int>(6);
            AddCompositeQuad(vertices, uvs, triangles,
                new Vector3(UiContentMinX, UiContentMinY, 0f),
                new Vector3(UiContentMaxX, UiContentMinY, 0f),
                new Vector3(UiContentMinX, UiContentMaxY, 0f),
                new Vector3(UiContentMaxX, UiContentMaxY, 0f),
                0f, 0f, 1f, 1f);
            var mesh = new Mesh { name = "UiOverlayMesh" };
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private Vector3 UiContentCenterWorld()
        {
            var rootRect = (RectTransform)transform;
            return rootRect.TransformPoint(new Vector3(UiContentCenterX, UiContentCenterY, 0f));
        }

        private void SyncUiCompositeQuad()
        {
            if (_uiCompositeGo == null)
                return;
            var rootRect = (RectTransform)transform;
            var parent = _uiCompositeGo.transform.parent;
            var lossy = rootRect.lossyScale;
            var parentLossy = parent != null ? parent.lossyScale : Vector3.one;
            var localScale = new Vector3(
                Mathf.Abs(parentLossy.x) > 1e-6f ? lossy.x / parentLossy.x : lossy.x,
                Mathf.Abs(parentLossy.y) > 1e-6f ? lossy.y / parentLossy.y : lossy.y,
                Mathf.Abs(parentLossy.z) > 1e-6f ? lossy.z / parentLossy.z : lossy.z);
            // Mesh vertices are in canvas-local units, so the host sits at the
            // canvas root transform (not at the content centre).
            _uiCompositeGo.transform.SetPositionAndRotation(rootRect.position, rootRect.rotation);
            _uiCompositeGo.transform.localScale = localScale;
        }

        private void SyncUiRenderCamera()
        {
            if (_uiRenderCamera == null)
                return;
            // Canvas local +Z points away from the viewer; place the
            // orthographic camera 10 canvas-sized metres in front of the
            // content centre on the -Z side, looking along +Z with the same
            // orientation.
            var rootRotation = transform.rotation;
            var cameraPos = UiContentCenterWorld() - rootRotation * Vector3.forward * 10f;
            _uiRenderCamera.transform.SetPositionAndRotation(cameraPos, rootRotation);
            // Orthographic size is in world units; the canvas is scaled down
            // by its lossyScale (0.0013), so multiply by it to frame the full
            // 2172x1124 content rectangle exactly.
            var canvasScaleY = Mathf.Abs(transform.lossyScale.y);
            _uiRenderCamera.orthographicSize = UiContentHeight * 0.5f * canvasScaleY;
            _uiRenderCamera.aspect = (float)UiRenderWidth / UiRenderHeight;
        }

        private void SyncCanvasSpaceComposite(GameObject go)
        {
            if (go == null)
                return;
            var rootRect = (RectTransform)transform;
            var parent = go.transform.parent;
            var lossy = rootRect.lossyScale;
            var parentLossy = parent != null ? parent.lossyScale : Vector3.one;
            var localScale = new Vector3(
                Mathf.Abs(parentLossy.x) > 1e-6f ? lossy.x / parentLossy.x : lossy.x,
                Mathf.Abs(parentLossy.y) > 1e-6f ? lossy.y / parentLossy.y : lossy.y,
                Mathf.Abs(parentLossy.z) > 1e-6f ? lossy.z / parentLossy.z : lossy.z);
            // Mesh vertices are in canvas-local units, so the host sits at the
            // canvas root transform (not at the content centre).
            go.transform.SetPositionAndRotation(rootRect.position, rootRect.rotation);
            go.transform.localScale = localScale;
        }

        private void SyncUiOverlayCompositorAndCamera()
        {
            SyncCanvasSpaceComposite(_uiOverlayCompositeGo);
            if (_uiOverlayRenderCamera == null)
                return;
            var rootRotation = transform.rotation;
            var cameraPos = UiContentCenterWorld() - rootRotation * Vector3.forward * 10f;
            _uiOverlayRenderCamera.transform.SetPositionAndRotation(cameraPos, rootRotation);
            var canvasScaleY = Mathf.Abs(transform.lossyScale.y);
            _uiOverlayRenderCamera.orthographicSize = UiContentHeight * 0.5f * canvasScaleY;
            _uiOverlayRenderCamera.aspect = (float)UiOverlayRenderWidth / UiOverlayRenderHeight;
        }

        private bool IsUiOverlayContentActive()
        {
            if (_textViewerSaveConfirm != null && _textViewerSaveConfirm.activeSelf)
                return true;
            for (var i = 0; i < _textViewerWindows.Count; i++)
                if (_textViewerWindows[i] != null && _textViewerWindows[i].IsOpen)
                    return true;
            if (_keyboardPanel != null && _keyboardPanel.activeSelf)
                return true;
            return false;
        }

        private System.Collections.IEnumerator DebugUiCompositorProbe()
        {
            yield return new WaitForSecondsRealtime(5f);
            if (_uiCompositeGo == null || _camera == null)
                yield break;
            var viewport = _camera.WorldToViewportPoint(_uiCompositeGo.transform.position);
            Debug.Log($"[KuruPlayer] UI probe: quadVisible={(_uiCompositeRenderer != null && _uiCompositeRenderer.isVisible)} " +
                      $"quadEnabled={(_uiCompositeRenderer != null && _uiCompositeRenderer.enabled)} " +
                      $"camEnabled={(_uiRenderCamera != null && _uiRenderCamera.enabled)} " +
                      $"rtCreated={(_uiRenderTexture != null && _uiRenderTexture.IsCreated())} " +
                      $"quadPos={_uiCompositeGo.transform.position} quadScale={_uiCompositeGo.transform.lossyScale} " +
                      $"viewport={viewport} hidden={_hidden} layer={gameObject.layer} " +
                      $"rootPos={transform.position} camPos={_camera.transform.position}");
            try
            {
                var previous = RenderTexture.active;
                RenderTexture.active = _uiRenderTexture;
                var tex = new Texture2D(UiRenderWidth, UiRenderHeight, TextureFormat.RGBA32, false);
                tex.ReadPixels(new Rect(0, 0, UiRenderWidth, UiRenderHeight), 0, 0);
                tex.Apply();
                RenderTexture.active = previous;
                var path = System.IO.Path.Combine(Application.persistentDataPath, "ui_composite_dump.png");
                System.IO.File.WriteAllBytes(path, tex.EncodeToPNG());
                Destroy(tex);
                Debug.Log("[KuruPlayer] UI probe: dumped " + path);
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] UI probe dump failed: " + ex.Message);
            }
        }

        private void LateUpdate()
        {
            if (!_uiCompositorReady || _uiRenderCamera == null || _camera == null)
                return;

            SyncUiCompositeQuad();
            SyncUiOverlayCompositorAndCamera();
            var cam = _uiRenderCamera;
            SyncUiRenderCamera();

            // While the interface is fully hidden the RT would only be cleared
            // to transparent; skip the UI camera and the composite quad.
            var visible = !_hidden || (_group != null && _group.alpha > 0.001f);
            if (cam.enabled != visible)
                cam.enabled = visible;
            if (_uiCompositeRenderer != null && _uiCompositeRenderer.enabled != visible)
                _uiCompositeRenderer.enabled = visible;

            if (_freeUiGroup != null && _group != null)
            {
                if (!Mathf.Approximately(_freeUiGroup.alpha, _group.alpha))
                    _freeUiGroup.alpha = _group.alpha;
                if (_freeUiGroup.blocksRaycasts != _group.blocksRaycasts)
                    _freeUiGroup.blocksRaycasts = _group.blocksRaycasts;
                if (_freeUiGroup.interactable != _group.interactable)
                    _freeUiGroup.interactable = _group.interactable;
            }

            var overlayVisible = visible && IsUiOverlayContentActive();
            if (_uiOverlayRenderCamera != null && _uiOverlayRenderCamera.enabled != overlayVisible)
                _uiOverlayRenderCamera.enabled = overlayVisible;
            if (_uiOverlayRenderer != null && _uiOverlayRenderer.enabled != overlayVisible)
                _uiOverlayRenderer.enabled = overlayVisible;
        }

        private void CleanupUiCompositor()
        {
            _uiCompositorReady = false;
            if (_uiRenderCamera != null)
            {
                _uiRenderCamera.targetTexture = null;
                Destroy(_uiRenderCamera.gameObject);
                _uiRenderCamera = null;
            }
            if (_uiCompositeGo != null)
            {
                Destroy(_uiCompositeGo);
                _uiCompositeGo = null;
            }
            if (_uiCompositeRenderer != null)
                _uiCompositeRenderer = null;
            if (_uiCompositeMaterial != null)
            {
                Destroy(_uiCompositeMaterial);
                _uiCompositeMaterial = null;
            }
            if (_uiCompositeMesh != null)
            {
                Destroy(_uiCompositeMesh);
                _uiCompositeMesh = null;
            }
            if (_uiRenderTexture != null)
            {
                _uiRenderTexture.Release();
                Destroy(_uiRenderTexture);
                _uiRenderTexture = null;
            }
            if (_uiOverlayRenderCamera != null)
            {
                _uiOverlayRenderCamera.targetTexture = null;
                Destroy(_uiOverlayRenderCamera.gameObject);
                _uiOverlayRenderCamera = null;
            }
            if (_uiOverlayCompositeGo != null)
            {
                Destroy(_uiOverlayCompositeGo);
                _uiOverlayCompositeGo = null;
            }
            _uiOverlayRenderer = null;
            if (_uiOverlayMaterial != null)
            {
                Destroy(_uiOverlayMaterial);
                _uiOverlayMaterial = null;
            }
            if (_uiOverlayMesh != null)
            {
                Destroy(_uiOverlayMesh);
                _uiOverlayMesh = null;
            }
            if (_uiOverlayRenderTexture != null)
            {
                _uiOverlayRenderTexture.Release();
                Destroy(_uiOverlayRenderTexture);
                _uiOverlayRenderTexture = null;
            }
        }
    }
}
