import android.util.Log;

import java.io.IOException;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.util.Locale;

/**
 * Random-access reader over HTTP Range requests for a Blu-ray ISO image
 * exposed by the loopback SMB / WebDAV proxies or a direct HTTP URL.
 *
 * <p>Keeps a small LRU of aligned multi-megabyte windows. Blu-ray clips are
 * stored as many UDF extents and a single 4 MB window thrashed whenever a
 * read crossed an extent boundary (or when the MVC demuxer and the audio
 * loader touched neighbouring windows), issuing a fresh Range GET for every
 * few packets. Several cached windows make sequential access and adjacent
 * extent switches cheap for both readers.
 */
final class AmbientHttpSource implements AmbientIsoImage.Source {
    private static final String TAG = "AmbientHttpSource";
    private static final int CHUNK = 4 * 1024 * 1024;
    private static final int SLOTS = 4;
    private static final int CONNECT_TIMEOUT_MS = 15000;
    private static final int READ_TIMEOUT_MS = 30000;

    private static final java.util.concurrent.atomic.AtomicInteger IDS =
            new java.util.concurrent.atomic.AtomicInteger();

    private final String url;
    private final int id = IDS.incrementAndGet();
    private long total = -1L;
    private final long[] slotStart = new long[SLOTS];
    private final int[] slotLength = new int[SLOTS];
    private final long[] slotUsed = new long[SLOTS];
    private final byte[][] slotData = new byte[SLOTS][];
    private long useClock;
    private volatile boolean closed;

    AmbientHttpSource(String url) {
        this.url = url;
        for (int i = 0; i < SLOTS; i++)
            slotStart[i] = -1L;
        Log.i(TAG, "source#" + id + " open url=" + url);
    }

    static long probeLength(String url) throws IOException {
        IOException firstError = null;
        try {
            HttpURLConnection head = open(url);
            head.setRequestMethod("HEAD");
            int code = head.getResponseCode();
            long length = head.getContentLengthLong();
            head.disconnect();
            if (code >= 200 && code < 400 && length >= 0)
                return length;
        } catch (IOException e) {
            firstError = e;
        }

        HttpURLConnection range = open(url);
        try {
            range.setRequestProperty("Range", "bytes=0-0");
            int code = range.getResponseCode();
            String contentRange = range.getHeaderField("Content-Range");
            if (contentRange != null) {
                int slash = contentRange.lastIndexOf('/');
                if (slash >= 0) {
                    try {
                        long total = Long.parseLong(contentRange.substring(slash + 1).trim());
                        if (total > 0)
                            return total;
                    } catch (NumberFormatException ignored) {
                    }
                }
            }
            long length = range.getContentLengthLong();
            if ((code == 200 || code == 206) && length > 0) {
                if (code == 206)
                    return length;
                // 200 with Range ignored still gives the full length.
                return length;
            }
            throw new IOException("cannot determine remote ISO length (HTTP " + code + ")");
        } finally {
            range.disconnect();
        }
    }

    private static HttpURLConnection open(String url) throws IOException {
        HttpURLConnection c = (HttpURLConnection) new URL(url).openConnection();
        c.setConnectTimeout(CONNECT_TIMEOUT_MS);
        c.setReadTimeout(READ_TIMEOUT_MS);
        c.setInstanceFollowRedirects(true);
        c.setUseCaches(false);
        c.setRequestProperty("Accept-Encoding", "identity");
        return c;
    }

    @Override
    public long length() throws IOException {
        if (total < 0L)
            total = probeLength(url);
        return total;
    }

    /** Loads one aligned window into {@code dst}; returns bytes read. */
    private int fetchWindow(long start, int want, byte[] dst) throws IOException {
        long t0 = System.currentTimeMillis();
        long totalLength = length();
        long end = Math.min(totalLength - 1L, start + want - 1L);
        int cappedWant = (int) (end - start + 1L);

        HttpURLConnection c = open(url);
        int got = 0;
        try {
            c.setRequestProperty("Range", "bytes=" + start + "-" + end);
            int code = c.getResponseCode();
            if (code != 206 && code != 200)
                throw new IOException("remote ISO read failed: HTTP " + code);
            InputStream in = c.getInputStream();
            long skip = (code == 200) ? start : 0L;
            while (skip > 0L) {
                long n = in.skip(skip);
                if (n <= 0L) {
                    if (in.read() < 0)
                        break;
                    n = 1L;
                }
                skip -= n;
            }
            while (got < cappedWant) {
                int n = in.read(dst, got, cappedWant - got);
                if (n <= 0)
                    break;
                got += n;
            }
            in.close();
        } finally {
            c.disconnect();
        }
        long dt = Math.max(1L, System.currentTimeMillis() - t0);
        Log.i(TAG, "source#" + id + " load " + start + "+" + cappedWant + " got=" + got
                + " in " + dt + "ms = "
                + Math.round(got / 1000.0 / dt * 10.0) / 10.0 + " MB/s thread="
                + Thread.currentThread().getName());
        return got;
    }

    private int findSlot(long position) {
        for (int i = 0; i < SLOTS; i++) {
            if (slotStart[i] >= 0L && position >= slotStart[i]
                    && position < slotStart[i] + slotLength[i])
                return i;
        }
        return -1;
    }

    private int victimSlot(long alignedStart) {
        int victim = 0;
        long oldest = Long.MAX_VALUE;
        for (int i = 0; i < SLOTS; i++) {
            if (slotStart[i] == alignedStart) {
                victim = i;
                oldest = Long.MIN_VALUE;
                break;
            }
            if (slotStart[i] < 0L) {
                victim = i;
                oldest = Long.MIN_VALUE;
                break;
            }
            if (slotUsed[i] < oldest) {
                oldest = slotUsed[i];
                victim = i;
            }
        }
        return victim;
    }

    @Override
    public synchronized int read(long position, byte[] buffer, int offset, int length) throws IOException {
        if (length == 0)
            return 0;
        if (closed)
            return -1;
        long totalLength = length();
        if (position < 0L || position >= totalLength)
            return -1;

        int slot = findSlot(position);
        if (slot < 0) {
            long alignedStart = (position / CHUNK) * CHUNK;
            int want = (int) Math.min((long) CHUNK, totalLength - alignedStart);
            // Align to the window grid: [alignedStart, alignedStart + want).
            slot = victimSlot(alignedStart);
            if (slotData[slot] == null || slotData[slot].length < want)
                slotData[slot] = new byte[want];
            int got = fetchWindow(alignedStart, want, slotData[slot]);
            slotStart[slot] = alignedStart;
            slotLength[slot] = Math.max(0, got);
            slotUsed[slot] = ++useClock;
            if (got <= 0)
                return -1;
        }
        int within = (int) (position - slotStart[slot]);
        int take = Math.min(length, slotLength[slot] - within);
        if (take <= 0)
            return -1;
        System.arraycopy(slotData[slot], within, buffer, offset, take);
        slotUsed[slot] = ++useClock;
        return take;
    }

    @Override
    public synchronized void close() {
        if (closed)
            return;
        closed = true;
        for (int i = 0; i < SLOTS; i++) {
            slotStart[i] = -1L;
            slotLength[i] = 0;
            slotData[i] = null;
        }
        Log.i(TAG, "source#" + id + " close");
    }
}
