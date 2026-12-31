import android.net.Uri;
import android.util.Log;

import androidx.media3.common.C;
import androidx.media3.common.DataReader;
import androidx.media3.common.Format;
import androidx.media3.common.util.ParsableByteArray;
import androidx.media3.datasource.DataSource;
import androidx.media3.datasource.DataSpec;
import androidx.media3.datasource.DefaultHttpDataSource;
import androidx.media3.datasource.FileDataSource;
import androidx.media3.extractor.DefaultExtractorInput;
import androidx.media3.extractor.Extractor;
import androidx.media3.extractor.ExtractorInput;
import androidx.media3.extractor.ExtractorOutput;
import androidx.media3.extractor.PositionHolder;
import androidx.media3.extractor.SeekMap;
import androidx.media3.extractor.SeekPoint;
import androidx.media3.extractor.TrackOutput;
import androidx.media3.extractor.mkv.MatroskaExtractor;

import java.io.ByteArrayOutputStream;
import java.io.DataOutputStream;
import java.io.File;
import java.io.IOException;
import java.io.RandomAccessFile;
import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;

/**
 * Native H.264 MVC video engine for Blu-ray 3D ISO (SSIF) and MVC MKV.
 *
 * <p>The video stream is demuxed on a worker thread into Annex-B access units
 * (ISO SSIF: TS/PES demuxer; MKV: Media3 MatroskaExtractor) and decoded by the
 * altc264 C library (third_party/altc264). altc264 returns one packed SBS
 * frame per access unit; ambient_mvc.cpp converts/queues it and blits it into
 * the Unity RenderTexture on the GL thread, driven by the audio ExoPlayer
 * position supplied from the C# tick. Audio, pause, speed and seeking remain
 * owned by Media3/ExoPlayer in AmbientMediaVideo.
 */
final class AmbientMvcPlayer {
    private static final String TAG = "KuruPlayer";

    static {
        System.loadLibrary("altc264");
        System.loadLibrary("ambient_mvc");
    }

    private static native boolean nativeOpen(int threads);
    private static native void nativeClose();
    private static native void nativeReset();
    private static native void nativeSetExtradata(byte[] data);
    private static native void nativeSendData(byte[] data, long ptsUs, boolean hasPts);
    private static native void nativeDrain();
    private static native int nativeQueuedFrames();
    private static native int nativeWidth();
    private static native int nativeHeight();
    private static native long nativeFrameCount();
    private static native long nativeShownCount();
    private static native long nativeBlitSkipped();
    private static native long nativeBlitCalls();
    private static native long nativeErrorCount();
    private static native void nativeSetClock(long posUs, boolean playing, float speed);

    private static volatile boolean active;
    private static volatile boolean prepared;
    private static volatile String error = "";
    private static volatile int displayWidth;
    private static volatile int displayHeight;
    private static volatile int renderWidth;
    private static volatile int renderHeight;
    /** Total duration from the Blu-ray playlist when ExoPlayer cannot tell it. */
    private static volatile long durationMs;

    private static volatile long clockUs;
    private static volatile boolean playing;
    private static volatile float speed = 1f;

    private static volatile long seekTargetUs = -1L;
    private static volatile long seekDurationUs;

    // PGS records captured by the ISO SSIF demuxer while it reads video
    // packets. Keeping the records in the same pass avoids a second full
    // scan of a multi-gigabyte ISO (which on TorrServe blocked playback).
    private static final Object PGS_LOCK = new Object();
    private static final ByteArrayOutputStream PGS_RECORDS =
            new ByteArrayOutputStream(256 * 1024);
    private static final int PGS_RECORDS_LIMIT = 64 * 1024 * 1024;

    private static void resetPgsRecords() {
        synchronized (PGS_LOCK) {
            PGS_RECORDS.reset();
        }
    }

    private static void publishPgsRecords(byte[] chunk) {
        if (chunk == null || chunk.length == 0)
            return;
        synchronized (PGS_LOCK) {
            if (PGS_RECORDS.size() + chunk.length <= PGS_RECORDS_LIMIT)
                PGS_RECORDS.write(chunk, 0, chunk.length);
        }
    }

    static byte[] takePgsRecords() {
        synchronized (PGS_LOCK) {
            if (PGS_RECORDS.size() == 0)
                return new byte[0];
            byte[] out = PGS_RECORDS.toByteArray();
            PGS_RECORDS.reset();
            return out;
        }
    }

    private static Thread worker;
    private static MvcDemuxer demuxer;
    private static volatile boolean stopWorker;

    // Tunables (0 = auto/defaults). Configured from Settings.Global keys
    // "kuru_mvc_threads", "kuru_mvc_queue", "kuru_mvc_lookahead_ms" so device
    // tests can sweep them with `adb shell settings put global ...`.
    private static volatile int confThreads;
    private static volatile int queueCap = 8;
    private static volatile long lookaheadUs = 2_000_000L;

    private AmbientMvcPlayer() {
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

    static String error() {
        return error;
    }

    static int displayWidth() {
        return displayWidth;
    }

    static int displayHeight() {
        return displayHeight;
    }

    static int renderWidth() {
        return renderWidth;
    }

    static int renderHeight() {
        return renderHeight;
    }

    static long durationMs() {
        return durationMs;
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

    static int queuedFrames() {
        return active ? nativeQueuedFrames() : 0;
    }

    static void configure(int threads, int queue, int lookaheadMs) {
        confThreads = threads > 0 ? Math.max(1, Math.min(12, threads)) : 0;
        queueCap = queue > 0 ? Math.max(2, Math.min(40, queue)) : 8;
        lookaheadUs = (lookaheadMs > 0 ? Math.max(250, Math.min(10000, lookaheadMs)) : 2000)
                * 1000L;
    }

    static long errorCount() {
        return active ? nativeErrorCount() : 0L;
    }

    static void setClock(long positionUs, boolean isPlaying, float playbackSpeed) {
        clockUs = positionUs;
        playing = isPlaying;
        speed = playbackSpeed;
        if (active)
            nativeSetClock(positionUs, isPlaying, playbackSpeed);
    }

    static void requestSeek(long targetUs, long durationUs) {
        seekDurationUs = durationUs > 0 ? durationUs : 0L;
        seekTargetUs = Math.max(0L, targetUs);
    }

    // ------------------------------------------------------------------
    // Probe
    // ------------------------------------------------------------------

    static boolean probe(String path) {
        return probe(path, -1);
    }

    static boolean probe(String path, int isoTitleIndex) {
        String local = toLocalPath(path);
        boolean remote = local == null && AmbientRemote.isHttp(path);
        if (local == null && !remote)
            return false;
        String target = local != null ? local : path;
        String name = local != null ? local : AmbientRemote.fileName(path);
        String lower = name.toLowerCase(Locale.ROOT);
        try {
            if (lower.endsWith(".iso"))
                return probeIso(target, remote, isoTitleIndex);
            // MVC is H.264 Multiview (Blu-ray 3D). WebM/VP9/AV1 files never
            // carry MVC and probing compressed VP9 bytes for H.264 NAL start
            // codes gave false positives (the "MVC" decoder then failed on a
            // normal WebM). Only Matroska .mkv can hold an MVC pair.
            if (lower.endsWith(".mkv"))
                return probeMkv(target, remote);
        } catch (Throwable t) {
            Log.w(TAG, "MVC probe failed for " + path + ": " + t);
        }
        return false;
    }

    private static boolean probeIso(String path, boolean remote, int isoTitleIndex) {
        RandomAccessFile raf = null;
        AmbientHttpSource http = null;
        AmbientIsoImage image = null;
        try {
            if (remote) {
                http = new AmbientHttpSource(path);
                image = new AmbientIsoImage(http, true, isoTitleIndex);
            } else {
                raf = new RandomAccessFile(path, "r");
                image = new AmbientIsoImage(raf, true, isoTitleIndex);
            }
            boolean ssif = image.usedSsif();
            Log.i(TAG, "MVC probe ISO " + path + ": " + image.describe() + " ssif=" + ssif);
            return ssif;
        } catch (Throwable t) {
            Log.i(TAG, "MVC probe ISO not applicable " + path + ": " + t);
            return false;
        } finally {
            if (image != null)
                image.close();
            else if (raf != null) {
                try {
                    raf.close();
                } catch (IOException ignored) {
                }
            } else if (http != null) {
                http.close();
            }
        }
    }

    private static final class ProbeTrack implements TrackOutput {
        final boolean video;
        boolean found;
        boolean sampleDone;
        boolean notAvc;
        String codecLabel = "";
        final ByteArrayOutputStream buffer = new ByteArrayOutputStream();

        ProbeTrack(boolean video) {
            this.video = video;
        }

        @Override
        public void format(Format format) {
            if (!video || format == null)
                return;
            String mime = format.sampleMimeType == null ? "" : format.sampleMimeType.toLowerCase(Locale.ROOT);
            codecLabel = mime + (format.codecs == null ? "" : " " + format.codecs);
            boolean avc = mime.equals("video/avc") || mime.equals("video/x-h264")
                    || mime.equals("video/h264");
            if (!avc) {
                // VP9/AV1/HEVC/MPEG2 etc. cannot contain H.264 MVC; stop the
                // probe instead of scanning their compressed bytes for NALs.
                notAvc = true;
                return;
            }
            if (format.initializationData != null) {
                for (byte[] data : format.initializationData) {
                    if (containsMvcNal(data, data.length))
                        found = true;
                }
            }
        }

        @Override
        public int sampleData(DataReader input, int length, boolean allowEndOfInput, int sampleDataPart)
                throws IOException {
            if (!video || notAvc) {
                // Dummy/non-AVC track: consume without buffering.
                byte[] tmp = new byte[Math.min(length, 64 * 1024)];
                int remaining = length;
                int total = 0;
                while (remaining > 0) {
                    int n = input.read(tmp, 0, Math.min(tmp.length, remaining));
                    if (n <= 0)
                        break;
                    remaining -= n;
                    total += n;
                }
                return total;
            }
            byte[] tmp = new byte[length];
            int read = 0;
            while (read < length) {
                int n = input.read(tmp, read, length - read);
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
            if (!video || notAvc) {
                data.skipBytes(length);
                return;
            }
            byte[] tmp = new byte[length];
            data.readBytes(tmp, 0, length);
            buffer.write(tmp, 0, length);
        }

        @Override
        public void sampleMetadata(long timeUs, int flags, int size, int offset,
                                   CryptoData cryptoData) {
            if (!video || notAvc)
                return;
            byte[] data = buffer.toByteArray();
            buffer.reset();
            if (containsMvcNal(data, data.length))
                found = true;
            sampleDone = true;
        }
    }

    private static final class ProbeSink implements ExtractorOutput {
        final ProbeTrack video = new ProbeTrack(true);
        final ProbeTrack dummy = new ProbeTrack(false);

        @Override
        public TrackOutput track(int id, int type) {
            return type == C.TRACK_TYPE_VIDEO ? video : dummy;
        }

        @Override
        public void endTracks() {
        }

        @Override
        public void seekMap(SeekMap seekMap) {
        }
    }

    private static DataSource openFileDataSource(String path, boolean remote, long position)
            throws IOException {
        if (remote) {
            DataSource source = new DefaultHttpDataSource.Factory()
                    .setConnectTimeoutMs(15000)
                    .setReadTimeoutMs(30000)
                    .setAllowCrossProtocolRedirects(true)
                    .createDataSource();
            source.open(new DataSpec(Uri.parse(path), position, C.LENGTH_UNSET));
            return source;
        }
        File file = new File(path);
        FileDataSource source = new FileDataSource();
        source.open(new DataSpec(Uri.fromFile(file), position, C.LENGTH_UNSET));
        return source;
    }

    private static boolean probeMkv(String path, boolean remote) {
        DataSource ds = null;
        try {
            long length = remote ? AmbientHttpSource.probeLength(path) : new File(path).length();
            ds = openFileDataSource(path, remote, 0L);
            ExtractorInput input = new DefaultExtractorInput(ds, 0L, length);
            MatroskaExtractor extractor = new MatroskaExtractor();
            if (!extractor.sniff(input)) {
                ds.close();
                return false;
            }
            ProbeSink sink = new ProbeSink();
            extractor.init(sink);
            PositionHolder ph = new PositionHolder();
            int reads = 0;
            while (!sink.video.sampleDone && !sink.video.found && !sink.video.notAvc && reads < 400) {
                reads++;
                int result = extractor.read(input, ph);
                if (result == Extractor.RESULT_SEEK) {
                    ds.close();
                    ds = openFileDataSource(path, remote, ph.position);
                    input = new DefaultExtractorInput(ds, ph.position, length);
                } else if (result == Extractor.RESULT_END_OF_INPUT) {
                    break;
                }
            }
            boolean found = sink.video.found && !sink.video.notAvc;
            if (sink.video.notAvc)
                Log.i(TAG, "MVC probe MKV " + path + ": skipped non-AVC codec " + sink.video.codecLabel);
            else
                Log.i(TAG, "MVC probe MKV " + path + ": mvc=" + found + " codec=" + sink.video.codecLabel);
            extractor.release();
            ds.close();
            return found;
        } catch (Throwable t) {
            Log.i(TAG, "MVC probe MKV not applicable " + path + ": " + t);
            try {
                if (ds != null)
                    ds.close();
            } catch (Throwable ignored) {
            }
            return false;
        }
    }

    private static boolean containsMvcNal(byte[] data, int length) {
        if (data == null || length < 5)
            return false;
        for (int pos = 0; pos + 4 <= length; pos++) {
            if (data[pos] == 0 && data[pos + 1] == 0 && data[pos + 2] == 1) {
                int header = pos + 3;
                if (header < length) {
                    int type = data[header] & 0x1f;
                    if (type == 15 || type == 20)
                        return true;
                }
                pos = header;
            }
        }
        return false;
    }

    // ------------------------------------------------------------------
    // Open / worker thread
    // ------------------------------------------------------------------

    static boolean open(String path) {
        return open(path, -1);
    }

    static boolean open(String path, int isoTitleIndex) {
        close();
        String local = toLocalPath(path);
        boolean remote = local == null && AmbientRemote.isHttp(path);
        if (local == null && !remote) {
            error = "MVC requires a local file or HTTP source";
            return false;
        }
        String target = local != null ? local : path;
        String name = local != null ? local : AmbientRemote.fileName(path);
        error = "";
        prepared = false;
        displayWidth = displayHeight = renderWidth = renderHeight = 0;
        durationMs = 0L;
        clockUs = 0;
        playing = false;
        speed = 1f;
        seekTargetUs = -1L;
        seekDurationUs = 0;
        stopWorker = false;
        resetPgsRecords();
        int cpus = Runtime.getRuntime().availableProcessors();
        int threads = confThreads > 0 ? confThreads
                : Math.max(2, Math.min(6, cpus - 1));
        if (!nativeOpen(threads)) {
            error = "altc264 open failed";
            Log.e(TAG, error);
            return false;
        }
        String lower = name.toLowerCase(Locale.ROOT);
        if (lower.endsWith(".iso"))
            demuxer = new IsoSsvDemuxer(target, remote, isoTitleIndex);
        else
            demuxer = new MkvMvcDemuxer(target, remote);
        active = true;
        worker = new Thread(new Runnable() {
            @Override
            public void run() {
                workerLoop();
            }
        }, "KuruMvcDecode");
        worker.start();
        Log.i(TAG, "MVC open " + target + " threads=" + threads + " queue=" + queueCap
                + " lookahead=" + (lookaheadUs / 1000L) + "ms" + (remote ? " remote=1" : ""));
        return true;
    }

    private static void fail(String message) {
        error = message;
        Log.e(TAG, "MVC error: " + message);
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
                Log.i(TAG, "MVC seek " + (seek / 1000L) + " ms");
                continue;
            }

            if (eof) {
                sleepQuiet(15);
                continue;
            }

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

            // Limit decoded lookahead to two seconds (or a small frame queue)
            // ahead of the audio clock. This keeps memory bounded and makes
            // pause/seek responsive without extra timing threads.
            if (au.ptsUs > clockUs + lookaheadUs) {
                held = au;
                sleepQuiet(8);
                continue;
            }

            nativeSendData(au.data, au.ptsUs, true);

            if (!prepared) {
                int w = nativeWidth();
                int h = nativeHeight();
                if (w > 0 && h > 0) {
                    renderWidth = w;
                    renderHeight = h;
                    displayWidth = w / 2;
                    displayHeight = h;
                    prepared = true;
                    Log.i(TAG, "MVC ready packed=" + w + "x" + h
                            + " perEye=" + displayWidth + "x" + displayHeight
                            + " frame=" + nativeFrameCount());
                }
            }

            if (!loggedErrors && nativeErrorCount() > 0) {
                loggedErrors = true;
                Log.w(TAG, "MVC decode errors=" + nativeErrorCount());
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
        MvcDemuxer d = demuxer;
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
        resetPgsRecords();
        prepared = false;
        displayWidth = displayHeight = renderWidth = renderHeight = 0;
        durationMs = 0L;
    }

    // ------------------------------------------------------------------
    // Demuxer abstraction
    // ------------------------------------------------------------------

    private static final class Au {
        final byte[] data;
        final long ptsUs;

        Au(byte[] data, long ptsUs) {
            this.data = data;
            this.ptsUs = ptsUs;
        }
    }

    private interface MvcDemuxer {
        void open() throws Exception;

        Au nextAccessUnit() throws Exception;

        void seek(long targetUs, long durationUs) throws Exception;

        void close();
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

    // ==================================================================
    // ISO SSIF (BDMV/STREAM/SSIF/*.ssif exposed as a virtual 188-byte TS)
    // ==================================================================

    private static final class IsoSsvDemuxer implements MvcDemuxer {
        private static final int TS_PACKET_SIZE = 188;
        private static final int CHUNK_PACKETS = 512;

        private final String path;
        private final boolean remote;
        private final int titleIndex;
        private AmbientIsoImage image;
        private long streamLength;
        private long imagePos;
        private byte[] readBuf;
        private int bufPos;
        private int bufLen;

        private int pmtPid = -1;
        private int basePid = -1;
        private int depPid = -1;
        private int pgsPid = -1;
        private boolean loggedPids;

        private final Map<Integer, ByteArrayOutputStream> activePes = new LinkedHashMap<Integer, ByteArrayOutputStream>();
        private final Map<Long, PendingIsoAu> pending = new LinkedHashMap<Long, PendingIsoAu>();
        private final ArrayDeque<Au> ready = new ArrayDeque<Au>();
        private long streamStartPtsUs = -1L;

        // PGS (Blu-ray bitmap subtitles) are carried in the base-view extents
        // of the SSIF that the MVC demuxer already reads sequentially. Parse
        // them in this pass instead of opening a second full-ISO stream.
        private ByteArrayOutputStream pgsPes;
        private ByteArrayOutputStream pgsChunk;
        private DataOutputStream pgsOut;
        private final ByteArrayOutputStream pgsPending = new ByteArrayOutputStream(64 * 1024);
        private final long[] pgsPendingPtsUs = new long[]{-1L};
        private final int[] pgsRecordCount = new int[]{0};

        IsoSsvDemuxer(String path, boolean remote) {
            this(path, remote, -1);
        }

        IsoSsvDemuxer(String path, boolean remote, int titleIndex) {
            this.path = path;
            this.remote = remote;
            this.titleIndex = titleIndex;
        }

        @Override
        public void open() throws Exception {
            if (remote) {
                AmbientHttpSource http = new AmbientHttpSource(path);
                try {
                    image = new AmbientIsoImage(http, true, titleIndex);
                } catch (Throwable t) {
                    http.close();
                    throw new IOException("remote ISO MVC open failed: " + t.getMessage(), t);
                }
            } else {
                RandomAccessFile raf = new RandomAccessFile(path, "r");
                try {
                    image = new AmbientIsoImage(raf, true, titleIndex);
                } catch (Throwable t) {
                    try {
                        raf.close();
                    } catch (IOException ignored) {
                    }
                    throw new IOException("ISO MVC open failed: " + t.getMessage(), t);
                }
            }
            if (!image.usedSsif())
                throw new IOException("ISO has no SSIF MVC stream");
            AmbientMvcPlayer.durationMs = image.durationMs();
            streamLength = image.length();
            readBuf = new byte[TS_PACKET_SIZE * CHUNK_PACKETS];
            imagePos = 0;
            bufPos = bufLen = 0;
            activePes.clear();
            pending.clear();
            ready.clear();
            streamStartPtsUs = -1L;
            pgsPid = -1;
            pgsPes = null;
            pgsChunk = new ByteArrayOutputStream(64 * 1024);
            pgsOut = new DataOutputStream(pgsChunk);
            pgsPending.reset();
            pgsPendingPtsUs[0] = -1L;
            pgsRecordCount[0] = 0;
            Log.i(TAG, "MVC ISO stream " + image.describe());
        }

        @Override
        public Au nextAccessUnit() throws Exception {
            while (ready.isEmpty()) {
                if (bufPos + TS_PACKET_SIZE > bufLen) {
                    if (!readChunk())
                        break;
                }
                processPacket(readBuf, bufPos);
                bufPos += TS_PACKET_SIZE;
            }
            return ready.poll();
        }

        private boolean readChunk() throws IOException {
            if (image == null || imagePos >= streamLength)
                return false;
            int want = (int) Math.min(readBuf.length, streamLength - imagePos);
            want -= want % TS_PACKET_SIZE;
            if (want <= 0)
                return false;
            int n = image.read(imagePos, readBuf, 0, want);
            if (n <= 0)
                return false;
            imagePos += n;
            bufPos = 0;
            bufLen = n;
            return true;
        }

        private void processPacket(byte[] buf, int off) {
            if (buf[off] != 0x47)
                return;
            int pid = ((buf[off + 1] & 0x1f) << 8) | (buf[off + 2] & 0xff);
            boolean pusi = (buf[off + 1] & 0x40) != 0;
            int afc = (buf[off + 3] >> 4) & 3;
            int payload = off + 4;
            if ((afc & 2) != 0) {
                int alen = buf[off + 4] & 0xff;
                payload += 1 + alen;
            }
            boolean hasPayload = (afc & 1) != 0 && payload < off + TS_PACKET_SIZE;

            if (pid == 0) {
                if (pusi && hasPayload)
                    parsePat(buf, payload, off + TS_PACKET_SIZE);
                return;
            }
            if (pmtPid >= 0 && pid == pmtPid) {
                if (pusi && hasPayload)
                    parsePmt(buf, payload, off + TS_PACKET_SIZE);
                return;
            }
            if (pgsPid >= 0 && pid == pgsPid) {
                if (pusi) {
                    finishPgsPes();
                    pgsPes = new ByteArrayOutputStream(4096);
                }
                if (pgsPes != null && hasPayload)
                    pgsPes.write(buf, payload, off + TS_PACKET_SIZE - payload);
                return;
            }
            if (pid != basePid && pid != depPid)
                return;

            if (pusi) {
                finishPes(pid);
                ByteArrayOutputStream pes = new ByteArrayOutputStream(64 * 1024);
                if (hasPayload)
                    pes.write(buf, payload, off + TS_PACKET_SIZE - payload);
                activePes.put(pid, pes);
            } else if (hasPayload) {
                ByteArrayOutputStream pes = activePes.get(pid);
                if (pes != null)
                    pes.write(buf, payload, off + TS_PACKET_SIZE - payload);
            }
        }

        private void parsePat(byte[] buf, int payload, int end) {
            int ptr = buf[payload] & 0xff;
            int pos = payload + 1 + ptr;
            if (pos + 8 > end)
                return;
            if ((buf[pos] & 0xff) != 0x00)
                return;
            int sectionLength = ((buf[pos + 1] & 0x0f) << 8) | (buf[pos + 2] & 0xff);
            int sectionEnd = Math.min(end, pos + 3 + sectionLength - 4);
            int p = pos + 8;
            while (p + 4 <= sectionEnd) {
                int program = ((buf[p] & 0xff) << 8) | (buf[p + 1] & 0xff);
                int pid = ((buf[p + 2] & 0x1f) << 8) | (buf[p + 3] & 0xff);
                p += 4;
                if (program != 0) {
                    pmtPid = pid;
                    return;
                }
            }
        }

        private void parsePmt(byte[] buf, int payload, int end) {
            int ptr = buf[payload] & 0xff;
            int pos = payload + 1 + ptr;
            if (pos + 12 > end)
                return;
            if ((buf[pos] & 0xff) != 0x02)
                return;
            int sectionLength = ((buf[pos + 1] & 0x0f) << 8) | (buf[pos + 2] & 0xff);
            int sectionEnd = Math.min(end, pos + 3 + sectionLength - 4);
            int programInfoLength = ((buf[pos + 10] & 0x0f) << 8) | (buf[pos + 11] & 0xff);
            int p = pos + 12 + programInfoLength;
            int foundBase = basePid;
            int foundDep = depPid;
            int foundPgs = pgsPid;
            while (p + 5 <= sectionEnd) {
                int streamType = buf[p] & 0xff;
                int pid = ((buf[p + 1] & 0x1f) << 8) | (buf[p + 2] & 0xff);
                int esInfoLength = ((buf[p + 3] & 0x0f) << 8) | (buf[p + 4] & 0xff);
                p += 5 + esInfoLength;
                if (streamType == 0x1b)
                    foundBase = pid;
                else if (streamType == 0x20)
                    foundDep = pid;
                else if (streamType == 0x90)
                    foundPgs = pid;
            }
            // SSIF extents carry different PMT versions: the dependent-view
            // extent advertises only the MVC stream (0x20) and the next
            // base-view extent advertises only the AVC stream (0x1b) + audio.
            // Accept each PID independently instead of requiring both in one
            // PMT section (which never happens in SSIF).
            if (foundBase >= 0)
                basePid = foundBase;
            if (foundDep >= 0)
                depPid = foundDep;
            if (foundPgs >= 0)
                pgsPid = foundPgs;
            if (basePid >= 0 && depPid >= 0 && !loggedPids) {
                loggedPids = true;
                Log.i(TAG, "MVC ISO PIDs base=0x" + Integer.toHexString(basePid)
                        + " dep=0x" + Integer.toHexString(depPid)
                        + " pgs=0x" + Integer.toHexString(pgsPid));
            }
        }

        private void finishPgsPes() {
            ByteArrayOutputStream stream = pgsPes;
            pgsPes = null;
            if (stream == null || stream.size() < 14)
                return;
            byte[] pes = stream.toByteArray();
            byte[] payload = AmbientTsMedia.pesPayload(pes);
            long rawPtsUs = AmbientTsMedia.parsePesPts(pes, -1L);
            if (payload == null || rawPtsUs < 0L)
                return;
            long base = streamStartPtsUs >= 0L ? streamStartPtsUs : rawPtsUs;
            long ptsUs = Math.max(0L, rawPtsUs - base);
            try {
                AmbientTsMedia.feedPgs(payload, ptsUs, pgsPending, pgsPendingPtsUs,
                        pgsOut, pgsRecordCount);
                pgsOut.flush();
                if (pgsChunk.size() > 0) {
                    byte[] chunk = pgsChunk.toByteArray();
                    pgsChunk.reset();
                    publishPgsRecords(chunk);
                }
            } catch (IOException ignored) {
            }
        }

        private void finishPes(int pid) {
            ByteArrayOutputStream stream = activePes.remove(pid);
            if (stream == null || stream.size() < 14)
                return;
            byte[] pes = stream.toByteArray();
            if (pes[0] != 0 || pes[1] != 0 || pes[2] != 1)
                return;
            int flags = pes[7] & 0xff;
            int headerLength = pes[8] & 0xff;
            if ((flags & 0x80) == 0)
                return;
            int payloadStart = 9 + headerLength;
            if (payloadStart >= pes.length)
                return;
            long ptsTicks = parsePts(pes, 9);
            if (ptsTicks < 0)
                return;
            long rawPtsUs = ptsTicks * 100L / 9L;
            if (streamStartPtsUs < 0)
                streamStartPtsUs = rawPtsUs;
            long normPtsUs = rawPtsUs - streamStartPtsUs;
            byte[] payload = Arrays.copyOfRange(pes, payloadStart, pes.length);

            PendingIsoAu au = pending.get(normPtsUs);
            if (au == null) {
                au = new PendingIsoAu();
                pending.put(normPtsUs, au);
            }
            if (pid == basePid)
                au.base = payload;
            else
                au.dep = payload;

            if (au.base != null && au.dep != null) {
                byte[] combined = new byte[au.base.length + au.dep.length];
                System.arraycopy(au.base, 0, combined, 0, au.base.length);
                System.arraycopy(au.dep, 0, combined, au.base.length, au.dep.length);
                pending.remove(normPtsUs);
                ready.add(new Au(combined, normPtsUs));
            } else if (pending.size() > 900) {
                // Corrupt/missing counterpart: drop the oldest pending sample
                // instead of letting the map grow without bound.
                Long oldest = pending.keySet().iterator().next();
                pending.remove(oldest);
            }
        }

        private static long parsePts(byte[] b, int offset) {
            long b0 = b[offset] & 0xffL;
            long b1 = b[offset + 1] & 0xffL;
            long b2 = b[offset + 2] & 0xffL;
            long b3 = b[offset + 3] & 0xffL;
            long b4 = b[offset + 4] & 0xffL;
            return ((b0 >> 1) & 0x07) << 30
                    | (b1 << 22)
                    | ((b2 >> 1) & 0x7f) << 15
                    | (b3 << 7)
                    | ((b4 >> 1) & 0x7f);
        }

        @Override
        public void seek(long targetUs, long durationUs) throws Exception {
            ready.clear();
            pending.clear();
            activePes.clear();
            pgsPes = null;
            pgsPending.reset();
            pgsPendingPtsUs[0] = -1L;
            if (pgsChunk != null)
                pgsChunk.reset();
            bufPos = bufLen = 0;
            long off = 0L;
            if (durationUs > 0 && targetUs > 0) {
                double frac = (double) targetUs / (double) durationUs;
                if (frac > 1.0)
                    frac = 1.0;
                long est = (long) (frac * (double) streamLength);
                // Start a little before the target so the first IDR is
                // included even when the clip bitrate varies locally.
                long margin = (long) ((double) streamLength * (1500000.0 / (double) durationUs));
                off = Math.max(0L, est - margin);
                off -= off % TS_PACKET_SIZE;
            }
            imagePos = off;
            Log.i(TAG, "MVC ISO seek target=" + (targetUs / 1000L) + "ms off=" + off);
        }

        @Override
        public void close() {
            if (image != null) {
                image.close();
                image = null;
            }
            ready.clear();
            pending.clear();
            activePes.clear();
            pgsPes = null;
            pgsPending.reset();
            pgsPendingPtsUs[0] = -1L;
            if (pgsChunk != null)
                pgsChunk.reset();
        }

        private static final class PendingIsoAu {
            byte[] base;
            byte[] dep;
        }
    }

    // ==================================================================
    // MKV (Media3 MatroskaExtractor, video samples already Annex-B)
    // ==================================================================

    private static final class MkvMvcDemuxer implements MvcDemuxer {
        private final String path;
        private final boolean remote;
        private long totalLength;
        private DataSource ds;
        private ExtractorInput input;
        private MatroskaExtractor extractor;
        private SeekMap seekMap;
        private VideoTrackOutput videoOut;
        private final ArrayDeque<Au> pending = new ArrayDeque<Au>();
        private final PositionHolder positionHolder = new PositionHolder();
        private boolean loggedFormat;

        MkvMvcDemuxer(String path, boolean remote) {
            this.path = path;
            this.remote = remote;
        }

        @Override
        public void open() throws Exception {
            totalLength = remote ? AmbientHttpSource.probeLength(path)
                    : new File(path).length();
            extractor = new MatroskaExtractor();
            openAt(0L);
            if (!extractor.sniff(input))
                throw new IOException("not a Matroska stream");
            MkvOutput output = new MkvOutput();
            extractor.init(output);
            pending.clear();
            Log.i(TAG, "MVC MKV open " + path + (remote ? " remote=1" : ""));
        }

        private void openAt(long position) throws IOException {
            if (ds != null) {
                try {
                    ds.close();
                } catch (IOException ignored) {
                }
            }
            ds = openFileDataSource(path, remote, position);
            input = new DefaultExtractorInput(ds, position, totalLength);
        }

        @Override
        public Au nextAccessUnit() throws Exception {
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

        @Override
        public void seek(long targetUs, long durationUs) throws Exception {
            pending.clear();
            if (videoOut != null)
                videoOut.buffer.reset();
            if (seekMap != null && seekMap.isSeekable()) {
                SeekMap.SeekPoints points = seekMap.getSeekPoints(Math.max(0L, targetUs));
                SeekPoint point = points.first;
                openAt(point.position);
                extractor.seek(point.position, point.timeUs);
                Log.i(TAG, "MVC MKV seek target=" + (targetUs / 1000L) + "ms pos=" + point.position
                        + " pts=" + (point.timeUs / 1000L) + "ms");
                return;
            }
            // Fallback for a non-indexed file: restart from the beginning.
            extractor.release();
            if (ds != null)
                ds.close();
            extractor = new MatroskaExtractor();
            loggedFormat = false;
            if (videoOut != null) {
                videoOut.formatSet = false;
                videoOut.buffer.reset();
            }
            openAt(0L);
            extractor.sniff(input);
            extractor.init(new MkvOutput());
            Log.i(TAG, "MVC MKV seek fallback from start");
        }

        @Override
        public void close() {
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
        }

        private final class MkvOutput implements ExtractorOutput {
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
                    Log.i(TAG, "MVC MKV video " + format.width + "x" + format.height
                            + " codec=" + format.codecs + " initData="
                            + (format.initializationData != null ? format.initializationData.size() : 0));
                }
                if (!formatSet && format.initializationData != null && !format.initializationData.isEmpty()) {
                    int total = 0;
                    for (byte[] d : format.initializationData)
                        total += d != null ? d.length : 0;
                    byte[] extra = new byte[total];
                    int pos = 0;
                    for (byte[] d : format.initializationData) {
                        if (d == null)
                            continue;
                        System.arraycopy(d, 0, extra, pos, d.length);
                        pos += d.length;
                    }
                    nativeSetExtradata(extra);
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
            int remaining = length;
            int total = 0;
            while (remaining > 0) {
                int n = input.read(tmp, 0, Math.min(tmp.length, remaining));
                if (n <= 0)
                    break;
                remaining -= n;
                total += n;
            }
            return total;
        }

        @Override
        public void sampleData(ParsableByteArray data, int length, int sampleDataPart) {
            data.skipBytes(length);
        }

        @Override
        public void sampleMetadata(long timeUs, int flags, int size, int offset,
                                   CryptoData cryptoData) {
        }
    }
}
