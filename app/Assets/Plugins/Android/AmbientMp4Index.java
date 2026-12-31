import java.io.File;
import java.io.IOException;
import java.io.InputStream;
import java.io.RandomAccessFile;
import java.net.HttpURLConnection;
import java.net.URI;
import java.net.URL;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Comparator;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

/**
 * Seek index for fragmented MP4 files whose movie header has no duration.
 *
 * <p>ExoPlayer's FragmentedMp4Extractor only publishes a seek map when the
 * container has a valid mvhd duration or a sidx box. Files produced by some
 * encoders (for example ffmpeg with empty_moov and no mehd/sidx) have
 * duration 0 in mvhd/mdhd/tkhd and no sidx, so ExoPlayer treats them as
 * unseekable: getDuration() is 0 and every seek is forced back to 0.
 *
 * <p>This parser walks the top-level boxes, reads the moov timing tables and
 * then reads the small moof headers (skipping mdat payloads) to recover the
 * real duration and one seek point per fragment. Local files are read with
 * RandomAccessFile; HTTP/HTTPS streams (including the loopback SMB, NFS,
 * WebDAV and media-server proxies) are read with small cached Range requests.
 */
final class AmbientMp4Index {
    private static final int BOX_MOOV = type("moov");
    private static final int BOX_MOOF = type("moof");
    private static final int BOX_MVHD = type("mvhd");
    private static final int BOX_TRAK = type("trak");
    private static final int BOX_TKHD = type("tkhd");
    private static final int BOX_MDIA = type("mdia");
    private static final int BOX_MDHD = type("mdhd");
    private static final int BOX_MVEX = type("mvex");
    private static final int BOX_MEHD = type("mehd");
    private static final int BOX_TREX = type("trex");
    private static final int BOX_TRAF = type("traf");
    private static final int BOX_TFHD = type("tfhd");
    private static final int BOX_TFDT = type("tfdt");
    private static final int BOX_TRUN = type("trun");

    private static final long MAX_MOOV_BYTES = 64L * 1024L * 1024L;
    private static final long MAX_MOOF_BYTES = 16L * 1024L * 1024L;

    private final long[] positions;
    private final long[] timesUs;
    private final long durationUs;
    private final int fragmentCount;
    private final boolean completeTiming;

    private AmbientMp4Index(long[] positions, long[] timesUs, long durationUs,
                            boolean completeTiming) {
        this.positions = positions;
        this.timesUs = timesUs;
        this.durationUs = durationUs;
        this.fragmentCount = positions.length;
        this.completeTiming = completeTiming;
    }

    boolean isSeekable() {
        return positions.length > 0 && durationUs > 0L;
    }

    /** True when every fragment carried sample durations (trun / tfhd / trex). */
    boolean hasCompleteTiming() {
        return completeTiming;
    }

    long durationUs() {
        return durationUs;
    }

    int fragmentCount() {
        return fragmentCount;
    }

    androidx.media3.extractor.IndexSeekMap toSeekMap() {
        return new androidx.media3.extractor.IndexSeekMap(positions, timesUs, durationUs);
    }

    private interface Reader {
        long length();
        void readFully(long position, byte[] dst, int dstOffset, int length) throws IOException;
        void close();
    }

    private static final class LocalReader implements Reader {
        private final RandomAccessFile file;
        private final long length;

        LocalReader(File source) throws IOException {
            file = new RandomAccessFile(source, "r");
            length = file.length();
        }

        @Override
        public long length() {
            return length;
        }

        @Override
        public void readFully(long position, byte[] dst, int dstOffset, int length) throws IOException {
            file.seek(position);
            file.readFully(dst, dstOffset, length);
        }

        @Override
        public void close() {
            try {
                file.close();
            } catch (Throwable ignored) {
            }
        }
    }

    /**
     * HTTP Range reader with a small LRU of 64 KB pages. Fragment headers are
     * sparse (moof boxes separated by mdat payloads); fetching whole 4 MB
     * windows like the ISO reader would download most of a large fragmented
     * file just to build its seek index.
     */
    private static final class HttpReader implements Reader {
        private static final int PAGE_BYTES = 64 * 1024;
        private static final int SLOTS = 8;
        private static final int CONNECT_TIMEOUT_MS = 8000;
        private static final int READ_TIMEOUT_MS = 15000;

        private final String url;
        private final long length;
        private final long[] pageStart = new long[SLOTS];
        private final int[] pageLength = new int[SLOTS];
        private final long[] pageUsed = new long[SLOTS];
        private final byte[][] pageData = new byte[SLOTS][];
        private long clock;

        HttpReader(String sourceUrl) throws IOException {
            url = sourceUrl;
            length = AmbientHttpSource.probeLength(sourceUrl);
            if (length <= 0L)
                throw new IOException("empty remote MP4");
            for (int i = 0; i < SLOTS; i++)
                pageStart[i] = -1L;
        }

        @Override
        public long length() {
            return length;
        }

        @Override
        public void readFully(long position, byte[] dst, int dstOffset, int want) throws IOException {
            if (want < 0 || position < 0L || position > length - want)
                throw new IOException("remote MP4 read out of range");
            int copied = 0;
            while (copied < want) {
                long at = position + copied;
                int slot = findPage(at);
                if (slot < 0)
                    slot = loadPage((at / PAGE_BYTES) * PAGE_BYTES);
                int within = (int) (at - pageStart[slot]);
                int take = Math.min(want - copied, pageLength[slot] - within);
                if (take <= 0)
                    throw new IOException("short remote MP4 read");
                System.arraycopy(pageData[slot], within, dst, dstOffset + copied, take);
                pageUsed[slot] = ++clock;
                copied += take;
            }
        }

        private int findPage(long position) {
            for (int i = 0; i < SLOTS; i++) {
                if (pageStart[i] >= 0L && position >= pageStart[i]
                        && position < pageStart[i] + pageLength[i])
                    return i;
            }
            return -1;
        }

        private int loadPage(long start) throws IOException {
            int slot = 0;
            long oldest = Long.MAX_VALUE;
            for (int i = 0; i < SLOTS; i++) {
                if (pageStart[i] == start) {
                    pageUsed[i] = ++clock;
                    return i;
                }
                if (pageUsed[i] < oldest) {
                    oldest = pageUsed[i];
                    slot = i;
                }
            }

            long end = Math.min(length - 1L, start + PAGE_BYTES - 1L);
            int size = (int) (end - start + 1L);
            HttpURLConnection connection = null;
            InputStream input = null;
            try {
                connection = (HttpURLConnection) new URL(url).openConnection();
                connection.setConnectTimeout(CONNECT_TIMEOUT_MS);
                connection.setReadTimeout(READ_TIMEOUT_MS);
                connection.setUseCaches(false);
                connection.setInstanceFollowRedirects(true);
                connection.setRequestProperty("Accept-Encoding", "identity");
                connection.setRequestProperty("Range", "bytes=" + start + "-" + end);
                int code = connection.getResponseCode();
                if (code != 206 && code != 200)
                    throw new IOException("remote MP4 index HTTP " + code);
                input = connection.getInputStream();
                if (code == 200 && start > 0L) {
                    long skip = start;
                    while (skip > 0L) {
                        long n = input.skip(skip);
                        if (n <= 0L) {
                            if (input.read() < 0)
                                break;
                            n = 1L;
                        }
                        skip -= n;
                    }
                }
                if (pageData[slot] == null || pageData[slot].length < size)
                    pageData[slot] = new byte[size];
                int got = 0;
                while (got < size) {
                    int n = input.read(pageData[slot], got, size - got);
                    if (n <= 0)
                        break;
                    got += n;
                }
                if (got <= 0)
                    throw new IOException("empty remote MP4 range");
                pageStart[slot] = start;
                pageLength[slot] = got;
                pageUsed[slot] = ++clock;
                return slot;
            } finally {
                if (input != null) {
                    try {
                        input.close();
                    } catch (Throwable ignored) {
                    }
                }
                if (connection != null)
                    connection.disconnect();
            }
        }

        @Override
        public void close() {
            for (int i = 0; i < SLOTS; i++) {
                pageStart[i] = -1L;
                pageLength[i] = 0;
                pageData[i] = null;
            }
        }
    }

    /** Returns null when the file is not a fragmented MP4 or has no usable index. */
    static AmbientMp4Index parse(String path) {
        if (path == null || path.length() == 0)
            return null;

        Reader input = null;
        try {
            if (path.startsWith("http://") || path.startsWith("https://")) {
                input = new HttpReader(path);
            } else {
                File file = localFile(path);
                if (file == null || !file.isFile())
                    return null;
                input = new LocalReader(file);
            }
            Parser parser = new Parser(input, input.length());
            return parser.parse();
        } catch (Throwable ignored) {
            return null;
        } finally {
            if (input != null)
                input.close();
        }
    }

    private static File localFile(String path) {
        if (path == null || path.length() == 0)
            return null;

        if (path.startsWith("file://")) {
            try {
                String decoded = new URI(path).getPath();
                return decoded == null ? null : new File(decoded);
            } catch (Throwable ignored) {
                return null;
            }
        }

        if (path.startsWith("content://") || path.startsWith("jar:"))
            return null;

        return new File(path);
    }

    private static int type(String value) {
        return (value.charAt(0) << 24) | (value.charAt(1) << 16)
                | (value.charAt(2) << 8) | value.charAt(3);
    }

    private static final class Parser {
        private final Reader input;
        private final long length;

        private final Map<Integer, Integer> trackTimescales = new HashMap<>();
        private final Map<Integer, Long> trackDefaults = new HashMap<>();
        private final Map<Integer, Long> trackCursors = new HashMap<>();
        private final List<long[]> seekPoints = new ArrayList<>();

        private long movieTimescale;
        private long movieDurationUnits;
        private long fragmentDurationUnits;
        private long maxEndUs;
        private boolean completeTiming = true;

        Parser(Reader input, long length) {
            this.input = input;
            this.length = length;
        }

        AmbientMp4Index parse() throws Exception {
            readTopLevelBoxes();

            if (seekPoints.isEmpty())
                return null;

            Collections.sort(seekPoints, new Comparator<long[]>() {
                @Override
                public int compare(long[] left, long[] right) {
                    int byTime = Long.compare(left[0], right[0]);
                    return byTime != 0 ? byTime : Long.compare(left[1], right[1]);
                }
            });

            long durationUs = maxEndUs;

            if (durationUs <= 0L && movieTimescale > 0L) {
                if (movieDurationUnits > 0L)
                    durationUs = toUs(movieDurationUnits, movieTimescale);
                else if (fragmentDurationUnits > 0L)
                    durationUs = toUs(fragmentDurationUnits, movieTimescale);
            }

            if (durationUs <= 0L)
                return null;

            // A seek to the beginning must stay at the first fragment, not
            // rewind to byte 0 and make the extractor parse moov again.
            if (seekPoints.get(0)[0] > 0L)
                seekPoints.get(0)[0] = 0L;

            long[] positions = new long[seekPoints.size()];
            long[] timesUs = new long[seekPoints.size()];

            for (int i = 0; i < seekPoints.size(); i++) {
                timesUs[i] = seekPoints.get(i)[0];
                positions[i] = seekPoints.get(i)[1];
            }

            return new AmbientMp4Index(positions, timesUs, durationUs,
                    completeTiming && maxEndUs > 0L);
        }

        private void readTopLevelBoxes() throws Exception {
            long position = 0L;

            while (position + 8L <= length) {
                Box box = readTopLevelBox(position);

                if (box == null)
                    break;

                if (box.type == BOX_MOOV && box.size <= MAX_MOOV_BYTES) {
                    byte[] data = readBoxBytes(box);
                    parseMoov(data, box.header, data.length);
                } else if (box.type == BOX_MOOF && box.size <= MAX_MOOF_BYTES) {
                    byte[] data = readBoxBytes(box);
                    parseMoof(data, box.header, data.length, position);
                }

                position += box.size;
            }
        }

        private Box readTopLevelBox(long position) throws Exception {
            if (position < 0L || position + 8L > length)
                return null;

            byte[] head = new byte[16];
            input.readFully(position, head, 0, 8);
            long size = u32(head, 0);
            int boxType = (int) u32(head, 4);
            int header = 8;

            if (size == 1L) {
                if (position + 16L > length)
                    return null;

                input.readFully(position + 8L, head, 8, 8);
                size = u64(head, 8);
                header = 16;
            } else if (size == 0L) {
                size = length - position;
            }

            if (size < header || position + size > length)
                return null;

            return new Box(position, size, header, boxType);
        }

        private byte[] readBoxBytes(Box box) throws Exception {
            byte[] data = new byte[(int) box.size];
            input.readFully(box.start, data, 0, data.length);
            return data;
        }

        private void parseMoov(byte[] data, int start, int end) {
            for (Box box : readBoxes(data, start, end)) {
                if (box.type == BOX_MVHD) {
                    parseMvhd(data, box);
                } else if (box.type == BOX_TRAK) {
                    parseTrak(data, box);
                } else if (box.type == BOX_MVEX) {
                    parseMvex(data, box);
                }
            }
        }

        private void parseMvhd(byte[] data, Box box) {
            int p = box.payload();
            int version = data[p] & 0xff;
            p += 4;

            if (version == 1) {
                p += 16;
                movieTimescale = u32(data, p);
                movieDurationUnits = u64(data, p + 4);
            } else {
                p += 8;
                movieTimescale = u32(data, p);
                movieDurationUnits = u32(data, p + 4);
            }
        }

        private void parseTrak(byte[] data, Box trak) {
            int trackId = 0;
            int timescale = 0;

            for (Box box : readBoxes(data, trak.payload(), trak.end())) {
                if (box.type == BOX_TKHD) {
                    trackId = parseTrackId(data, box);
                } else if (box.type == BOX_MDIA) {
                    timescale = parseMediaTimescale(data, box);
                }
            }

            if (trackId > 0 && timescale > 0)
                trackTimescales.put(trackId, timescale);
        }

        private int parseTrackId(byte[] data, Box box) {
            int p = box.payload();
            int version = data[p] & 0xff;
            p += 4 + (version == 1 ? 16 : 8);
            return (int) u32(data, p);
        }

        private int parseMediaTimescale(byte[] data, Box mdia) {
            for (Box box : readBoxes(data, mdia.payload(), mdia.end())) {
                if (box.type != BOX_MDHD)
                    continue;

                int p = box.payload();
                int version = data[p] & 0xff;
                p += 4 + (version == 1 ? 16 : 8);
                return (int) u32(data, p);
            }

            return 0;
        }

        private void parseMvex(byte[] data, Box mvex) {
            for (Box box : readBoxes(data, mvex.payload(), mvex.end())) {
                if (box.type == BOX_MEHD) {
                    int p = box.payload();
                    int version = data[p] & 0xff;
                    fragmentDurationUnits = version == 1 ? u64(data, p + 4) : u32(data, p + 4);
                } else if (box.type == BOX_TREX) {
                    int p = box.payload() + 4;
                    int trackId = (int) u32(data, p);
                    long defaultDuration = u32(data, p + 8);
                    trackDefaults.put(trackId, defaultDuration);
                }
            }
        }

        private void parseMoof(byte[] data, int start, int end, long moofPosition) {
            long fragmentStartUs = Long.MAX_VALUE;

            for (Box traf : readBoxes(data, start, end)) {
                if (traf.type != BOX_TRAF)
                    continue;

                long startUnits = -1L;
                long totalUnits = 0L;
                long defaultDuration = 0L;
                int trackId = 0;
                boolean hasTrun = false;

                for (Box box : readBoxes(data, traf.payload(), traf.end())) {
                    if (box.type == BOX_TFHD) {
                        trackId = parseTfhd(data, box);
                        defaultDuration = parseTfhdDuration(data, box);
                    } else if (box.type == BOX_TFDT) {
                        startUnits = parseTfdt(data, box);
                    }
                }

                if (trackId <= 0)
                    continue;

                Long trackDefault = trackDefaults.get(trackId);
                if (defaultDuration <= 0L && trackDefault != null)
                    defaultDuration = trackDefault;

                for (Box box : readBoxes(data, traf.payload(), traf.end())) {
                    if (box.type != BOX_TRUN)
                        continue;

                    totalUnits += parseTrun(data, box, defaultDuration);
                    hasTrun = true;
                }

                if (!hasTrun)
                    continue;

                Integer timescaleValue = trackTimescales.get(trackId);
                if (timescaleValue == null || timescaleValue <= 0) {
                    completeTiming = false;
                    continue;
                }

                long timescale = timescaleValue;

                if (startUnits < 0L) {
                    Long cursor = trackCursors.get(trackId);
                    startUnits = cursor == null ? 0L : cursor;
                }

                long endUnits = startUnits + totalUnits;
                trackCursors.put(trackId, endUnits);

                long startUs = toUs(startUnits, timescale);
                long endUs = toUs(endUnits, timescale);

                if (startUs < fragmentStartUs)
                    fragmentStartUs = startUs;
                if (endUs > maxEndUs)
                    maxEndUs = endUs;
            }

            if (fragmentStartUs != Long.MAX_VALUE)
                seekPoints.add(new long[] { fragmentStartUs, moofPosition });
        }

        private int parseTfhd(byte[] data, Box box) {
            return (int) u32(data, box.payload() + 4);
        }

        private long parseTfhdDuration(byte[] data, Box box) {
            int p = box.payload();
            long flags = u32(data, p) & 0xffffffL;
            p += 8; // version/flags + track_ID

            if ((flags & 0x000001L) != 0L)
                p += 8;
            if ((flags & 0x000002L) != 0L)
                p += 4;
            if ((flags & 0x000008L) != 0L)
                return u32(data, p);

            return 0L;
        }

        private long parseTfdt(byte[] data, Box box) {
            int p = box.payload();
            int version = data[p] & 0xff;
            return version == 1 ? u64(data, p + 4) : u32(data, p + 4);
        }

        private long parseTrun(byte[] data, Box box, long defaultDuration) {
            int p = box.payload();
            long flags = u32(data, p) & 0xffffffL;
            p += 4;

            long sampleCount = u32(data, p);
            p += 4;

            if ((flags & 0x000001L) != 0L)
                p += 4;
            if ((flags & 0x000004L) != 0L)
                p += 4;

            long total = 0L;
            boolean perSampleDuration = (flags & 0x000100L) != 0L;
            if (!perSampleDuration && defaultDuration <= 0L && sampleCount > 0L)
                completeTiming = false;

            for (long i = 0L; i < sampleCount && p + 4 <= box.end(); i++) {
                if (perSampleDuration) {
                    total += u32(data, p);
                    p += 4;
                } else {
                    total += defaultDuration;
                }

                if ((flags & 0x000200L) != 0L)
                    p += 4;
                if ((flags & 0x000400L) != 0L)
                    p += 4;
                if ((flags & 0x000800L) != 0L)
                    p += 4;
            }

            return total;
        }

        private static long toUs(long units, long timescale) {
            return (units * 1000000L + timescale / 2L) / timescale;
        }
    }

    private static List<Box> readBoxes(byte[] data, int start, int end) {
        List<Box> result = new ArrayList<>();
        int position = start;

        while (position + 8 <= end) {
            long size = u32(data, position);
            int boxType = (int) u32(data, position + 4);
            int header = 8;

            if (size == 1L) {
                if (position + 16 > end)
                    break;

                size = u64(data, position + 8);
                header = 16;
            } else if (size == 0L) {
                size = end - position;
            }

            if (size < header || position + size > end)
                break;

            result.add(new Box(position, size, header, boxType));
            position += (int) size;
        }

        return result;
    }

    private static long u32(byte[] data, int offset) {
        return ((long) (data[offset] & 0xff) << 24)
                | ((long) (data[offset + 1] & 0xff) << 16)
                | ((long) (data[offset + 2] & 0xff) << 8)
                | (long) (data[offset + 3] & 0xff);
    }

    private static long u64(byte[] data, int offset) {
        return (u32(data, offset) << 32) | u32(data, offset + 4);
    }

    private static final class Box {
        final long start;
        final long size;
        final int header;
        final int type;

        Box(long start, long size, int header, int type) {
            this.start = start;
            this.size = size;
            this.header = header;
            this.type = type;
        }

        int payload() {
            return (int) start + header;
        }

        int end() {
            return (int) (start + size);
        }
    }
}

