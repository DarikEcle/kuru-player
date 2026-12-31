using System;
using UnityEngine;

namespace KuruPlayer
{
    /// <summary>
    /// Shared UV helpers for the eyedropper: mirror the orientation,
    /// Kaleidoscope and crop mapping used by both video shaders so a raycast
    /// hit on a mesh samples the source pixel that is actually on screen.
    /// </summary>
    internal static class VideoUvMapping
    {
        public static Vector2 Orient(Vector2 uv, bool flipH, bool flipV, float rotate90)
        {
            var p = uv;
            var rot = ((int)rotate90) % 4;
            if (rot < 0) rot += 4;

            if (rot == 1)      p = new Vector2(1f - uv.y, uv.x);
            else if (rot == 2) p = new Vector2(1f - uv.x, 1f - uv.y);
            else if (rot == 3) p = new Vector2(uv.y, 1f - uv.x);

            if (flipH) p.x = 1f - p.x;
            if (flipV) p.y = 1f - p.y;
            return p;
        }

        public static Vector2 Kaleidoscope(Vector2 uv, float amount)
        {
            var k = Mathf.Clamp01(amount);
            if (k <= 0.0001f) return uv;

            var p = new Vector2(uv.x - 0.5f, uv.y - 0.5f);
            var r = p.magnitude;
            var a = Mathf.Atan2(p.y, p.x);
            var segments = Mathf.Lerp(2f, 16f, k);
            var sector = 6.28318530718f / segments;
            var foldedA = Mathf.Abs(Frac(a / sector + 0.5f) - 0.5f) * sector;
            var folded = new Vector2(
                0.5f + r * Mathf.Cos(foldedA),
                0.5f + r * Mathf.Sin(foldedA));
            return new Vector2(Mathf.Clamp01(folded.x), Mathf.Clamp01(folded.y));
        }

        private static float Frac(float value) => value - Mathf.Floor(value);
    }

    /// <summary>
    /// Eyedropper pixel capture. Reads a 5x5 arithmetic-mean patch around a
    /// source UV. ExoPlayer/VideoPlayer frames arrive as an sRGB RenderTexture
    /// (already blitted from the Android external OES texture by the native
    /// bridge), which is read directly. Texture2D sources are read directly
    /// when readable; any other texture falls back to a temporary sRGB
    /// RenderTexture filled with Graphics.Blit (the same safe capture path
    /// used for the flat screen before).
    /// </summary>
    internal static class VideoColorSampler
    {
        private const int PatchSize = 5;

        public static bool TrySampleAverage(Texture source, Vector2 uv, out Color color)
        {
            color = Color.white;
            if (source == null)
                return false;

            var width = source.width;
            var height = source.height;
            if (width <= 0 || height <= 0)
                return false;

            uv.x = Mathf.Clamp01(uv.x);
            uv.y = Mathf.Clamp01(uv.y);

            var patchW = Mathf.Min(PatchSize, width);
            var patchH = Mathf.Min(PatchSize, height);
            var centerX = Mathf.Clamp(Mathf.RoundToInt(uv.x * (width - 1)), 0, width - 1);
            var centerY = Mathf.Clamp(Mathf.RoundToInt(uv.y * (height - 1)), 0, height - 1);
            var startX = Mathf.Clamp(centerX - patchW / 2, 0, width - patchW);
            var startY = Mathf.Clamp(centerY - patchH / 2, 0, height - patchH);

            Color[] pixels = null;

            if (source is Texture2D texture2D)
            {
                try
                {
                    pixels = texture2D.GetPixels(startX, startY, patchW, patchH);
                }
                catch (UnityException)
                {
                    // Non-readable Texture2D: use the RenderTexture fallback.
                    pixels = null;
                }
            }
            else if (source is RenderTexture renderTexture)
            {
                if (renderTexture.IsCreated())
                    pixels = ReadRenderTargetPatch(renderTexture, startX, startY, patchW, patchH);
            }

            if (pixels == null || pixels.Length == 0)
                pixels = ReadViaBlit(source, startX, startY, patchW, patchH, width, height);

            if (pixels == null || pixels.Length == 0)
                return false;

            double sumR = 0.0;
            double sumG = 0.0;
            double sumB = 0.0;

            for (var i = 0; i < pixels.Length; i++)
            {
                sumR += pixels[i].r;
                sumG += pixels[i].g;
                sumB += pixels[i].b;
            }

            var inv = 1.0 / pixels.Length;
            color = new Color((float)(sumR * inv), (float)(sumG * inv), (float)(sumB * inv), 1f);
            return true;
        }

        private static Color[] ReadRenderTargetPatch(RenderTexture source, int startX, int startY,
            int patchW, int patchH)
        {
            var tmp = new Texture2D(patchW, patchH, TextureFormat.RGBA32, false);
            var previous = RenderTexture.active;

            try
            {
                RenderTexture.active = source;
                tmp.ReadPixels(new Rect(startX, startY, patchW, patchH), 0, 0, false);
                tmp.Apply(false, false);
                return tmp.GetPixels();
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                RenderTexture.active = previous;
                UnityEngine.Object.Destroy(tmp);
            }
        }

        private static Color[] ReadViaBlit(Texture source, int startX, int startY,
            int patchW, int patchH, int sourceWidth, int sourceHeight)
        {
            RenderTexture temp = null;
            Texture2D tmp = null;
            var previous = RenderTexture.active;

            try
            {
                // sRGB target keeps the captured bytes in the same encoding as
                // the UI colour picker (and as direct RenderTexture readback).
                temp = new RenderTexture(patchW, patchH, 0, RenderTextureFormat.ARGB32,
                    RenderTextureReadWrite.sRGB)
                {
                    name = "EyedropperPatch",
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    useMipMap = false,
                    autoGenerateMips = false,
                    antiAliasing = 1
                };
                temp.Create();

                var scale = new Vector2((float)patchW / sourceWidth, (float)patchH / sourceHeight);
                var offset = new Vector2((float)startX / sourceWidth, (float)startY / sourceHeight);
                Graphics.Blit(source, temp, scale, offset);

                tmp = new Texture2D(patchW, patchH, TextureFormat.RGBA32, false);
                RenderTexture.active = temp;
                tmp.ReadPixels(new Rect(0, 0, patchW, patchH), 0, 0, false);
                tmp.Apply(false, false);
                return tmp.GetPixels();
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                RenderTexture.active = previous;

                if (tmp != null)
                    UnityEngine.Object.Destroy(tmp);

                if (temp != null)
                {
                    temp.Release();
                    UnityEngine.Object.Destroy(temp);
                }
            }
        }
    }
}
