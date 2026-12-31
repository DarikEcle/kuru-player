using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR;

namespace KuruPlayer
{
    /// <summary>
    /// Opaque, controller-driven "hands" for KuruPlayer: wool mittens or
    /// chitin pincers that sit on the Touch grip pose and point along the aim
    /// ray. No hand tracking is involved — input stays on the controllers.
    ///
    /// Rendering: the meshes are ordinary opaque geometry (Geometry queue,
    /// ZWrite On, ZTest LEqual). The video shaders never write depth and draw
    /// in Transparent/Background queues, so the hands cover the flat screen,
    /// the depth-warped picture, 180/360 VR video, the ambient dome and the
    /// passthrough background, while the world-space UI still depth-sorts
    /// against them. They stay visible when the UI is hidden (cinema mode).
    /// </summary>
    public sealed class HandVisuals : MonoBehaviour
    {
        private const float ClawOpenDegrees = 22f;
        private const float ClawCloseDegrees = 0f;

        private sealed class HandRig
        {
            public float Side;              // -1 = left, +1 = right
            public Transform Root;          // world pose: grip position + aim rotation
            public Transform Mitten;        // mitten mesh, squeezed by trigger/grip
            public Transform Claw;          // claw holder, braces on grip
            public Transform UpperJaw;
            public Transform LowerJaw;
            public float Visibility;        // 0..1 pop-in scale
            public float Squeeze;           // smoothed trigger/grip for mittens
            public float JawClose;          // smoothed 0 = open, 1 = snapped shut
            public float Grip;              // smoothed grip for claws
        }

        private Transform _rigRoot;
        private Transform _head;
        private HandRig _left;
        private HandRig _right;
        private HandVisualMode _mode = HandVisualMode.Off;

        public static HandVisuals Create(Transform parent, Transform rigRoot, Transform head)
        {
            var go = new GameObject("Hand Visuals");
            go.transform.SetParent(parent, false);
            var hands = go.AddComponent<HandVisuals>();
            hands._rigRoot = rigRoot;
            hands._head = head;
            hands.Build();
            return hands;
        }

        private void Build()
        {
            var mittenMaterial = CreateMaterial("HandMitten",
                new Color(0.48f, 0.80f, 1f, 1f), 2.4f, 0.55f, 26f);
            var clawMaterial = CreateMaterial("HandClaw",
                new Color(0.84f, 0.54f, 1f, 1f), 2.8f, 0.70f, 34f);

            _left = BuildHand(-1f, mittenMaterial, clawMaterial);
            _right = BuildHand(1f, mittenMaterial, clawMaterial);

            ApplyMode(AppState.HandVisual);
        }

        private HandRig BuildHand(float side, Material mittenMaterial, Material clawMaterial)
        {
            var rig = new HandRig
            {
                Side = side,
                Visibility = 0f,
                JawClose = 0.14f
            };

            var root = new GameObject(side < 0f ? "Hand Left" : "Hand Right");
            root.transform.SetParent(transform, false);
            rig.Root = root.transform;

            var mitten = new GameObject("Mitten");
            mitten.transform.SetParent(root.transform, false);
            AddMesh(mitten, BuildMittenMesh(side), mittenMaterial);
            rig.Mitten = mitten.transform;

            var claw = new GameObject("Claw");
            claw.transform.SetParent(root.transform, false);
            rig.Claw = claw.transform;

            var palm = new GameObject("Palm");
            palm.transform.SetParent(claw.transform, false);
            AddMesh(palm, BuildClawPalmMesh(side), clawMaterial);

            var upper = new GameObject("UpperJaw");
            upper.transform.SetParent(claw.transform, false);
            upper.transform.localPosition = new Vector3(0f, 0.014f, 0.040f);
            AddMesh(upper, BuildJawMesh(side, 1f), clawMaterial);
            rig.UpperJaw = upper.transform;

            var lower = new GameObject("LowerJaw");
            lower.transform.SetParent(claw.transform, false);
            lower.transform.localPosition = new Vector3(0f, -0.014f, 0.040f);
            AddMesh(lower, BuildJawMesh(side, -1f), clawMaterial);
            rig.LowerJaw = lower.transform;

            root.SetActive(false);
            return rig;
        }

        private static void AddMesh(GameObject go, Mesh mesh, Material material)
        {
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
        }

        private static Material CreateMaterial(string name, Color rimColor, float rimPower,
            float rimStrength, float gloss)
        {
            var shader = Shader.Find("KuruPlayer/HandSkin");
            if (shader == null)
            {
                // Never fall back to a transparent shader: the hands are opaque
                // by contract. A null material shows Unity's opaque error
                // shader, which makes a missing shader obvious immediately.
                Debug.LogError("[KuruPlayer] HandSkin shader missing");
                return null;
            }

            var material = new Material(shader) { name = name };
            material.SetColor("_RimColor", rimColor);
            material.SetFloat("_RimPower", rimPower);
            material.SetFloat("_RimStrength", rimStrength);
            material.SetFloat("_Gloss", gloss);
            return material;
        }

        private void ApplyMode(HandVisualMode mode)
        {
            _mode = mode;
            var mittens = mode == HandVisualMode.Mittens;
            var claws = mode == HandVisualMode.Claws;

            if (_left != null)
            {
                _left.Mitten.gameObject.SetActive(mittens);
                _left.Claw.gameObject.SetActive(claws);
            }

            if (_right != null)
            {
                _right.Mitten.gameObject.SetActive(mittens);
                _right.Claw.gameObject.SetActive(claws);
            }
        }

        private void LateUpdate()
        {
            var mode = AppState.HandVisual;
            if (mode != _mode)
                ApplyMode(mode);

            var dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            var head = _head != null ? _head.position : Vector3.zero;

            UpdateHand(_right, XRNode.RightHand, head, dt, mode);
            UpdateHand(_left, XRNode.LeftHand, head, dt, mode);
        }

        private void UpdateHand(HandRig rig, XRNode node, Vector3 head, float dt, HandVisualMode mode)
        {
            if (rig == null)
                return;

            var state = XrHandInput.Read(node, _rigRoot, head);
            var active = mode != HandVisualMode.Off && state.tracked;

            // Opaque geometry cannot fade alpha, so show/hide is a short
            // scale pop: quick enough not to lag the controller, soft enough
            // not to blink when tracking momentarily drops.
            rig.Visibility = Mathf.MoveTowards(rig.Visibility, active ? 1f : 0f,
                dt / (active ? 0.09f : 0.07f));

            var show = rig.Visibility > 0.001f;
            if (rig.Root.gameObject.activeSelf != show)
                rig.Root.gameObject.SetActive(show);

            if (!show)
                return;

            // Grip pose = centre of the controller handle (where the palm is);
            // aim pose = the pointing ray, used only for orientation so the
            // model points at whatever the beam points at.
            var forward = state.aimRotation * Vector3.forward;
            if (forward.sqrMagnitude < 0.0001f)
                forward = state.aim.sqrMagnitude > 0.0001f ? state.aim : Vector3.forward;
            forward.Normalize();

            var up = state.aimRotation * Vector3.up;
            if (up.sqrMagnitude < 0.0001f || Mathf.Abs(Vector3.Dot(forward, up.normalized)) > 0.98f)
                up = Vector3.up;

            rig.Root.SetPositionAndRotation(state.gripPosition,
                Quaternion.LookRotation(forward, up));

            var scale = Mathf.SmoothStep(0f, 1f, rig.Visibility);
            rig.Root.localScale = new Vector3(scale, scale, scale);

            var trigger = Mathf.Clamp01(state.triggerValue);
            var grip = Mathf.Clamp01(state.gripValue);

            if (mode == HandVisualMode.Mittens)
            {
                // Trigger or grip squeezes the fist: the mitten shortens along
                // the aim axis and bulges sideways a little.
                var targetSqueeze = Mathf.Max(trigger, grip * 0.85f);
                rig.Squeeze = Mathf.Lerp(rig.Squeeze, targetSqueeze, 1f - Mathf.Exp(-22f * dt));
                var squeeze = rig.Squeeze;
                rig.Mitten.localScale = new Vector3(
                    1f + 0.050f * squeeze,
                    1f + 0.040f * squeeze,
                    1f - 0.075f * squeeze);
            }
            else if (mode == HandVisualMode.Claws)
            {
                // Trigger snaps the pincer shut; grip braces the whole claw
                // back toward the wrist a few millimetres.
                var targetClose = 0.14f + 0.86f * trigger;
                rig.JawClose = Mathf.Lerp(rig.JawClose, targetClose, 1f - Mathf.Exp(-30f * dt));
                var angle = Mathf.Lerp(ClawOpenDegrees, ClawCloseDegrees, rig.JawClose);
                rig.UpperJaw.localRotation = Quaternion.Euler(-angle, 0f, 0f);
                rig.LowerJaw.localRotation = Quaternion.Euler(angle, 0f, 0f);

                rig.Grip = Mathf.Lerp(rig.Grip, grip, 1f - Mathf.Exp(-20f * dt));
                var brace = rig.Grip;
                rig.Claw.localScale = new Vector3(
                    1f + 0.03f * brace,
                    1f + 0.03f * brace,
                    1f - 0.035f * brace);
                rig.Claw.localRotation = Quaternion.Euler(-5f * brace, 0f, 0f);
            }
        }

        // ------------------------------------------------------------------
        // Procedural geometry. Everything is generated once at startup and
        // never changes afterwards; animation only moves transforms. Models
        // are authored for the right hand (+X = knuckles/outer side, -X =
        // thumb side, +Y = up, +Z = pointing direction) and mirrored for left.
        // ------------------------------------------------------------------

        private sealed class MeshBuilder
        {
            private readonly List<Vector3> _vertices = new List<Vector3>();
            private readonly List<Vector3> _normals = new List<Vector3>();
            private readonly List<Color> _colors = new List<Color>();
            private readonly List<int> _triangles = new List<int>();

            public void AddEllipsoid(Vector3 center, Vector3 radii, Quaternion rotation, Color color,
                int rings = 8, int segments = 14)
            {
                var start = _vertices.Count;

                for (var ring = 0; ring <= rings; ring++)
                {
                    var lat = (ring / (float)rings - 0.5f) * Mathf.PI;
                    var cosLat = Mathf.Cos(lat);
                    var sinLat = Mathf.Sin(lat);

                    for (var seg = 0; seg <= segments; seg++)
                    {
                        var lon = seg / (float)segments * Mathf.PI * 2f;
                        var unit = new Vector3(Mathf.Cos(lon) * cosLat, sinLat, Mathf.Sin(lon) * cosLat);
                        var offset = new Vector3(unit.x * radii.x, unit.y * radii.y, unit.z * radii.z);
                        var normal = new Vector3(unit.x / radii.x, unit.y / radii.y, unit.z / radii.z).normalized;

                        _vertices.Add(center + rotation * offset);
                        _normals.Add(rotation * normal);
                        _colors.Add(color);
                    }
                }

                var stride = segments + 1;
                for (var ring = 0; ring < rings; ring++)
                {
                    for (var seg = 0; seg < segments; seg++)
                    {
                        var a = start + ring * stride + seg;
                        var b = a + stride;
                        _triangles.Add(a);
                        _triangles.Add(b);
                        _triangles.Add(a + 1);
                        _triangles.Add(a + 1);
                        _triangles.Add(b);
                        _triangles.Add(b + 1);
                    }
                }
            }

            /// <summary>
            /// Tapered elliptical tube along a centreline, used for the curved
            /// talons. Radius is independent along the local side and up axes
            /// so talons can be blade-shaped (wider than tall).
            /// </summary>
            public void AddTube(IList<Vector3> centers, IList<float> widths, IList<float> heights,
                IList<Color> colors, int sides = 10)
            {
                var start = _vertices.Count;
                var count = centers.Count;

                for (var i = 0; i < count; i++)
                {
                    var previous = centers[Mathf.Max(0, i - 1)];
                    var next = centers[Mathf.Min(count - 1, i + 1)];
                    var tangent = next - previous;
                    if (tangent.sqrMagnitude < 1e-10f)
                        tangent = Vector3.forward;
                    tangent.Normalize();

                    var side = Vector3.Cross(tangent, Vector3.up);
                    if (side.sqrMagnitude < 0.0001f)
                        side = Vector3.Cross(tangent, Vector3.right);
                    side.Normalize();
                    var up = Vector3.Cross(side, tangent).normalized;

                    var width = Mathf.Max(widths[i], 0.0005f);
                    var height = Mathf.Max(heights[i], 0.0005f);
                    var color = colors[i];

                    for (var seg = 0; seg <= sides; seg++)
                    {
                        var angle = seg / (float)sides * Mathf.PI * 2f;
                        var cos = Mathf.Cos(angle);
                        var sin = Mathf.Sin(angle);

                        _vertices.Add(centers[i] + side * (cos * width) + up * (sin * height));
                        _normals.Add((side * (cos / width) + up * (sin / height)).normalized);
                        _colors.Add(color);
                    }
                }

                var stride = sides + 1;
                for (var i = 0; i < count - 1; i++)
                {
                    for (var seg = 0; seg < sides; seg++)
                    {
                        var a = start + i * stride + seg;
                        var b = a + stride;
                        _triangles.Add(a);
                        _triangles.Add(b);
                        _triangles.Add(a + 1);
                        _triangles.Add(a + 1);
                        _triangles.Add(b);
                        _triangles.Add(b + 1);
                    }
                }
            }

            public Mesh Build(string name, float side)
            {
                if (side < 0f)
                {
                    // Mirror across X for the left hand: positions and normals
                    // flip on X, and the winding has to flip with them.
                    for (var i = 0; i < _vertices.Count; i++)
                    {
                        var p = _vertices[i];
                        p.x = -p.x;
                        _vertices[i] = p;

                        var n = _normals[i];
                        n.x = -n.x;
                        _normals[i] = n;
                    }

                    for (var i = 0; i + 2 < _triangles.Count; i += 3)
                    {
                        var swap = _triangles[i + 1];
                        _triangles[i + 1] = _triangles[i + 2];
                        _triangles[i + 2] = swap;
                    }
                }

                var mesh = new Mesh { name = name };
                mesh.SetVertices(_vertices);
                mesh.SetNormals(_normals);
                mesh.SetColors(_colors);
                mesh.SetTriangles(_triangles, 0);
                mesh.RecalculateBounds();
                mesh.UploadMeshData(true);
                return mesh;
            }
        }

        private static Color Lit(float r, float g, float b)
        {
            var color = new Color(r, g, b, 1f);
            return QualitySettings.activeColorSpace == ColorSpace.Linear ? color.linear : color;
        }

        private static Mesh BuildMittenMesh(float side)
        {
            var b = new MeshBuilder();

            var woolDark = Lit(0.105f, 0.10f, 0.19f);     // cuff
            var woolBase = Lit(0.225f, 0.23f, 0.40f);     // back of the mitten
            var woolLight = Lit(0.31f, 0.33f, 0.55f);     // folded fingers / thumb
            var trim = Lit(0.32f, 0.76f, 0.95f);          // cyan cuff band

            // Wrist cuff with a bright band; it sits behind and below the grip
            // origin, where the handle leaves the palm.
            b.AddEllipsoid(new Vector3(0f, -0.026f, -0.060f),
                new Vector3(0.040f, 0.036f, 0.034f), Quaternion.identity, woolDark);
            b.AddEllipsoid(new Vector3(0f, -0.024f, -0.072f),
                new Vector3(0.043f, 0.039f, 0.011f), Quaternion.identity, trim);

            // Fist: back of the hand plus the rolled four-finger lobe.
            b.AddEllipsoid(new Vector3(0.003f, 0.001f, 0.006f),
                new Vector3(0.047f, 0.041f, 0.058f), Quaternion.identity, woolBase);
            b.AddEllipsoid(new Vector3(-0.002f, 0.003f, 0.046f),
                new Vector3(0.046f, 0.040f, 0.036f), Quaternion.identity, woolLight);

            // Thumb wraps around the inner (-X) side of the grip.
            b.AddEllipsoid(new Vector3(-0.040f, 0.011f, 0.026f),
                new Vector3(0.019f, 0.021f, 0.034f), Quaternion.Euler(0f, 18f, 0f), woolLight);

            return b.Build("HandMitten", side);
        }

        private static Mesh BuildClawPalmMesh(float side)
        {
            var b = new MeshBuilder();

            var shell = Lit(0.185f, 0.155f, 0.285f);
            var shellLight = Lit(0.27f, 0.23f, 0.41f);
            var gauntlet = Lit(0.095f, 0.08f, 0.155f);
            var band = Lit(0.74f, 0.36f, 0.88f);

            // Wrist gauntlet + bright band.
            b.AddEllipsoid(new Vector3(0f, -0.026f, -0.058f),
                new Vector3(0.040f, 0.036f, 0.034f), Quaternion.identity, gauntlet);
            b.AddEllipsoid(new Vector3(0f, -0.024f, -0.070f),
                new Vector3(0.043f, 0.039f, 0.011f), Quaternion.identity, band);

            // Carapace + the two knuckle mounts the jaws hinge on.
            b.AddEllipsoid(new Vector3(0f, 0f, 0.004f),
                new Vector3(0.045f, 0.038f, 0.050f), Quaternion.identity, shell);
            b.AddEllipsoid(new Vector3(0f, 0.012f, 0.034f),
                new Vector3(0.031f, 0.021f, 0.026f), Quaternion.identity, shellLight);
            b.AddEllipsoid(new Vector3(0f, -0.012f, 0.034f),
                new Vector3(0.031f, 0.021f, 0.026f), Quaternion.identity, shellLight);

            // Fixed thumb talon on the inner (-X) side, curving inward.
            var centers = new List<Vector3>();
            var widths = new List<float>();
            var heights = new List<float>();
            var colors = new List<Color>();
            var dark = Lit(0.20f, 0.17f, 0.30f);
            var bright = Lit(0.86f, 0.74f, 1f);
            const int steps = 8;
            for (var i = 0; i <= steps; i++)
            {
                var t = i / (float)steps;
                centers.Add(new Vector3(-0.039f + 0.020f * t * t, 0.010f + 0.003f * t, 0.012f + 0.052f * t));
                var w = 0.0105f * Mathf.Pow(1f - t, 0.85f) + 0.0008f;
                widths.Add(w);
                heights.Add(w * 0.8f);
                colors.Add(Mix(dark, bright, t * t));
            }
            b.AddTube(centers, widths, heights, colors, 8);

            return b.Build("HandClawPalm", side);
        }

        private static Mesh BuildJawMesh(float side, float upSign)
        {
            var b = new MeshBuilder();

            var baseColor = Lit(0.16f, 0.13f, 0.25f);
            var midColor = Lit(0.43f, 0.29f, 0.68f);
            var tipColor = Lit(0.93f, 0.86f, 1f);

            var centers = new List<Vector3>();
            var widths = new List<float>();
            var heights = new List<float>();
            var colors = new List<Color>();
            const int steps = 14;
            for (var i = 0; i <= steps; i++)
            {
                var t = i / (float)steps;

                // Hooked arc: leaves the hinge along +Z and curls toward the
                // opposing jaw near the tip. Both jaws at 0 degrees meet at
                // y = 0 (closed pincer); opening rotates them apart.
                centers.Add(new Vector3(0f, -0.0155f * Mathf.Pow(t, 2.1f) * upSign, 0.100f * t));

                var w = 0.0145f * Mathf.Pow(1f - t, 0.85f) + 0.0008f;
                widths.Add(w);
                heights.Add(w * 0.78f);

                colors.Add(t < 0.55f
                    ? Mix(baseColor, midColor, t / 0.55f)
                    : Mix(midColor, tipColor, (t - 0.55f) / 0.45f));
            }

            b.AddTube(centers, widths, heights, colors, 10);
            return b.Build(upSign > 0f ? "HandClawJawUpper" : "HandClawJawLower", side);
        }

        private static Color Mix(Color a, Color b, float t)
        {
            return Color.Lerp(a, b, Mathf.Clamp01(t));
        }
    }
}
