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
 * NAL 20) from H.264 base-view samples.
 *
 * <p>Matroska packs MVC base + dependent view into one Block with a single
 * V_MPEG4/ISO/AVC codec id. The hardware H.264 decoder on Quest is not MVC
 * aware: NAL 20/15 inside an otherwise base-view sample either turn the frame
 * black or make the decoder drop it (slideshow). This wrapper rewrites each
 * sample so that only base-view NAL units (1/5/7/8 plus avcC init data) reach
 * the decoder.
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
        private static final int NAL_UNIT_TYPE_SPS = 7;
        private static final int NAL_UNIT_TYPE_PPS = 8;
        private static final int NAL_UNIT_TYPE_SUBSET_SPS = 15;
        private static final int NAL_UNIT_TYPE_SLICE_EXT = 20;

        private final int id;
        private Format pendingFormat;
        private final byte[] scratch = new byte[8 * 1024 * 1024];
        private int scratchLength;

        FrameRateTrackOutput(int id, TrackOutput output) {
            super(output);
            this.id = id;
        }

        @Override
        public void sampleData(ParsableByteArray data, int length) {
            filterMvcSample(data, length);
            data.skipBytes(length);
        }

        @Override
        public int sampleData(DataReader input, int length, boolean allowEndOfInput,
                int sampleDataPart) throws IOException {
            if (length <= 0) {
                return super.sampleData(input, length, allowEndOfInput, sampleDataPart);
            }
            byte[] buffer = new byte[length];
            int read = input.read(buffer, 0, length);
            if (read == C.RESULT_END_OF_INPUT) {
                return C.RESULT_END_OF_INPUT;
            }
            filterMvcSampleBytes(buffer, 0, read);
            ParsableByteArray wrapped = new ParsableByteArray(buffer, read);
            super.sampleData(wrapped, read);
            return read;
        }

        @Override
        public void sampleData(ParsableByteArray data, int length, int sampleDataPart) {
            sampleData(data, length);
        }

        @Override
        public void sampleMetadata(long timeUs, int flags, int size, int offset,
                TrackOutput.CryptoData cryptoData) {
            // Media3's SampleQueue only keeps largestQueuedTimestampUs; it never
            // drops samples whose PTS goes backwards. The 318 non-monotonic
            // B-frames of 3D-full-MVC must therefore reach the decoder.
            super.sampleMetadata(timeUs, flags, size, offset, cryptoData);
        }

        @Override
        public void format(Format format) {
            // Matroska calls endTracks after every track format is known. Hold
            // the format until DefaultDuration for this track is available.
            pendingFormat = format;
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

        /**
         * Keeps base-view NAL units (SPS/PPS/IDR/non-IDR slices) and drops
         * subset SPS (15) and dependent slices (20) from an Annex-B sample.
         * Frames without any surviving NAL unit are forwarded unchanged so a
         * non-Annex-B or non-H.264 sample is never lost.
         */
        private void filterMvcSample(ParsableByteArray data, int length) {
            byte[] bytes = data.getData();
            int offset = data.getPosition();
            filterMvcSampleBytes(bytes, offset, length);
        }

        private void filterMvcSampleBytes(byte[] data, int offset, int length) {
            scratchLength = 0;
            int end = offset + length;
            int p = offset;
            int written = 0;
            while (p + 4 <= end) {
                int len = ((data[p] & 0xff) << 24) | ((data[p + 1] & 0xff) << 16)
                        | ((data[p + 2] & 0xff) << 8) | (data[p + 3] & 0xff);
                p += 4;
                if (len <= 0 || p + len > end) {
                    break;
                }
                int nalType = data[p] & 0x1f;
                if (nalType == NAL_UNIT_TYPE_SUBSET_SPS || nalType == NAL_UNIT_TYPE_SLICE_EXT) {
                    p += len;
                    continue;
                }
                if (scratchLength + 4 + len > scratch.length) {
                    // Single 1080p frame never reaches this; a non-Annex-B or
                    // non-H.264 sample is forwarded untouched below.
                    p += len;
                    continue;
                }
                scratch[scratchLength] = 0;
                scratch[scratchLength + 1] = 0;
                scratch[scratchLength + 2] = 0;
                scratch[scratchLength + 3] = 1;
                System.arraycopy(data, p, scratch, scratchLength + 4, len);
                scratchLength += 4 + len;
                p += len;
                written++;
            }
            if (written == 0) {
                // Not an Annex-B AVC sample: forward it untouched.
                super.sampleData(new ParsableByteArray(data, offset + length), length);
                return;
            }
            ParsableByteArray out = new ParsableByteArray(scratch, scratchLength);
            super.sampleData(out, scratchLength);
        }
    }
}