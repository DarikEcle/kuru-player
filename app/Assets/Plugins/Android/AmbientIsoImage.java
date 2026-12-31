import java.io.IOException;
import java.io.RandomAccessFile;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.Comparator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;

/**
 * Minimal read-only UDF 2.50/2.60 (Blu-ray BDMV) image reader.
 *
 * <p>It parses the volume descriptors, physical/metadata partitions and the
 * BDMV directory tree, selects the main clip from BDMV/PLAYLIST/*.mpls (or
 * the largest .m2ts in BDMV/STREAM) and exposes that file as one virtual byte
 * stream, transparently mapping its UDF extents onto the ISO file. ExoPlayer's
 * standard TsExtractor then sniffs and plays the M2TS bytes.
 */
final class AmbientIsoImage {
    private static final int SECTOR = 2048;

    private static final int TAG_AVDP = 2;
    private static final int TAG_PD = 5;
    private static final int TAG_LVD = 6;
    private static final int TAG_TERM = 8;
    private static final int TAG_FSD = 256;
    private static final int TAG_FID = 257;
    private static final int TAG_AED = 258;
    private static final int TAG_INDIRECT = 259;
    private static final int TAG_FE = 261;
    private static final int TAG_EFE = 266;

    private static final int FID_DIRECTORY = 0x02;
    private static final int FID_DELETED = 0x04;
    private static final int FID_PARENT = 0x08;
    private static final int MAX_ICB_CHAIN = 4;
    private static final int MAX_AD_CHAIN = 64;
    private static final int TS_PACKET_SIZE = 188;
    private static final int M2TS_PACKET_SIZE = 192;
    private static final int M2TS_HEADER_SIZE = 4;
    private static final int PACKET_BATCH = 340;

    interface Source {
        long length() throws IOException;
        int read(long position, byte[] buffer, int offset, int length) throws IOException;
        void close();
    }

    private static Source wrap(final RandomAccessFile file) {
        return new Source() {
            @Override
            public long length() throws IOException {
                return file.length();
            }

            @Override
            public int read(long position, byte[] buffer, int offset, int length) throws IOException {
                file.seek(position);
                return file.read(buffer, offset, length);
            }

            @Override
            public void close() {
                try {
                    file.close();
                } catch (IOException ignored) {
                }
            }
        };
    }

    private final Source source;
    private final long fileLength;
    private final List<PartitionMap> maps = new ArrayList<PartitionMap>();
    private final List<Pd> partitions = new ArrayList<Pd>();
    private final List<Segment> segments = new ArrayList<Segment>();
    private final List<TitleInfo> titles = new ArrayList<TitleInfo>();

    /** One selectable Blu-ray title / episode: an .mpls playlist and its first clip. */
    static final class TitleInfo {
        final int index;
        final String playlistName;
        final String clipName;
        final long durationMs;
        final Entry baseEntry;
        final Entry ssifEntry;

        TitleInfo(int index, String playlistName, String clipName, long durationMs,
                  Entry baseEntry, Entry ssifEntry) {
            this.index = index;
            this.playlistName = playlistName == null ? "" : playlistName;
            this.clipName = clipName == null ? "" : clipName;
            this.durationMs = Math.max(0L, durationMs);
            this.baseEntry = baseEntry;
            this.ssifEntry = ssifEntry;
        }

        boolean hasSsif() {
            return ssifEntry != null;
        }
    }

    private byte[] lvd;
    private long rawLength;
    private long virtualLength;
    private final boolean preferSsif;
    private final int requestedTitleIndex;
    private int selectedTitleIndex = -1;
    private boolean usedSsif;
    private int packetStride = TS_PACKET_SIZE;
    private int packetHeader;
    private byte[] stripScratch;
    private String streamName = "";
    private String summary = "";
    private String extentSummary = "";
    private long playlistDurationMs;

    AmbientIsoImage(RandomAccessFile file) throws IOException {
        this(wrap(file), false, -1);
    }

    AmbientIsoImage(RandomAccessFile file, boolean preferSsif) throws IOException {
        this(wrap(file), preferSsif, -1);
    }

    AmbientIsoImage(RandomAccessFile file, boolean preferSsif, int titleIndex) throws IOException {
        this(wrap(file), preferSsif, titleIndex);
    }

    AmbientIsoImage(Source source) throws IOException {
        this(source, false, -1);
    }

    AmbientIsoImage(Source source, boolean preferSsif) throws IOException {
        this(source, preferSsif, -1);
    }

    AmbientIsoImage(Source source, boolean preferSsif, int titleIndex) throws IOException {
        this.source = source;
        this.fileLength = source.length();
        this.preferSsif = preferSsif;
        this.requestedTitleIndex = titleIndex;

        try {
            parse();
        } catch (IOException e) {
            throw e;
        } catch (RuntimeException e) {
            throw new IOException("ISO: " + e, e);
        }
    }

    int titleCount() {
        return titles.size();
    }

    TitleInfo titleAt(int index) {
        return index >= 0 && index < titles.size() ? titles.get(index) : null;
    }

    int selectedTitleIndex() {
        return selectedTitleIndex;
    }

    long length() {
        return virtualLength;
    }

    String describe() {
        return summary;
    }

    boolean usedSsif() {
        return usedSsif;
    }

    /** Duration in milliseconds from the selected .mpls playlist, or 0 if unknown. */
    long durationMs() {
        return playlistDurationMs;
    }

    String extentSummary() {
        return extentSummary;
    }

    void close() {
        source.close();
    }

    /**
     * Reads up to {@code length} bytes of the exposed stream at {@code position}.
     * Returns -1 at end of stream. Blu-ray M2TS clips store a 4-byte TP_extra
     * header in front of every 188-byte transport packet; Media3's TsExtractor
     * only sniffs/reads plain 188-byte packets, so that header is stripped here
     * and the exposed stream is a standard 188-byte Transport Stream.
     */
    int read(long position, byte[] buffer, int offset, int length) {
        if (packetHeader == 0)
            return readRaw(position, buffer, offset, length);
        if (length == 0)
            return 0;
        if (position < 0 || position >= virtualLength)
            return -1;

        byte[] scratch = stripScratch;
        if (scratch == null) {
            scratch = new byte[PACKET_BATCH * M2TS_PACKET_SIZE];
            stripScratch = scratch;
        }

        int total = 0;
        while (total < length && position < virtualLength) {
            long packetIndex = position / TS_PACKET_SIZE;
            int within = (int) (position % TS_PACKET_SIZE);
            long packetStart = packetIndex * M2TS_PACKET_SIZE;
            long packetsAvailable = (rawLength - packetStart) / M2TS_PACKET_SIZE;
            if (packetsAvailable <= 0)
                break;

            int packetsToRead = (int) Math.min(packetsAvailable, PACKET_BATCH);
            int rawBytes = packetsToRead * M2TS_PACKET_SIZE;
            int got = readRaw(packetStart, scratch, 0, rawBytes);
            if (got <= packetHeader)
                break;

            int consumed = 0;
            int skip = within;
            for (int scratchPos = 0;
                 scratchPos + packetHeader < got && total < length;
                 scratchPos += M2TS_PACKET_SIZE) {
                int payloadStart = scratchPos + packetHeader + skip;
                int available = Math.min(TS_PACKET_SIZE - skip, got - payloadStart);
                if (available <= 0)
                    break;
                int take = Math.min(available, length - total);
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
        return total > 0 ? total : -1;
    }

    /**
     * Reads raw logical bytes of the clip exactly as stored in the image
     * (M2TS packets still include their 4-byte TP_extra header).
     */
    private int readRaw(long position, byte[] buffer, int offset, int length) {
        if (length == 0)
            return 0;
        if (position < 0 || position >= rawLength)
            return -1;

        int total = 0;
        try {
            while (total < length && position < rawLength) {
                Segment segment = findSegment(position);
                if (segment == null)
                    break;

                long inSegment = position - segment.virtualStart;
                long available = Math.min(segment.length - inSegment, rawLength - position);
                int count = (int) Math.min(available, length - total);
                if (count <= 0)
                    break;

                if (segment.fileOffset < 0) {
                    Arrays.fill(buffer, offset + total, offset + total + count, (byte) 0);
                } else {
                    int filled = 0;
                    while (filled < count) {
                        int got = readPartial(segment.fileOffset + inSegment + filled,
                                buffer, offset + total + filled, count - filled);
                        if (got <= 0)
                            break;
                        filled += got;
                    }
                    if (filled < count) {
                        // Truncated image: keep playback deterministic.
                        Arrays.fill(buffer, offset + total + filled,
                                offset + total + count, (byte) 0);
                    }
                }

                total += count;
                position += count;
            }
        } catch (IOException e) {
            return total > 0 ? total : -1;
        }

        return total > 0 ? total : -1;
    }

    private void detectPacketLayout() {
        packetStride = TS_PACKET_SIZE;
        packetHeader = 0;
        int need = M2TS_PACKET_SIZE * 5;
        if (rawLength < need)
            return;
        byte[] head = new byte[need];
        if (readRaw(0, head, 0, need) < need)
            return;

        if (isTs188(head))
            return;

        if (head[4] == 0x47
                && head[4 + 192] == 0x47
                && head[4 + 384] == 0x47
                && head[4 + 576] == 0x47
                && head[4 + 768] == 0x47) {
            packetStride = M2TS_PACKET_SIZE;
            packetHeader = M2TS_HEADER_SIZE;
        }
    }

    private static boolean isTs188(byte[] data) {
        for (int i = 0; i < 5; i++) {
            if (data[i * TS_PACKET_SIZE] != 0x47)
                return false;
        }
        return true;
    }

    // ------------------------------------------------------------------
    // UDF parsing
    // ------------------------------------------------------------------

    private void parse() throws IOException {
        long totalSectors = fileLength / SECTOR;
        if (totalSectors < 300)
            throw new IOException("file too small to be UDF");

        long[] candidates = {256L, totalSectors - 1, totalSectors - 257, 512L};
        byte[] anchor = null;
        for (long candidate : candidates) {
            if (candidate < 0 || candidate >= totalSectors)
                continue;
            byte[] block = readSectorOrNull(candidate);
            if (block == null)
                continue;
            if (u16(block, 0) == TAG_AVDP && u16(block, 2) >= 2
                    && u32(block, 12) == candidate) {
                anchor = block;
                break;
            }
        }
        if (anchor == null)
            throw new IOException("UDF anchor not found");

        long mainLen = u32(anchor, 16);
        long mainLoc = u32(anchor, 20);
        long reserveLen = u32(anchor, 24);
        long reserveLoc = u32(anchor, 28);

        boolean loaded = loadVolumeDescriptors(mainLoc, mainLen);
        if (!loaded) {
            partitions.clear();
            lvd = null;
            loaded = loadVolumeDescriptors(reserveLoc, reserveLen);
        }
        if (!loaded || lvd == null)
            throw new IOException("UDF volume descriptors not found");

        int mapTableLength = (int) u32(lvd, 264);
        int mapCount = (int) u32(lvd, 268);
        if (440 + mapTableLength > SECTOR || mapTableLength < 0 || mapCount <= 0)
            throw new IOException("bad UDF partition map table");

        int offset = 440;
        int mapEnd = 440 + mapTableLength;
        for (int index = 0; index < mapCount && offset + 2 <= mapEnd; index++) {
            int type = lvd[offset] & 0xff;
            int length = lvd[offset + 1] & 0xff;
            if (length < 2 || offset + length > mapEnd)
                throw new IOException("bad UDF partition map entry");

            PartitionMap map = new PartitionMap();
            map.type = type;
            if (type == 1) {
                if (length < 6)
                    throw new IOException("short physical partition map");
                map.partNum = u16(lvd, offset + 4);
            } else if (type == 2) {
                if (length < 60)
                    throw new IOException("short metadata partition map");
                map.partNum = u16(lvd, offset + 38);
                map.metaFileLoc = u32(lvd, offset + 40);
                map.mirrorFileLoc = u32(lvd, offset + 44);
                map.bitmapFileLoc = u32(lvd, offset + 48);
            }
            maps.add(map);
            offset += length;
        }
        if (maps.isEmpty())
            throw new IOException("no UDF partition maps");

        int firstPhysical = -1;
        for (int i = 0; i < maps.size(); i++) {
            PartitionMap map = maps.get(i);
            if (map.type == 1) {
                Pd pd = findPartitionDescriptor(map.partNum);
                if (pd == null)
                    throw new IOException("no partition descriptor for map " + i);
                map.pdStart = pd.start;
                map.pdLength = pd.length;
                map.physRef = i;
                if (firstPhysical < 0)
                    firstPhysical = i;
            }
        }
        if (firstPhysical < 0)
            throw new IOException("no physical UDF partition");

        for (int i = 0; i < maps.size(); i++) {
            PartitionMap map = maps.get(i);
            if (map.type != 2)
                continue;

            map.physRef = firstPhysical;
            for (int j = 0; j < maps.size(); j++) {
                PartitionMap candidate = maps.get(j);
                if (candidate.type == 1 && candidate.partNum == map.partNum) {
                    map.physRef = j;
                    break;
                }
            }
            loadMetadataPartition(map);
        }

        long blockSize = u32(lvd, 212);
        if (blockSize != SECTOR)
            throw new IOException("unsupported UDF block size " + blockSize);

        long fsdLength = u32(lvd, 248);
        long fsdBlock = u32(lvd, 252);
        int fsdPart = u16(lvd, 256);
        if (fsdPart < 0 || fsdPart >= maps.size())
            throw new IOException("bad FSD partition reference");
        byte[] fsd = readPartitionBytes(fsdPart, fsdBlock,
                (int) Math.min(Math.max(fsdLength, 512L), SECTOR));
        if (u16(fsd, 0) != TAG_FSD)
            throw new IOException("file set descriptor not found");

        long rootBlock = u32(fsd, 404);
        int rootPart = u16(fsd, 408);
        Map<String, Entry> root = listDirectory(rootPart, rootBlock);

        Entry bdmv = findEntry(root, "BDMV");
        if (bdmv == null)
            bdmv = findBdmvRecursive(root, 3);
        if (bdmv == null)
            throw new IOException("BDMV folder not found on disc");

        Map<String, Entry> bdmvDir = listDirectory(bdmv.partRef, bdmv.block);
        Entry playlistDir = findEntry(bdmvDir, "PLAYLIST");
        Entry streamDir = findEntry(bdmvDir, "STREAM");
        if (streamDir == null || (streamDir.characteristics & FID_DIRECTORY) == 0)
            throw new IOException("BDMV/STREAM not found");

        Map<String, Entry> streams = listDirectory(streamDir.partRef, streamDir.block);

        // BDMV/SSIF (or BDMV/STREAM/SSIF) holds the MVC pairs. Each title can
        // be 3D (has a matching .ssif) or 2D-only (extras on a 3D disc).
        Map<String, Entry> ssifFiles = Collections.emptyMap();
        Entry ssifDir = findEntry(bdmvDir, "SSIF");
        if (ssifDir == null || (ssifDir.characteristics & FID_DIRECTORY) == 0)
            ssifDir = findEntry(streams, "SSIF");
        if (ssifDir != null && (ssifDir.characteristics & FID_DIRECTORY) != 0) {
            try {
                ssifFiles = listDirectory(ssifDir.partRef, ssifDir.block);
            } catch (IOException ignored) {
                ssifFiles = Collections.emptyMap();
            }
        }

        if (playlistDir != null && (playlistDir.characteristics & FID_DIRECTORY) != 0) {
            Map<String, Entry> playlists = listDirectory(playlistDir.partRef, playlistDir.block);
            List<Entry> files = new ArrayList<Entry>();
            for (Entry entry : playlists.values()) {
                if ((entry.characteristics & FID_DIRECTORY) == 0
                        && entry.name.toLowerCase(Locale.ROOT).endsWith(".mpls"))
                    files.add(entry);
            }
            Collections.sort(files, new Comparator<Entry>() {
                @Override
                public int compare(Entry a, Entry b) {
                    return a.name.compareToIgnoreCase(b.name);
                }
            });
            for (Entry playlist : files) {
                String clip;
                long[] durationMsOut = new long[1];
                try {
                    clip = readPlaylistFirstClip(playlist, durationMsOut);
                } catch (IOException e) {
                    clip = null;
                }
                if (clip == null)
                    continue;
                String base = clip.toLowerCase(Locale.ROOT);
                String candidateName = base + ".m2ts";
                Entry candidate = findEntry(streams, candidateName);
                if (candidate == null || (candidate.characteristics & FID_DIRECTORY) != 0)
                    continue;
                Entry ssif = null;
                Entry ssifCandidate = findEntry(ssifFiles, base + ".ssif");
                if (ssifCandidate != null && (ssifCandidate.characteristics & FID_DIRECTORY) == 0)
                    ssif = ssifCandidate;
                titles.add(new TitleInfo(titles.size(), playlist.name, base,
                        durationMsOut[0], candidate, ssif));
            }
        }

        // No usable playlist: expose the largest .m2ts as a single title.
        if (titles.isEmpty()) {
            Entry largest = null;
            long bestSize = -1;
            for (Entry entry : streams.values()) {
                if ((entry.characteristics & FID_DIRECTORY) != 0)
                    continue;
                String lower = entry.name.toLowerCase(Locale.ROOT);
                if (!lower.endsWith(".m2ts"))
                    continue;
                try {
                    Fe fe = readFe(entry.partRef, entry.block);
                    if (fe.infoLength > bestSize) {
                        bestSize = fe.infoLength;
                        largest = entry;
                    }
                } catch (IOException ignored) {
                }
            }
            if (largest == null)
                throw new IOException("no .m2ts stream found in BDMV/STREAM");
            String base = largest.name.toLowerCase(Locale.ROOT);
            if (base.endsWith(".m2ts"))
                base = base.substring(0, base.length() - ".m2ts".length());
            Entry ssif = null;
            Entry ssifCandidate = findEntry(ssifFiles, base + ".ssif");
            if (ssifCandidate != null && (ssifCandidate.characteristics & FID_DIRECTORY) == 0)
                ssif = ssifCandidate;
            titles.add(new TitleInfo(0, "", base, 0L, largest, ssif));
        }

        // Default choice: when 3D is preferred, the longest title that has an
        // SSIF pair, otherwise the longest title. A requested title index from
        // the UI title picker wins over the heuristic.
        TitleInfo chosen = null;
        if (requestedTitleIndex >= 0 && requestedTitleIndex < titles.size())
            chosen = titles.get(requestedTitleIndex);
        if (chosen == null) {
            // The default main title is the longest playlist regardless of
            // preferSsif, so the auto-selected title is identical for the MVC
            // probe, MVC open and the 2D ExoPlayer ISO data source. Only when
            // no playlist has a duration do we prefer an SSIF title.
            boolean any3d = false;
            boolean anyDuration = false;
            for (TitleInfo t : titles) {
                if (t.hasSsif())
                    any3d = true;
                if (t.durationMs > 0L)
                    anyDuration = true;
            }
            long bestDuration = -1L;
            for (TitleInfo t : titles) {
                if (preferSsif && any3d && !anyDuration && !t.hasSsif())
                    continue;
                if (t.durationMs > bestDuration) {
                    bestDuration = t.durationMs;
                    chosen = t;
                }
            }
            if (chosen == null)
                chosen = titles.get(0);
        }

        selectedTitleIndex = chosen.index;
        playlistDurationMs = chosen.durationMs;
        Entry selected;
        String selectedName;
        usedSsif = false;
        if (preferSsif && chosen.ssifEntry != null) {
            selected = chosen.ssifEntry;
            selectedName = chosen.ssifEntry.name;
            usedSsif = true;
        } else {
            selected = chosen.baseEntry;
            selectedName = chosen.baseEntry.name;
        }

        Fe video = readFe(selected.partRef, selected.block);
        if (video.infoLength <= 0 || video.infoLength > (1L << 40))
            throw new IOException("bad stream size " + video.infoLength);
        buildSegments(video);

        this.rawLength = video.infoLength;
        detectPacketLayout();
        if (packetHeader > 0) {
            long packets = rawLength / packetStride;
            this.virtualLength = packets * (packetStride - packetHeader);
        } else {
            this.virtualLength = rawLength;
        }
        if (virtualLength <= 0)
            throw new IOException("empty stream " + video.infoLength);

        this.streamName = selectedName.toUpperCase(Locale.ROOT);
        StringBuilder es = new StringBuilder();
        for (Extent e : video.extents) {
            es.append(e.type).append(':').append(e.partRef).append(':').append(e.block)
                    .append(':').append(e.length).append(' ');
        }
        this.extentSummary = es.toString();
        this.summary = "stream=" + streamName + " length=" + virtualLength
                + " segments=" + segments.size() + " maps=" + maps.size()
                + (packetHeader > 0 ? " packets=192->188" : "")
                + (usedSsif ? " ssif=1" : "")
                + " title=" + (selectedTitleIndex + 1) + "/" + titles.size()
                + " durMs=" + playlistDurationMs;
    }

    private boolean loadVolumeDescriptors(long loc, long len) throws IOException {
        long count = Math.min(len / SECTOR, 64);
        if (loc <= 0 || count <= 0 || (loc + count) * SECTOR > fileLength)
            return false;

        for (long i = 0; i < count; i++) {
            byte[] block = readSectorOrNull(loc + i);
            if (block == null)
                break;
            int tag = u16(block, 0);
            if (tag == TAG_PD) {
                partitions.add(new Pd(u16(block, 0x16), u32(block, 0xbc), u32(block, 0xc0)));
            } else if (tag == TAG_LVD) {
                if (lvd == null)
                    lvd = block;
            } else if (tag == TAG_TERM) {
                break;
            } else if (tag == 0 || tag > 9) {
                break;
            }
        }
        return lvd != null && !partitions.isEmpty();
    }

    private Pd findPartitionDescriptor(int partNum) {
        for (Pd pd : partitions) {
            if (pd.number == partNum)
                return pd;
        }
        return partitions.isEmpty() ? null : partitions.get(0);
    }

    private void loadMetadataPartition(PartitionMap map) throws IOException {
        long loc = map.metaFileLoc;
        if (loc == 0xffffffffL || loc == 0)
            loc = map.mirrorFileLoc;
        if (loc != 0xffffffffL) {
            try {
                Fe fe = readFe(map.physRef, loc);
                map.metaChunks = buildMetaChunks(fe);
                if (!map.metaChunks.isEmpty())
                    return;
            } catch (IOException ignored) {
            }
        }
        if (map.mirrorFileLoc != 0xffffffffL && map.mirrorFileLoc != loc) {
            try {
                Fe fe = readFe(map.physRef, map.mirrorFileLoc);
                map.metaChunks = buildMetaChunks(fe);
                if (!map.metaChunks.isEmpty())
                    return;
            } catch (IOException ignored) {
            }
        }
        throw new IOException("metadata partition file not readable");
    }

    private List<MetaChunk> buildMetaChunks(Fe fe) throws IOException {
        List<MetaChunk> chunks = new ArrayList<MetaChunk>();
        long logical = 0;
        for (Extent extent : fe.extents) {
            if (extent.length <= 0)
                continue;
            long fileOffset = -1;
            if (extent.type == 0) {
                fileOffset = mapPartitionOffset(extent.partRef, extent.block * SECTOR);
                if (fileOffset < 0)
                    fileOffset = -1;
            }
            chunks.add(new MetaChunk(logical, extent.length, fileOffset));
            logical += extent.length;
        }
        return chunks;
    }

    private Fe readFe(int partRef, long block) throws IOException {
        int part = partRef;
        long blockNum = block;
        for (int depth = 0; depth < MAX_ICB_CHAIN; depth++) {
            byte[] data = readPartitionBytes(part, blockNum, SECTOR);
            int tag = u16(data, 0);
            if (tag == TAG_INDIRECT) {
                long length = u32(data, 36);
                long nextBlock = u32(data, 40);
                int nextPart = u16(data, 44);
                if (length <= 0 || nextPart < 0 || nextPart >= maps.size())
                    throw new IOException("bad indirect entry");
                part = nextPart;
                blockNum = nextBlock;
                continue;
            }
            return parseFe(data, part);
        }
        throw new IOException("ICB chain too deep");
    }

    private Fe parseFe(byte[] data, int fePart) throws IOException {
        int tag = u16(data, 0);
        if (tag != TAG_FE && tag != TAG_EFE)
            throw new IOException("unexpected file entry tag " + tag);

        int leaOffset;
        int ladOffset;
        int base;
        if (tag == TAG_EFE) {
            leaOffset = 208;
            ladOffset = 212;
            base = 216;
        } else {
            leaOffset = 168;
            ladOffset = 172;
            base = 176;
        }

        Fe fe = new Fe();
        fe.tag = tag;
        fe.fileType = data[27] & 0xff;
        fe.infoLength = u64(data, 56);

        int flags = u16(data, 34);
        int adType = flags & 7;
        long lea = u32(data, leaOffset);
        long lad = u32(data, ladOffset);
        if (lea < 0 || lad < 0 || base + lea + lad > SECTOR)
            throw new IOException("FE descriptors exceed block (adType=" + adType + ")");
        if (adType > 2)
            throw new IOException("unsupported allocation descriptor type " + adType);

        int start = (int) (base + lea);
        int bytes = (int) lad;
        parseAdChain(data, start, bytes, adType, fePart, fe.extents);
        return fe;
    }

    private void parseAdChain(byte[] data, int start, int bytes, int adType, int fePart,
                             List<Extent> out) throws IOException {
        int stride = adType == 0 ? 8 : (adType == 1 ? 16 : 20);
        int blockOffset = start;
        int blockBytes = bytes;
        byte[] block = data;
        int chains = 0;

        while (true) {
            boolean followed = false;
            int p = blockOffset;
            int end = blockOffset + blockBytes;
            while (p + stride <= end) {
                long rawLength = u32(block, p);
                int type = (int) (rawLength >>> 30);
                long length = rawLength & 0x3fffffffL;

                long extentBlock;
                int extentPart;
                if (adType == 0) {
                    extentBlock = u32(block, p + 4);
                    extentPart = fePart;
                } else if (adType == 1) {
                    extentBlock = u32(block, p + 4);
                    extentPart = u16(block, p + 8);
                } else {
                    extentBlock = u32(block, p + 12);
                    extentPart = u16(block, p + 16);
                }

                if (type == 3) {
                    if (++chains > MAX_AD_CHAIN)
                        throw new IOException("allocation descriptor chain too long");
                    byte[] next = readPartitionBytes(extentPart, extentBlock, SECTOR);
                    if (u16(next, 0) != TAG_AED)
                        throw new IOException("allocation extent descriptor missing");
                    long nextLen = u32(next, 20);
                    if (nextLen < 0 || nextLen > SECTOR - 24)
                        throw new IOException("bad allocation extent length");
                    block = next;
                    blockOffset = 24;
                    blockBytes = (int) nextLen;
                    followed = true;
                    break;
                }

                if (type == 0 && (adType == 2)) {
                    // ext_ad: Recorded Length (4) and Information Length (8) follow
                    // the 4-byte extent length; use the recorded bytes for the stream.
                    long recorded = u32(block, p + 4);
                    if (recorded > 0 && recorded < length)
                        length = recorded;
                }

                if (length > 0) {
                    Extent extent = new Extent();
                    extent.type = type;
                    extent.length = length;
                    extent.partRef = extentPart;
                    extent.block = extentBlock;
                    out.add(extent);
                }
                p += stride;
            }
            if (!followed)
                break;
        }
    }

    private Map<String, Entry> listDirectory(int partRef, long block) throws IOException {
        Fe fe = readFe(partRef, block);
        if (fe.fileType != 4)
            throw new IOException("not a directory (type " + fe.fileType + ")");
        Map<String, Entry> result = new LinkedHashMap<String, Entry>();
        if (fe.infoLength <= 0 || fe.infoLength > (16L << 20))
            return result;

        int length = (int) fe.infoLength;
        byte[] data = new byte[length];
        int written = 0;
        for (Extent extent : fe.extents) {
            if (written >= length)
                break;
            int take = (int) Math.min(extent.length, length - written);
            if (take <= 0)
                continue;
            if (extent.type == 0)
                readPartitionInto(extent.partRef, extent.block, data, written, take);
            written += take;
        }

        int pos = 0;
        while (pos + 38 <= length) {
            if (u16(data, pos) != TAG_FID)
                break;
            int characteristics = data[pos + 18] & 0xff;
            int nameLength = data[pos + 19] & 0xff;
            long icbLength = u32(data, pos + 20);
            long icbBlock = u32(data, pos + 24);
            int icbPart = u16(data, pos + 28);
            int implementationUseLength = u16(data, pos + 36);
            int total = 38 + implementationUseLength + nameLength;
            int nameOffset = pos + 38 + implementationUseLength;
            if (nameOffset + nameLength > length || total <= 0)
                break;

            if ((characteristics & (FID_DELETED | FID_PARENT)) == 0 && nameLength > 1) {
                String name = decodeDstring(data, nameOffset, nameLength);
                if (name.length() > 0) {
                    Entry entry = new Entry();
                    entry.name = name;
                    entry.characteristics = characteristics;
                    entry.partRef = icbPart;
                    entry.block = icbBlock;
                    entry.length = icbLength;
                    result.put(name.toLowerCase(Locale.ROOT), entry);
                }
            }

            int step = (total + 3) & ~3;
            if (step <= 0)
                break;
            pos += step;
        }
        return result;
    }

    private Entry findBdmvRecursive(Map<String, Entry> directory, int depth) throws IOException {
        if (depth <= 0)
            return null;
        List<Entry> subdirs = new ArrayList<Entry>();
        for (Entry entry : directory.values()) {
            if ((entry.characteristics & FID_DIRECTORY) == 0)
                continue;
            if ("BDMV".equalsIgnoreCase(entry.name))
                return entry;
            subdirs.add(entry);
        }
        for (Entry dir : subdirs) {
            if (dir.name.startsWith("."))
                continue;
            try {
                Map<String, Entry> child = listDirectory(dir.partRef, dir.block);
                Entry found = findBdmvRecursive(child, depth - 1);
                if (found != null)
                    return found;
            } catch (IOException ignored) {
            }
        }
        return null;
    }

    private String readPlaylistFirstClip(Entry playlist, long[] durationMsOut) throws IOException {
        if (playlist.length <= 0 || playlist.length > (1L << 20))
            return null;
        Fe fe = readFe(playlist.partRef, playlist.block);
        if (fe.infoLength < 20 || fe.infoLength > (1L << 20))
            return null;
        byte[] data = new byte[(int) fe.infoLength];
        int written = 0;
        for (Extent extent : fe.extents) {
            if (written >= data.length)
                break;
            int take = (int) Math.min(extent.length, data.length - written);
            if (take <= 0)
                continue;
            if (extent.type == 0)
                readPartitionInto(extent.partRef, extent.block, data, written, take);
            written += take;
        }
        if (written < 20 || data[0] != 'M' || data[1] != 'P' || data[2] != 'L' || data[3] != 'S')
            return null;
        long playlistStart = be32(data, 8);
        if (playlistStart < 0 || playlistStart + 12 > data.length)
            return null;
        int itemCount = be16(data, (int) playlistStart + 6);
        int itemLength = be16(data, (int) playlistStart + 10);
        if (itemCount <= 0 || itemLength < 7)
            return null;

        // The image exposes only the clip file of the first PlayItem, so its
        // IN_time / OUT_time (45 kHz ticks) is the duration of what is actually
        // played. This .mpls is the only duration source for a raw Blu-ray TS:
        // ExoPlayer's TsExtractor reports TIME_UNSET for it.
        int pos = (int) playlistStart + 10;
        if (pos + 2 > data.length)
            return null;
        int length = be16(data, pos);
        if (length < 22 || pos + 2 + length > data.length)
            return null;

        StringBuilder clip = new StringBuilder(5);
        for (int c = 0; c < 5; c++) {
            char ch = (char) (data[pos + 2 + c] & 0xff);
            if (!((ch >= '0' && ch <= '9') || (ch >= 'A' && ch <= 'Z') ||
                    (ch >= 'a' && ch <= 'z')))
                return null;
            clip.append(ch);
        }
        long inTime = be32(data, pos + 14);
        long outTime = be32(data, pos + 18);
        if (durationMsOut != null)
            durationMsOut[0] = outTime > inTime ? (outTime - inTime) / 45L : 0L;
        return clip.toString();
    }

    // ------------------------------------------------------------------
    // Extent -> virtual stream mapping
    // ------------------------------------------------------------------

    private void buildSegments(Fe fe) throws IOException {
        segments.clear();
        long virtual = 0;
        for (Extent extent : fe.extents) {
            if (virtual >= fe.infoLength)
                break;
            long take = Math.min(extent.length, fe.infoLength - virtual);
            if (take <= 0)
                continue;

            if (extent.type != 0 || extent.partRef < 0 || extent.partRef >= maps.size()) {
                segments.add(new Segment(virtual, take, -1));
            } else {
                PartitionMap map = maps.get(extent.partRef);
                if (map.type == 1) {
                    long fileOffset = (map.pdStart + extent.block) * SECTOR;
                    segments.add(new Segment(virtual, take, fileOffset));
                } else if (map.type == 2) {
                    long posInPart = extent.block * SECTOR;
                    long done = 0;
                    while (done < take) {
                        long fileOffset = mapPartitionOffset(extent.partRef, posInPart + done);
                        long chunk = Math.min(take - done, SECTOR - ((posInPart + done) % SECTOR));
                        if (chunk <= 0)
                            break;
                        segments.add(new Segment(virtual + done, chunk, fileOffset));
                        done += chunk;
                    }
                } else {
                    throw new IOException("stream uses unsupported partition map " + map.type);
                }
            }
            virtual += take;
        }
        if (virtual < fe.infoLength)
            segments.add(new Segment(virtual, fe.infoLength - virtual, -1));
    }

    private Segment findSegment(long position) {
        int low = 0;
        int high = segments.size() - 1;
        while (low <= high) {
            int mid = (low + high) >>> 1;
            Segment segment = segments.get(mid);
            if (position < segment.virtualStart) {
                high = mid - 1;
            } else if (position >= segment.virtualStart + segment.length) {
                low = mid + 1;
            } else {
                return segment;
            }
        }
        return null;
    }

    private long mapPartitionOffset(int partRef, long byteOffset) throws IOException {
        if (partRef < 0 || partRef >= maps.size())
            throw new IOException("bad partition reference " + partRef);
        PartitionMap map = maps.get(partRef);
        if (map.type == 1) {
            long offset = map.pdStart * SECTOR + byteOffset;
            if (offset < 0 || offset >= fileLength)
                throw new IOException("physical partition offset out of range");
            return offset;
        }
        if (map.type == 2) {
            if (map.metaChunks == null)
                throw new IOException("metadata partition not loaded");
            for (MetaChunk chunk : map.metaChunks) {
                if (byteOffset >= chunk.logicalStart
                        && byteOffset < chunk.logicalStart + chunk.length) {
                    if (chunk.fileOffset < 0)
                        return -1;
                    return chunk.fileOffset + (byteOffset - chunk.logicalStart);
                }
            }
            throw new IOException("metadata block outside metadata file");
        }
        throw new IOException("unsupported partition map type " + map.type);
    }

    private void readPartitionInto(int partRef, long block, byte[] dst, int dstOffset,
                                   int length) throws IOException {
        long posInPart = block * SECTOR;
        int done = 0;
        while (done < length) {
            long fileOffset = mapPartitionOffset(partRef, posInPart);
            int inBlock = (int) (posInPart & (SECTOR - 1));
            int chunk = Math.min(length - done, SECTOR - inBlock);
            if (fileOffset < 0) {
                Arrays.fill(dst, dstOffset + done, dstOffset + done + chunk, (byte) 0);
            } else {
                readFully(fileOffset, dst, dstOffset + done, chunk);
            }
            posInPart += chunk;
            done += chunk;
        }
    }

    private byte[] readPartitionBytes(int partRef, long block, int length) throws IOException {
        byte[] data = new byte[length];
        readPartitionInto(partRef, block, data, 0, length);
        return data;
    }

    private byte[] readSectorOrNull(long sector) throws IOException {
        long offset = sector * SECTOR;
        if (offset < 0 || offset + SECTOR > fileLength)
            return null;
        byte[] data = new byte[SECTOR];
        readFully(offset, data, 0, SECTOR);
        return data;
    }

    private void readFully(long offset, byte[] dst, int dstOffset, int length) throws IOException {
        if (offset < 0 || offset + length > fileLength)
            throw new IOException("read outside ISO image");
        int filled = 0;
        while (filled < length) {
            int got = source.read(offset + filled, dst, dstOffset + filled, length - filled);
            if (got <= 0)
                throw new java.io.EOFException("short read in ISO image");
            filled += got;
        }
    }

    private int readPartial(long offset, byte[] dst, int dstOffset, int length) throws IOException {
        if (offset < 0 || offset >= fileLength)
            return -1;
        int capped = (int) Math.min(length, fileLength - offset);
        return source.read(offset, dst, dstOffset, capped);
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private static String decodeDstring(byte[] data, int offset, int length) {
        if (length <= 0)
            return "";
        int compression = data[offset] & 0xff;
        int start = offset + 1;
        int count = length - 1;
        if (compression == 8)
            return new String(data, start, count, StandardCharsets.UTF_8).trim();
        if (compression == 16) {
            count &= ~1;
            return new String(data, start, count, StandardCharsets.UTF_16BE).trim();
        }
        return new String(data, start, count, StandardCharsets.ISO_8859_1).trim();
    }

    private static Entry findEntry(Map<String, Entry> entries, String name) {
        return entries.get(name.toLowerCase(Locale.ROOT));
    }

    private static int u16(byte[] data, int offset) {
        return (data[offset] & 0xff) | ((data[offset + 1] & 0xff) << 8);
    }

    private static long u32(byte[] data, int offset) {
        return (data[offset] & 0xffL)
                | ((data[offset + 1] & 0xffL) << 8)
                | ((data[offset + 2] & 0xffL) << 16)
                | ((data[offset + 3] & 0xffL) << 24);
    }

    private static long u64(byte[] data, int offset) {
        return u32(data, offset) | (u32(data, offset + 4) << 32);
    }

    private static int be16(byte[] data, int offset) {
        return ((data[offset] & 0xff) << 8) | (data[offset + 1] & 0xff);
    }

    private static long be32(byte[] data, int offset) {
        return ((data[offset] & 0xffL) << 24)
                | ((data[offset + 1] & 0xffL) << 16)
                | ((data[offset + 2] & 0xffL) << 8)
                | (data[offset + 3] & 0xffL);
    }

    // ------------------------------------------------------------------
    // Data holders
    // ------------------------------------------------------------------

    private static final class Pd {
        final int number;
        final long start;
        final long length;

        Pd(int number, long start, long length) {
            this.number = number;
            this.start = start;
            this.length = length;
        }
    }

    private static final class PartitionMap {
        int type;
        int partNum;
        int physRef = -1;
        long pdStart = -1;
        long pdLength;
        long metaFileLoc = 0xffffffffL;
        long mirrorFileLoc = 0xffffffffL;
        long bitmapFileLoc = 0xffffffffL;
        List<MetaChunk> metaChunks;
    }

    private static final class MetaChunk {
        final long logicalStart;
        final long length;
        final long fileOffset;

        MetaChunk(long logicalStart, long length, long fileOffset) {
            this.logicalStart = logicalStart;
            this.length = length;
            this.fileOffset = fileOffset;
        }
    }

    private static final class Extent {
        int type;
        long length;
        int partRef;
        long block;
    }

    private static final class Segment {
        final long virtualStart;
        final long length;
        final long fileOffset;

        Segment(long virtualStart, long length, long fileOffset) {
            this.virtualStart = virtualStart;
            this.length = length;
            this.fileOffset = fileOffset;
        }
    }

    private static final class Fe {
        int tag;
        int fileType;
        long infoLength;
        final List<Extent> extents = new ArrayList<Extent>();
    }

    private static final class Entry {
        String name;
        int characteristics;
        int partRef;
        long block;
        long length;
    }
}
