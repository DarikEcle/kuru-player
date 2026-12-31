import android.util.Log;

import androidx.media3.common.C;
import androidx.media3.common.Format;
import androidx.media3.common.Timeline;
import androidx.media3.common.util.Util;
import androidx.media3.exoplayer.LoadControl;
import androidx.media3.exoplayer.analytics.PlayerId;
import androidx.media3.exoplayer.source.MediaSource;
import androidx.media3.exoplayer.source.TrackGroupArray;
import androidx.media3.exoplayer.trackselection.ExoTrackSelection;
import androidx.media3.exoplayer.upstream.Allocator;
import androidx.media3.exoplayer.upstream.DefaultAllocator;

/**
 * Load control for KuruPlayer's Media3 path.
 *
 * <p>DefaultLoadControl caps all video sample queues at 131 MB of Java-heap
 * byte arrays and stops the loader whenever that cap is reached while less
 * than 50 s are buffered (its stock min buffer). For a 400 Mbit/s 4K HEVC
 * file 131 MB is only ~2.6 s, so the loader stops, the buffer drains and the
 * first seconds stutter. Simply raising the byte target with time-priority
 * loading makes ExoPlayer try to fill the stock 50 s (2.5 GB), which kills
 * the 256 MB Dalvik heap with OutOfMemoryError.
 *
 * <p>This policy bounds both dimensions instead:
 * <ul>
 *   <li>hard byte budget 96 MB of sample allocations (fits the 256 MB Java
 *       heap next to the app's ~90 MB baseline, leaves GC headroom);</li>
 *   <li>hysteresis between 5 s and 30 s of buffered media for normal
 *       bitrates (network/UPnP/SMB streams keep a deep buffer);</li>
 *   <li>for high bitrates the byte budget binds first: a 400 Mbit/s stream
 *       keeps ~1.9 s buffered and the loader keeps refilling as samples are
 *       consumed instead of stopping at a fixed byte target while the
 *       buffer drops below 500 ms.</li>
 * </ul>
 */
final class AmbientAdaptiveLoadControl implements LoadControl {
    private static final String TAG = "KuruPlayer";
    static final int BUDGET_BYTES = 96 * 1024 * 1024;
    private static final long DEFAULT_LOW_US = 5_000_000L;
    private static final long DEFAULT_HIGH_US = 30_000_000L;
    private static final long START_PLAYBACK_US = 1_000_000L;
    private static final long START_AFTER_REBUFFER_US = 1_000_000L;

    private final long lowUs;
    private final long highUs;
    private final DefaultAllocator allocator = new DefaultAllocator(true, 64 * 1024);
    private boolean loading;
    private boolean logged;

    AmbientAdaptiveLoadControl() {
        this(DEFAULT_LOW_US, DEFAULT_HIGH_US);
    }

    /** MVC mode only uses ExoPlayer for audio + clock, so a shallow queue is enough. */
    AmbientAdaptiveLoadControl(long lowUs, long highUs) {
        this.lowUs = lowUs;
        this.highUs = highUs;
        // Keep only a small cache of released 64 KB chunks; live sample data
        // is bounded by BUDGET_BYTES through shouldContinueLoading below.
        allocator.setTargetBufferSize(8 * 1024 * 1024);
    }

    @Override
    public void onPrepared(PlayerId playerId) {
        loading = false;
    }

    @Override
    public void onTracksSelected(Parameters parameters, TrackGroupArray trackGroups,
                                 ExoTrackSelection[] selections) {
        if (logged)
            return;
        logged = true;
        int bitrate = Format.NO_VALUE;
        int tracks = 0;
        if (selections != null) {
            for (ExoTrackSelection selection : selections) {
                if (selection == null)
                    continue;
                Format format = selection.getSelectedFormat();
                if (format == null)
                    continue;
                if (format.sampleMimeType != null && format.sampleMimeType.startsWith("video/")) {
                    tracks++;
                    if (format.bitrate > bitrate)
                        bitrate = format.bitrate;
                }
            }
        }
        Log.i(TAG, "AdaptiveLoadControl budget=" + (BUDGET_BYTES / (1024 * 1024))
                + "MB low=" + (lowUs / 1000) + "ms high=" + (highUs / 1000)
                + "ms videoTracks=" + tracks + " bitrate=" + bitrate);
    }

    @Override
    public void onStopped(PlayerId playerId) {
        loading = false;
    }

    @Override
    public void onReleased(PlayerId playerId) {
        loading = false;
    }

    @Override
    public Allocator getAllocator() {
        return allocator;
    }

    @Override
    public long getBackBufferDurationUs(PlayerId playerId) {
        return 0L;
    }

    @Override
    public boolean retainBackBufferFromKeyframe(PlayerId playerId) {
        return false;
    }

    @Override
    public boolean shouldContinueLoading(Parameters parameters) {
        int allocated = allocator.getTotalBytesAllocated();
        long bufferedUs = parameters.bufferedDurationUs;
        boolean overBudget = allocated >= BUDGET_BYTES;
        boolean buffered = bufferedUs >= highUs;
        if (overBudget || buffered)
            loading = false;
        else if (bufferedUs <= lowUs)
            loading = true;
        // Between LOW and HIGH keep the previous decision (hysteresis), so a
        // normal stream fills to HIGH and then drains to LOW before refilling.
        return loading;
    }

    @Override
    public boolean shouldStartPlayback(Parameters parameters) {
        long playoutDurationUs = Util.getPlayoutDurationForMediaDuration(
                parameters.bufferedDurationUs, parameters.playbackSpeed);
        long thresholdUs = parameters.rebuffering ? START_AFTER_REBUFFER_US : START_PLAYBACK_US;
        if (parameters.targetLiveOffsetUs != C.TIME_UNSET)
            thresholdUs = Math.min(thresholdUs, parameters.targetLiveOffsetUs / 2);
        if (thresholdUs <= 0L || playoutDurationUs >= thresholdUs)
            return true;
        // The byte budget may be reached before a full threshold at extreme
        // bitrates; start once we have a usable runway instead of deadlocking.
        return allocator.getTotalBytesAllocated() >= BUDGET_BYTES
                && parameters.bufferedDurationUs >= 500_000L;
    }

    @Override
    public boolean shouldContinuePreloading(Timeline timeline, MediaSource.MediaPeriodId mediaPeriodId,
                                            long bufferedDurationUs) {
        return !loading;
    }
}
