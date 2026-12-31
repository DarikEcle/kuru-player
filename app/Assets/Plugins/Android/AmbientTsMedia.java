import android.content.Context;
import android.net.Uri;
import android.util.Log;
import android.util.SparseArray;

import androidx.media3.common.C;
import androidx.media3.common.Format;
import androidx.media3.common.MimeTypes;
import androidx.media3.common.ParserException;
import androidx.media3.common.util.ParsableByteArray;
import androidx.media3.common.util.TimestampAdjuster;
import androidx.media3.common.util.Util;
import androidx.media3.datasource.DataSource;
import androidx.media3.datasource.DataSpec;
import androidx.media3.datasource.DefaultDataSource;
import androidx.media3.extractor.DtsUtil;
import androidx.media3.extractor.ExtractorOutput;
import androidx.media3.extractor.TrackOutput;
import androidx.media3.extractor.ts.Ac3Reader;
import androidx.media3.extractor.ts.DefaultTsPayloadReaderFactory;
import androidx.media3.extractor.ts.DtsReader;
import androidx.media3.extractor.ts.ElementaryStreamReader;
import androidx.media3.extractor.ts.PesReader;
import androidx.media3.extractor.ts.TsPayloadReader;

import java.io.BufferedOutputStream;
import java.io.ByteArrayOutputStream;
import java.io.DataOutputStream;
import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;

/**
 * MPEG-TS / M2TS / Blu-ray ISO media probing, PGS subtitle extraction and a
 * custom TsExtractor payload-reader factory.
 *
 * Media3's TsExtractor understands AC-3 (0x81), ATSC E-AC-3 (0x87) and some
 * DTS stream types, but not the Blu-ray stream types used by most BDs:
 * TrueHD (0x83, carries an AC-3 core), E-AC-3 (0x84, Dolby Atmos JOC),
 * DTS-HD HRA/MA (0x85/0x86) or PGS subtitles (0x90). The factory below
 * routes those to Media3's AC-3 / DTS readers (FFmpeg decodes the resulting
 * elementary streams), and the scanner exposes complete track metadata for
 * the UI because Android's MediaExtractor returns at most one bogus AC-3
 * track for such files.
 */
final class AmbientTsMedia {
    private static final String TAG = "KuruPlayer";
    private static final char FIELD = '\u001f';
    private static final char RECORD = '\u001e';
    private static final int TS_PACKET = 188;
    private static final int PROBE_BYTES = 2 * 1024 * 1024;

    private AmbientTsMedia() {
    }

    static Context context() {
        try {
            Class<?> unityPlayer = Class.forName("com.unity3d.player.UnityPlayer");
            Object activity = unityPlayer.getField("currentActivity").get(null);
            if (activity instanceof Context)
                return (Context) activity;
        } catch (Throwable ignored) {
        }
        return null;
    }

    static Uri toUri(String path) {
        if (path == null)
            return Uri.EMPTY;
        String lower = path.toLowerCase(Locale.ROOT);
        if (lower.startsWith("http://") || lower.startsWith("https://")
                || lower.startsWith("content://") || lower.startsWith("file://"))
            return Uri.parse(path);
        return Uri.fromFile(new File(path));
    }

    static DataSource openDataSource(String path) throws IOException {
        Context ctx = context();
        if (ctx == null)
            throw new IOException("no Android context");
        DataSource.Factory upstream = new DefaultDataSource.Factory(ctx);
        DataSource.Factory factory = new AmbientIsoDataSource.Factory(upstream);
        DataSource ds = factory.createDataSource();
        ds.open(new DataSpec(toUri(path)));
        return ds;
    }

    // ------------------------------------------------------------------
    // Track probe
    // ------------------------------------------------------------------

    static final class TsTrack {
        boolean audio;
        int index;
        int pid;
        String mime = "";
        String language = "";
        int channels;
        int sampleRate;
        String title = "";
    }

    static String probeTracks(String path) {
        DataSource ds = null;
        try {
            ds = openDataSource(path);
            byte[] data = readPrefix(ds, PROBE_BYTES);
            if (data == null || data.length < TS_PACKET * 4)
                return "";

            int pmtPid = findPmtPid(data);
            if (pmtPid < 0)
                return "";
            byte[] pmt = findSection(data, pmtPid);
            if (pmt == null || pmt.length < 12 || (pmt[0] & 0xff) != 0x02)
                return "";
            List<TsTrack> tracks = parsePmtTracks(pmt);
            if (tracks.isEmpty())
                return "";

            for (TsTrack t : tracks) {
                if (!t.audio)
                    continue;
                int mimeBits = MimeBits(t);
                if (mimeBits == MIME_AC3) {
                    int[] info = probeAc3Info(data, t.pid, false);
                    if (info != null) {
                        t.channels = info[0];
                        t.sampleRate = info[1];
                    }
                } else if (mimeBits == MIME_EAC3) {
                    int[] info = probeAc3Info(data, t.pid, true);
                    if (info != null) {
                        t.channels = info[0];
                        t.sampleRate = info[1];
                    }
                } else if (mimeBits == MIME_DTS || mimeBits == MIME_DTS_HD) {
                    // DTS channel layout is not parsed here; the decoder
                    // reports the real channel count when playback starts.
                    t.sampleRate = 48000;
                }
            }

            return encodeTracks(tracks);
        } catch (Throwable t) {
            Log.w(TAG, "TS probe failed for " + path + ": " + t);
            return "";
        } finally {
            if (ds != null) {
                try { ds.close(); } catch (Throwable ignored) {}
            }
        }
    }

    private static String encodeTracks(List<TsTrack> tracks) {
        StringBuilder out = new StringBuilder();
        int audioIdx = 0;
        int subIdx = 0;
        for (TsTrack t : tracks) {
            out.append(t.audio ? 'A' : 'S').append(FIELD)
                    .append(t.audio ? audioIdx++ : subIdx++).append(FIELD)
                    .append(t.mime).append(FIELD)
                    .append(t.language).append(FIELD)
                    .append(t.channels).append(FIELD)
                    .append(t.sampleRate).append(FIELD)
                    .append(t.title).append(FIELD)
                    .append(t.pid).append(RECORD);
        }
        return out.toString();
    }

    static List<TsTrack> parsePmtTracks(byte[] section) {
        List<TsTrack> out = new ArrayList<>();
        int sectionLength = ((section[1] & 0x0f) << 8) | (section[2] & 0xff);
        int sectionEnd = Math.min(section.length, 3 + sectionLength - 4);
        if (sectionEnd < 12)
            return out;
        int programInfoLength = ((section[10] & 0x0f) << 8) | (section[11] & 0xff);
        int pos = 12 + programInfoLength;
        while (pos + 5 <= sectionEnd) {
            int streamType = section[pos] & 0xff;
            int pid = ((section[pos + 1] & 0x1f) << 8) | (section[pos + 2] & 0xff);
            int esInfoLength = ((section[pos + 3] & 0x0f) << 8) | (section[pos + 4] & 0xff);
            int descStart = pos + 5;
            int descEnd = Math.min(sectionEnd, descStart + esInfoLength);
            String language = parseLanguageDescriptor(section, descStart, descEnd);
            int mimeBits = mimeBitsForStreamType(streamType);
            if (mimeBits != MIME_NONE) {
                TsTrack t = new TsTrack();
                t.pid = pid;
                t.audio = mimeBits != MIME_PGS;
                t.language = language;
                t.mime = mimeForBits(mimeBits);
                t.sampleRate = t.audio ? 0 : 0;
                if (mimeBits == MIME_PGS)
                    t.title = "PGS";
                else if (streamType == 0x83)
                    t.title = "TrueHD / AC-3"; // decoded through the AC-3 core
                else if (mimeBits == MIME_EAC3 && (streamType == 0x84))
                    t.title = "Dolby Atmos / E-AC-3";
                else if (streamType == 0x85)
                    t.title = "DTS-HD HRA";
                else if (streamType == 0x86)
                    t.title = "DTS-HD MA";
                out.add(t);
            }
            pos = descStart + esInfoLength;
        }
        return out;
    }

    private static String parseLanguageDescriptor(byte[] b, int start, int end) {
        int pos = start;
        while (pos + 2 <= end) {
            int tag = b[pos] & 0xff;
            int len = b[pos + 1] & 0xff;
            int data = pos + 2;
            if (tag == 0x0a && len >= 3 && data + 3 <= end) {
                int c0 = b[data] & 0xff;
                int c1 = b[data + 1] & 0xff;
                int c2 = b[data + 2] & 0xff;
                if (c0 >= 0x20 && c0 <= 0x7e && c1 >= 0x20 && c1 <= 0x7e
                        && c2 >= 0x20 && c2 <= 0x7e) {
                    String lang = "" + (char) c0 + (char) c1 + (char) c2;
                    if (!"und".equalsIgnoreCase(lang))
                        return lang;
                }
            }
            pos = data + len;
        }
        return "";
    }

    private static final int MIME_NONE = 0;
    private static final int MIME_AC3 = 1;
    private static final int MIME_EAC3 = 2;
    private static final int MIME_DTS = 3;
    private static final int MIME_DTS_HD = 4;
    private static final int MIME_PGS = 5;
    private static final int MIME_MP3 = 6;
    private static final int MIME_AAC = 7;

    private static int mimeBitsForStreamType(int streamType) {
        switch (streamType) {
            case 0x81: // AC-3
            case 0x83: // TrueHD with AC-3 core
                return MIME_AC3;
            case 0x84: // Blu-ray E-AC-3 (Dolby Atmos JOC)
            case 0x87: // ATSC E-AC-3
                return MIME_EAC3;
            case 0x82: // HDMV DTS
            case 0x8a: // DTS
                return MIME_DTS;
            case 0x85: // DTS-HD HRA
            case 0x86: // DTS-HD MA
            case 0x88: // DTS-HD
            case 0x8b: // DTS-UHD
                return MIME_DTS_HD;
            case 0x90: // HDMV PGS
                return MIME_PGS;
            case 0x03:
            case 0x04:
                return MIME_MP3;
            case 0x0f:
            case 0x11:
                return MIME_AAC;
            default:
                return MIME_NONE;
        }
    }

    private static String mimeForBits(int bits) {
        switch (bits) {
            case MIME_AC3: return "audio/ac3";
            case MIME_EAC3: return "audio/eac3";
            case MIME_DTS: return "audio/dts";
            case MIME_DTS_HD: return "audio/dts-hd";
            case MIME_PGS: return "subtitle/pgs";
            case MIME_MP3: return "audio/mpeg";
            case MIME_AAC: return "audio/mp4a-latm";
            default: return "";
        }
    }

    private static int MimeBits(TsTrack t) {
        if (t.mime.contains("eac3")) return MIME_EAC3;
        if (t.mime.contains("ac3")) return MIME_AC3;
        if (t.mime.contains("dts-hd")) return MIME_DTS_HD;
        if (t.mime.contains("dts")) return MIME_DTS;
        return MIME_NONE;
    }

    // ------------------------------------------------------------------
    // TS section helpers
    // ------------------------------------------------------------------

    private static byte[] readPrefix(DataSource ds, int maxBytes) throws IOException {
        ByteArrayOutputStream out = new ByteArrayOutputStream(Math.min(maxBytes, 262144));
        byte[] buf = new byte[64 * 1024];
        while (out.size() < maxBytes) {
            int want = Math.min(buf.length, maxBytes - out.size());
            int n = ds.read(buf, 0, want);
            if (n <= 0)
                break;
            out.write(buf, 0, n);
        }
        return out.toByteArray();
    }

    private static int findPmtPid(byte[] data) {
        byte[] pat = findSection(data, 0);
        if (pat == null || pat.length < 12 || (pat[0] & 0xff) != 0x00)
            return -1;
        int sectionLength = ((pat[1] & 0x0f) << 8) | (pat[2] & 0xff);
        int end = Math.min(pat.length, 3 + sectionLength - 4);
        int pos = 8;
        while (pos + 4 <= end) {
            int program = ((pat[pos] & 0xff) << 8) | (pat[pos + 1] & 0xff);
            int pid = ((pat[pos + 2] & 0x1f) << 8) | (pat[pos + 3] & 0xff);
            if (program != 0)
                return pid;
            pos += 4;
        }
        return -1;
    }

    /** Finds the first complete PSI section carried on pid inside an in-memory TS buffer. */
    private static byte[] findSection(byte[] data, int targetPid) {
        ByteArrayOutputStream acc = new ByteArrayOutputStream(1024);
        for (int off = 0; off + TS_PACKET <= data.length; off += TS_PACKET) {
            if ((data[off] & 0xff) != 0x47)
                continue;
            int pid = ((data[off + 1] & 0x1f) << 8) | (data[off + 2] & 0xff);
            if (pid != targetPid)
                continue;
            boolean pusi = (data[off + 1] & 0x40) != 0;
            int afc = (data[off + 3] >> 4) & 3;
            int payload = off + 4;
            if ((afc & 2) != 0) {
                int alen = data[off + 4] & 0xff;
                payload += 1 + alen;
            }
            if ((afc & 1) == 0 || payload >= off + TS_PACKET)
                continue;
            int end = off + TS_PACKET;
            if (pusi) {
                int ptr = data[payload] & 0xff;
                int p = payload + 1;
                if (acc.size() > 0 && ptr > 0) {
                    int tail = Math.min(ptr, end - p);
                    acc.write(data, p, tail);
                    byte[] complete = takeCompleteSection(acc);
                    if (complete != null)
                        return complete;
                }
                p += ptr;
                acc.reset();
                if (p < end)
                    acc.write(data, p, end - p);
            } else if (acc.size() > 0) {
                acc.write(data, payload, end - payload);
            } else {
                continue;
            }
            byte[] complete = takeCompleteSection(acc);
            if (complete != null)
                return complete;
        }
        return null;
    }

    private static byte[] takeCompleteSection(ByteArrayOutputStream acc) {
        byte[] b = acc.toByteArray();
        if (b.length < 3 || (b[0] & 0xff) == 0xff)
            return null;
        int sectionLength = ((b[1] & 0x0f) << 8) | (b[2] & 0xff);
        int total = 3 + sectionLength;
        if (sectionLength < 4 || b.length < total)
            return null;
        byte[] out = new byte[total];
        System.arraycopy(b, 0, out, 0, total);
        acc.reset();
        return out;
    }

    // ------------------------------------------------------------------
    // AC-3 / E-AC-3 frame header probe (channel count + sample rate)
    // ------------------------------------------------------------------

    private static int[] probeAc3Info(byte[] data, int targetPid, boolean eac3) {
        int[] baseInfo = null;
        int[] depInfo = null;
        boolean sawAc3Core = false;
        for (int off = 0; off + TS_PACKET <= data.length; off += TS_PACKET) {
            if ((data[off] & 0xff) != 0x47)
                continue;
            int pid = ((data[off + 1] & 0x1f) << 8) | (data[off + 2] & 0xff);
            if (pid != targetPid)
                continue;
            int afc = (data[off + 3] >> 4) & 3;
            int payload = off + 4;
            if ((afc & 2) != 0) {
                int alen = data[off + 4] & 0xff;
                payload += 1 + alen;
            }
            if ((afc & 1) == 0 || payload >= off + TS_PACKET)
                continue;
            int end = off + TS_PACKET;
            for (int p = payload; p + 12 <= end; p++) {
                if ((data[p] & 0xff) != 0x0b || (data[p + 1] & 0xff) != 0x77)
                    continue;
                byte[] frame = new byte[16];
                int copy = Math.min(frame.length, end - p);
                System.arraycopy(data, p, frame, 0, copy);
                int[] ac3 = parseAc3Header(frame);
                if (ac3 != null) {
                    sawAc3Core = true;
                    if (!eac3 && baseInfo == null)
                        baseInfo = ac3;
                    continue;
                }
                int[] eac = parseEac3Header(frame);
                if (eac != null) {
                    if (baseInfo == null) {
                        baseInfo = eac;
                        depInfo = eac;
                    } else {
                        depInfo = eac;
                    }
                    // Dolby Atmos on Blu-ray (stream type 0x84) alternates an
                    // AC-3-compatible core block with an E-AC-3 dependent
                    // block carrying the extra/object channels.
                    if (eac3 && sawAc3Core)
                        return new int[]{Math.max(baseInfo[0], 8), baseInfo[1]};
                }
            }
        }
        if (baseInfo == null)
            return null;
        if (eac3 && sawAc3Core)
            return new int[]{Math.max(baseInfo[0], 8), baseInfo[1]};
        return baseInfo;
    }

    private static final class BitReader {
        final byte[] b;
        int bit;

        BitReader(byte[] b, int byteOffset) {
            this.b = b;
            this.bit = byteOffset * 8;
        }

        int read(int bits) {
            int v = 0;
            for (int i = 0; i < bits; i++) {
                int idx = (bit + i) >> 3;
                int bitInByte = (bit + i) & 7;
                int val = idx < b.length ? ((b[idx] >> (7 - bitInByte)) & 1) : 0;
                v = (v << 1) | val;
            }
            bit += bits;
            return v;
        }
    }

    private static int acmodChannels(int acmod, int lfeon) {
        switch (acmod) {
            case 0: return 2 + lfeon;
            case 1: return 1 + lfeon;
            case 2: return 2 + lfeon;
            case 3: return 3 + lfeon;
            case 4: return 3 + lfeon;
            case 5: return 4 + lfeon;
            case 6: return 4 + lfeon;
            case 7: return 5 + lfeon;
            default: return 0;
        }
    }

    private static int ac3SampleRate(int fscod) {
        switch (fscod) {
            case 0: return 48000;
            case 1: return 44100;
            case 2: return 32000;
            default: return 0;
        }
    }

    /** Parses AC-3 BSI from a frame starting with 0x0B77. */
    private static int[] parseAc3Header(byte[] frame) {
        if (frame.length < 8 || (frame[0] & 0xff) != 0x0b || (frame[1] & 0xff) != 0x77)
            return null;
        BitReader r = new BitReader(frame, 2);
        r.read(16); // crc1
        int fscod = r.read(2);
        r.read(6); // frmsizecod
        int bsid = r.read(5);
        if (bsid > 10)
            return null; // that is E-AC-3
        r.read(3); // bsmod
        int acmod = r.read(3);
        if ((acmod & 1) != 0 && acmod != 1) r.read(2); // cmixlev
        if ((acmod & 4) != 0) r.read(2);               // surmixlev
        if (acmod == 2) r.read(2);                     // dsurmod
        int lfeon = r.read(1);
        int sr = ac3SampleRate(fscod);
        if (sr == 0) sr = 48000;
        int ch = acmodChannels(acmod, lfeon);
        return ch > 0 ? new int[]{ch, sr} : null;
    }

    /** Parses E-AC-3 BSI from a frame starting with 0x0B77 (stream types 0x84/0x87). */
    private static int[] parseEac3Header(byte[] frame) {
        if (frame.length < 8 || (frame[0] & 0xff) != 0x0b || (frame[1] & 0xff) != 0x77)
            return null;
        BitReader r = new BitReader(frame, 2);
        r.read(2);  // strmtyp
        r.read(3);  // substreamid
        r.read(11); // frmsiz
        int fscod = r.read(2);
        int numblkscod = r.read(2);
        int acmod = r.read(3);
        int lfeon = r.read(1);
        int bsid = r.read(5);
        if (bsid <= 10)
            return null;
        int sr;
        if (fscod == 3) {
            // fscod2 replaces numblkscod when fscod == 3 (handled later in the
            // header); 24/22.05/16 kHz are rare for film tracks.
            sr = numblkscod == 0 ? 24000 : (numblkscod == 1 ? 22050 : 16000);
        } else {
            sr = ac3SampleRate(fscod);
        }
        int ch;
        if (acmod == 0) {
            // channel map (16 bits) appears after a few fields; scan is not
            // needed for our 5.1/7.1 streams, fall back to 2 + lfe.
            ch = 2 + lfeon;
        } else {
            ch = acmodChannels(acmod, lfeon);
        }
        if (sr == 0) sr = 48000;
        return ch > 0 ? new int[]{ch, sr} : null;
    }

    // ------------------------------------------------------------------
    // PGS extraction (TS packets -> records: ptsUs LE64, len LE32, segment)
    // ------------------------------------------------------------------

    static boolean extractPgs(String path, int pid, String outputPath) {
        DataSource ds = null;
        DataOutputStream out = null;
        Log.i(TAG, "PGS extract begin pid=" + pid + " path=" + path + " out=" + outputPath);
        try {
            if (pid <= 0 || outputPath == null || outputPath.isEmpty())
                return false;
            ds = openDataSource(path);
            File file = new File(outputPath);
            File parent = file.getParentFile();
            if (parent != null && !parent.exists())
                parent.mkdirs();
            out = new DataOutputStream(new BufferedOutputStream(
                    new FileOutputStream(file), 256 * 1024));

            PacketReader reader = new PacketReader(ds);
            byte[] pkt = new byte[TS_PACKET];
            ByteArrayOutputStream pes = null;
            long lastPtsUs = -1L;
            long basePtsUs = Long.MIN_VALUE;
            long packets = 0L;
            long targetPackets = 0L;
            int[] records = new int[]{0};

            ByteArrayOutputStream pending = new ByteArrayOutputStream(64 * 1024);
            long[] pendingPtsUs = new long[]{-1L};

            while (reader.next(pkt)) {
                packets++;
                if ((pkt[0] & 0xff) != 0x47)
                    continue;
                int pktPid = ((pkt[1] & 0x1f) << 8) | (pkt[2] & 0xff);
                if (pktPid != pid)
                    continue;
                targetPackets++;
                boolean pusi = (pkt[1] & 0x40) != 0;
                int afc = (pkt[3] >> 4) & 3;
                int payload = 4;
                if ((afc & 2) != 0) {
                    int alen = pkt[4] & 0xff;
                    payload += 1 + alen;
                }
                boolean hasPayload = (afc & 1) != 0 && payload < TS_PACKET;

                if (pusi) {
                    if (pes != null) {
                        byte[] finished = pes.toByteArray();
                        long rawPts = parsePesPts(finished, lastPtsUs);
                        if (rawPts >= 0) lastPtsUs = rawPts;
                        if (basePtsUs == Long.MIN_VALUE && rawPts >= 0)
                            basePtsUs = rawPts;
                        long pts = rawPts >= 0 && basePtsUs != Long.MIN_VALUE
                                ? rawPts - basePtsUs : 0L;
                        byte[] payloadBytes = pesPayload(finished);
                        if (payloadBytes != null)
                            feedPgs(payloadBytes, pts, pending, pendingPtsUs, out, records);
                    }
                    pes = new ByteArrayOutputStream(4096);
                }
                if (pes != null && hasPayload)
                    pes.write(pkt, payload, TS_PACKET - payload);
            }
            if (pes != null) {
                byte[] finished = pes.toByteArray();
                long rawPts = parsePesPts(finished, lastPtsUs);
                if (rawPts >= 0) lastPtsUs = rawPts;
                if (basePtsUs == Long.MIN_VALUE && rawPts >= 0)
                    basePtsUs = rawPts;
                long pts = rawPts >= 0 && basePtsUs != Long.MIN_VALUE
                        ? rawPts - basePtsUs : 0L;
                byte[] payloadBytes = pesPayload(finished);
                if (payloadBytes != null)
                    feedPgs(payloadBytes, pts, pending, pendingPtsUs, out, records);
            }
            out.flush();
            Log.i(TAG, "PGS extracted pid=0x" + Integer.toHexString(pid)
                    + " bytes=" + file.length() + " records=" + records[0]
                    + " packets=" + packets + " targetPackets=" + targetPackets
                    + " -> " + outputPath);
            return file.length() > 0;
        } catch (Throwable t) {
            Log.w(TAG, "PGS extraction failed for " + path + ": " + t);
            return false;
        } finally {
            if (out != null) {
                try { out.close(); } catch (Throwable ignored) {}
            }
            if (ds != null) {
                try { ds.close(); } catch (Throwable ignored) {}
            }
        }
    }

    static void feedPgs(byte[] payload, long ptsUs,
                        ByteArrayOutputStream pending, long[] pendingPtsUs,
                        DataOutputStream out, int[] records) throws IOException {
        if (pending.size() == 0 || pendingPtsUs[0] < 0L)
            pendingPtsUs[0] = ptsUs;
        pending.write(payload, 0, payload.length);
        byte[] all = pending.toByteArray();
        int pos = 0;
        while (pos + 3 <= all.length) {
            int size = ((all[pos + 1] & 0xff) << 8) | (all[pos + 2] & 0xff);
            int total = 3 + size;
            if (pos + total > all.length)
                break;
            out.writeLong(Long.reverseBytes(pendingPtsUs[0]));
            out.writeInt(Integer.reverseBytes(total));
            out.write(all, pos, total);
            records[0]++;
            pos += total;
            // If another segment starts inside the same PES it shares the PTS;
            // a leftover partial segment keeps its PTS until completed.
            pendingPtsUs[0] = ptsUs;
        }
        if (pos > 0) {
            pending.reset();
            if (pos < all.length)
                pending.write(all, pos, all.length - pos);
        }
    }

    static long parsePesPts(byte[] pes, long fallbackUs) {
        if (pes == null || pes.length < 14)
            return fallbackUs;
        if (pes[0] != 0 || pes[1] != 0 || pes[2] != 1)
            return fallbackUs;
        int flags = pes[7] & 0xff;
        int headerLength = pes[8] & 0xff;
        if ((flags & 0x80) == 0 || 9 + headerLength > pes.length)
            return fallbackUs;
        long b0 = pes[9] & 0xffL;
        long b1 = pes[10] & 0xffL;
        long b2 = pes[11] & 0xffL;
        long b3 = pes[12] & 0xffL;
        long b4 = pes[13] & 0xffL;
        long pts = ((b0 >> 1) & 0x07) << 30
                | (b1 << 22)
                | ((b2 >> 1) & 0x7f) << 15
                | (b3 << 7)
                | ((b4 >> 1) & 0x7f);
        return pts * 100L / 9L;
    }

    static byte[] pesPayload(byte[] pes) {
        if (pes == null || pes.length < 9)
            return null;
        if (pes[0] != 0 || pes[1] != 0 || pes[2] != 1)
            return null;
        int headerLength = pes[8] & 0xff;
        int start = 9 + headerLength;
        if (start >= pes.length)
            return null;
        byte[] out = new byte[pes.length - start];
        System.arraycopy(pes, start, out, 0, out.length);
        return out;
    }

    /** Packet-aligned reader over a DataSource. */
    static final class PacketReader {
        private final DataSource ds;
        private final byte[] buf;
        private int pos;
        private int len;
        private boolean eof;

        PacketReader(DataSource ds) {
            this.ds = ds;
            this.buf = new byte[TS_PACKET * 256];
        }

        boolean next(byte[] out) throws IOException {
            while (len - pos < TS_PACKET) {
                if (eof)
                    return false;
                if (pos > 0) {
                    System.arraycopy(buf, pos, buf, 0, len - pos);
                    len -= pos;
                    pos = 0;
                }
                int want = buf.length - len;
                if (want <= 0) {
                    // compact to make room (should not happen with 188 alignment)
                    return false;
                }
                int n = ds.read(buf, len, want);
                if (n <= 0) {
                    eof = true;
                } else {
                    len += n;
                }
            }
            System.arraycopy(buf, pos, out, 0, TS_PACKET);
            pos += TS_PACKET;
            return true;
        }
    }

    // ------------------------------------------------------------------
    // ExoSplayer extractor payload factory for Blu-ray TS audio types
    // ------------------------------------------------------------------

    static final class PayloadReaderFactory implements TsPayloadReader.Factory {
        private final DefaultTsPayloadReaderFactory delegate =
                new DefaultTsPayloadReaderFactory(
                        DefaultTsPayloadReaderFactory.FLAG_ENABLE_HDMV_DTS_AUDIO_STREAMS);

        @Override
        public SparseArray<TsPayloadReader> createInitialPayloadReaders() {
            return delegate.createInitialPayloadReaders();
        }

        @Override
        public TsPayloadReader createPayloadReader(int streamType, TsPayloadReader.EsInfo esInfo) {
            switch (streamType) {
                case 0x83: // TrueHD + AC-3 core: decode the AC-3 core frames
                    return new PesReader(new Ac3CoreFilterReader(esInfo));
                case 0x84: // Blu-ray E-AC-3 (Atmos JOC): AC-3 core + dependent frames
                    return new PesReader(new BluRayEac3Reader(esInfo.language));
                case 0x81:
                case 0x87: // AC-3 / ATSC E-AC-3: let Media3's Ac3Reader frame them
                    return ac3Reader(esInfo);
                case 0x85: // DTS-HD HRA
                case 0x86: // DTS-HD MA
                case 0x88: // DTS-HD (ATSC)
                    return new PesReader(new DtsHdReader(esInfo.language,
                            esInfo.getRoleFlags()));
                default:
                    return delegate.createPayloadReader(streamType, esInfo);
            }
        }

        private static TsPayloadReader ac3Reader(TsPayloadReader.EsInfo esInfo) {
            return new PesReader(new Ac3Reader(esInfo.language, esInfo.getRoleFlags(),
                    MimeTypes.VIDEO_MP2T));
        }
    }

    /**
     * Feeds only AC-3-core PES packets of a TrueHD PID (stream type 0x83) to
     * Media3's Ac3Reader. The same PID also carries TrueHD frames; their
     * payload is not AC-3 and must not be scanned for the 0x0B77 syncword
     * (a false sync there makes Ac3Util read past its header scratch).
     */
    static final class Ac3CoreFilterReader implements ElementaryStreamReader {
        private final Ac3Reader inner;
        private long pendingTimeUs;
        private int pendingFlags;
        private int mode; // 0 = first chunk, 1 = forwarding, 2 = dropping

        Ac3CoreFilterReader(TsPayloadReader.EsInfo esInfo) {
            inner = new Ac3Reader(esInfo.language, esInfo.getRoleFlags(), MimeTypes.VIDEO_MP2T);
        }

        @Override
        public void seek() {
            inner.seek();
            mode = 0;
        }

        @Override
        public void createTracks(ExtractorOutput output, TsPayloadReader.TrackIdGenerator idGenerator) {
            inner.createTracks(output, idGenerator);
        }

        @Override
        public void packetStarted(long timeUs, int flags) {
            pendingTimeUs = timeUs;
            pendingFlags = flags;
            mode = 0;
        }

        @Override
        public void consume(ParsableByteArray data) throws ParserException {
            if (data.bytesLeft() <= 0)
                return;
            if (mode == 0) {
                int pos = data.getPosition();
                byte[] d = data.getData();
                boolean sync = pos + 1 < data.limit()
                        && (d[pos] & 0xff) == 0x0b && (d[pos + 1] & 0xff) == 0x77;
                if (sync) {
                    mode = 1;
                    inner.packetStarted(pendingTimeUs, pendingFlags);
                } else {
                    mode = 2;
                }
            }
            if (mode == 1)
                inner.consume(data);
            else
                data.skipBytes(data.bytesLeft());
        }

        @Override
        public void packetFinished(boolean endsWithEos) {
            if (mode == 1)
                inner.packetFinished(endsWithEos);
            mode = 0;
        }
    }

    /**
     * Re-assembles complete DTS-HD access units (DTS core frame followed by
     * its extension substream EXSS frames) and emits each one as a single
     * sample. Media3's stock DtsReader hands the core frame and the EXSS
     * extension to the decoder as two separate samples; FFmpeg's dca decoder
     * parses core and EXSS (LBR/DTS-HD HRA and XLL/DTS-HD MA) inside one
     * packet and otherwise only decodes the lossy core. DTS-HD HRA/MA in
     * Blu-ray TS/M2TS/ISO (stream types 0x85/0x86) therefore needs the
     * combined access unit.
     */
    static final class DtsHdReader implements ElementaryStreamReader {
        private static final int CORE_HEADER_SIZE = 18;
        private static final int EXSS_MIN_HEADER = 7;
        private static final int MAX_HEADER = 5408;
        private static final int MAX_FRAME = 1024 * 1024;

        private final String language;
        private final int roleFlags;
        private final ByteArrayOutputStream pending = new ByteArrayOutputStream(16384);
        private final ByteArrayOutputStream au = new ByteArrayOutputStream(16384);
        private byte[] scratch = new byte[MAX_HEADER];

        private String formatId;
        private TrackOutput output;

        private boolean haveCore;
        private boolean auHasExss;
        private Format coreFormat;
        private String exssMimeType;
        private int exssChannels;
        private int exssSampleRate;
        private long auTimeUs = C.TIME_UNSET;
        private long auDurationUs;
        private long pesTimeUs = C.TIME_UNSET;
        private long carryTimeUs = C.TIME_UNSET;
        private boolean pesTimeFresh;

        private String emittedMime;
        private int emittedChannels;
        private int emittedSampleRate;

        DtsHdReader(String language, int roleFlags) {
            this.language = language;
            this.roleFlags = roleFlags;
        }

        @Override
        public void seek() {
            pending.reset();
            au.reset();
            haveCore = false;
            auHasExss = false;
            coreFormat = null;
            exssMimeType = null;
            exssChannels = 0;
            exssSampleRate = 0;
            auTimeUs = C.TIME_UNSET;
            auDurationUs = 0L;
            pesTimeUs = C.TIME_UNSET;
            carryTimeUs = C.TIME_UNSET;
            pesTimeFresh = false;
            emittedMime = null;
            emittedChannels = 0;
            emittedSampleRate = 0;
        }

        @Override
        public void createTracks(ExtractorOutput extractorOutput,
                                 TsPayloadReader.TrackIdGenerator idGenerator) {
            idGenerator.generateNewId();
            formatId = idGenerator.getFormatId();
            output = extractorOutput.track(idGenerator.getTrackId(), C.TRACK_TYPE_AUDIO);
        }

        @Override
        public void packetStarted(long timeUs, @TsPayloadReader.Flags int flags) {
            if (timeUs != C.TIME_UNSET) {
                pesTimeUs = timeUs;
                pesTimeFresh = true;
            }
        }

        @Override
        public void consume(ParsableByteArray data) throws ParserException {
            int n = data.bytesLeft();
            if (n <= 0)
                return;
            byte[] chunk = new byte[n];
            data.readBytes(chunk, 0, n);
            pending.write(chunk, 0, n);
            parse(false);
        }

        @Override
        public void packetFinished(boolean endsWithEos) {
            if (!endsWithEos)
                return;
            try {
                parse(true);
            } catch (ParserException ignore) {
                // End of stream: drop a malformed trailing frame.
            }
        }

        private void parse(boolean eos) throws ParserException {
            byte[] buf = pending.toByteArray();
            int len = buf.length;
            int pos = 0;

            while (true) {
                int syncStart = -1;
                int frameType = DtsUtil.FRAME_TYPE_UNKNOWN;
                int sync = 0;
                for (int i = pos; i < len; i++) {
                    sync = (sync << 8) | (buf[i] & 0xff);
                    if (i - pos + 1 < 4)
                        continue;
                    int type = DtsUtil.getFrameType(sync);
                    if (type != DtsUtil.FRAME_TYPE_UNKNOWN) {
                        syncStart = i - 3;
                        frameType = type;
                        break;
                    }
                }

                if (syncStart < 0) {
                    // Keep a possible sync split across two PES chunks.
                    pos = Math.max(pos, len - 3);
                    break;
                }

                if (frameType == DtsUtil.FRAME_TYPE_CORE) {
                    if (len - syncStart < CORE_HEADER_SIZE)
                        break;
                    System.arraycopy(buf, syncStart, scratch, 0, CORE_HEADER_SIZE);
                    int frameSize = DtsUtil.getDtsFrameSize(scratch);
                    if (frameSize < CORE_HEADER_SIZE || frameSize > MAX_FRAME) {
                        pos = syncStart + 4;
                        continue;
                    }
                    if (len - syncStart < frameSize)
                        break;

                    emitPending();

                    Format fmt = DtsUtil.parseDtsFormat(scratch, formatId, language,
                            roleFlags, MimeTypes.VIDEO_MP2T, null);
                    coreFormat = fmt;
                    int sampleCount = DtsUtil.parseDtsAudioSampleCount(scratch);
                    int rate = fmt.sampleRate > 0 ? fmt.sampleRate : 48000;
                    auDurationUs = Util.sampleCountToDurationUs(sampleCount, rate);

                    if (pesTimeFresh && pesTimeUs != C.TIME_UNSET)
                        auTimeUs = pesTimeUs;
                    else if (carryTimeUs != C.TIME_UNSET)
                        auTimeUs = carryTimeUs;
                    else
                        auTimeUs = 0L;
                    pesTimeFresh = false;

                    au.reset();
                    au.write(buf, syncStart, frameSize);
                    haveCore = true;
                    auHasExss = false;
                    pos = syncStart + frameSize;
                } else if (frameType == DtsUtil.FRAME_TYPE_EXTENSION_SUBSTREAM) {
                    if (len - syncStart < EXSS_MIN_HEADER)
                        break;
                    System.arraycopy(buf, syncStart, scratch, 0, EXSS_MIN_HEADER);
                    int headerSize = DtsUtil.parseDtsHdHeaderSize(scratch);
                    if (headerSize < 4 || headerSize > MAX_HEADER) {
                        pos = syncStart + 4;
                        continue;
                    }
                    if (len - syncStart < headerSize)
                        break;
                    System.arraycopy(buf, syncStart, scratch, 0, headerSize);
                    DtsUtil.DtsHeader header = DtsUtil.parseDtsHdHeader(scratch);
                    int frameSize = header.frameSize;
                    if (frameSize < headerSize || frameSize > MAX_FRAME) {
                        pos = syncStart + 4;
                        continue;
                    }
                    if (len - syncStart < frameSize)
                        break;

                    if (haveCore) {
                        // FFmpeg's dca decoder looks for the EXSS sync at
                        // FFALIGN(core.frame_size, 4); keep the padding bytes
                        // between the core frame and the extension substream.
                        int pad = (4 - (au.size() & 3)) & 3;
                        for (int k = 0; k < pad; k++)
                            au.write(0);
                        au.write(buf, syncStart, frameSize);
                        auHasExss = true;
                        if (header.mimeType != null && !header.mimeType.isEmpty())
                            exssMimeType = header.mimeType;
                        if (header.channelCount > 0)
                            exssChannels = header.channelCount;
                        if (header.sampleRate > 0)
                            exssSampleRate = header.sampleRate;
                    }
                    pos = syncStart + frameSize;
                } else {
                    // DTS-UHD frames are handled by Media3's DtsReader; skip
                    // any unexpected marker instead of stalling the stream.
                    pos = syncStart + 4;
                }
            }

            if (eos) {
                emitPending();
                pos = len;
            }

            int remaining = len - pos;
            pending.reset();
            if (remaining > 0)
                pending.write(buf, pos, remaining);
        }

        private void emitPending() {
            if (!haveCore || output == null) {
                haveCore = false;
                au.reset();
                auHasExss = false;
                coreFormat = null;
                return;
            }

            byte[] bytes = au.toByteArray();
            au.reset();
            Format fmt = buildFormat();
            if (fmt != null && (emittedMime == null
                    || !fmt.sampleMimeType.equals(emittedMime)
                    || fmt.channelCount != emittedChannels
                    || fmt.sampleRate != emittedSampleRate)) {
                emittedMime = fmt.sampleMimeType;
                emittedChannels = fmt.channelCount;
                emittedSampleRate = fmt.sampleRate;
                output.format(fmt);
            }

            long ts = auTimeUs != C.TIME_UNSET ? auTimeUs : 0L;
            if (bytes.length > 0) {
                ParsableByteArray pba = new ParsableByteArray(bytes, bytes.length);
                output.sampleData(pba, bytes.length);
                output.sampleMetadata(ts, C.BUFFER_FLAG_KEY_FRAME, bytes.length, 0, null);
            }
            long durationUs = auDurationUs > 0 ? auDurationUs : 21333L;
            carryTimeUs = ts + durationUs;
            auTimeUs = C.TIME_UNSET;
            haveCore = false;
            auHasExss = false;
            coreFormat = null;
            exssMimeType = null;
            exssChannels = 0;
            exssSampleRate = 0;
        }

        private Format buildFormat() {
            if (coreFormat == null)
                return null;
            if (!auHasExss)
                return coreFormat;
            Format.Builder builder = coreFormat.buildUpon();
            // Media3's DtsUtil reports the extension as
            // "audio/vnd.dts.hd;profile=lbr". FfmpegLibrary matches MIME types
            // exactly, so the profile suffix makes it find no codec; the
            // renderer would still be selected and then crash in
            // FfmpegAudioDecoder.<init> with a null AVCodec. FFmpeg's dca
            // decoder consumes the combined core+EXSS packet directly, so
            // advertise the plain DTS-HD MIME it knows.
            builder.setSampleMimeType(MimeTypes.AUDIO_DTS_HD);
            if (exssChannels > 0)
                builder.setChannelCount(exssChannels);
            if (exssSampleRate > 0)
                builder.setSampleRate(exssSampleRate);
            return builder.build();
        }
    }

    /**
     * Blu-ray E-AC-3 (stream type 0x84, Dolby Atmos JOC) carries one access
     * unit as an AC-3-compatible core block followed by an E-AC-3 dependent
     * block (two 0x0B77 syncframes, typically 5120 bytes per 32 ms frame).
     * Media3's Ac3Reader parses one syncframe at a time and crashes on the
     * pair, while FFmpeg's E-AC-3 decoder expects the whole pair as one
     * packet. This reader re-pairs them and emits one sample per access unit.
     */
    static final class BluRayEac3Reader implements ElementaryStreamReader {
        private final String language;
        private TrackOutput output;
        private long currentTimeUs;
        private final ByteArrayOutputStream current = new ByteArrayOutputStream(8192);
        private byte[] pending;
        private long pendingTimeUs;

        BluRayEac3Reader(String language) {
            this.language = language;
        }

        @Override
        public void seek() {
            current.reset();
            pending = null;
        }

        @Override
        public void createTracks(ExtractorOutput extractorOutput,
                                 TsPayloadReader.TrackIdGenerator idGenerator) {
            idGenerator.generateNewId();
            output = extractorOutput.track(idGenerator.getTrackId(), C.TRACK_TYPE_AUDIO);
            Format format = new Format.Builder()
                    .setId(idGenerator.getFormatId())
                    .setSampleMimeType(MimeTypes.AUDIO_E_AC3)
                    .setChannelCount(8)
                    .setSampleRate(48000)
                    .setLanguage(language)
                    .build();
            output.format(format);
        }

        @Override
        public void packetStarted(long timeUs, int flags) {
            currentTimeUs = timeUs;
            current.reset();
        }

        @Override
        public void consume(ParsableByteArray data) throws ParserException {
            int n = data.bytesLeft();
            if (n <= 0)
                return;
            byte[] tmp = new byte[n];
            data.readBytes(tmp, 0, n);
            current.write(tmp, 0, n);
        }

        @Override
        public void packetFinished(boolean endsWithEos) {
            if (current.size() == 0)
                return;
            byte[] payload = current.toByteArray();
            current.reset();
            if (payload.length < 8 || (payload[0] & 0xff) != 0x0b
                    || (payload[1] & 0xff) != 0x77) {
                return;
            }

            if (hasTwoBlocks(payload)) {
                if (pending != null) {
                    emit(pending, pendingTimeUs);
                    pending = null;
                }
                emit(payload, currentTimeUs);
                return;
            }
            if (isEac3Frame(payload)) {
                if (pending != null) {
                    byte[] merged = new byte[pending.length + payload.length];
                    System.arraycopy(pending, 0, merged, 0, pending.length);
                    System.arraycopy(payload, 0, merged, pending.length, payload.length);
                    emit(merged, pendingTimeUs);
                    pending = null;
                } else {
                    emit(payload, currentTimeUs);
                }
            } else {
                if (pending != null)
                    emit(pending, pendingTimeUs);
                pending = payload;
                pendingTimeUs = currentTimeUs;
            }
        }

        private void emit(byte[] data, long timeUs) {
            if (output == null || data == null || data.length == 0)
                return;
            ParsableByteArray pba = new ParsableByteArray(data, data.length);
            output.sampleData(pba, data.length);
            output.sampleMetadata(timeUs, C.BUFFER_FLAG_KEY_FRAME, data.length, 0, null);
        }

        private static boolean isEac3Frame(byte[] data) {
            return data.length >= 6 && (((data[5] & 0xf8) >> 3) > 10);
        }

        private static boolean hasTwoBlocks(byte[] data) {
            // Never scan for random 0x0B77 bytes inside compressed payload:
            // a false sync would split an access unit and desynchronise the
            // timestamps. A combined PES must be large (>= two 2 KB frames)
            // and have a second sync at a real block boundary.
            if (data.length < 4096)
                return false;
            if (!(data[0] == 0x0b && data[1] == 0x77))
                return false;
            int half = data.length / 2;
            if (isSyncAt(data, half) || isSyncAt(data, 2560) || isSyncAt(data, 1536))
                return true;
            return false;
        }

        private static boolean isSyncAt(byte[] data, int offset) {
            return offset > 0 && offset + 1 < data.length
                    && (data[offset] & 0xff) == 0x0b
                    && (data[offset + 1] & 0xff) == 0x77;
        }
    }
}
