using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace KuruPlayer
{
    /// <summary>
    /// Draws a 180/360 equirectangular video around the viewer, optionally in
    /// side-by-side or over/under stereo. The sphere follows the head position
    /// but not its rotation: looking around is what reveals the rest of the
    /// clip. "Recenter" yaws the sphere so its centre is in front of the user.
    /// </summary>
    public sealed class VrVideoSphere : MonoBehaviour
    {
        private const float Radius = 20f;

        private Camera _camera;
        private MeshRenderer _renderer;
        private MeshFilter _filter;
        private Material _material;
        private Mesh _mesh;
        private MeshCollider _collider;
        private bool _pickColliderActive;
        private bool _suppressed;
        private Texture _video;
        private VrVideoMode _mode = VrVideoMode.Off;
        private VrVideoMode _builtMode = (VrVideoMode)(-1);
        private bool _fisheye;

        // Focal-length style zoom: 1 = the clip's native projection, 2 = twice
        // as close. Implemented in the shader by shrinking the sampled UV
        // window, so it costs nothing on the GPU and never stretches pixels.
        private float _zoom = 1f;

        // Renderer-side view distance expressed as a FOV/UV pull-back scale:
        // 0 = native, positive pulls the picture back from the viewer, negative
        // pushes it forward. Kept separate from focal zoom so the grip stick
        // can control each axis independently.
        private float _viewDistance;

        public void Initialize(Camera camera)
        {
            _camera = camera;
            transform.SetParent(camera != null ? camera.transform.parent : null, false);
            transform.localPosition = Vector3.zero;
            transform.localRotation = Quaternion.identity;

            _filter = gameObject.AddComponent<MeshFilter>();
            _renderer = gameObject.AddComponent<MeshRenderer>();
            _renderer.shadowCastingMode = ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _renderer.lightProbeUsage = LightProbeUsage.Off;
            _renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;

            _material = new Material(Shader.Find("KuruPlayer/VrVideo")) { name = "VrVideoSphere" };
            _renderer.sharedMaterial = _material;
            _renderer.enabled = false;

            // Physics picker for the eyedropper. Kept disabled unless the
            // eyedropper is armed so the sphere never participates in other
            // physics queries.
            _collider = gameObject.AddComponent<MeshCollider>();
            _collider.convex = false;
            _collider.enabled = false;
        }

        public void SetVideo(Texture texture)
        {
            _video = texture;

            if (_material != null)
                _material.SetTexture("_MainTex", texture);

            AutoConvergence.SetSource(texture);
        }

        /// <summary>
        /// Source per-eye frames are equidistant 180 fisheye instead of
        /// equirectangular; remap into the sphere. Applies to the current
        /// stereo layout (mono / SBS / over-under).
        /// </summary>
        public void SetFisheye(bool fisheye)
        {
            _fisheye = fisheye;

            if (_material != null)
                _material.SetFloat("_SourceFisheye", _fisheye ? 1f : 0f);
        }

        /// <summary>
        /// Temporarily hides the video sphere without changing its mode, so
        /// the audio visualizer can take over the 180/360 view while playback
        /// (and the stick orbit/recenter state) keeps running underneath.
        /// </summary>
        public bool Suppressed
        {
            get { return _suppressed; }
            set
            {
                _suppressed = value;
                if (_renderer != null)
                    _renderer.enabled = !_suppressed && _mode != VrVideoMode.Off && _video != null;
            }
        }

        public void SetMode(VrVideoMode mode)
        {
            _mode = mode;

            if (_mode != _builtMode)
                Rebuild();

            var visible = mode != VrVideoMode.Off && _video != null && !_suppressed;

            if (_renderer != null)
                _renderer.enabled = visible;

            if (_collider != null)
                _collider.enabled = _pickColliderActive && _mode != VrVideoMode.Off && _mesh != null && !_suppressed;

            if (_material != null)
            {
                _material.SetFloat("_StereoLayout",
                    VrVideoNames.IsSbs(mode) ? 1f : VrVideoNames.IsOverUnder(mode) ? 2f : 0f);
                _material.SetFloat("_Is180", VrVideoNames.Is360(mode) ? 0f : 1f);
                AutoConvergence.SetLayout(
                    VrVideoNames.IsSbs(mode) ? AutoConvergence.LayoutSbs
                    : VrVideoNames.IsOverUnder(mode) ? AutoConvergence.LayoutOverUnder
                    : AutoConvergence.LayoutNone);
                _material.SetFloat("_SourceFisheye", _fisheye ? 1f : 0f);
                _material.SetFloat("_VideoTransparency", AppState.VideoTransparency ? 1f : 0f);
                _material.SetFloat("_TransparencyKeyMode", AppState.VideoTransparencyKeyMode);
                _material.SetFloat("_PackedChannel", AppState.PackedChannel);
                _material.SetFloat("_PackedInvert", AppState.PackedInvert ? 1f : 0f);
                // Raw sRGB values: the shader compares the sampled pixel after
                // SourceToSRGB, so SetColor's linear conversion would shift the key.
                var keyColor = AppState.TransparencyKeyColor;
                _material.SetVector("_TransparencyKeyColor", new Vector4(keyColor.r, keyColor.g, keyColor.b, 1f));
                _material.SetVector("_KeyHSV", AppState.VideoTransparencyKeyHSV);
                _material.SetFloat("_TransparencyKeyTolerance", AppState.VideoTransparencyKeyTolerance);
                _material.SetFloat("_EdgeSoftness", AppState.ChromaKeyEdgeSoftness);
                _material.SetFloat("_AreaPriority", AppState.ChromaKeyAreaPriority);
                _material.renderQueue = AppState.VideoTransparency
                    ? (int)RenderQueue.Transparent
                    : (int)RenderQueue.Background;
            }
        }

        /// <summary>
        /// Controller dragging on the sphere: yaw left/right and pitch
        /// up/down. Roll is never applied, and pitch stops short of the
        /// poles so the picture cannot be turned inside out.
        /// </summary>
        public void Orbit(float dyaw, float dpitch)
        {
            var euler = transform.localRotation.eulerAngles;

            // Unity stores angles 0..360; recover a signed pitch. The sign is
            // inverted on purpose: dragging the controller up must move the
            // picture up, exactly like dragging the flat frame. With +dpitch
            // the sphere turned the other way and vertical control felt
            // inverted.
            var pitch = euler.x > 180f ? euler.x - 360f : euler.x;
            var newPitch = Mathf.Clamp(pitch - dpitch, -75f, 75f);

            transform.localRotation = Quaternion.Euler(newPitch, euler.y + dyaw, 0f);
        }

        /// <summary>
        /// Puts the centre of the sphere in front of the viewer, restores
        /// horizontal pitch + roll, and resets focal zoom back to native
        /// (stick click = full recenter, not just re-face).
        /// </summary>
        public void Recenter()
        {
            _zoom = 1f;
            _viewDistance = 0f;

            if (_material != null)
                _material.SetFloat("_ViewDistance", _viewDistance);

            if (_camera == null)
                return;

            var head = _camera.transform;
            var flatForward = head.forward;
            flatForward.y = 0f;

            if (flatForward.sqrMagnitude < 0.0001f)
                flatForward = head.up;

            transform.rotation = Quaternion.LookRotation(flatForward.normalized, Vector3.up);
        }

        /// <summary>
        /// Comfort snap: turns the clip by a fixed angle instead of gliding.
        /// A positive angle turns the view to the right (the sphere itself
        /// rotates the other way), matching the direction the stick is pushed.
        /// </summary>
        public void SnapYaw(float degrees)
        {
            var euler = transform.localRotation.eulerAngles;
            var pitch = euler.x > 180f ? euler.x - 360f : euler.x;

            // Roll is deliberately dropped: Euler(..., ..., 0).
            transform.localRotation = Quaternion.Euler(pitch, euler.y - degrees, 0f);
        }

        /// <summary>
        /// Focal-length zoom. Native projection is the widest setting, so the
        /// range only moves closer; that keeps the sampled window inside the
        /// eye rectangle of a stereo clip.
        /// </summary>
        public void ZoomBy(float delta)
        {
            _zoom = Mathf.Clamp(_zoom + delta, 1f, 3f);
        }

        /// <summary>
        /// Pulls the projected video back from the viewer (positive) or
        /// pushes it forward (negative) by widening/narrowing the sampled
        /// view FOV. Separate from <see cref="ZoomBy"/> focal zoom.
        /// </summary>
        public void DistanceBy(float delta)
        {
            _viewDistance = Mathf.Clamp(_viewDistance + delta, -0.5f, 1f);
        }

        /// <summary>
        /// Looks up or down without touching yaw or roll. Positive means look
        /// up, so the same stick direction reads the same in every mode.
        /// </summary>
        public void PitchBy(float degrees)
        {
            var euler = transform.localRotation.eulerAngles;
            var pitch = euler.x > 180f ? euler.x - 360f : euler.x;

            transform.localRotation = Quaternion.Euler(
                Mathf.Clamp(pitch + degrees, -75f, 75f), euler.y, 0f);
        }

        public float ZoomLevel => _zoom;
        public float ViewDistance => _viewDistance;

        private void LateUpdate()
        {
            if (_mode == VrVideoMode.Off)
                return;

            AutoConvergence.Tick();

            if (_renderer != null)
                _renderer.enabled = _video != null && !_suppressed;

            if (_camera != null)
                transform.position = _camera.transform.position;

            if (_material != null)
            {
                _material.SetFloat("_Sharpness", AppState.SharpnessStrength);
                _material.SetFloat("_Saturation", AppState.Saturation);
                _material.SetFloat("_Contrast", AppState.Contrast);
                _material.SetFloat("_Gamma", AppState.Gamma);
                _material.SetFloat("_Deband", AppState.Deband * 0.008f);
                _material.SetFloat("_ColorIsolationHue", AppState.ColorIsolationHue);
                _material.SetFloat("_ColorIsolationMix", AppState.ColorIsolationMix);
                _material.SetFloat("_ColorIsolationWidth", AppState.ColorIsolationWidth);
                _material.SetFloat("_GlobalHue", AppState.GlobalHue);
                VideoScreenController.ApplyTritoneUniforms(_material, AppState.TritoneMode);

                // Focal zoom shrinks the sampled UV window; the mesh and the
                // stereo split stay untouched, so 180/360 clips keep their
                // projection instead of being stretched.
                _material.SetFloat("_UvScale", 1f / Mathf.Max(0.1f, _zoom));
                _material.SetFloat("_ViewDistance", _viewDistance);

                // IPD works on VR video as a small per-eye horizontal shift.
                // 64 mm is neutral; the effect is deliberately gentle because
                // on a 20 m sphere a large shift would tear the stereo pair.
                _material.SetFloat("_IpdShift", (AppState.Ipd - 64f) * 0.00025f);

                var headFwd = _camera != null ? _camera.transform.forward : Vector3.forward;
                var headUp = _camera != null ? _camera.transform.up : Vector3.up;
                _material.SetVector("_HeadFwd", new Vector4(headFwd.x, headFwd.y, headFwd.z, 0f));
                _material.SetVector("_HeadUp", new Vector4(headUp.x, headUp.y, headUp.z, 0f));
                VideoScreenController.ComputeNightFlashlight(_camera,
                    _camera != null ? _camera.transform.parent : null,
                    out var flashSource, out var flashDirection);
                _material.SetVector("_NightSourceWorld",
                    new Vector4(flashSource.x, flashSource.y, flashSource.z, 0f));
                _material.SetVector("_NightSourceDir",
                    new Vector4(flashDirection.x, flashDirection.y, flashDirection.z, 0f));
                _material.SetFloat("_NightUseDepth", 0f);
                _material.SetFloat("_NightOn", AppState.NightFilterEnabled ? 1f : 0f);
                _material.SetFloat("_NightFlashlight", AppState.NightFlashlightEnabled ? 1f : 0f);
                _material.SetFloat("_NightDarken", AppState.NightDarken);
                _material.SetFloat("_NightTint", AppState.NightTint);
                _material.SetFloat("_NightBrightness", AppState.NightBrightness);
                _material.SetFloat("_NightBeam", AppState.NightBeam);
                _material.SetFloat("_NightFlashHeight", AppState.NightFlashHeight);
                _material.SetFloat("_NightStyle", AppState.NightStyle);
                _material.SetFloat("_NightMix", AppState.NightMix);
                _material.SetFloat("_NeonGlow", AppState.NightGlow);
            _material.SetFloat("_FlipHorizontal", AppState.FlipHorizontal ? 1f : 0f);
            _material.SetFloat("_FlipVertical", AppState.FlipVertical ? 1f : 0f);
            _material.SetFloat("_Rotate90CW", AppState.Rotate90Cw);
            _material.SetFloat("_AutoConvergenceShift",
                AppState.AutoConvergence ? AutoConvergence.CurrentShift : 0f);
                _material.SetFloat("_NightNeonFillHue", AppState.NightNeonFillHue);
                _material.SetFloat("_NightNeonLineHue", AppState.NightNeonLineHue);
                _material.SetFloat("_NightIrHue", AppState.NightIrHue);
                _material.SetFloat("_NightIrContrast", AppState.NightIrContrast);
            }
        }

        /// <summary>
        /// Toggles the MeshCollider used by the transparency eyedropper.
        /// Enabled only while the eyedropper is armed; the picker also
        /// enables it briefly for its own raycast if needed.
        /// </summary>
        public void SetPickCollider(bool active)
        {
            _pickColliderActive = active;

            if (_collider != null)
                _collider.enabled = active && _mode != VrVideoMode.Off && _mesh != null;
        }

        /// <summary>
        /// Eyedropper in VR mode: raycast the controller aim ray against the
        /// active sphere/hemisphere MeshCollider, map the hit UV through the
        /// same stereo layout / zoom / orientation path as VrVideo.shader,
        /// then average a 5x5 source-texture patch around it.
        /// </summary>
        public bool TryPickColorAtRay(Ray worldRay, int eyeIndex, out Color color)
        {
            color = Color.white;

            if (_mode == VrVideoMode.Off || _video == null || _mesh == null)
                return false;

            if (_collider == null)
            {
                _collider = gameObject.AddComponent<MeshCollider>();
                _collider.convex = false;
            }

            if (_collider.sharedMesh != _mesh)
                _collider.sharedMesh = _mesh;

            var wasEnabled = _collider.enabled;
            if (!wasEnabled)
                _collider.enabled = true;

            RaycastHit hit = default;
            var found = false;
            var previousBackfaces = Physics.queriesHitBackfaces;

            try
            {
                // The equirect mesh is viewed from inside, so its outward
                // winding presents back faces to the controller ray. Physics
                // queries ignore those by default; allow them just for this
                // synchronous pick (and restore the global flag immediately).
                Physics.queriesHitBackfaces = true;
                Physics.SyncTransforms();
                found = _collider.Raycast(worldRay, out hit, Radius * 2f + 1f);
            }
            finally
            {
                Physics.queriesHitBackfaces = previousBackfaces;
                if (!wasEnabled)
                    _collider.enabled = _pickColliderActive && _mode != VrVideoMode.Off && _mesh != null;
            }

            if (!found)
                return false;

            if (!TryMapHitUvToSource(hit, eyeIndex, out var sourceUv))
                return false;

            var sampled = VideoColorSampler.TrySampleAverage(_video, sourceUv, out color);
            if (sampled)
            {
                Debug.Log($"[Eyedropper] VR {_mode} eye={Mathf.Clamp(eyeIndex, 0, 1)} " +
                          $"hitUV: ({hit.textureCoord.x:F3}, {hit.textureCoord.y:F3}) " +
                          $"UV: ({sourceUv.x:F3}, {sourceUv.y:F3}) -> " +
                          $"Picked RGB: ({color.r:F2}, {color.g:F2}, {color.b:F2})");
            }
            return sampled;
        }

        private bool TryMapHitUvToSource(RaycastHit hit, int eyeIndex, out Vector2 sourceUv)
        {
            sourceUv = hit.textureCoord;

            var eye = Mathf.Clamp(eyeIndex, 0, 1);
            var eyeMin = new Vector2(0.001f, 0.001f);
            var eyeMax = new Vector2(0.999f, 0.999f);
            var overUnder = VrVideoNames.IsOverUnder(_mode);
            var sideBySide = VrVideoNames.IsSbs(_mode);

            if (overUnder)
            {
                eyeMin = new Vector2(0.001f, (1f - eye) * 0.5f + 0.001f);
                eyeMax = new Vector2(0.999f, (1f - eye) * 0.5f + 0.499f);
            }
            else if (sideBySide)
            {
                eyeMin = new Vector2(eye * 0.5f + 0.001f, 0.001f);
                eyeMax = new Vector2(eye * 0.5f + 0.499f, 0.999f);
            }

            var eyeSign = eye > 0 ? -1f : 1f;

            // Read uniforms set for the renderer (same values the shader uses),
            // falling back to the controller state when the material is absent.
            var uvScale = _material != null ? _material.GetFloat("_UvScale") : 1f / Mathf.Max(0.1f, _zoom);
            var viewDistance = _material != null ? _material.GetFloat("_ViewDistance") : _viewDistance;
            var ipdShift = _material != null
                ? _material.GetFloat("_IpdShift")
                : (AppState.Ipd - 64f) * 0.00025f;
            var autoShift = _material != null
                ? _material.GetFloat("_AutoConvergenceShift")
                : (AppState.AutoConvergence ? AutoConvergence.CurrentShift : 0f);
            var sourceFisheye = _material != null
                ? _material.GetFloat("_SourceFisheye")
                : (_fisheye ? 1f : 0f);
            var flipH = _material != null
                ? _material.GetFloat("_FlipHorizontal") > 0.5f
                : AppState.FlipHorizontal;
            var flipV = _material != null
                ? _material.GetFloat("_FlipVertical") > 0.5f
                : AppState.FlipVertical;
            var rotate90 = _material != null ? _material.GetFloat("_Rotate90CW") : AppState.Rotate90Cw;
            var neonGlow = _material != null ? _material.GetFloat("_NeonGlow") : AppState.NightGlow;

            Vector2 uv;

            if (sourceFisheye > 0.5f)
            {
                // Same equidistant fisheye remap as FisheyeSourceUv in the shader.
                var localDir = transform.InverseTransformPoint(hit.point).normalized;
                const float thetaMax = 1.5707963f;
                var theta = Mathf.Acos(Mathf.Clamp(localDir.z, -1f, 1f));
                if (theta > thetaMax)
                    return false;

                var r = theta / thetaMax;
                var phi = Mathf.Atan2(localDir.y, localDir.x);
                var localUv = new Vector2(
                    0.5f + 0.5f * r * Mathf.Cos(phi),
                    0.5f + 0.5f * r * Mathf.Sin(phi));

                var viewScale = uvScale;
                if (Mathf.Abs(viewDistance) > 0.0001f)
                    viewScale *= 1f + viewDistance * 0.65f;

                localUv = new Vector2(0.5f, 0.5f) +
                          new Vector2(localUv.x - 0.5f, localUv.y - 0.5f) * viewScale;

                if (localUv.x < 0f || localUv.x > 1f || localUv.y < 0f || localUv.y > 1f)
                    return false;

                localUv.x = Mathf.Clamp01(localUv.x + eyeSign * ipdShift);
                localUv.y = Mathf.Clamp01(localUv.y);

                uv = new Vector2(
                    eyeMin.x + localUv.x * (eyeMax.x - eyeMin.x),
                    eyeMin.y + localUv.y * (eyeMax.y - eyeMin.y));
                uv.x = Mathf.Clamp(uv.x, eyeMin.x, eyeMax.x);
                uv.y = Mathf.Clamp(uv.y, eyeMin.y, eyeMax.y);
            }
            else
            {
                // Equirectangular: split SBS / over-under into this eye's half
                // (the shader does this per eye; VrVideo material has no
                // MainTex_ST tiling/offset, the split is uniform-driven).
                uv = hit.textureCoord;

                if (overUnder)
                    uv.y = uv.y * 0.5f + (1f - eye) * 0.5f;
                else if (sideBySide)
                    uv.x = uv.x * 0.5f + eye * 0.5f;

                var center = (eyeMin + eyeMax) * 0.5f;
                var viewScale = uvScale;
                if (Mathf.Abs(viewDistance) > 0.0001f)
                    viewScale *= 1f + viewDistance * 0.65f;

                var offset = uv - center;
                uv = new Vector2(center.x + offset.x * viewScale, center.y + offset.y * viewScale);

                if (Mathf.Abs(viewDistance) > 0.0001f &&
                    (uv.x < eyeMin.x || uv.x > eyeMax.x || uv.y < eyeMin.y || uv.y > eyeMax.y))
                    return false;   // shader drops this pixel outside the eye window

                uv.x = Mathf.Clamp(uv.x, eyeMin.x, eyeMax.x);
                uv.y = Mathf.Clamp(uv.y, eyeMin.y, eyeMax.y);
                uv.x = Mathf.Clamp(uv.x + eyeSign * ipdShift, eyeMin.x, eyeMax.x);
            }

            // Orientation + Kaleidoscope inside the eye rectangle (shader order).
            var eyeSize = new Vector2(
                Mathf.Max(0.001f, eyeMax.x - eyeMin.x),
                Mathf.Max(0.001f, eyeMax.y - eyeMin.y));
            var local = new Vector2(
                (uv.x - eyeMin.x) / eyeSize.x,
                (uv.y - eyeMin.y) / eyeSize.y);
            local = VideoUvMapping.Orient(local, flipH, flipV, rotate90);
            local = VideoUvMapping.Kaleidoscope(local, neonGlow);
            uv = new Vector2(
                eyeMin.x + local.x * eyeSize.x,
                eyeMin.y + local.y * eyeSize.y);
            uv.x = Mathf.Clamp(uv.x, eyeMin.x, eyeMax.x);
            uv.y = Mathf.Clamp(uv.y, eyeMin.y, eyeMax.y);

            if (Mathf.Abs(autoShift) > 0.000001f)
                uv.x = Mathf.Clamp(uv.x + autoShift * eyeSign, eyeMin.x, eyeMax.x);

            sourceUv = uv;
            return true;
        }

        private void Rebuild()
        {
            _builtMode = _mode;

            if (_mesh != null)
            {
                if (_collider != null)
                    _collider.sharedMesh = null;
                Destroy(_mesh);
            }

            var sphere360 = VrVideoNames.Is360(_mode);
            var yawLimit = sphere360 ? 180f : 90f;

            _filter.sharedMesh = _mesh = BuildMesh(Radius, yawLimit, 96, 48);

            if (_collider != null)
            {
                _collider.sharedMesh = _mesh;
                _collider.enabled = _pickColliderActive && _mode != VrVideoMode.Off;
            }
        }

        /// <summary>
        /// Equirectangular sphere patch. UV runs 0..1 across the horizontal
        /// field and 0..1 from the bottom pole to the top; a 180 clip is the
        /// front half only, so its sides remain black instead of repeating.
        /// </summary>
        private static Mesh BuildMesh(float radius, float yawLimit, int yawSegments, int latSegments)
        {
            var vertices = new Vector3[(yawSegments + 1) * (latSegments + 1)];
            var uvs = new Vector2[vertices.Length];
            var triangles = new int[yawSegments * latSegments * 6];

            var index = 0;

            for (var y = 0; y <= latSegments; y++)
            {
                var lat = Mathf.Lerp(-90f, 90f, (float)y / latSegments);
                var v = (float)y / latSegments;

                for (var x = 0; x <= yawSegments; x++)
                {
                    var yaw = Mathf.Lerp(-yawLimit, yawLimit, (float)x / yawSegments);
                    var direction = Quaternion.Euler(-lat, yaw, 0f) * Vector3.forward;

                    vertices[index] = direction * radius;
                    uvs[index] = new Vector2((float)x / yawSegments, v);
                    index++;
                }
            }

            var t = 0;

            for (var y = 0; y < latSegments; y++)
            {
                for (var x = 0; x < yawSegments; x++)
                {
                    var a = y * (yawSegments + 1) + x;
                    var b = a + 1;
                    var c = a + (yawSegments + 1);
                    var d = c + 1;

                    // Seen from inside the sphere, so the winding is reversed
                    // relative to a normal outside-facing sphere.
                    triangles[t++] = a;
                    triangles[t++] = b;
                    triangles[t++] = c;

                    triangles[t++] = b;
                    triangles[t++] = d;
                    triangles[t++] = c;
                }
            }

            var mesh = new Mesh { name = "VrVideoSphere" };
            mesh.vertices = vertices;
            mesh.uv = uvs;
            mesh.triangles = triangles;
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * (radius * 2.1f));
            return mesh;
        }

        private void OnDestroy()
        {
            if (_material != null)
                Destroy(_material);
            if (_mesh != null)
                Destroy(_mesh);
        }
    }
}
