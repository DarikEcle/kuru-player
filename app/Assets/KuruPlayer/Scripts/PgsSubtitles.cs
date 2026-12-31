using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.UI;

namespace KuruPlayer
{
    /// <summary>One decoded PGS object bitmap (RLE data kept until needed).</summary>
    public sealed class PgsObject
    {
        public int Id;
        public int Version;
        public int Width;
        public int Height;
        public byte[] Rle;
        public int ExpectedLength;
        // Pre-decoded RGBA bitmap (bottom-up rows, Unity texture order) for
        // non-PGS bitmap formats such as VobSub.
        public byte[] Rgba;

        public byte[] Decode(int[] palette, bool bt709)
        {
            if (Rgba != null)
                return (byte[])Rgba.Clone();
            if (Width <= 0 || Height <= 0 || Rle == null)
                return null;
            int count = Width * Height;
            var rgba = new byte[count * 4];
            int pixel = 0;
            int pos = 0;
            while (pos < Rle.Length && pixel < count)
            {
                int color = Rle[pos++];
                int run = 1;
                if (color == 0)
                {
                    if (pos >= Rle.Length)
                        break;
                    int flags = Rle[pos++];
                    run = flags & 0x3f;
                    if ((flags & 0x40) != 0)
                    {
                        if (pos >= Rle.Length) break;
                        run = (run << 8) + Rle[pos++];
                    }
                    if ((flags & 0x80) != 0)
                    {
                        if (pos >= Rle.Length) break;
                        color = Rle[pos++];
                    }
                    else
                    {
                        color = 0;
                    }
                }

                if (run > 0)
                {
                    if (pixel + run > count)
                        run = Math.Max(0, count - pixel);
                    uint c = palette != null && color >= 0 && color < palette.Length
                        ? (uint)palette[color] : 0u;
                    byte r = (byte)(c & 0xff);
                    byte g = (byte)((c >> 8) & 0xff);
                    byte b = (byte)((c >> 16) & 0xff);
                    byte a = (byte)((c >> 24) & 0xff);
                    for (int i = 0; i < run; i++)
                    {
                        int o = (pixel + i) * 4;
                        rgba[o] = r;
                        rgba[o + 1] = g;
                        rgba[o + 2] = b;
                        rgba[o + 3] = a;
                    }
                    pixel += run;
                }
                else
                {
                    // End of scanline. A complete line already points at the
                    // next row; jumping unconditionally skipped every other
                    // row and cut the bottom half off the glyphs. Only align
                    // an under-filled line to the next row boundary.
                    int remainder = pixel % Width;
                    if (remainder != 0)
                        pixel += Width - remainder;
                }
            }

            // PGS rows are top-down; Unity textures address row 0 at the bottom.
            int rowBytes = Width * 4;
            var temp = new byte[rowBytes];
            for (int top = 0, bottom = Height - 1; top < bottom; top++, bottom--)
            {
                int a = top * rowBytes;
                int b = bottom * rowBytes;
                Array.Copy(rgba, a, temp, 0, rowBytes);
                Array.Copy(rgba, b, rgba, a, rowBytes);
                Array.Copy(temp, 0, rgba, b, rowBytes);
            }
            return rgba;
        }
    }

    public sealed class PgsPlacedObject
    {
        public PgsObject Object;
        public int X;
        public int Y;
        public bool Cropped;
        public int CropX;
        public int CropY;
        public int CropW;
        public int CropH;
        public int[] Palette;
    }

    public sealed class PgsDisplaySet
    {
        public double Start;
        public double End;
        public int Width;
        public int Height;
        public readonly List<PgsPlacedObject> Objects = new List<PgsPlacedObject>();
    }

    /// <summary>
    /// Parses the PGS record stream written by AmbientTsMedia.extractPgs
    /// (little-endian ptsUs, length, raw segment including type+size).
    /// </summary>
    public static class PgsSubtitleParser
    {
        public static List<PgsDisplaySet> ParseFile(string path, bool live = false)
        {
            var sets = new List<PgsDisplaySet>();
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return sets;

            var palettes = new Dictionary<int, int[]>();
            var objects = new Dictionary<int, PgsObject>();
            var pending = new List<PgsPlacedObject>();
            bool havePcs = false;
            int pcsWidth = 1920;
            int pcsHeight = 1080;
            int pcsPaletteId = 0;
            double pcsPts = 0.0;
            int pcsObjectCount = 0;
            bool bt709 = true;

            List<(int id, int x, int y, bool cropped, int cx, int cy, int cw, int ch)> refs = null;

            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 256 * 1024))
            using (var br = new BinaryReader(fs))
            {
                long fileLen = fs.Length;
                while (fs.Position + 12 <= fileLen)
                {
                    long ptsUs = br.ReadInt64();
                    int len = br.ReadInt32();
                    if (len < 3 || len > 16 * 1024 * 1024 || fs.Position + len > fileLen)
                        break;
                    var seg = br.ReadBytes(len);

                    int type = seg[0];
                    int size = (seg[1] << 8) | seg[2];
                    if (3 + size > seg.Length)
                        continue;
                    int payload = 3;
                    int end = payload + size;

                    if (type == 0x16) // PCS
                    {
                        if (size < 11) continue;
                        int w = (seg[payload] << 8) | seg[payload + 1];
                        int h = (seg[payload + 2] << 8) | seg[payload + 3];
                        int state = seg[payload + 7] >> 6;
                        if (state != 0)
                        {
                            palettes.Clear();
                            objects.Clear();
                        }
                        pcsWidth = w > 0 ? w : 1920;
                        pcsHeight = h > 0 ? h : 1080;
                        bt709 = pcsHeight > 576;
                        pcsPaletteId = seg[payload + 9];
                        pcsObjectCount = seg[payload + 10];
                        pcsPts = ptsUs / 1000000.0;
                        refs = new List<(int, int, int, bool, int, int, int, int)>();
                        int p = payload + 11;
                        for (int i = 0; i < pcsObjectCount && p + 8 <= end; i++)
                        {
                            int id = (seg[p] << 8) | seg[p + 1];
                            // window id = seg[p+2]; flags = seg[p+3]
                            int flags = seg[p + 3];
                            int x = (seg[p + 4] << 8) | seg[p + 5];
                            int y = (seg[p + 6] << 8) | seg[p + 7];
                            p += 8;
                            bool cropped = (flags & 0x80) != 0;
                            int cx = 0, cy = 0, cw = 0, ch = 0;
                            if (cropped && p + 8 <= end)
                            {
                                cx = (seg[p] << 8) | seg[p + 1];
                                cy = (seg[p + 2] << 8) | seg[p + 3];
                                cw = (seg[p + 4] << 8) | seg[p + 5];
                                ch = (seg[p + 6] << 8) | seg[p + 7];
                                p += 8;
                            }
                            refs.Add((id, x, y, cropped, cx, cy, cw, ch));
                        }
                        havePcs = true;
                    }
                    else if (type == 0x14) // PDS
                    {
                        if (size < 2) continue;
                        int pid = seg[payload];
                        if (!palettes.TryGetValue(pid, out var palette))
                        {
                            palette = new int[256];
                            palettes[pid] = palette;
                        }
                        int p = payload + 2;
                        while (p + 5 <= end)
                        {
                            int entry = seg[p];
                            int yy = seg[p + 1];
                            int cr = seg[p + 2];
                            int cb = seg[p + 3];
                            int alpha = seg[p + 4];
                            p += 5;
                            ConvertYcbcr(yy, cb, cr, alpha, bt709, out byte r, out byte g, out byte b);
                            palette[entry & 0xff] = (alpha << 24) | (r << 16) | (g << 8) | b;
                        }
                    }
                    else if (type == 0x15) // ODS
                    {
                        if (size < 4) continue;
                        int id = (seg[payload] << 8) | seg[payload + 1];
                        int version = seg[payload + 2];
                        int seq = seg[payload + 3];
                        if ((seq & 0x80) != 0)
                        {
                            if (size < 11) continue;
                            int totalLen = (seg[payload + 4] << 16) | (seg[payload + 5] << 8) | seg[payload + 6];
                            int rleLen = totalLen - 4;
                            int w = (seg[payload + 7] << 8) | seg[payload + 8];
                            int h = (seg[payload + 9] << 8) | seg[payload + 10];
                            if (w <= 0 || h <= 0 || w > 4096 || h > 4096)
                                continue;
                            var obj = new PgsObject
                            {
                                Id = id,
                                Version = version,
                                Width = w,
                                Height = h,
                                ExpectedLength = Math.Max(0, rleLen)
                            };
                            int dataStart = payload + 11;
                            int dataLen = Math.Max(0, end - dataStart);
                            obj.Rle = new byte[dataLen];
                            if (dataLen > 0)
                                Array.Copy(seg, dataStart, obj.Rle, 0, dataLen);
                            objects[id] = obj;
                        }
                        else if (objects.TryGetValue(id, out var existing))
                        {
                            int dataStart = payload + 4;
                            int add = Math.Max(0, end - dataStart);
                            if (add > 0)
                            {
                                int oldLen = existing.Rle?.Length ?? 0;
                                var merged = new byte[oldLen + add];
                                if (oldLen > 0) Array.Copy(existing.Rle, 0, merged, 0, oldLen);
                                Array.Copy(seg, dataStart, merged, oldLen, add);
                                existing.Rle = merged;
                            }
                        }
                    }
                    else if (type == 0x80) // END: display set complete
                    {
                        if (!havePcs)
                            continue;
                        var display = new PgsDisplaySet
                        {
                            Start = pcsPts,
                            Width = pcsWidth,
                            Height = pcsHeight
                        };
                        if (pcsObjectCount > 0 && refs != null)
                        {
                            palettes.TryGetValue(pcsPaletteId, out var palette);
                            foreach (var r in refs)
                            {
                                if (!objects.TryGetValue(r.id, out var obj))
                                    continue;
                                display.Objects.Add(new PgsPlacedObject
                                {
                                    Object = obj,
                                    X = r.x,
                                    Y = r.y,
                                    Cropped = r.cropped,
                                    CropX = r.cx,
                                    CropY = r.cy,
                                    CropW = r.cw,
                                    CropH = r.ch,
                                    Palette = palette != null ? (int[])palette.Clone() : new int[256]
                                });
                            }
                        }
                        sets.Add(display);
                        havePcs = false;
                        refs = null;
                        pcsObjectCount = 0;
                    }
                }
            }

            sets.Sort((a, b) => a.Start.CompareTo(b.Start));
            for (int i = 0; i < sets.Count; i++)
            {
                // A live (still growing) record stream has no next PCS yet
                // for its newest display set; keep that cue visible until
                // the next display set or clear arrives instead of dropping
                // it after the static-file default.
                double end = i + 1 < sets.Count
                    ? sets[i + 1].Start
                    : sets[i].Start + (live ? 3600.0 : 10.0);
                if (end <= sets[i].Start)
                    end = sets[i].Start + 0.001;
                sets[i].End = end;
            }
            return sets;
        }

        public static PgsDisplaySet ActiveAt(List<PgsDisplaySet> sets, double time)
        {
            if (sets == null || sets.Count == 0)
                return null;
            int lo = 0, hi = sets.Count - 1, best = -1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                if (sets[mid].Start <= time)
                {
                    best = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }
            if (best < 0)
                return null;
            if (best < 0 || time >= sets[best].End)
                return null;
            return sets[best];
        }

        private static void ConvertYcbcr(int y, int cb, int cr, int alpha, bool bt709,
            out byte r, out byte g, out byte b)
        {
            double yy = 1.164383 * (y - 16);
            double u = cb - 128;
            double v = cr - 128;
            double rr, gg, bb;
            if (bt709)
            {
                rr = yy + 1.792741 * v;
                gg = yy - 0.213249 * u - 0.532909 * v;
                bb = yy + 2.112402 * u;
            }
            else
            {
                rr = yy + 1.596027 * v;
                gg = yy - 0.391762 * u - 0.812968 * v;
                bb = yy + 2.017232 * u;
            }
            r = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(rr)));
            g = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(gg)));
            b = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(bb)));
        }
    }

    /// <summary>
    /// Full-frame bitmap subtitle overlay (PGS). Renders the active display
    /// set's object bitmaps onto a world-space canvas that sits just in front
    /// of the video screen, so both eyes of a 3D (MVC/SBS) presentation see
    /// the subtitle at screen depth.
    /// </summary>
    public sealed class PgsOverlay : MonoBehaviour
    {
        private const float CanvasScale = 0.0013f;

        private RectTransform _root;
        private CanvasGroup _group;
        private RectTransform _canvasRect;
        private readonly RawImage[] _slots = new RawImage[2];
        private readonly Texture2D[] _textures = new Texture2D[2];
        private PgsDisplaySet _shown;
        private float _scale = CanvasScale;
        private float _halfWidth;
        private float _frameHalfWidth;
        private float _distance = 4.2f;
        private float _lastCurvature = -1f;
        private float _frameWidth = 6f;
        private float _frameHeight = 3.4f;
        private int _lastColor = -1;
        private float _lastUserScale = 1f;

        public void Build(Camera camera)
        {
            var canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = camera;
            canvas.sortingOrder = 40;

            _group = gameObject.AddComponent<CanvasGroup>();
            _group.blocksRaycasts = false;
            _group.interactable = false;
            _group.alpha = 0f;

            _root = (RectTransform)transform;
            _root.sizeDelta = new Vector2(1920f, 1080f);
            _root.localScale = Vector3.one * CanvasScale;

            var canvasGo = new GameObject("PgsCanvas", typeof(RectTransform));
            canvasGo.transform.SetParent(transform, false);
            _canvasRect = (RectTransform)canvasGo.transform;
            _canvasRect.anchorMin = new Vector2(0.5f, 0.5f);
            _canvasRect.anchorMax = new Vector2(0.5f, 0.5f);
            _canvasRect.pivot = new Vector2(0.5f, 0.5f);
            _canvasRect.sizeDelta = new Vector2(1920f, 1080f);
            _canvasRect.anchoredPosition = Vector2.zero;

            for (int i = 0; i < _slots.Length; i++)
            {
                var go = new GameObject("PgsObject" + i, typeof(RectTransform));
                go.transform.SetParent(canvasGo.transform, false);
                var img = go.AddComponent<RawImage>();
                img.raycastTarget = false;
                img.color = Color.white;
                img.enabled = false;
                var rt = img.rectTransform;
                rt.anchorMin = new Vector2(0f, 0f);
                rt.anchorMax = new Vector2(0f, 0f);
                rt.pivot = new Vector2(0f, 0f);
                rt.anchoredPosition = Vector2.zero;
                rt.sizeDelta = new Vector2(1f, 1f);
                _slots[i] = img;
            }
            _lastCurvature = AppState.CurvatureAmount;
            _lastColor = AppState.SubtitleColorIndex;
            _lastUserScale = AppState.SubtitleScale;
        }

        public void SetFrame(float width, float height, float viewDistance)
        {
            if (_root == null)
                return;
            _frameWidth = Mathf.Max(0.2f, width);
            _frameHeight = Mathf.Max(0.2f, height);
            _distance = Mathf.Max(0.1f, viewDistance);
            // Fit the active subtitle canvas inside the frame. User scaling
            // is applied per bitmap object in Render(), so the canvas itself
            // always matches the screen frame.
            var canvasWidth = _shown != null && _shown.Width > 0 ? _shown.Width : 1920;
            var canvasHeight = _shown != null && _shown.Height > 0 ? _shown.Height : 1080;
            _scale = Mathf.Min(_frameWidth / canvasWidth, _frameHeight / canvasHeight);
            _halfWidth = canvasWidth * _scale * 0.5f;
            _frameHalfWidth = _frameWidth * 0.5f;
            _lastCurvature = AppState.CurvatureAmount;
            _root.localScale = Vector3.one * _scale;
            _root.localPosition = new Vector3(0f, 0f, ZOffset());
            if (_shown != null)
                Render();
        }

        private float ZOffset()
        {
            // Negative local Z is toward the viewer (screen face is -Z).
            return -AppState.CurvatureFold(_halfWidth, _frameHalfWidth, _distance) - 0.015f;
        }

        private void Update()
        {
            if (_root == null)
                return;

            if (_shown != null &&
                (_lastColor != AppState.SubtitleColorIndex ||
                 !Mathf.Approximately(_lastUserScale, AppState.SubtitleScale)))
            {
                Render();
                return;
            }

            if (Mathf.Approximately(_lastCurvature, AppState.CurvatureAmount))
                return;
            _lastCurvature = AppState.CurvatureAmount;
            var p = _root.localPosition;
            p.z = ZOffset();
            _root.localPosition = p;
        }

        public void Show(PgsDisplaySet set)
        {
            var unchanged = set == _shown &&
                            _lastColor == AppState.SubtitleColorIndex &&
                            Mathf.Approximately(_lastUserScale, AppState.SubtitleScale);
            if (unchanged)
                return;
            _shown = set;
            Render();
        }

        private void Render()
        {
            var set = _shown;
            _lastColor = AppState.SubtitleColorIndex;
            _lastUserScale = AppState.SubtitleScale;

            if (set == null || set.Objects.Count == 0)
            {
                _group.alpha = 0f;
                for (int i = 0; i < _slots.Length; i++)
                    if (_slots[i] != null) _slots[i].enabled = false;
                return;
            }

            _canvasRect.sizeDelta = new Vector2(Mathf.Max(1, set.Width), Mathf.Max(1, set.Height));
            // Fit this display set's canvas inside the screen frame.
            _scale = Mathf.Min(_frameWidth / Mathf.Max(1, set.Width),
                               _frameHeight / Mathf.Max(1, set.Height));
            _root.localScale = Vector3.one * _scale;
            _halfWidth = Mathf.Max(1, set.Width) * _scale * 0.5f;
            _frameHalfWidth = _frameWidth * 0.5f;
            _root.localPosition = new Vector3(0f, 0f, ZOffset());
            _lastCurvature = AppState.CurvatureAmount;

            var tint = AppState.SubtitleTint;
            var userScale = Mathf.Clamp(AppState.SubtitleScale, AppState.SubtitleScaleMin, AppState.SubtitleScaleMax);

            for (int i = 0; i < _slots.Length; i++)
            {
                if (i >= set.Objects.Count)
                {
                    _slots[i].enabled = false;
                    continue;
                }
                var placed = set.Objects[i];
                var obj = placed.Object;
                var rgba = obj.Decode(placed.Palette, set.Height > 576);
                if (rgba == null || obj.Width <= 0 || obj.Height <= 0)
                {
                    _slots[i].enabled = false;
                    continue;
                }

                ApplyTint(rgba, tint);

                var tex = _textures[i];
                if (tex == null || tex.width != obj.Width || tex.height != obj.Height)
                {
                    if (tex != null)
                        UnityEngine.Object.Destroy(tex);
                    tex = new Texture2D(obj.Width, obj.Height, TextureFormat.RGBA32, false);
                    tex.wrapMode = TextureWrapMode.Clamp;
                    tex.filterMode = FilterMode.Bilinear;
                    _textures[i] = tex;
                }
                tex.LoadRawTextureData(rgba);
                tex.Apply(false, false);

                int srcX = placed.Cropped ? placed.CropX : 0;
                int srcY = placed.Cropped ? placed.CropY : 0;
                int srcW = placed.Cropped ? Math.Min(placed.CropW, obj.Width - srcX) : obj.Width;
                int srcH = placed.Cropped ? Math.Min(placed.CropH, obj.Height - srcY) : obj.Height;
                if (srcW <= 0) srcW = obj.Width;
                if (srcH <= 0) srcH = obj.Height;
                int dstX = placed.X;
                int dstY = placed.Y;

                var img = _slots[i];
                img.texture = tex;
                img.uvRect = new Rect(
                    srcX / (float)obj.Width,
                    1f - (srcY + srcH) / (float)obj.Height,
                    srcW / (float)obj.Width,
                    srcH / (float)obj.Height);
                var rt = img.rectTransform;

                // Grow/shrink the bitmap in place around its bottom centre,
                // keeping it inside the canvas. Scaling the whole PGS canvas
                // would push bottom-aligned captions below the screen edge.
                var objectScale = userScale;
                float maxW = Mathf.Max(1, set.Width);
                float maxH = Mathf.Max(1, set.Height);
                if (objectScale > 1f)
                {
                    // Never let a single object outgrow the subtitle canvas.
                    objectScale = Mathf.Min(objectScale, Mathf.Max(1f, maxW / srcW));
                    objectScale = Mathf.Min(objectScale, Mathf.Max(1f, maxH / srcH));
                }
                float width = srcW * objectScale;
                float height = srcH * objectScale;
                float x = dstX + (srcW - width) * 0.5f;
                float y = maxH - dstY - srcH;
                x = Mathf.Clamp(x, 0f, Mathf.Max(0f, maxW - width));
                y = Mathf.Clamp(y, 0f, Mathf.Max(0f, maxH - height));
                rt.anchoredPosition = new Vector2(x, y);
                rt.sizeDelta = new Vector2(width, height);
                img.enabled = true;
            }
            _group.alpha = 1f;
        }

        /// <summary>
        /// Recolours decoded PGS pixels to the chosen subtitle tint while
        /// preserving alpha and shading (dark outlines stay dark). The white
        /// preset leaves the original bitmap untouched.
        /// </summary>
        private static void ApplyTint(byte[] rgba, Color tint)
        {
            if (rgba == null)
                return;
            if (tint.r >= 0.999f && tint.g >= 0.999f && tint.b >= 0.999f)
                return;

            for (int i = 0; i + 3 < rgba.Length; i += 4)
            {
                if (rgba[i + 3] == 0)
                    continue;
                float luma = (0.299f * rgba[i] + 0.587f * rgba[i + 1] + 0.114f * rgba[i + 2]) / 255f;
                // Slightly lift mid-bright glyph fills so typical white or
                // yellow PGS text maps to the full chosen colour.
                float coverage = Mathf.Clamp01(luma * 1.15f);
                rgba[i] = (byte)Mathf.Clamp(Mathf.RoundToInt(tint.r * coverage * 255f), 0, 255);
                rgba[i + 1] = (byte)Mathf.Clamp(Mathf.RoundToInt(tint.g * coverage * 255f), 0, 255);
                rgba[i + 2] = (byte)Mathf.Clamp(Mathf.RoundToInt(tint.b * coverage * 255f), 0, 255);
            }
        }

        public void Clear()
        {
            Show(null);
        }
    }
}
