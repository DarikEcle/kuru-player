import android.net.Uri;
import android.util.Log;

import androidx.media3.common.C;
import androidx.media3.datasource.BaseDataSource;
import androidx.media3.datasource.DataSource;
import androidx.media3.datasource.DataSourceException;
import androidx.media3.datasource.DataSpec;

import java.io.IOException;
import java.io.RandomAccessFile;
import java.util.Locale;

/**
 * DataSource which turns a local Blu-ray disc image (.iso) into the main BDMV
 * clip byte stream and adapts local 192-byte M2TS files to a plain 188-byte
 * Transport Stream. Remote URLs (HTTP/WebDAV/SMB proxy) and every other local
 * file are passed straight to the wrapped upstream factory.
 *
 * <p>For local .iso paths the image is parsed by {@link AmbientIsoImage}:
 * the main playlist clip (or the largest .m2ts) is exposed as one virtual
 * stream with its 4-byte M2TS packet headers stripped, so Media3's standard
 * TsExtractor sniffs and reads it like a plain 188-byte TS, including random
 * access seeking. Local .m2ts/.mts files get the same packet adaptation.
 */
final class AmbientIsoDataSource extends BaseDataSource {
    private static final String TAG = "KuruPlayer";

    /** Duration of the currently opened ISO image (playlist) when its TS stream has none. */
    private static volatile long lastDurationMs;

    static long durationMs() {
        return lastDurationMs;
    }

    static void resetDuration() {
        lastDurationMs = 0L;
    }

    /** Wraps the regular DataSource.Factory; only local .iso/.m2ts paths are intercepted. */
    static final class Factory implements DataSource.Factory {
        private final DataSource.Factory upstreamFactory;
        private final int titleIndex;

        Factory(DataSource.Factory upstreamFactory) {
            this(upstreamFactory, -1);
        }

        Factory(DataSource.Factory upstreamFactory, int titleIndex) {
            this.upstreamFactory = upstreamFactory;
            this.titleIndex = titleIndex;
        }

        @Override
        public DataSource createDataSource() {
            return new AmbientIsoDataSource(upstreamFactory, titleIndex);
        }
    }

    private final DataSource.Factory upstreamFactory;
    private final int titleIndex;

    private AmbientIsoImage image;
    private M2tsView m2ts;
    private DataSource delegate;
    private Uri uri;
    private long position;
    private long bytesRemaining;
    private boolean opened;

    // Remote/loopback .m2ts/.mts (SMB, NFS, WebDAV, HTTP, media servers):
    // the upstream is a 192-byte-packet M2TS stream; expose it as a plain
    // 188-byte TS by skipping the 4-byte TP_extra header of every packet.
    private static final int TS_PACKET_SIZE = 188;
    private static final int M2TS_PACKET_SIZE = 192;
    private static final int M2TS_HEADER_SIZE = 4;
    private boolean remoteM2ts;
    private boolean remoteM2tsStarted;
    private int remotePacketRemaining;
    private byte[] remoteSkip = new byte[M2TS_HEADER_SIZE];

    private AmbientIsoDataSource(DataSource.Factory upstreamFactory, int titleIndex) {
        super(false);
        this.upstreamFactory = upstreamFactory;
        this.titleIndex = titleIndex;
    }

    @Override
    public long open(DataSpec dataSpec) throws IOException {
        close();
        transferInitializing(dataSpec);
        this.uri = dataSpec.uri;

        String isoPath = localPath(dataSpec.uri, ".iso");
        String isoRemote = isoPath == null ? remoteIsoUrl(dataSpec.uri) : null;
        if (isoPath != null || isoRemote != null) {
            AmbientIsoImage parsed;
            RandomAccessFile raf = null;
            AmbientHttpSource http = null;
            try {
                if (isoRemote != null) {
                    http = new AmbientHttpSource(isoRemote);
                    parsed = new AmbientIsoImage(http, false, titleIndex);
                } else {
                    raf = new RandomAccessFile(isoPath, "r");
                    parsed = new AmbientIsoImage(raf, false, titleIndex);
                }
                lastDurationMs = parsed.durationMs();
            } catch (IOException | RuntimeException e) {
                if (raf != null) {
                    try {
                        raf.close();
                    } catch (IOException ignored) {
                    }
                }
                if (http != null)
                    http.close();
                Log.w(TAG, "media3 open ISO failed " + (isoRemote != null ? isoRemote : isoPath)
                        + ": " + e.getMessage());
                throw new IOException("ISO open failed: "
                        + (isoRemote != null ? isoRemote : isoPath) + ": " + e.getMessage(), e);
            }

            image = parsed;
            position = dataSpec.position;
            long imageLength = parsed.length();
            if (position > imageLength) {
                close();
                throw new DataSourceException(DataSourceException.POSITION_OUT_OF_RANGE);
            }
            long available = imageLength - position;
            bytesRemaining = dataSpec.length == C.LENGTH_UNSET
                    ? available
                    : Math.min(dataSpec.length, available);
            opened = true;
            transferStarted(dataSpec);
            Log.i(TAG, "media3 open ISO " + (isoRemote != null ? isoRemote : isoPath)
                    + ": " + parsed.describe()
                    + " pos=" + position + " len=" + bytesRemaining);
            return bytesRemaining;
        }

        String m2tsPath = localPath(dataSpec.uri, ".m2ts");
        if (m2tsPath == null)
            m2tsPath = localPath(dataSpec.uri, ".mts");
        if (m2tsPath != null) {
            M2tsView view = M2tsView.open(m2tsPath);
            if (view != null) {
                m2ts = view;
                position = dataSpec.position;
                long viewLength = view.length();
                if (position > viewLength) {
                    close();
                    throw new DataSourceException(DataSourceException.POSITION_OUT_OF_RANGE);
                }
                long available = viewLength - position;
                bytesRemaining = dataSpec.length == C.LENGTH_UNSET
                        ? available
                        : Math.min(dataSpec.length, available);
                opened = true;
                transferStarted(dataSpec);
                Log.i(TAG, "media3 open M2TS " + m2tsPath + " length=" + viewLength
                        + " packets=192->188 pos=" + position + " len=" + bytesRemaining);
                return bytesRemaining;
            }
        }

        // Remote M2TS (loopback SMB/NFS/WebDAV/media-server URLs keep the
        // original name in ?fn=; direct HTTP URLs end in .m2ts). ExoPlayer's
        // TsExtractor only understands 188-byte packets, so adapt the stream
        // on the fly exactly like the local M2tsView does.
        if (uri != null && AmbientRemote.looksM2ts(uri.toString())) {
            DataSpec upstreamSpec = new DataSpec.Builder()
                    .setUri(uri)
                    .setPosition(0L)
                    .setLength(C.LENGTH_UNSET)
                    .build();
            DataSource raw = upstreamFactory.createDataSource();
            long rawRemaining = raw.open(upstreamSpec);
            long rawLength = rawRemaining == C.LENGTH_UNSET
                    ? C.LENGTH_UNSET
                    : rawRemaining;
            long virtualLength = rawLength == C.LENGTH_UNSET
                    ? C.LENGTH_UNSET
                    : (rawLength / M2TS_PACKET_SIZE) * TS_PACKET_SIZE;
            long reqPos = Math.max(0L, dataSpec.position);
            if (virtualLength != C.LENGTH_UNSET && reqPos > virtualLength) {
                raw.close();
                throw new DataSourceException(DataSourceException.POSITION_OUT_OF_RANGE);
            }
            int within = (int) (reqPos % TS_PACKET_SIZE);
            long packetIndex = reqPos / TS_PACKET_SIZE;
            long rawPos = packetIndex * M2TS_PACKET_SIZE + M2TS_HEADER_SIZE + within;
            if (rawPos > 0) {
                // Reopen at the raw byte that corresponds to the requested
                // virtual TS position (first packet may start mid-payload).
                raw.close();
                DataSpec seekSpec = new DataSpec.Builder()
                        .setUri(uri)
                        .setPosition(rawPos)
                        .setLength(C.LENGTH_UNSET)
                        .build();
                raw = upstreamFactory.createDataSource();
                raw.open(seekSpec);
            }
            delegate = raw;
            remoteM2ts = true;
            remoteM2tsStarted = false;
            remotePacketRemaining = TS_PACKET_SIZE - within;
            position = reqPos;
            long available = virtualLength == C.LENGTH_UNSET
                    ? C.LENGTH_UNSET
                    : virtualLength - reqPos;
            bytesRemaining = dataSpec.length == C.LENGTH_UNSET
                    ? available
                    : (available == C.LENGTH_UNSET
                            ? dataSpec.length : Math.min(dataSpec.length, available));
            this.uri = uri;
            opened = true;
            transferStarted(dataSpec);
            Log.i(TAG, "media3 open remote M2TS " + uri + " length=" + virtualLength
                    + " packets=192->188 pos=" + position + " len=" + bytesRemaining);
            return bytesRemaining;
        }

        delegate = upstreamFactory.createDataSource();
        long length = delegate.open(dataSpec);
        this.uri = delegate.getUri();
        opened = true;
        transferStarted(dataSpec);
        return length;
    }

    @Override
    public int read(byte[] buffer, int offset, int length) throws IOException {
        if (length == 0)
            return 0;

        if (image != null) {
            if (bytesRemaining == 0 || position >= image.length())
                return C.RESULT_END_OF_INPUT;

            int want = length;
            if (bytesRemaining != C.LENGTH_UNSET)
                want = (int) Math.min(want, bytesRemaining);
            int read = image.read(position, buffer, offset, want);
            if (read <= 0) {
                bytesRemaining = 0;
                return C.RESULT_END_OF_INPUT;
            }
            position += read;
            if (bytesRemaining != C.LENGTH_UNSET)
                bytesRemaining -= read;
            bytesTransferred(read);
            return read;
        }

        if (m2ts != null) {
            if (bytesRemaining == 0 || position >= m2ts.length())
                return C.RESULT_END_OF_INPUT;

            int want = length;
            if (bytesRemaining != C.LENGTH_UNSET)
                want = (int) Math.min(want, bytesRemaining);
            int read = m2ts.read(position, buffer, offset, want);
            if (read <= 0) {
                bytesRemaining = 0;
                return C.RESULT_END_OF_INPUT;
            }
            position += read;
            if (bytesRemaining != C.LENGTH_UNSET)
                bytesRemaining -= read;
            bytesTransferred(read);
            return read;
        }

        if (delegate == null)
            return C.RESULT_END_OF_INPUT;

        if (remoteM2ts) {
            if (bytesRemaining == 0)
                return C.RESULT_END_OF_INPUT;
            int want = length;
            if (bytesRemaining != C.LENGTH_UNSET)
                want = (int) Math.min(want, bytesRemaining);
            int total = 0;
            while (total < want) {
                if (remotePacketRemaining == 0) {
                    int skipped = 0;
                    while (skipped < M2TS_HEADER_SIZE) {
                        int n = delegate.read(remoteSkip, skipped, M2TS_HEADER_SIZE - skipped);
                        if (n <= 0) break;
                        skipped += n;
                    }
                    if (skipped < M2TS_HEADER_SIZE) break;
                    remotePacketRemaining = TS_PACKET_SIZE;
                }
                int take = Math.min(want - total, remotePacketRemaining);
                int n = delegate.read(buffer, offset + total, take);
                if (n <= 0) break;
                total += n;
                remotePacketRemaining -= n;
            }
            if (total > 0) {
                position += total;
                if (bytesRemaining != C.LENGTH_UNSET)
                    bytesRemaining -= total;
                bytesTransferred(total);
                return total;
            }
            bytesRemaining = 0;
            return C.RESULT_END_OF_INPUT;
        }

        int read = delegate.read(buffer, offset, length);
        if (read > 0)
            bytesTransferred(read);
        return read;
    }

    @Override
    public Uri getUri() {
        if (delegate != null)
            return delegate.getUri();
        return uri;
    }

    @Override
    public void close() throws IOException {
        IOException failure = null;
        if (image != null) {
            image.close();
            image = null;
        }
        if (m2ts != null) {
            m2ts.close();
            m2ts = null;
        }
        remoteM2ts = false;
        remoteM2tsStarted = false;
        remotePacketRemaining = 0;
        if (delegate != null) {
            try {
                delegate.close();
            } catch (IOException e) {
                failure = e;
            }
            delegate = null;
        }
        if (opened) {
            opened = false;
            transferEnded();
        }
        if (failure != null)
            throw failure;
    }

    private static String remoteIsoUrl(Uri uri) {
        if (uri == null)
            return null;
        String scheme = uri.getScheme();
        if (scheme == null || (!"http".equalsIgnoreCase(scheme) && !"https".equalsIgnoreCase(scheme)))
            return null;
        String url = uri.toString();
        return AmbientRemote.looksIso(url) ? url : null;
    }

    private static String localPath(Uri uri, String extension) {
        if (uri == null)
            return null;
        String scheme = uri.getScheme();
        if (scheme != null && scheme.length() > 0 && !"file".equalsIgnoreCase(scheme))
            return null;
        String path = uri.getPath();
        if (path == null || path.length() < extension.length())
            return null;
        if (!path.toLowerCase(Locale.ROOT).endsWith(extension))
            return null;
        return path;
    }

    /**
     * Sequential/seekable view of a raw 192-byte-packet M2TS file that exposes
     * a plain 188-byte Transport Stream (each packet's 4-byte TP_extra header
     * is skipped).
     */
    private static final class M2tsView {
        private static final int TS_PACKET_SIZE = 188;
        private static final int M2TS_PACKET_SIZE = 192;
        private static final int M2TS_HEADER_SIZE = 4;
        private static final int PACKET_BATCH = 340;

        private final RandomAccessFile file;
        private final long rawLength;
        private final long length;
        private final byte[] scratch = new byte[PACKET_BATCH * M2TS_PACKET_SIZE];

        private M2tsView(RandomAccessFile file, long rawLength, long length) {
            this.file = file;
            this.rawLength = rawLength;
            this.length = length;
        }

        static M2tsView open(String path) throws IOException {
            RandomAccessFile raf = new RandomAccessFile(path, "r");
            try {
                long raw = raf.length();
                int need = M2TS_PACKET_SIZE * 5;
                if (raw < need) {
                    raf.close();
                    return null;
                }
                byte[] head = new byte[need];
                raf.seek(0);
                raf.readFully(head);
                boolean plainTs = true;
                for (int i = 0; i < 5; i++) {
                    if (head[i * TS_PACKET_SIZE] != 0x47) {
                        plainTs = false;
                        break;
                    }
                }
                if (plainTs) {
                    raf.close();
                    return null;
                }
                boolean m2tsPackets = true;
                for (int i = 0; i < 5; i++) {
                    if (head[M2TS_HEADER_SIZE + i * M2TS_PACKET_SIZE] != 0x47) {
                        m2tsPackets = false;
                        break;
                    }
                }
                if (!m2tsPackets) {
                    raf.close();
                    return null;
                }
                long packets = raw / M2TS_PACKET_SIZE;
                long virtualLength = packets * TS_PACKET_SIZE;
                if (virtualLength <= 0) {
                    raf.close();
                    return null;
                }
                return new M2tsView(raf, raw, virtualLength);
            } catch (IOException e) {
                try {
                    raf.close();
                } catch (IOException ignored) {
                }
                throw e;
            }
        }

        long length() {
            return length;
        }

        void close() {
            try {
                file.close();
            } catch (IOException ignored) {
            }
        }

        int read(long position, byte[] buffer, int offset, int len) {
            if (len == 0)
                return 0;
            if (position < 0 || position >= length)
                return -1;

            int total = 0;
            try {
                while (total < len && position < length) {
                    long packetIndex = position / TS_PACKET_SIZE;
                    int within = (int) (position % TS_PACKET_SIZE);
                    long packetStart = packetIndex * M2TS_PACKET_SIZE;
                    long packetsAvailable = (rawLength - packetStart) / M2TS_PACKET_SIZE;
                    if (packetsAvailable <= 0)
                        break;

                    int packetsToRead = (int) Math.min(packetsAvailable, PACKET_BATCH);
                    int rawBytes = packetsToRead * M2TS_PACKET_SIZE;
                    file.seek(packetStart);
                    int got = 0;
                    while (got < rawBytes) {
                        int n = file.read(scratch, got, rawBytes - got);
                        if (n <= 0)
                            break;
                        got += n;
                    }
                    if (got <= M2TS_HEADER_SIZE)
                        break;

                    int consumed = 0;
                    int skip = within;
                    for (int scratchPos = 0;
                         scratchPos + M2TS_HEADER_SIZE < got && total < len;
                         scratchPos += M2TS_PACKET_SIZE) {
                        int payloadStart = scratchPos + M2TS_HEADER_SIZE + skip;
                        int available = Math.min(TS_PACKET_SIZE - skip, got - payloadStart);
                        if (available <= 0)
                            break;
                        int take = Math.min(available, len - total);
                        System.arraycopy(scratch, payloadStart, buffer, offset + total, take);
                        total += take;
                        consumed += take;
                        skip = 0;
                        if (take < available || scratchPos + M2TS_PACKET_SIZE > got)
                            break;
                    }
                    if (consumed <= 0)
                        break;
                    position += consumed;
                }
            } catch (IOException e) {
                return total > 0 ? total : -1;
            }
            return total > 0 ? total : -1;
        }
    }
}
