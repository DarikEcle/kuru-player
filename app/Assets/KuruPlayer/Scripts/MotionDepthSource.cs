using System;
using System.Diagnostics;
using UnityEngine;

namespace KuruPlayer
{
    /// <summary>
    /// Lightweight "Depth from Motion" source. It compares the current video
    /// frame with the previous one on the GPU and turns the local frame
    /// difference into a crude near/far cue: during camera motion near objects
    /// slide further than the background. No neural model, no CPU pixel loop.
    ///
    /// This is deliberately approximate - it is an alternative to the neural
    /// converter, not a replacement for it - so the map is heavily smoothed
    /// and the temporal blend is high.
    /// </summary>
    public sealed class MotionDepthSource : IDepthSource, IDisposable
    {
        private const int MotionWidth = 160;
        private const int MotionHeight = 90;

        private Material _material;
        private RenderTexture _current;
        private RenderTexture _previous;
        private RenderTexture _newDepth;
        private RenderTexture _smooth;

        private bool _hasPrevious;
        private float _milliseconds;
        private int _version;
        private Texture _lastVideo;
        private long _lastFrameToken = long.MinValue;

        public string DisplayName => "Motion (lite)";
        public Vector2 UvScale => Vector2.one;
        public Vector2 UvOffset => Vector2.zero;
        public float AverageMilliseconds => _milliseconds;
        public int Version => _version;
        public bool IsStalled => false;

        public void Initialize()
        {
            var shader = Shader.Find("KuruPlayer/MotionDepth");

            if (shader == null)
                return;

            _material = new Material(shader)
            {
                name = "MotionDepth",
                hideFlags = HideFlags.HideAndDontSave
            };
        }

        public void SetSourceAspect(float aspect)
        {
            // The motion probe is always a fixed 16:9 grid; the depth texture
            // is stretched back over the video, so the aspect cancels out.
        }

        public void UpdateDepth(Texture video, RenderTexture depth, float deltaTime, long frameToken)
        {
            if (video == null || depth == null || depth.width < 2 || depth.height < 2)
                return;

            if (!ReferenceEquals(video, _lastVideo))
            {
                _lastVideo = video;
                _lastFrameToken = long.MinValue;
                _hasPrevious = false;
            }

            // Paused / duplicate frame: four full-screen blits change nothing.
            if (frameToken >= 0 && frameToken == _lastFrameToken)
                return;

            if (_material == null)
                Initialize();

            if (_material == null)
                return;

            EnsureTextures(depth);

            _lastFrameToken = frameToken;
            var watch = Stopwatch.StartNew();

            Graphics.Blit(video, _current);

            _material.SetTexture("_PrevTex", _previous);
            _material.SetTexture("_PrevDepth", _smooth);
            _material.SetFloat("_HasPrev", _hasPrevious ? 1f : 0f);
            _material.SetFloat("_Blend", 0.35f);
            _material.SetFloat("_MotionGain", 7f);

            Graphics.Blit(_current, _newDepth, _material);
            Graphics.Blit(_newDepth, depth);
            Graphics.Blit(_newDepth, _smooth);

            // Keep this frame for the next difference. Copy after the shader
            // has read it, never before.
            Graphics.Blit(_current, _previous);
            _hasPrevious = true;

            watch.Stop();
            var measured = (float)watch.Elapsed.TotalMilliseconds;
            _milliseconds = _milliseconds <= 0f
                ? measured
                : Mathf.Lerp(_milliseconds, measured, 0.1f);
            _version++;
        }

        public void TickDisplay(float deltaTime, RenderTexture depth)
        {
        }

        public void AdvanceBlend(float deltaTime)
        {
        }

        public void Recover()
        {
            _hasPrevious = false;
            _lastFrameToken = long.MinValue;
        }

        private void EnsureTextures(RenderTexture depth)
        {
            if (_current == null)
            {
                _current = NewTarget(MotionWidth, MotionHeight, "MotionCurrent");
                _previous = NewTarget(MotionWidth, MotionHeight, "MotionPrevious");
            }

            if (_newDepth == null ||
                _newDepth.width != depth.width ||
                _newDepth.height != depth.height)
            {
                Release(ref _newDepth);
                Release(ref _smooth);

                _newDepth = NewTarget(depth.width, depth.height, "MotionDepthNew");
                _smooth = NewTarget(depth.width, depth.height, "MotionDepthSmooth");

                // The first frame has no history; neutral grey is the same
                // value the pipeline uses before a map arrives.
                var previousActive = RenderTexture.active;
                RenderTexture.active = _smooth;
                GL.Clear(true, false, new Color(0.5f, 0.5f, 0.5f, 1f));
                RenderTexture.active = previousActive;
                _hasPrevious = false;
            }
        }

        private static RenderTexture NewTarget(int width, int height, string name)
        {
            var target = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32)
            {
                name = name,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false,
                autoGenerateMips = false
            };

            target.Create();
            return target;
        }

        private static void Release(ref RenderTexture texture)
        {
            if (texture == null)
                return;

            texture.Release();
            UnityEngine.Object.Destroy(texture);
            texture = null;
        }

        public void Dispose()
        {
            Release(ref _current);
            Release(ref _previous);
            Release(ref _newDepth);
            Release(ref _smooth);

            if (_material != null)
            {
                UnityEngine.Object.Destroy(_material);
                _material = null;
            }
        }
    }
}
