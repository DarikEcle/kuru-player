import android.util.Log;

import androidx.media3.common.C;
import androidx.media3.common.DataReader;
import androidx.media3.common.Format;
import androidx.media3.common.MimeTypes;
import androidx.media3.common.ParserException;
import androidx.media3.common.util.ParsableByteArray;
import androidx.media3.extractor.ExtractorOutput;
import androidx.media3.extractor.ForwardingExtractor;
import androidx.media3.extractor.ForwardingExtractorOutput;
import androidx.media3.extractor.ForwardingTrackOutput;
import androidx.media3.extractor.TrackOutput;
import androidx.media3.extractor.mkv.MatroskaExtractor;
import androidx.media3.extractor.text.DefaultSubtitleParserFactory;

import java.io.IOException;
import java.util.HashMap;
import java.util.Map;

/**
 * Matroska extractor which exposes DefaultDuration as the video frame rate and
 * strips MVC dependent-view NAL units (subset SPS / NAL 15, dependent slice /
 * NAL 20, and the dependent PPS referencing the subset SPS) from H.264 samples.
 *
 * <p>Matroska packs MVC base + dependent view into one Block with a single
 * V_MPEG4/ISO/AVC codec id. Media3 1.7.1 writes each NAL to TrackOutput as a
 * 4-byte start code through {@code sampleData(ParsableByteArray, int)}
 * followed by the NAL payload through {@code sampleData(DataReader, int,
 * boolean)}. The payload therefore arrives as raw NAL bytes without a start
 * code, so the old per-chunk Annex-B filter never saw NAL headers.
 *
 * <p>This wrapper tracks each start code + payload pair, reads the NAL type
 * from the first payload byte, and forwards only base-view NAL units
 * (SPS/PPS/SEI/IDR/non-IDR slices) to the decoder. It reports the actually
 * forwarded byte count in sampleMetadata because the wrapped SampleQueue
 * consumes exactly that many bytes.
 *
 * <p>Media3 1.7.1 reads DefaultDuration for laced samples but does not put it
 * in Format.frameRate. Quest decoders need that value when the bitstream does
 * not carry timing information; MP4 supplies it through stts instead.
 */
final class AmbientMatroskaExtractor extends ForwardingExtractor {
    private static final int ID_TRACK_ENTRY = 0xAE;

    private final FrameRateMatroskaExtractor matroska;

    AmbientMatroskaExtractor() {
        this(new FrameRateMatroskaExtractor());
    }

    private AmbientMatroskaExtractor(FrameRateMatroskaExtractor matroska) {
        super(matroska);
        this.matroska = matroska;
    }

    @Override
    public void init(ExtractorOutput output) {
        super.init(new FrameRateOutput(output, matroska));
    }

    private static final class FrameRateMatroskaExtractor extends MatroskaExtractor {
        private final Map<Integer, Integer> defaultDurations = new HashMap<>();

        FrameRateMatroskaExtractor() {
            super(new DefaultSubtitleParserFactory());
        }

        int defaultDurationNs(int trackId) {
            Integer value = defaultDurations.get(trackId);
            return value == null ? 0 : value;
        }

        @Override
        protected void endMasterElement(int id) throws ParserException {
            if (id == ID_TRACK_ENTRY) {
                Track track = getCurrentTrack(id);
                if (track.defaultSampleDurationNs > 0) {
                    defaultDurations.put(track.number, track.defaultSampleDurationNs);
                }
            }
            super.endMasterElement(id);
        }
    }

    private static final class FrameRateOutput extends ForwardingExtractorOutput {
        private final FrameRateMatroskaExtractor matroska;
        private final Map<Integer, FrameRateTrackOutput> tracks = new HashMap<>();

        FrameRateOutput(ExtractorOutput output, FrameRateMatroskaExtractor matroska) {
            super(output);
            this.matroska = matroska;
        }

        @Override
        public TrackOutput track(int id, int type) {
            FrameRateTrackOutput existing = tracks.get(id);
            if (existing != null) {
                return existing;
            }

            FrameRateTrackOutput track = new FrameRateTrackOutput(id, super.track(id, type));
            tracks.put(id, track);
            return track;
        }

        @Override
        public void endTracks() {
            for (FrameRateTrackOutput track : tracks.values()) {
                track.flushFormat(matroska.defaultDurationNs(track.id));
            }
            super.endTracks();
        }
    }

    private static final class FrameRateTrackOutput extends ForwardingTrackOutput {
        private static final int NAL_UNIT_TYPE_PPS = 8;
        private static final int NAL_UNIT_TYPE_SUBSET_SPS = 15;
        private static final int NAL_UNIT_TYPE_SLICE_EXT = 20;

        private final int id;
        private Format pendingFormat;

        // NAL-aware MVC filter state. MatroskaExtractor emits a 4-byte start
        // code chunk and then streams the NAL payload in one or more chunks.
        private boolean avc;
        private boolean nalPending;
        private boolean nalDrop;
        private boolean afterSubsetSps;
        private int forwardedBytes;
        private byte[] ioBuffer = new byte[256 * 1024];
        private final byte[] startCodeBytes = new byte[]{0, 0, 0, 1};
        private final ParsableByteArray startCode = new ParsableByteArray(startCodeBytes);

        FrameRateTrackOutput(int id, TrackOutput output) {
            super(output);
            this.id = id;
        }

        @Override
        public void sampleData(ParsableByteArray data, int length) {
            if (!avc) {
                super.sampleData(data, length);
                return;
            }
            if (length == 4 && isStartCode(data.getData(), data.getPosition())) {
                // Defer the start code until the first payload byte reveals
                // whether this NAL belongs to the base view.
                data.skipBytes(4);
                nalPending = true;
                nalDrop = false;
                return;
            }
            super.sampleData(data, length);
            forwardedBytes += length;
        }

        @Override
        public int sampleData(DataReader input, int length, boolean allowEndOfInput,
                int sampleDataPart) throws IOException {
            if (sampleDataPart == TrackOutput.SAMPLE_DATA_PART_MAIN) {
                return sampleData(input, length, allowEndOfInput);
            }
            return super.sampleData(input, length, allowEndOfInput, sampleDataPart);
        }

        @Override
        public void sampleData(ParsableByteArray data, int length, int sampleDataPart) {
            if (sampleDataPart == TrackOutput.SAMPLE_DATA_PART_MAIN) {
                sampleData(data, length);
                return;
            }
            super.sampleData(data, length, sampleDataPart);
        }

        @Override
        public int sampleData(DataReader input, int length, boolean allowEndOfInput)
                throws IOException {
            if (!avc) {
                return super.sampleData(input, length, allowEndOfInput);
            }
            if (length <= 0) {
                return 0;
            }
            if (ioBuffer.length < length) {
                ioBuffer = new byte[length];
            }

            int read = input.read(ioBuffer, 0, length);
            if (read == C.RESULT_END_OF_INPUT) {
                return C.RESULT_END_OF_INPUT;
            }
            if (read <= 0) {
                return 0;
            }

            if (nalPending) {
                nalPending = false;
                int type = ioBuffer[0] & 0x1f;

                if (type == NAL_UNIT_TYPE_SUBSET_SPS) {
                    // Subset SPS carries the MVC view description.
                    nalDrop = true;
                    afterSubsetSps = true;
                } else if (type == NAL_UNIT_TYPE_SLICE_EXT) {
                    // NAL 20 is the dependent-view (second eye) slice.
                    nalDrop = true;
                    afterSubsetSps = false;
                } else if (type == NAL_UNIT_TYPE_PPS) {
                    // The PPS following a subset SPS references sps_id 1.
                    // Without the subset SPS it must be dropped as well.
                    boolean dependentPps = afterSubsetSps
                            || ppsUsesNonZeroSps(ioBuffer, read);
                    nalDrop = dependentPps;
                    afterSubsetSps = false;
                } else {
                    nalDrop = false;
                    afterSubsetSps = false;
                }

                if (!nalDrop) {
                    startCode.setPosition(0);
                    super.sampleData(startCode, 4);
                    forwardedBytes += 4;
                }
            }

            if (!nalDrop) {
                ParsableByteArray chunk = new ParsableByteArray(ioBuffer, read);
                super.sampleData(chunk, read);
                forwardedBytes += read;
            }

            return read;
        }

        @Override
        public void sampleMetadata(long timeUs, int flags, int size, int offset,
                TrackOutput.CryptoData cryptoData) {
            int reportedSize = size;
            if (avc) {
                reportedSize = forwardedBytes;
                forwardedBytes = 0;
            }
            nalPending = false;
            nalDrop = false;
            // Media3's SampleQueue only keeps largestQueuedTimestampUs; it never
            // drops samples whose PTS goes backwards. The non-monotonic
            // B-frames of 3D-full-MVC must therefore reach the decoder.
            super.sampleMetadata(timeUs, flags, reportedSize, offset, cryptoData);
        }

        @Override
        public void format(Format format) {
            // Matroska calls endTracks after every track format is known. Hold
            // the format until DefaultDuration for this track is available.
            pendingFormat = format;
            avc = format != null && MimeTypes.VIDEO_H264.equals(format.sampleMimeType);
        }

        void flushFormat(int defaultDurationNs) {
            Format format = pendingFormat;
            pendingFormat = null;
            if (format == null) {
                return;
            }

            if (defaultDurationNs > 0
                    && format.sampleMimeType != null
                    && MimeTypes.isVideo(format.sampleMimeType)
                    && format.frameRate == Format.NO_VALUE) {
                float frameRate = 1_000_000_000f / defaultDurationNs;
                if (frameRate > 0 && !Float.isNaN(frameRate) && !Float.isInfinite(frameRate)) {
                    format = format.buildUpon().setFrameRate(frameRate).build();
                    Log.i("KuruPlayer", "Matroska frame rate track=" + id + " fps=" + frameRate);
                }
            }

            super.format(format);
        }

        private static boolean isStartCode(byte[] data, int offset) {
            return offset + 4 <= data.length
                    && data[offset] == 0 && data[offset + 1] == 0
                    && data[offset + 2] == 0 && data[offset + 3] == 1;
        }

        /**
         * Parses the first two ue(v) fields of a PPS RBSP:
         * pic_parameter_set_id and seq_parameter_set_id. Returns true when the
         * PPS references a non-zero SPS (the MVC subset SPS has id 1).
         */
        private static boolean ppsUsesNonZeroSps(byte[] data, int length) {
            if (length < 3) {
                return false;
            }

            // Collect the first few RBSP bytes after the NAL header, removing
            // emulation-prevention 0x03 bytes.
            byte[] rbsp = new byte[8];
            int n = 0;
            for (int i = 1; i < length && n < rbsp.length; i++) {
                int b = data[i] & 0xff;
                if (n >= 2 && rbsp[n - 1] == 0 && rbsp[n - 2] == 0 && b == 3) {
                    continue;
                }
                rbsp[n++] = (byte) b;
            }

            int bit = 0;
            int[] values = new int[2];
            for (int k = 0; k < 2; k++) {
                int zeros = 0;
                while (true) {
                    if ((bit >> 3) >= n) {
                        return false;
                    }
                    int b = (rbsp[bit >> 3] >> (7 - (bit & 7))) & 1;
                    bit++;
                    if (b == 1) {
                        break;
                    }
                    if (++zeros > 31) {
                        return false;
                    }
                }
                int suffix = 0;
                for (int j = 0; j < zeros; j++) {
                    if ((bit >> 3) >= n) {
                        return false;
                    }
                    suffix = (suffix << 1) | ((rbsp[bit >> 3] >> (7 - (bit & 7))) & 1);
                    bit++;
                }
                values[k] = ((1 << zeros) - 1) + suffix;
            }

            // values[0] = pic_parameter_set_id, values[1] = seq_parameter_set_id.
            return values[1] != 0;
        }
    }
}
