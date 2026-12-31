import android.util.Log;

import androidx.media3.extractor.ExtractorInput;
import androidx.media3.extractor.ExtractorOutput;
import androidx.media3.extractor.SeekMap;
import androidx.media3.extractor.TrackOutput;
import androidx.media3.extractor.mp4.FragmentedMp4Extractor;

import java.io.IOException;

/**
 * FragmentedMp4Extractor with a recovered seek map.
 *
 * <p>Some fragmented MP4 files carry no mvhd duration, no mehd and no sidx,
 * so the stock extractor publishes an unseekable map with duration 0. The
 * parser attached here builds a seek map from the actual moof timing boxes.
 * Only files with a usable index are claimed; everything else falls through
 * to the default extractors exactly as before.
 */
final class AmbientSeekableFragmentedMp4Extractor extends FragmentedMp4Extractor {
    private final String path;
    private boolean indexParsed;
    private AmbientMp4Index index;

    AmbientSeekableFragmentedMp4Extractor(String path) {
        this.path = path;
    }

    @Override
    public boolean sniff(ExtractorInput input) throws IOException {
        if (!super.sniff(input))
            return false;

        ensureIndex();
        return index != null && index.isSeekable();
    }

    @Override
    public void init(ExtractorOutput output) {
        ensureIndex();

        if (index != null && index.isSeekable())
            super.init(new SeekMapOutput(output, index));
        else
            super.init(output);
    }

    private void ensureIndex() {
        if (indexParsed)
            return;

        indexParsed = true;
        index = AmbientMp4Index.parse(path);

        if (index != null && index.isSeekable()) {
            Log.i("KuruPlayer", "fragmented mp4 index: "
                    + index.fragmentCount() + " fragments, "
                    + (index.durationUs() / 1000000.0) + " s");
        }
    }

    private static final class SeekMapOutput implements ExtractorOutput {
        private final ExtractorOutput target;
        private final AmbientMp4Index index;

        SeekMapOutput(ExtractorOutput target, AmbientMp4Index index) {
            this.target = target;
            this.index = index;
        }

        @Override
        public TrackOutput track(int id, int type) {
            return target.track(id, type);
        }

        @Override
        public void endTracks() {
            target.endTracks();
        }

        @Override
        public void seekMap(SeekMap seekMap) {
            boolean useIndex = index != null && index.isSeekable();
            if (useIndex && seekMap != null && seekMap.isSeekable() && seekMap.getDurationUs() > 0L) {
                long stockUs = seekMap.getDurationUs();
                long indexUs = index.durationUs();
                long diff = Math.abs(stockUs - indexUs);
                // Trust the fragment-derived duration when the container header
                // clearly disagrees with the actual fragments (e.g. an MV-HEVC
                // Bento4 clip with mvhd/mehd 150 s for 8 s of samples). Only do
                // this when every fragment carried timing (trun/tfhd/trex), so
                // a files with sidx and duration-less fragments keeps its map.
                if (!index.hasCompleteTiming()
                        || diff <= Math.max(250_000L, indexUs / 20L))
                    useIndex = false;
            }
            if (useIndex)
                target.seekMap(index.toSeekMap());
            else
                target.seekMap(seekMap);
        }
    }
}
