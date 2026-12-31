import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.Typeface;
import android.os.Build;
import android.text.Layout;
import android.text.StaticLayout;
import android.text.TextDirectionHeuristics;
import android.text.TextPaint;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.Iterator;
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.locks.ReentrantLock;

/**
 * Complex-script text renderer for KuruPlayer's TextViewer.
 *
 * Android's text stack (Minikin + HarfBuzz + ICU bidi + system font fallback)
 * shapes Devanagari, Arabic, Georgian, Thai and color emoji (including ZWJ
 * sequences and flags) without bundling any font files.
 *
 * Design notes (performance):
 *  - The document is split into chunks (~1 KB, cut on line boundaries) that
 *    are shaped once and cached. Editing only re-shapes the chunk that
 *    changed, and scrolling never lays text out again.
 *  - layout() only builds/updates the chunk list and returns the total
 *    height. It publishes an immutable Doc snapshot so hitTest() on the
 *    Unity main thread reads it without blocking on a worker render.
 *  - renderRgba() paints a tall strip (several viewports) into a reusable
 *    ARGB_8888 bitmap, draws only chunks intersecting the strip and returns
 *    raw RGBA bytes. The Unity side keeps the strip as one texture and
 *    scrolls by moving its UV window, so no pixels are encoded (PNG/Base64)
 *    or transferred while the user scrolls.
 *
 * Every entry point is fail-soft: on any error layout() returns -1 and
 * renderRgba() returns null so the caller can stay on the TMP renderer.
 */
public final class AmbientTextRenderer {
    private static final int TEXT_COLOR = 0xFFE6EBFF;
    private static final int CHUNK_TARGET = 1024;
    private static final int MAX_STRIP_HEIGHT = 8192;
    private static final int CHUNK_CACHE_MAX_ENTRIES = 384;
    private static final int CHUNK_CACHE_MAX_CHARS = 400000;

    private static final Object CHUNK_CACHE_LOCK = new Object();
    private static final LinkedHashMap<ChunkKey, ChunkLayout> CHUNK_CACHE =
            new LinkedHashMap<>(128, 0.75f, true);
    private static int chunkCacheChars = 0;

    private static final Map<Integer, Entry> CACHE = new ConcurrentHashMap<>();

    private AmbientTextRenderer() {
    }

    public static boolean isSupported() {
        return Build.VERSION.SDK_INT >= Build.VERSION_CODES.M;
    }

    // ------------------------------------------------------------ data model

    private static final class ChunkLayout {
        final String text;
        final StaticLayout layout;
        final int height;

        ChunkLayout(String text, StaticLayout layout, int height) {
            this.text = text;
            this.layout = layout;
            this.height = height;
        }
    }

    private static final class ChunkKey {
        final String text;
        final int widthPx;
        final int sizeBits;
        final int multBits;
        final int addBits;
        final int hash;

        ChunkKey(String text, int widthPx, float textSizePx, float spacingMult, float spacingAddPx) {
            this.text = text;
            this.widthPx = widthPx;
            this.sizeBits = Float.floatToIntBits(textSizePx);
            this.multBits = Float.floatToIntBits(spacingMult);
            this.addBits = Float.floatToIntBits(spacingAddPx);
            int h = text.hashCode();
            h = 31 * h + widthPx;
            h = 31 * h + sizeBits;
            h = 31 * h + multBits;
            h = 31 * h + addBits;
            this.hash = h;
        }

        @Override
        public int hashCode() {
            return hash;
        }

        @Override
        public boolean equals(Object o) {
            if (this == o) return true;
            if (!(o instanceof ChunkKey)) return false;
            ChunkKey k = (ChunkKey) o;
            return widthPx == k.widthPx && sizeBits == k.sizeBits &&
                    multBits == k.multBits && addBits == k.addBits &&
                    text.equals(k.text);
        }
    }

    /** Immutable document snapshot read by render and hitTest. */
    private static final class Doc {
        final String text;
        final int widthPx;
        final float textSizePx;
        final float spacingMult;
        final float spacingAddPx;
        final int topPadPx;
        final int bottomPadPx;
        final int contentHeightPx;
        final int bodyHeight;
        final int[] chunkStart;
        final int[] chunkEnd;
        final int[] chunkTop;
        final ChunkLayout[] chunks;

        Doc(String text, int widthPx, float textSizePx, float spacingMult, float spacingAddPx,
            int topPadPx, int bottomPadPx, int[] chunkStart, int[] chunkEnd,
            int[] chunkTop, ChunkLayout[] chunks) {
            this.text = text;
            this.widthPx = widthPx;
            this.textSizePx = textSizePx;
            this.spacingMult = spacingMult;
            this.spacingAddPx = spacingAddPx;
            this.topPadPx = topPadPx;
            this.bottomPadPx = bottomPadPx;
            this.chunkStart = chunkStart;
            this.chunkEnd = chunkEnd;
            this.chunkTop = chunkTop;
            this.chunks = chunks;
            this.bodyHeight = chunkTop[chunks.length];
            this.contentHeightPx = topPadPx + bodyHeight + bottomPadPx;
        }
    }

    private static final class Entry {
        final Object layoutLock = new Object();
        final ReentrantLock renderLock = new ReentrantLock();
        volatile Doc doc;
        volatile boolean disposed;
        Bitmap scratch;
        byte[] rgba;
        int[] rowPixels;
    }

    private static TextPaint makePaint(float textSizePx) {
        TextPaint paint = new TextPaint(Paint.ANTI_ALIAS_FLAG | Paint.SUBPIXEL_TEXT_FLAG);
        paint.setColor(TEXT_COLOR);
        paint.setTextSize(textSizePx);
        paint.setTypeface(Typeface.create("sans-serif", Typeface.NORMAL));
        paint.setElegantTextHeight(true);
        return paint;
    }

    // ------------------------------------------------------------- shaping

    private static ChunkLayout getChunk(String chunkText, int widthPx, float textSizePx,
                                        float spacingMult, float spacingAddPx, TextPaint paint) {
        ChunkKey key = new ChunkKey(chunkText, widthPx, textSizePx, spacingMult, spacingAddPx);
        synchronized (CHUNK_CACHE_LOCK) {
            ChunkLayout cached = CHUNK_CACHE.get(key);
            if (cached != null) return cached;
        }

        String layoutText = chunkText.length() == 0 ? " " : chunkText;
        StaticLayout layout = StaticLayout.Builder
                .obtain(layoutText, 0, layoutText.length(), paint, widthPx)
                .setAlignment(Layout.Alignment.ALIGN_NORMAL)
                .setIncludePad(false)
                .setLineSpacing(spacingAddPx, spacingMult)
                .setBreakStrategy(Layout.BREAK_STRATEGY_SIMPLE)
                .setHyphenationFrequency(Layout.HYPHENATION_FREQUENCY_NONE)
                .setTextDirection(TextDirectionHeuristics.FIRSTSTRONG_LTR)
                .build();
        int height = layout.getHeight();
        if (height < 1) height = Math.round(textSizePx * 1.4f);
        ChunkLayout made = new ChunkLayout(chunkText, layout, height);

        synchronized (CHUNK_CACHE_LOCK) {
            ChunkLayout raced = CHUNK_CACHE.get(key);
            if (raced != null) return raced;
            CHUNK_CACHE.put(key, made);
            chunkCacheChars += chunkText.length();
            while ((CHUNK_CACHE.size() > CHUNK_CACHE_MAX_ENTRIES ||
                    chunkCacheChars > CHUNK_CACHE_MAX_CHARS) && CHUNK_CACHE.size() > 1) {
                Iterator<Map.Entry<ChunkKey, ChunkLayout>> it = CHUNK_CACHE.entrySet().iterator();
                Map.Entry<ChunkKey, ChunkLayout> eldest = it.next();
                if (eldest.getValue() == made) break;
                chunkCacheChars -= eldest.getKey().text.length();
                it.remove();
            }
        }
        return made;
    }

    private static int chooseChunkCut(String text, int pos, int n) {
        int limit = pos + CHUNK_TARGET;
        if (limit >= n) return n;

        // Prefer a line break just before the target size.
        int searchLo = Math.max(pos + 128, limit - 512);
        int nl = text.lastIndexOf('\n', limit - 1);
        if (nl >= searchLo) return nl + 1;

        // Otherwise a line break shortly after it.
        int fwd = text.indexOf('\n', limit);
        if (fwd >= 0 && fwd < limit + 768) return fwd + 1;

        // A single very long line: keep it whole so soft wrapping stays correct.
        int nextNl = text.indexOf('\n', limit);
        return nextNl >= 0 ? nextNl + 1 : n;
    }

    private static Doc buildDoc(String text, int widthPx, float textSizePx,
                                float spacingMult, float spacingAddPx) {
        TextPaint paint = makePaint(textSizePx);
        int n = text.length();
        ArrayList<ChunkLayout> chunks = new ArrayList<>();
        ArrayList<Integer> starts = new ArrayList<>();
        ArrayList<Integer> ends = new ArrayList<>();

        if (n == 0) {
            chunks.add(getChunk("", widthPx, textSizePx, spacingMult, spacingAddPx, paint));
            starts.add(0);
            ends.add(0);
        } else {
            int pos = 0;
            while (pos < n) {
                int cut = chooseChunkCut(text, pos, n);
                String chunkText = text.substring(pos, cut);
                chunks.add(getChunk(chunkText, widthPx, textSizePx, spacingMult, spacingAddPx, paint));
                starts.add(pos);
                ends.add(cut);
                pos = cut;
            }
        }

        int count = chunks.size();
        int[] chunkStart = new int[count];
        int[] chunkEnd = new int[count];
        int[] chunkTop = new int[count + 1];
        ChunkLayout[] arr = new ChunkLayout[count];
        int y = 0;
        for (int i = 0; i < count; i++) {
            ChunkLayout cl = chunks.get(i);
            arr[i] = cl;
            chunkStart[i] = starts.get(i);
            chunkEnd[i] = ends.get(i);
            chunkTop[i] = y;
            y += cl.height;
        }
        chunkTop[count] = y;

        int topPadPx = Math.max(2, Math.round(textSizePx * 0.30f));
        int bottomPadPx = Math.max(2, Math.round(textSizePx * 0.18f));
        return new Doc(text, widthPx, textSizePx, spacingMult, spacingAddPx,
                topPadPx, bottomPadPx, chunkStart, chunkEnd, chunkTop, arr);
    }

    // --------------------------------------------------------------- layout

    /**
     * Builds (or reuses) the chunked layout for a window handle.
     * Returns the total content height in pixels including top/bottom padding,
     * or -1 on failure.
     */
    public static int layout(int id, String text, int widthPx, float textSizePx,
                             float spacingMult, float spacingAddPx) {
        try {
            if (text == null) text = "";
            if (widthPx < 1) widthPx = 1;
            if (textSizePx < 1f) textSizePx = 1f;

            Entry entry = CACHE.get(id);
            if (entry == null) {
                Entry created = new Entry();
                Entry prev = CACHE.putIfAbsent(id, created);
                entry = prev != null ? prev : created;
            }

            synchronized (entry.layoutLock) {
                Doc current = entry.doc;
                if (current != null &&
                        current.widthPx == widthPx &&
                        current.textSizePx == textSizePx &&
                        current.spacingMult == spacingMult &&
                        current.spacingAddPx == spacingAddPx &&
                        current.text.equals(text)) {
                    return current.contentHeightPx;
                }
                Doc doc = buildDoc(text, widthPx, textSizePx, spacingMult, spacingAddPx);
                entry.doc = doc;
                return doc.contentHeightPx;
            }
        } catch (Throwable t) {
            return -1;
        }
    }

    // --------------------------------------------------------------- render

    /**
     * Draws the document slice [topPx, topPx + heightPx) into a viewW wide
     * image and returns straight-alpha RGBA bytes (top-down, 4 bytes/pixel),
     * or null on failure. The returned array is reused by the next call for
     * the same window handle; the caller must copy or consume it before
     * rendering again.
     */
    public static byte[] renderRgba(int id, int topPx, int heightPx, int viewW,
                                    int selStart, int selEnd, int caret, boolean drawCaret,
                                    int selColor, int caretColor) {
        Entry entry = CACHE.get(id);
        if (entry == null) return null;

        entry.renderLock.lock();
        try {
            if (entry.disposed) return null;
            Doc doc = entry.doc;
            if (doc == null || viewW < 1 || heightPx < 1) return null;
            if (topPx < 0) topPx = 0;
            if (heightPx > MAX_STRIP_HEIGHT) heightPx = MAX_STRIP_HEIGHT;

            int count = viewW * heightPx;
            Bitmap bitmap = entry.scratch;
            if (bitmap == null || bitmap.isRecycled() ||
                    bitmap.getWidth() != viewW || bitmap.getHeight() != heightPx) {
                if (bitmap != null && !bitmap.isRecycled()) bitmap.recycle();
                bitmap = Bitmap.createBitmap(viewW, heightPx, Bitmap.Config.ARGB_8888);
                entry.scratch = bitmap;
            } else {
                bitmap.eraseColor(0);
            }
            if (entry.rgba == null || entry.rgba.length != count * 4) {
                entry.rgba = new byte[count * 4];
            }
            if (entry.rowPixels == null || entry.rowPixels.length < viewW) {
                entry.rowPixels = new int[viewW];
            }

            Canvas canvas = new Canvas(bitmap);
            String text = doc.text;
            int len = text.length();

            int selA = -1;
            int selB = -1;
            if (selStart >= 0 && selEnd >= 0 && selStart != selEnd) {
                selA = Math.max(0, Math.min(Math.min(selStart, selEnd), len));
                selB = Math.max(0, Math.min(Math.max(selStart, selEnd), len));
            }
            int caretPos = (drawCaret && caret >= 0) ? Math.max(0, Math.min(caret, len)) : -1;

            int[] chunkTop = doc.chunkTop;
            int chunkCount = doc.chunks.length;
            int pad = doc.topPadPx;
            int visibleBottom = topPx + heightPx;

            // First chunk whose bottom passes the strip top.
            int first = chunkCount;
            int bodyTop = topPx - pad;
            int lo = 0;
            int hi = chunkCount - 1;
            while (lo <= hi) {
                int mid = (lo + hi) >>> 1;
                if (chunkTop[mid + 1] > bodyTop) {
                    first = mid;
                    hi = mid - 1;
                } else {
                    lo = mid + 1;
                }
            }

            Paint selectionPaint = null;
            Paint caretPaint = null;
            Path selectionPath = null;

            for (int i = first; i < chunkCount; i++) {
                int cTop = chunkTop[i];
                if (cTop >= visibleBottom - pad) break;

                ChunkLayout cl = doc.chunks[i];
                int start = doc.chunkStart[i];
                int end = doc.chunkEnd[i];
                int cLen = end - start;

                int save = canvas.save();
                canvas.translate(0, pad + cTop - topPx);

                if (selA >= 0) {
                    int a = Math.max(selA, start) - start;
                    int b = Math.min(selB, end) - start;
                    if (a < 0) a = 0;
                    if (b > cLen) b = cLen;
                    if (a < b) {
                        if (selectionPath == null) {
                            selectionPath = new Path();
                            selectionPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
                            selectionPaint.setStyle(Paint.Style.FILL);
                            selectionPaint.setColor(selColor);
                        }
                        selectionPath.reset();
                        cl.layout.getSelectionPath(a, b, selectionPath);
                        canvas.drawPath(selectionPath, selectionPaint);
                    }
                }

                cl.layout.draw(canvas);

                if (caretPos >= 0) {
                    boolean isLast = i == chunkCount - 1;
                    int lastCaret = isLast ? end : end - 1;
                    if (caretPos >= start && caretPos <= lastCaret) {
                        int cc = caretPos - start;
                        if (cc < 0) cc = 0;
                        if (cc > cLen) cc = cLen;
                        int lineCount = cl.layout.getLineCount();
                        if (lineCount > 0) {
                            int line = cl.layout.getLineForOffset(cc);
                            line = Math.max(0, Math.min(line, lineCount - 1));
                            float x = cl.layout.getPrimaryHorizontal(cc);
                            if (Float.isNaN(x)) x = cl.layout.getLineRight(line);
                            float lineTop = cl.layout.getLineTop(line);
                            float lineBottom = cl.layout.getLineBottom(line);
                            float caretWidth = Math.max(2f, doc.textSizePx * 0.11f);
                            if (caretPaint == null) {
                                caretPaint = new Paint();
                                caretPaint.setStyle(Paint.Style.FILL);
                                caretPaint.setColor(caretColor);
                            }
                            canvas.drawRect(x, lineTop, x + caretWidth, lineBottom, caretPaint);
                        }
                    }
                }

                canvas.restoreToCount(save);
            }

            // Convert ARGB ints to straight-alpha RGBA bytes row by row so no
            // full-size int[] is kept alive alongside the byte[]. Rows are
            // emitted bottom-up because Unity's Texture2D row 0 is the bottom
            // (UV v = 0), while the Canvas draws the strip top-down.
            byte[] out = entry.rgba;
            int[] row = entry.rowPixels;
            int outPos = 0;
            for (int y = heightPx - 1; y >= 0; y--) {
                bitmap.getPixels(row, 0, viewW, 0, y, viewW, 1);
                for (int x = 0; x < viewW; x++) {
                    int c = row[x];
                    out[outPos++] = (byte) ((c >> 16) & 0xFF);
                    out[outPos++] = (byte) ((c >> 8) & 0xFF);
                    out[outPos++] = (byte) (c & 0xFF);
                    out[outPos++] = (byte) ((c >>> 24) & 0xFF);
                }
            }
            return out;
        } catch (Throwable t) {
            return null;
        } finally {
            if (entry.disposed) {
                recycleScratch(entry);
            }
            entry.renderLock.unlock();
        }
    }

    // ------------------------------------------------------------ hit test

    /**
     * Maps a content pixel coordinate (x, y) to a UTF-16 offset in the text.
     * y is relative to the top of the layout content (including top padding).
     * Reads the published immutable Doc without taking any lock.
     */
    public static int hitTest(int id, float x, float y) {
        try {
            Entry entry = CACHE.get(id);
            if (entry == null) return -1;
            Doc doc = entry.doc;
            if (doc == null) return -1;
            String text = doc.text;
            int len = text.length();
            if (len == 0) return 0;

            float bodyY = y - doc.topPadPx;
            if (bodyY <= 0f) return 0;
            if (bodyY >= doc.bodyHeight) return len;

            int count = doc.chunks.length;
            int[] chunkTop = doc.chunkTop;
            int lo = 0;
            int hi = count - 1;
            int idx = 0;
            while (lo <= hi) {
                int mid = (lo + hi) >>> 1;
                if (chunkTop[mid] <= bodyY) {
                    idx = mid;
                    lo = mid + 1;
                } else {
                    hi = mid - 1;
                }
            }

            ChunkLayout cl = doc.chunks[idx];
            int start = doc.chunkStart[idx];
            int cLen = doc.chunkEnd[idx] - start;
            float localY = bodyY - chunkTop[idx];
            int lineCount = cl.layout.getLineCount();
            if (lineCount <= 0) return start;

            int line = cl.layout.getLineForVertical((int) localY);
            if (line < 0) line = 0;
            if (line >= lineCount) line = lineCount - 1;

            int offset = cl.layout.getOffsetForHorizontal(line, x);
            if (offset < 0) offset = 0;
            if (offset > cLen) offset = cLen;
            String chunkText = cl.text;
            if (offset > 0 && offset < chunkText.length() &&
                    Character.isLowSurrogate(chunkText.charAt(offset)) &&
                    Character.isHighSurrogate(chunkText.charAt(offset - 1))) {
                offset--;
            }
            return start + offset;
        } catch (Throwable t) {
            return -1;
        }
    }

    // -------------------------------------------------------------- dispose

    private static void recycleScratch(Entry entry) {
        if (entry.scratch != null) {
            if (!entry.scratch.isRecycled()) entry.scratch.recycle();
            entry.scratch = null;
        }
        entry.rgba = null;
        entry.rowPixels = null;
    }

    public static void dispose(int id) {
        Entry entry = CACHE.remove(id);
        if (entry == null) return;
        entry.disposed = true;
        entry.doc = null;
        // Never block the caller (Unity main thread) on a worker render in
        // progress: the render thread recycles the scratch buffers itself.
        if (entry.renderLock.tryLock()) {
            try {
                recycleScratch(entry);
            } finally {
                entry.renderLock.unlock();
            }
        }
    }

    public static void disposeAll() {
        for (Integer key : new ArrayList<>(CACHE.keySet())) {
            dispose(key);
        }
    }
}
