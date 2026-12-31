import java.io.File;
import java.io.IOException;
import java.io.RandomAccessFile;

import androidx.media3.common.C;
import androidx.media3.common.Format;
import androidx.media3.common.util.ParsableByteArray;
import androidx.media3.extractor.Extractor;
import androidx.media3.extractor.ExtractorInput;
import androidx.media3.extractor.ExtractorOutput;
import androidx.media3.extractor.PositionHolder;
import androidx.media3.extractor.SeekMap;
import androidx.media3.extractor.TrackOutput;

/** Runs AmbientMatroskaExtractor on a real file and summarizes video samples. */
public final class ExtractorHarness {
    static final class VideoOutput implements TrackOutput {
        private Format format;
        private int sampleIndex;
        private int printed;
        private final int maxPrint;
        private long prevUs = -1;
        private long nonMonotonic;
        private long minDeltaUs = Long.MAX_VALUE;
        private long maxDeltaUs = 0;
        private byte[] lastKeyFrame;
        private byte[] currentBuffer = new byte[16 * 1024 * 1024];
        private int bufferSize;
        private int keyFrames;

        VideoOutput(int maxPrint) { this.maxPrint = maxPrint; }

        @Override public void format(Format format) {
            this.format = format;
            System.out.println("VIDEO FORMAT: codecs=" + format.codecs
                    + " mime=" + format.sampleMimeType
                    + " size=" + format.width + "x" + format.height
                    + " frameRate=" + format.frameRate
                    + " initial=" + format.initializationData.size()
                    + (format.initializationData.size() > 0
                        ? " init[0]=" + format.initializationData.get(0).length + "B" : ""));
            for (int i = 0; i < format.initializationData.size(); i++) {
                byte[] d = format.initializationData.get(i);
                StringBuilder sb = new StringBuilder();
                for (int j = 0; j < Math.min(d.length, 24); j++) sb.append(String.format("%02x ", d[j]));
                System.out.println("  init[" + i + "] len=" + d.length + " : " + sb);
            }
        }

        @Override public int sampleData(androidx.media3.common.DataReader input, int length, boolean allowEndOfInput, int sampleDataPart) throws IOException {
            byte[] tmp = new byte[Math.min(length, 65536)];
            int left = length;
            int done = 0;
            while (left > 0) {
                int n = input.read(tmp, 0, Math.min(tmp.length, left));
                if (n == C.RESULT_END_OF_INPUT) break;
                if (bufferSize + n <= currentBuffer.length) {
                    System.arraycopy(tmp, 0, currentBuffer, bufferSize, n);
                    bufferSize += n;
                }
                left -= n;
                done += n;
            }
            return done;
        }

        @Override public void sampleData(ParsableByteArray data, int length, int sampleDataPart) {
            if (bufferSize + length <= currentBuffer.length) {
                System.arraycopy(data.getData(), data.getPosition(), currentBuffer, bufferSize, length);
                bufferSize += length;
            }
            data.skipBytes(length);
        }


        @Override public void sampleMetadata(long timeUs, int flags, int size, int offset, TrackOutput.CryptoData cryptoData) {
            // Summarize NAL types inside this sample (length-prefixed AVCC).
            String nalTypes = nalSummary();
            if (prevUs >= 0) {
                long d = timeUs - prevUs;
                if (d < 0) nonMonotonic++;
                if (d > 0 && d < minDeltaUs) minDeltaUs = d;
                if (d > maxDeltaUs) maxDeltaUs = d;
            }
            prevUs = timeUs;
            boolean key = (flags & C.BUFFER_FLAG_KEY_FRAME) != 0;
            if (key) keyFrames++;
            if (printed < maxPrint) {
                System.out.println("  sample #" + sampleIndex + " t=" + timeUs + " us size=" + size
                        + " key=" + key + " nals=" + nalTypes);
                StringBuilder hex = new StringBuilder();
                for (int i = 0; i < Math.min(bufferSize, 96); i++) hex.append(String.format("%02x ", currentBuffer[i]));
                System.out.println("    head: " + hex);
                printed++;
            }
            sampleIndex++;
            bufferSize = 0;
        }

        private String nalSummary() {
            int p = 0;
            StringBuilder sb = new StringBuilder();
            int count = 0;
            int nalLenSize = 4;
            if (format != null && format.initializationData.size() > 0 && format.initializationData.get(0).length > 4) {
                nalLenSize = (format.initializationData.get(0)[4] & 3) + 1;
            }
            boolean fourByte = nalLenSize == 4;
            while (p + 4 <= bufferSize && count < 12) {
                int len;
                if (fourByte) {
                    len = ((currentBuffer[p] & 0xff) << 24) | ((currentBuffer[p + 1] & 0xff) << 16)
                            | ((currentBuffer[p + 2] & 0xff) << 8) | (currentBuffer[p + 3] & 0xff);
                    p += 4;
                } else {
                    len = ((currentBuffer[p] & 0xff) << 8) | (currentBuffer[p + 1] & 0xff);
                    p += 2;
                }
                if (len <= 0 || p + len > bufferSize) break;
                int type = currentBuffer[p] & 0x1f;
                if (sb.length() > 0) sb.append(',');
                sb.append(type).append(':').append(len);
                p += len;
                count++;
            }
            sb.append(" (total ").append(count).append(")");
            return sb.toString();
        }

        long samples() { return sampleIndex; }
        long nonMonotonic() { return nonMonotonic; }
        long minDelta() { return minDeltaUs; }
        long maxDelta() { return maxDeltaUs; }
        int keyFrames() { return keyFrames; }
    }

    static final class FileExtractorInput implements ExtractorInput {
        private final RandomAccessFile raf;
        private final long length;
        private long pos;
        private long peekPos;

        FileExtractorInput(RandomAccessFile raf, long length) { this.raf = raf; this.length = length; }

        @Override public int read(byte[] target, int offset, int length) throws IOException {
            if (pos >= this.length) return C.RESULT_END_OF_INPUT;
            raf.seek(pos);
            int n = raf.read(target, offset, (int) Math.min(length, this.length - pos));
            if (n <= 0) return C.RESULT_END_OF_INPUT;
            pos += n;
            peekPos = pos;
            return n;
        }
        @Override public boolean readFully(byte[] target, int offset, int length, boolean allowEndOfInput) throws IOException {
            int done = 0;
            while (done < length) {
                int n = read(target, offset + done, length - done);
                if (n == C.RESULT_END_OF_INPUT) return false;
                done += n;
            }
            return true;
        }
        @Override public void readFully(byte[] target, int offset, int length) throws IOException { readFully(target, offset, length, false); }
        @Override public int skip(int length) throws IOException {
            long next = Math.min(length + pos, this.length);
            int skipped = (int) (next - pos);
            pos = next;
            peekPos = pos;
            return skipped == 0 && pos >= this.length ? C.RESULT_END_OF_INPUT : skipped;
        }
        @Override public boolean skipFully(int length, boolean allowEndOfInput) throws IOException {
            int skipped = skip(length);
            return skipped != C.RESULT_END_OF_INPUT && skipped == length;
        }
        @Override public void skipFully(int length) throws IOException { skipFully(length, false); }
        @Override public int peek(byte[] target, int offset, int length) throws IOException {
            if (peekPos >= this.length) return C.RESULT_END_OF_INPUT;
            raf.seek(peekPos);
            int n = raf.read(target, offset, (int) Math.min(length, this.length - peekPos));
            if (n <= 0) return C.RESULT_END_OF_INPUT;
            peekPos += n;
            return n;
        }
        @Override public boolean peekFully(byte[] target, int offset, int length, boolean allowEndOfInput) throws IOException {
            int done = 0;
            while (done < length) {
                int n = peek(target, offset + done, length - done);
                if (n == C.RESULT_END_OF_INPUT) return false;
                done += n;
            }
            return true;
        }
        @Override public void peekFully(byte[] target, int offset, int length) throws IOException { peekFully(target, offset, length, false); }
        @Override public boolean advancePeekPosition(int length, boolean allowEndOfInput) throws IOException { peekPos += length; return peekPos <= this.length; }
        @Override public void advancePeekPosition(int length) throws IOException { peekPos += length; }
        @Override public void resetPeekPosition() { peekPos = pos; }
        @Override public long getPeekPosition() { return peekPos; }
        @Override public long getPosition() { return pos; }
        @Override public long getLength() { return length; }
        @Override public <E extends Throwable> void setRetryPosition(long retryPosition, E throwable) throws E {
            pos = retryPosition; peekPos = retryPosition; throw throwable;
        }
        void seekTo(long p) { pos = p; peekPos = p; }
    }

    public static void main(String[] args) throws Exception {
        File file = new File(args[0]);
        int maxPrint = args.length > 1 ? Integer.parseInt(args[1]) : 2;
        int maxIterations = args.length > 2 ? Integer.parseInt(args[2]) : 200000;
        long stopAfterBytes = args.length > 3 ? Long.parseLong(args[3]) : 0;

        Extractor extractor = new AmbientMatroskaExtractor();
        final VideoOutput[] videoOut = new VideoOutput[1];

        ExtractorOutput out = new ExtractorOutput() {
            @Override public TrackOutput track(int id, int type) {
                if (type == C.TRACK_TYPE_VIDEO) {
                    videoOut[0] = new VideoOutput(maxPrint);
                    return videoOut[0];
                }
                return new TrackOutput() {
                    @Override public void format(Format format) {}
                    @Override public int sampleData(androidx.media3.common.DataReader input, int length, boolean allowEndOfInput, int sampleDataPart) throws IOException {
                        return input.read(new byte[Math.min(length, 65536)], 0, Math.min(length, 65536));
                    }
                    @Override public void sampleData(ParsableByteArray data, int length, int sampleDataPart) { data.skipBytes(length); }
                    @Override public void sampleMetadata(long timeUs, int flags, int size, int offset, TrackOutput.CryptoData cryptoData) {}
                };
            }
            @Override public void endTracks() { System.out.println("endTracks"); }
            @Override public void seekMap(SeekMap seekMap) { System.out.println("seekMap durationUs=" + seekMap.getDurationUs() + " seekable=" + seekMap.isSeekable()); }
        };

        extractor.init(out);
        long start = System.nanoTime();
        int result = Extractor.RESULT_CONTINUE;
        int iterations = 0;
        long lastPos = 0;
        int seeks = 0;
        try (RandomAccessFile raf = new RandomAccessFile(file, "r")) {
            FileExtractorInput input = new FileExtractorInput(raf, stopAfterBytes > 0 ? Math.min(raf.length(), stopAfterBytes) : raf.length());
            PositionHolder holder = new PositionHolder();
            while (result == Extractor.RESULT_CONTINUE && iterations++ < maxIterations) {
                lastPos = input.getPosition();
                result = extractor.read(input, holder);
                if (result == Extractor.RESULT_SEEK) {
                    seeks++;
                    if (seeks < 8) System.out.println("  seek -> " + holder.position);
                    input.seekTo(holder.position);
                    result = Extractor.RESULT_CONTINUE;
                }
                if (iterations % 5000 == 0) {
                    System.out.println("  [iter " + iterations + " pos=" + input.getPosition()
                            + " samples=" + (videoOut[0] == null ? 0 : videoOut[0].samples()) + "]");
                }
            }
            System.out.println("read result=" + result + " iterations=" + iterations + " seeks=" + seeks
                    + " elapsed=" + ((System.nanoTime() - start) / 1_000_000) + " ms pos=" + lastPos);
            if (videoOut[0] != null) {
                System.out.println("video samples=" + videoOut[0].samples()
                        + " keyFrames=" + videoOut[0].keyFrames()
                        + " nonMonotonic=" + videoOut[0].nonMonotonic()
                        + " minDeltaUs=" + videoOut[0].minDelta()
                        + " maxDeltaUs=" + videoOut[0].maxDelta());
            }
        }
    }
}
