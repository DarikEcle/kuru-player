using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace KuruPlayer
{
    /// <summary>
    /// Per-window cancellation token. Main thread bumps Generation whenever
    /// the text, layout or window state changes; the render worker checks it
    /// between Java calls so stale work is skipped.
    /// </summary>
    internal sealed class TextViewerSystemTextToken
    {
        public volatile int Generation;
    }

    /// <summary>One requested layout + strip render, owned by a text window.</summary>
    internal sealed class TextViewerSystemRenderJob
    {
        public int WindowId;
        public int Serial;
        public int LayoutVersion;
        public int Generation;
        public TextViewerSystemTextToken Token;
        public string Text;
        public int WidthPx;
        public float TextSizePx;
        public float SpacingMult;
        public float SpacingAddPx;
        public int AnchorScrollPx;
        public int ViewW;
        public int ViewH;
        public int StripHeightPx;
        public int SelStart;
        public int SelEnd;
        public int Caret;
        public bool DrawCaret;
        public int SelColor;
        public int CaretColor;
    }

    /// <summary>Result of a render job; acquire via the volatile Done flag.</summary>
    internal sealed class TextViewerSystemTextResult
    {
        public volatile bool Done;
        public bool Cancelled;
        public bool Failed;
        public string Error;
        public int WindowId;
        public int Serial;
        public int LayoutVersion;
        public int Generation;
        public int TopPx;
        public int StripHeightPx;
        public int ViewW;
        public int ContentHeightPx;
        public int SelStart = -1;
        public int SelEnd = -1;
        public int Caret = -1;
        public bool Editing;
        public byte[] Pixels;
    }

    /// <summary>
    /// Thin JNI bridge around AmbientTextRenderer.java. Android's system text
    /// stack shapes complex scripts (Devanagari, Arabic RTL, Georgian, Thai)
    /// and color emoji (ZWJ sequences, flags) using the OS fallback fonts, so
    /// the text viewer does not bundle large fonts or fake shaping in C#.
    ///
    /// Layout and rasterization run on a dedicated background worker thread
    /// (which attaches to the JVM once); the Unity main thread only uploads
    /// the finished strip to a texture. The worker paints a strip several
    /// viewports tall so scrolling is a UV move with no Java work at all.
    /// Fails soft: in the editor, on a non-Android platform, or when the
    /// plugin is missing/unusable every call reports failure and the viewer
    /// stays on its TMP renderer.
    /// </summary>
    internal static class TextViewerSystemText
    {
        private static AndroidJavaClass _renderer;
        private static bool _checked;
        private static volatile bool _available;

        public static bool IsAvailable
        {
            get
            {
                if (_checked) return _available;
                _checked = true;
                _available = false;
                if (Application.platform != RuntimePlatform.Android || Application.isEditor)
                    return false;

                try
                {
                    _renderer = new AndroidJavaClass("AmbientTextRenderer");
                    _available = _renderer.CallStatic<bool>("isSupported");
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[KuruPlayer] System text renderer unavailable: " + ex.Message);
                    _renderer = null;
                    _available = false;
                }

                if (!_available)
                    _renderer = null;
                return _available;
            }
        }

        /// <summary>Permanently disables the bridge after a runtime failure.</summary>
        public static void ReportFailure()
        {
            _available = false;
        }

        // ------------------------------------------------------- worker queue

        private sealed class WorkItem
        {
            public TextViewerSystemRenderJob Job;
            public TextViewerSystemTextResult Result;
        }

        private static readonly object QueueLock = new object();
        private static readonly Queue<WorkItem> Queue = new Queue<WorkItem>();
        private static Thread _worker;
        // Created on the main thread (FindClass works there), then only used
        // by the attached worker thread. Creating AndroidJavaClass on an
        // attached worker cannot see the app class loader.
        private static AndroidJavaClass _workerRenderer;
        private static volatile bool _workerFailed;

        /// <summary>Queues a background layout+render. Main thread only.</summary>
        public static TextViewerSystemTextResult Enqueue(TextViewerSystemRenderJob job)
        {
            var result = new TextViewerSystemTextResult
            {
                WindowId = job.WindowId,
                Serial = job.Serial,
                LayoutVersion = job.LayoutVersion,
                Generation = job.Generation,
                StripHeightPx = job.StripHeightPx,
                ViewW = job.ViewW,
                SelStart = job.SelStart,
                SelEnd = job.SelEnd,
                Caret = job.Caret,
                Editing = job.DrawCaret,
            };

            if (!IsAvailable || _workerFailed)
            {
                result.Failed = true;
                result.Done = true;
                return result;
            }

            EnsureWorker();
            lock (QueueLock)
            {
                Queue.Enqueue(new WorkItem { Job = job, Result = result });
                Monitor.Pulse(QueueLock);
            }
            return result;
        }

        private static void EnsureWorker()
        {
            if (_worker != null)
                return;

            try
            {
                var cls = new AndroidJavaClass("AmbientTextRenderer");
                if (cls.GetRawClass() != IntPtr.Zero)
                    _workerRenderer = cls;
                else
                    cls.Dispose();
            }
            catch (Exception)
            {
                _workerRenderer = null;
            }
            if (_workerRenderer == null)
                _workerFailed = true;

            _worker = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = "KuruTextRender",
                Priority = System.Threading.ThreadPriority.BelowNormal,
            };
            _worker.Start();
        }

        private static void WorkerLoop()
        {
            var attached = false;
            try
            {
                attached = AndroidJNI.AttachCurrentThread() == 0;
            }
            catch (Exception)
            {
                attached = false;
            }
            if (!attached)
                _workerFailed = true;

            while (true)
            {
                WorkItem item;
                lock (QueueLock)
                {
                    while (Queue.Count == 0)
                        Monitor.Wait(QueueLock);
                    item = Queue.Dequeue();
                }
                ProcessJob(item);
            }
        }

        private static bool IsCancelled(TextViewerSystemRenderJob job)
        {
            return job.Token != null && job.Token.Generation != job.Generation;
        }

        private static void ProcessJob(WorkItem item)
        {
            var job = item.Job;
            var result = item.Result;
            try
            {
                if (_workerFailed || _workerRenderer == null)
                {
                    result.Failed = true;
                    result.Error = "worker unavailable";
                    return;
                }
                if (IsCancelled(job))
                {
                    result.Cancelled = true;
                    return;
                }

                var height = _workerRenderer.CallStatic<int>("layout", job.WindowId,
                    job.Text ?? string.Empty, job.WidthPx, job.TextSizePx,
                    job.SpacingMult, job.SpacingAddPx);
                if (height <= 0)
                {
                    result.Failed = true;
                    result.Error = "layout failed";
                    return;
                }
                result.ContentHeightPx = height;

                if (IsCancelled(job))
                {
                    result.Cancelled = true;
                    return;
                }

                // Centre the viewport inside the strip; clamp both ends so
                // the strip never asks Java to draw outside the document.
                var stripHeight = job.StripHeightPx;
                var viewH = job.ViewH;
                if (viewH < 1) viewH = 1;
                if (stripHeight < viewH) stripHeight = viewH;
                var maxScroll = Math.Max(0, height - viewH);
                var anchor = Math.Max(0, Math.Min(job.AnchorScrollPx, maxScroll));
                var margin = Math.Max(0, (stripHeight - viewH) / 2);
                var maxTop = Math.Max(0, height - stripHeight);
                var top = anchor - margin;
                if (top < 0) top = 0;
                if (top > maxTop) top = maxTop;

                var pixels = _workerRenderer.CallStatic<byte[]>("renderRgba",
                    job.WindowId, top, stripHeight, job.ViewW,
                    job.SelStart, job.SelEnd, job.Caret, job.DrawCaret,
                    job.SelColor, job.CaretColor);
                if (pixels == null || pixels.Length < job.ViewW * stripHeight * 4)
                {
                    result.Failed = true;
                    result.Error = "render failed";
                    return;
                }

                result.TopPx = top;
                result.StripHeightPx = stripHeight;
                result.ViewW = job.ViewW;
                result.Pixels = pixels;
            }
            catch (Exception ex)
            {
                result.Failed = true;
                result.Error = ex.Message;
            }
            finally
            {
                result.Done = true;
            }
        }

        // ------------------------------------------- main-thread JNI helpers

        public static int HitTest(int id, float x, float y)
        {
            if (_renderer == null || !_available) return -1;
            try
            {
                return _renderer.CallStatic<int>("hitTest", id, x, y);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] System text hit test failed: " + ex.Message);
                return -1;
            }
        }

        public static void Dispose(int id)
        {
            if (_renderer == null) return;
            try { _renderer.CallStatic("dispose", id); }
            catch { }
        }
    }
}
