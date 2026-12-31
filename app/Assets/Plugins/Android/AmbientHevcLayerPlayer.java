import android.net.Uri;
import android.util.Log;

import androidx.media3.common.C;
import androidx.media3.common.DataReader;
import androidx.media3.common.Format;
import androidx.media3.common.util.ParsableByteArray;
import androidx.media3.datasource.DataSource;
import androidx.media3.datasource.DataSpec;
import androidx.media3.datasource.FileDataSource;
import androidx.media3.extractor.DefaultExtractorInput;
import androidx.media3.extractor.Extractor;
import androidx.media3.extractor.ExtractorInput;
import androidx.media3.extractor.ExtractorOutput;
import androidx.media3.extractor.PositionHolder;
import androidx.media3.extractor.SeekMap;
import androidx.media3.extractor.SeekPoint;
import androidx.media3.extractor.TrackOutput;
import androidx.media3.extractor.mp4.FragmentedMp4Extractor;
import androidx.media3.extractor.mp4.Mp4Extractor;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.IOException;
import java.io.RandomAccessFile;
import java.util.ArrayDeque;

/**
 * Multi-layer HEVC video engine ("своими силами").
 *
 * <p>Handles two HEVC stream shapes that the stock MediaCodec path cannot
 * render completely:
 * <ul>
 *   <li>HEVC with a separate alpha layer (two layers in one track): FFmpeg's
 *   multilayer HEVC decoder outputs YUVA; native renders the real alpha plane
 *   into the Unity RenderTexture so the existing source-alpha transparency
 *   works. The hardware base-layer decode (ExoPlayer) remains the clock and
 *   audio owner.</li>
 *   <li>MV-HEVC (two views, lhvC/vexu): FFmpeg decodes both views
 *   (view_ids=-1) and native packs them side-by-side; the existing SBS
 *   stereo shader shows real stereo. On Quest 3 the software decoder runs at
 *   about 29 fps for 4K24 MV-HEVC and ~110 fps for 720p60 alpha.</li>
 * </ul>
 *
 * <p>Demuxing uses Media3 extractors (Mp4Extractor / FragmentedMp4Extractor /
 * AmbientSeekableFragmentedMp4Extractor); samples are fed to native as
 * length-prefixed MP4 NALs with timestamps. Playback clock, pause, speed and
 * seeking stay synchronized with ExoPlayer's audio clock in AmbientMediaVideo.
 */
final class AmbientHevcLayerPlayer {
    private static final String TAG = "KuruPlayer";

    static final int MODE_NONE = 0;
    static final int MODE_ALPHA = 1;
    static final int MODE_MULTIVIEW = 2;

    private static final boolean NATIVE_AVAILABLE;

    static {
        boolean loaded = false;
        try {
            System.loadLibrary("ambient_hevc");
            loaded = true;
        } catch (Throwable t) {
            Log.w(TAG, "ambient_hevc native library unavailable: " + t);
        }
        NATIVE_AVAILABLE = loaded;
    }

    private static native boolean nativeOpen(int threads, int mode);
    private static native void nativeClose();
    private static native void nativeReset();
    private static native void nativeSetExtradata(byte[] data);
    private static native void nativeSendData(byte[] data, long ptsUs, boolean hasPts);
    private static native void nativeDrain();
    private static native int nativeQueuedFrames();
    private static native int nativeDisplayWidth();
    private static native int nativeDisplayHeight();
    private static native int nativeRenderWidth();
    private static native int nativeRenderHeight();
    private static native long nativeFrameCount();
    private static native long nativeShownCount();
    private static native long nativeBlitSkipped();
    private static native long nativeBlitCalls();
    private static native long nativeErrorCount();
    private static native boolean nativeFrameHasAlpha();
    private static native void nativeSetClock(long posUs, boolean playing, float speed);

    private static volatile boolean active;
    private static volatile boolean prepared;
    private static volatile int mode;
    private static volatile String error = "";

    private static volatile long clockUs;
    private static volatile boolean playing;
    private static volatile float speed = 1f;

    private static volatile long seekTargetUs = -1L;
    private static volatile long seekDurationUs;

    private static Thread worker;
    private static Mp4LayerDemuxer demuxer;
    private static volatile boolean stopWorker;

    // Tunables (0 = defaults), for adb settings sweeps:
    // kuru_hevc_threads / kuru_hevc_queue / kuru_hevc_lookahead_ms.
    private static volatile int confThreads;
    private static volatile int queueCap = 3;
    private static volatile long lookaheadUs = 600_000L;

    private AmbientHevcLayerPlayer() {
    }

    // ------------------------------------------------------------------
    // State queried by AmbientMediaVideo / MediaVideoBridge
    // ------------------------------------------------------------------

    static boolean isActive() {
        return active;
    }

    static boolean isPrepared() {
        return prepared;
    }

    static int mode() {
        return active ? mode : 0;
    }

    static String error() {
        return error;
    }

    static int displayWidth() {
        return active ? nativeDisplayWidth() : 0;
    }

    static int displayHeight() {
        return active ? nativeDisplayHeight() : 0;
    }

    static int renderWidth() {
        return active ? nativeRenderWidth() : 0;
    }

    static int renderHeight() {
        return active ? nativeRenderHeight() : 0;
    }

    static long frameCount() {
        return active ? nativeFrameCount() : 0L;
    }

    static long shownCount() {
        return active ? nativeShownCount() : 0L;
    }

    static long blitSkipped() {
        return active ? nativeBlitSkipped() : 0L;
    }

    static long blitCalls() {
        return active ? nativeBlitCalls() : 0L;
    }

    static long errorCount() {
        return active ? nativeErrorCount() : 0L;
    }

    static int queuedFrames() {
        return active ? nativeQueuedFrames() : 0;
    }

    static boolean frameHasAlpha() {
        return active && nativeFrameHasAlpha();
    }

    static void setClock(long posUs, boolean isPlaying, float playbackSpeed) {
        clockUs = posUs;
        playing = isPlaying;
        speed = playbackSpeed;
        if (active)
            nativeSetClock(posUs, isPlaying, playbackSpeed);
    }

    static void requestSeek(long targetUs, long durationUs) {
        seekDurationUs = durationUs > 0 ? durationUs : 0L;
        seekTargetUs = Math.max(0L, targetUs);
    }

    static void configure(int threads, int queue, int lookaheadMs) {
        if (threads > 0)
            confThreads = Math.max(1, Math.min(6, threads));
        if (queue > 0)
            queueCap = Math.max(1, Math.min(8, queue));
        if (lookaheadMs > 0)
            lookaheadUs = Math.max(150_000L, Math.min(3_000_000L, lookaheadMs * 1000L));
    }

    // ------------------------------------------------------------------
    // Probe (MP4 sample entry: hvcC layers / lhvC+vexu)
    // ------------------------------------------------------------------

    /**
     * Returns MODE_ALPHA for HEVC with a second (alpha) layer in hvcC,
     * MODE_MULTIVIEW for MV-HEVC (lhvC / vexu), or MODE_NONE.
     * Only local MP4 files are probed; everything else falls back to Media3.
     */
    static int probeMode(String path) {
        String local = toLocalPath(path);
        if (local == null)
            return MODE_NONE;
        File file = new File(local);
        if (!file.isFile())
            return MODE_NONE;
        RandomAccessFile raf = null;
        try {
            raf = new RandomAccessFile(file, "r");
            long len = raf.length();
            if (len < 32)
                return MODE_NONE;
            long pos = 0;
            while (pos + 8 <= len) {
                raf.seek(pos);
                long size = raf.readInt() & 0xffffffffL;
                int type = raf.readInt();
                int hdr = 8;
                if (size == 1L) {
                    if (pos + 16 > len)
                        break;
                    size = raf.readLong();
                    hdr = 16;
                } else if (size == 0L) {
                    size = len - pos;
                }
                if (size < hdr || pos + size > len)
                    break;
                if (type == fourcc("moov") && size <= 64L * 1024 * 1024) {
                    byte[] moov = new byte[(int) size];
                    raf.seek(pos);
                    raf.readFully(moov);
                    return parseMoovForHevcLayers(moov);
                }
                pos += size;
            }
            return MODE_NONE;
        } catch (Throwable t) {
            Log.w(TAG, "HEVC layer probe failed for " + path + ": " + t);
            return MODE_NONE;
        } finally {
            if (raf != null) {
                try {
                    raf.close();
                } catch (IOException ignored) {
                }
            }
        }
    }

    private static int fourcc(String s) {
        return (s.charAt(0) << 24) | (s.charAt(1) << 16) | (s.charAt(2) << 8) | s.charAt(3);
    }

    private static int parseMoovForHevcLayers(byte[] d) {
        int[] moov = findBox(d, 0, d.length, fourcc("moov"));
        if (moov == null)
            return MODE_NONE;
        int p = moov[0];
        int end = moov[0] + moov[1];
        while (p + 8 <= end) {
            int size = readInt(d, p);
            int type = readInt(d, p + 4);
            if (size < 8 || p + size > end)
                break;
            if (type == fourcc("trak")) {
                int r = parseTrakForHevcLayers(d, p + 8, p + size);
                if (r != MODE_NONE)
                    return r;
            }
            p += size;
        }
        return MODE_NONE;
    }

    private static int parseTrakForHevcLayers(byte[] d, int start, int end) {
        int[] mdia = findBox(d, start, end, fourcc("mdia"));
        if (mdia == null)
            return MODE_NONE;
        int p = mdia[0];
        int mdiaEnd = mdia[0] + mdia[1];
        boolean video = false;
        int[] minf = null;
        while (p + 8 <= mdiaEnd) {
            int size = readInt(d, p);
            int type = readInt(d, p + 4);
            if (size < 8 || p + size > mdiaEnd)
                break;
            if (type == fourcc("hdlr") && size >= 8 + 12) {
                try {
                    String handler = new String(d, p + 8 + 8, 4, "US-ASCII");
                    video = "vide".equals(handler);
                } catch (Throwable ignored) {
                }
            } else if (type == fourcc("minf")) {
                minf = new int[] { p + 8, size - 8 };
            }
            p += size;
        }
        if (!video || minf == null)
            return MODE_NONE;
        int[] stbl = findBox(d, minf[0], minf[0] + minf[1], fourcc("stbl"));
        if (stbl == null)
            return MODE_NONE;
        int[] stsd = findBox(d, stbl[0], stbl[0] + stbl[1], fourcc("stsd"));
        if (stsd == null)
            return MODE_NONE;
        // FullBox(4) + entry_count(4); inspect the first visual sample entry.
        int entry = stsd[0] + 8;
        int stsdEnd = stsd[0] + stsd[1];
        if (entry + 8 + 78 > stsdEnd)
            return MODE_NONE;
        int entrySize = readInt(d, entry);
        int entryType = readInt(d, entry + 4);
        if (entrySize < 86 || entry + entrySize > stsdEnd)
            return MODE_NONE;
        if (entryType != fourcc("hvc1") && entryType != fourcc("hev1"))
            return MODE_NONE;

        boolean hasLhvC = false;
        boolean hvcCExtraLayer = false;
        int child = entry + 8 + 78;
        int childEnd = entry + entrySize;
        while (child + 8 <= childEnd) {
            int size = readInt(d, child);
            int type = readInt(d, child + 4);
            if (size < 8 || child + size > childEnd)
                break;
            if (type == fourcc("lhvC")) {
                hasLhvC = true;
            } else if (type == fourcc("hvcC")) {
                hvcCExtraLayer = hvccHasHigherLayer(d, child + 8, child + size);
            }
            child += size;
        }
        if (hasLhvC)
            return MODE_MULTIVIEW;
        if (hvcCExtraLayer)
            return MODE_ALPHA;
        return MODE_NONE;
    }

    /** HEVCDecoderConfigurationRecord: does any parameter-set NAL use nuh_layer_id > 0? */
    private static boolean hvccHasHigherLayer(byte[] d, int start, int end) {
        if (end - start < 23)
            return false;
        int numArrays = d[start + 22] & 0xff;
        int p = start + 23;
        for (int i = 0; i < numArrays && p + 3 <= end; i++) {
            int nalType = d[p] & 0x3f;
            int numNalus = ((d[p + 1] & 0xff) << 8) | (d[p + 2] & 0xff);
            p += 3;
            for (int j = 0; j < numNalus && p + 2 <= end; j++) {
                int len = ((d[p] & 0xff) << 8) | (d[p + 1] & 0xff);
                p += 2;
                if (len < 2 || p + len > end)
                    return false;
                int b0 = d[p] & 0xff;
                int b1 = d[p + 1] & 0xff;
                int layerId = ((b0 & 1) << 5) | ((b1 >> 3) & 0x1f);
                if (layerId > 0 && (nalType == 33 || nalType == 34))
                    return true;
                p += len;
            }
        }
        return false;
    }

    private static int[] findBox(byte[] d, int start, int end, int type) {
        int p = start;
        while (p + 8 <= end) {
            int size = readInt(d, p);
            int t = readInt(d, p + 4);
            int hdr = 8;
            if (size == 1 && p + 16 <= end) {
                long large = readLong(d, p + 8);
                if (large < 16 || large > end - p)
                    return null;
                size = (int) large;
                hdr = 16;
            } else if (size == 0) {
                size = end - p;
            }
            if (size < hdr || p + size > end)
                return null;
            if (t == type)
                return new int[] { p + hdr, size - hdr };
            p += size;
        }
        return null;
    }

    private static int readInt(byte[] d, int p) {
        return ((d[p] & 0xff) << 24) | ((d[p + 1] & 0xff) << 16) |
                ((d[p + 2] & 0xff) << 8) | (d[p + 3] & 0xff);
    }

    private static long readLong(byte[] d, int p) {
        return ((long) readInt(d, p) << 32) | (readInt(d, p + 4) & 0xffffffffL);
    }

    // ------------------------------------------------------------------
    // Open / worker thread
    // ------------------------------------------------------------------

    static boolean open(String path, int modeValue) {
        close();
        String local = toLocalPath(path);
        if (local == null) {
            error = "layer HEVC requires a local file";
            return false;
        }
        if (modeValue != MODE_ALPHA && modeValue != MODE_MULTIVIEW) {
            error = "unsupported layer mode";
            return false;
        }
        if (!NATIVE_AVAILABLE) {
            error = "ambient_hevc native library unavailable";
            return false;
        }
        error = "";
        prepared = false;
        mode = modeValue;
        clockUs = 0;
        playing = false;
        speed = 1f;
        seekTargetUs = -1L;
        seekDurationUs = 0;
        stopWorker = false;
        int cpus = Runtime.getRuntime().availableProcessors();
        int threads = confThreads > 0 ? confThreads : Math.max(2, Math.min(4, cpus - 1));
        if (!nativeOpen(threads, modeValue)) {
            error = "native open failed";
            mode = 0;
            Log.e(TAG, "HEVC layer: " + error);
            return false;
        }
        demuxer = new Mp4LayerDemuxer(local);
        active = true;
        worker = new Thread(new Runnable() {
            @Override
            public void run() {
                workerLoop();
            }
        }, "KuruHevcLayerDecode");
        worker.start();
        Log.i(TAG, "HEVC layer open " + local + " mode=" + modeValue + " threads=" + threads
                + " queue=" + queueCap + " lookahead=" + (lookaheadUs / 1000L) + "ms");
        return true;
    }

    private static void fail(String message) {
        error = message;
        Log.e(TAG, "HEVC layer error: " + message);
    }

    private static void workerLoop() {
        try {
            demuxer.open();
        } catch (Throwable t) {
            fail("demux open: " + t);
            return;
        }
        Au held = null;
        boolean eof = false;
        boolean loggedErrors = false;
        while (!stopWorker) {
            long seek = seekTargetUs;
            if (seek >= 0L) {
                long duration = seekDurationUs;
                seekTargetUs = -1L;
                held = null;
                eof = false;
                nativeReset();
                try {
                    demuxer.seek(seek, duration);
                } catch (Throwable t) {
                    fail("seek: " + t);
                    return;
                }
                Log.i(TAG, "HEVC layer seek " + (seek / 1000L) + " ms");
                continue;
            }
            if (eof) {
                sleepQuiet(12);
                continue;
            }
            // Wait while the native frame queue is full (bounded memory).
            if (nativeQueuedFrames() >= queueCap) {
                sleepQuiet(4);
                continue;
            }
            Au au = held;
            held = null;
            if (au == null) {
                try {
                    au = demuxer.nextAccessUnit();
                } catch (Throwable t) {
                    fail("demux: " + t);
                    return;
                }
                if (au == null) {
                    nativeDrain();
                    eof = true;
                    continue;
                }
            }
            // Keep decode lookahead bounded relative to the ExoPlayer clock.
            // When paused, clockUs stops and decode settles at the current frame.
            if (!playing && nativeQueuedFrames() >= 1) {
                held = au;
                sleepQuiet(8);
                continue;
            }
            if (au.ptsUs > clockUs + lookaheadUs) {
                held = au;
                sleepQuiet(6);
                continue;
            }
            nativeSendData(au.data, au.ptsUs, true);
            if (!prepared) {
                int w = nativeRenderWidth();
                int h = nativeRenderHeight();
                if (w > 0 && h > 0 && nativeDisplayWidth() > 0) {
                    prepared = true;
                    Log.i(TAG, "HEVC layer ready render=" + w + "x" + h
                            + " perEye=" + nativeDisplayWidth() + "x" + nativeDisplayHeight()
                            + " mode=" + mode);
                }
            }
            if (!loggedErrors && nativeErrorCount() > 0) {
                loggedErrors = true;
                Log.w(TAG, "HEVC layer decode errors=" + nativeErrorCount());
            }
        }
    }

    private static void sleepQuiet(long ms) {
        try {
            Thread.sleep(ms);
        } catch (InterruptedException ignored) {
        }
    }

    static void close() {
        stopWorker = true;
        seekTargetUs = -1L;
        Thread t = worker;
        worker = null;
        if (t != null) {
            try {
                t.join(3000);
            } catch (InterruptedException ignored) {
            }
            if (t.isAlive())
                t.interrupt();
        }
        Mp4LayerDemuxer d = demuxer;
        demuxer = null;
        if (d != null) {
            try {
                d.close();
            } catch (Throwable ignored) {
            }
        }
        if (active) {
            nativeClose();
            active = false;
        }
        prepared = false;
        mode = 0;
    }

    private static String toLocalPath(String path) {
        if (path == null || path.isEmpty())
            return null;
        if (path.startsWith("content://") || path.startsWith("http://") || path.startsWith("https://"))
            return null;
        if (path.startsWith("file://"))
            return Uri.parse(path).getPath();
        if (path.startsWith("/"))
            return path;
        return null;
    }

    // ------------------------------------------------------------------
    // MP4 demuxer (Media3 extractors)
    // ------------------------------------------------------------------

    private static final class Au {
        final byte[] data;
        final long ptsUs;

        Au(byte[] data, long ptsUs) {
            this.data = data;
            this.ptsUs = ptsUs;
        }
    }

    private static final class Mp4LayerDemuxer {
        private final String path;
        private long totalLength;
        private DataSource ds;
        private ExtractorInput input;
        private Extractor extractor;
        private SeekMap seekMap;
        private VideoTrackOutput videoOut;
        private final ArrayDeque<Au> pending = new ArrayDeque<Au>();
        private final PositionHolder positionHolder = new PositionHolder();
        private boolean loggedFormat;
        private boolean extraSet;
        private boolean opened;

        Mp4LayerDemuxer(String path) {
            this.path = path;
        }

        private DataSource openFileDataSource(long position) throws IOException {
            File file = new File(path);
            FileDataSource source = new FileDataSource();
            source.open(new DataSpec(Uri.fromFile(file), position, C.LENGTH_UNSET));
            return source;
        }

        private void openAt(long position) throws IOException {
            if (ds != null) {
                try {
                    ds.close();
                } catch (IOException ignored) {
                }
            }
            ds = openFileDataSource(position);
            input = new DefaultExtractorInput(ds, position, totalLength);
        }

        private boolean sniff(Extractor candidate) throws IOException {
            DataSource probe = openFileDataSource(0L);
            try {
                ExtractorInput in = new DefaultExtractorInput(probe, 0L, totalLength);
                return candidate.sniff(in);
            } finally {
                try {
                    probe.close();
                } catch (IOException ignored) {
                }
            }
        }

        void open() throws Exception {
            totalLength = new File(path).length();
            if (totalLength < 32)
                throw new IOException("file too small");
            Extractor chosen = new AmbientSeekableFragmentedMp4Extractor(path);
            if (!sniff(chosen)) {
                chosen = new FragmentedMp4Extractor();
                if (!sniff(chosen)) {
                    chosen = new Mp4Extractor();
                    if (!sniff(chosen))
                        throw new IOException("not an MP4 stream");
                }
            }
            extractor = chosen;
            openAt(0L);
            LayerOutput output = new LayerOutput();
            extractor.init(output);
            opened = true;
            Log.i(TAG, "HEVC layer demuxer " + extractor.getClass().getSimpleName()
                    + " length=" + totalLength);
        }

        Au nextAccessUnit() throws Exception {
            if (!pending.isEmpty())
                return pending.poll();
            int reads = 0;
            while (pending.isEmpty() && reads < 20000) {
                reads++;
                int result = extractor.read(input, positionHolder);
                if (!pending.isEmpty())
                    return pending.poll();
                if (result == Extractor.RESULT_SEEK) {
                    openAt(positionHolder.position);
                    continue;
                }
                if (result == Extractor.RESULT_END_OF_INPUT)
                    return null;
            }
            return pending.poll();
        }

        void seek(long targetUs, long durationUs) throws Exception {
            if (!opened)
                throw new IOException("extractor not open");
            pending.clear();
            if (videoOut != null)
                videoOut.buffer.reset();
            if (seekMap != null && seekMap.isSeekable()) {
                SeekMap.SeekPoints points = seekMap.getSeekPoints(Math.max(0L, targetUs));
                SeekPoint point = points.first;
                openAt(point.position);
                extractor.seek(point.position, point.timeUs);
                Log.i(TAG, "HEVC layer seek target=" + (targetUs / 1000L) + "ms pos=" + point.position
                        + " pts=" + (point.timeUs / 1000L) + "ms");
                return;
            }
            // Non-indexed fragmented MP4: restart from the first fragment.
            // Native drops already-past frames against the shared clock.
            openAt(0L);
            extractor.seek(0L, 0L);
            Log.i(TAG, "HEVC layer seek fallback from start target=" + (targetUs / 1000L) + "ms");
        }

        void close() {
            pending.clear();
            if (extractor != null) {
                try {
                    extractor.release();
                } catch (Throwable ignored) {
                }
                extractor = null;
            }
            if (ds != null) {
                try {
                    ds.close();
                } catch (IOException ignored) {
                }
                ds = null;
            }
            opened = false;
        }

        private final class LayerOutput implements ExtractorOutput {
            private TrackOutput videoTrack;
            private final TrackOutput dummyTrack = new DummyTrackOutput();

            @Override
            public TrackOutput track(int id, int type) {
                if (type == C.TRACK_TYPE_VIDEO && videoTrack == null) {
                    videoOut = new VideoTrackOutput();
                    videoTrack = videoOut;
                    return videoTrack;
                }
                return dummyTrack;
            }

            @Override
            public void endTracks() {
            }

            @Override
            public void seekMap(SeekMap map) {
                seekMap = map;
            }
        }

        private final class VideoTrackOutput implements TrackOutput {
            final ByteArrayOutputStream buffer = new ByteArrayOutputStream(256 * 1024);
            boolean formatSet;

            @Override
            public void format(Format format) {
                if (format == null)
                    return;
                if (!loggedFormat) {
                    loggedFormat = true;
                    Log.i(TAG, "HEVC layer video mime=" + format.sampleMimeType + " codec=" + format.codecs
                            + " " + format.width + "x" + format.height + " initData="
                            + (format.initializationData != null ? format.initializationData.size() : 0));
                }
                if (!extraSet && format.initializationData != null && !format.initializationData.isEmpty()) {
                    int total = 0;
                    for (byte[] d : format.initializationData)
                        total += d != null ? d.length : 0;
                    if (total > 0) {
                        byte[] extra = new byte[total];
                        int pos = 0;
                        for (byte[] d : format.initializationData) {
                            if (d == null)
                                continue;
                            System.arraycopy(d, 0, extra, pos, d.length);
                            pos += d.length;
                        }
                        extraSet = true;
                        nativeSetExtradata(extra);
                    }
                }
                formatSet = true;
            }

            @Override
            public int sampleData(DataReader in, int length, boolean allowEndOfInput, int sampleDataPart)
                    throws IOException {
                byte[] tmp = new byte[length];
                int read = 0;
                while (read < length) {
                    int n = in.read(tmp, read, length - read);
                    if (n <= 0)
                        break;
                    read += n;
                }
                if (read > 0)
                    buffer.write(tmp, 0, read);
                return read;
            }

            @Override
            public void sampleData(ParsableByteArray data, int length, int sampleDataPart) {
                byte[] tmp = new byte[length];
                data.readBytes(tmp, 0, length);
                buffer.write(tmp, 0, length);
            }

            @Override
            public void sampleMetadata(long timeUs, int flags, int size, int offset,
                                       CryptoData cryptoData) {
                byte[] bytes = buffer.toByteArray();
                buffer.reset();
                if (bytes.length > 0)
                    pending.add(new Au(bytes, timeUs));
            }
        }
    }

    private static final class DummyTrackOutput implements TrackOutput {
        @Override
        public void format(Format format) {
        }

        @Override
        public int sampleData(DataReader input, int length, boolean allowEndOfInput, int sampleDataPart)
                throws IOException {
            byte[] tmp = new byte[Math.min(length, 64 * 1024)];
            int left = length;
            while (left > 0) {
                int n = input.read(tmp, 0, Math.min(tmp.length, left));
                if (n <= 0)
                    break;
                left -= n;
            }
            return length;
        }

        @Override
        public void sampleData(ParsableByteArray data, int length, int sampleDataPart) {
            data.skipBytes(length);
        }

        @Override
        public void sampleMetadata(long timeUs, int flags, int size, int offset, CryptoData cryptoData) {
        }
    }
}
