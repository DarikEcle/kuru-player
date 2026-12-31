import android.content.Context;
import android.media.MediaFormat;
import android.net.Uri;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.provider.Settings;
import android.view.Surface;
import android.util.Log;

import androidx.media3.common.C;
import androidx.media3.common.ColorInfo;
import androidx.media3.common.Format;
import androidx.media3.common.MediaItem;
import androidx.media3.common.PlaybackException;
import androidx.media3.common.PlaybackParameters;
import androidx.media3.common.Player;
import androidx.media3.common.TrackGroup;
import androidx.media3.common.TrackSelectionOverride;
import androidx.media3.common.TrackSelectionParameters;
import androidx.media3.common.Tracks;
import androidx.media3.datasource.DataSource;
import androidx.media3.datasource.DefaultDataSource;
import androidx.media3.exoplayer.ExoPlayer;
import androidx.media3.exoplayer.LoadControl;
import androidx.media3.exoplayer.analytics.AnalyticsListener;
import androidx.media3.exoplayer.trackselection.DefaultTrackSelector;
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory;
import androidx.media3.exoplayer.video.VideoFrameMetadataListener;
import androidx.media3.extractor.DefaultExtractorsFactory;
import androidx.media3.extractor.Extractor;
import androidx.media3.extractor.ExtractorsFactory;

import java.io.File;
import java.io.IOException;
import java.io.RandomAccessFile;
import java.util.List;
import java.util.Map;

import org.json.JSONArray;
import org.json.JSONObject;

/**
 * Full Media3 (ExoPlayer) video + audio pipeline.
 *
 * ExoPlayer is created and controlled on the Android main looper, while Unity
 * calls this class from its own main thread. Every command is therefore
 * posted to the looper and every value Unity reads is a volatile snapshot
 * refreshed by a short ticker, the same pattern AmbientMediaBridge uses for
 * the audio sidecar.
 *
 * The video frames go to a SurfaceTexture owned by libambient_oes.so; that
 * plugin blits the external texture into the Unity RenderTexture. Audio goes
 * through AmbientRenderersFactory, so the existing EQ / reverb / gain DSP is
 * applied to the same clock as the picture, and playback speed is handled by
 * ExoPlayer with pitch preservation.
 */
public final class AmbientMediaVideo {
    static {
        try {
            System.loadLibrary("ambient_oes");
        } catch (Throwable ignored) {
        }
    }

    private static final Handler MAIN = new Handler(Looper.getMainLooper());

    private static ExoPlayer player;
    private static volatile Surface surface;

    private static volatile boolean surfaceReady;
    private static volatile boolean prepared;
    private static volatile boolean playing;
    private static volatile boolean ended;
    private static volatile long positionMs;
    private static volatile long durationMs;
    private static volatile int videoWidth;
    private static volatile int videoHeight;
    private static volatile boolean hasVideo;
    private static volatile boolean mvcActive;
    // Software multi-layer HEVC engine (HEVC alpha layer / MV-HEVC stereo).
    // ExoPlayer still owns audio, clock, seek and (for clock stability) its
    // own hardware video track; MediaVideoBridge.Tick() skips the OES blit
    // while this is active and blits the layer engine's frame instead.
    private static volatile boolean layerActive;
    // 0 none, 1 HEVC alpha-layer stream, 2 MV-HEVC stream. Filled from the
    // Media3 video Format, so it is known for remote/content sources too
    // (where the local file probe / layer engine is not available).
    private static volatile int hevcStreamKind;
    /** Invalidates an in-flight MVC probe thread when a new open/release happens. */
    private static final java.util.concurrent.atomic.AtomicLong OPEN_GENERATION =
            new java.util.concurrent.atomic.AtomicLong();
    private static volatile boolean exoReady;
    // Bumped for every decoded frame handed to the SurfaceTexture. Unity
    // polls this cheaply per render frame so depth capture/inference can be
    // skipped while paused or on duplicate frames without waiting for the
    // 100 ms state poll.
    private static volatile long frameCount;

    // Color is tracked per source; the decoder (actual output format) wins
    // over the container, and unknown fields stay unknown (-1) instead of
    // being overwritten with SDR defaults that would mask the other source.
    // videoColor* is the effective result consumed by the native blit.
    private static volatile int videoColorTransfer = C.COLOR_TRANSFER_SDR;
    private static volatile int videoColorSpace = C.COLOR_SPACE_BT709;
    private static volatile int videoColorRange = C.COLOR_RANGE_LIMITED;
    private static volatile int containerColorTransferSrc = -1;
    private static volatile int containerColorSpaceSrc = -1;
    private static volatile int containerColorRangeSrc = -1;
    private static volatile int decoderColorTransferSrc = -1;
    private static volatile int decoderColorSpaceSrc = -1;
    private static volatile int decoderColorRangeSrc = -1;
    private static volatile boolean containerColorProbed;
    private static volatile boolean frameColorProbed;
    private static volatile String lastError = "";
    private static volatile float volume = 1f;
    private static volatile float speed = 1f;
    // Video-only smooth clock: when no audio track is selected the decoder
    // itself paces playback (MediaCodecVideoRenderer drop/skip disabled) and
    // smoothScale slows the player clock while the decoder is behind.
    private static volatile float smoothScale = 1f;
    private static volatile boolean smoothVideoOnly;
    private static volatile long lastRenderedPtsUs = -1L;
    private static long mvcLogLastMs;
    private static long mvcLastDecoded;
    private static long mvcLastShown;
    private static long mvcLastSkipped;
    private static long mvcLastCalls;
    private static long layerLogLastMs;
    private static long layerLastDecoded;
    private static long layerLastShown;
    private static long layerLastSkipped;
    private static long layerLastCalls;
    // ExoPlayerImpl.getCurrentPosition() (playbackInfo.positionUs) only
    // updates when the playback thread publishes a new PlaybackInfo, which
    // happens in ~100 ms steps while the audio clock itself runs smoothly.
    // Feeding those steps to the MVC blitter made it pop two or three video
    // frames at once (~10 displayed fps from a 24 fps stream). Interpolate a
    // monotonic microsecond clock from elapsedRealtime and steer it toward
    // each fresh ExoPlayer position sample.
    private static long mvcClockUs;
    private static long mvcClockLastNs;
    private static long mvcRawLastUs;
    private static boolean mvcClockInit;
    private static volatile boolean mvcClockRunning;
    private static int mvcClockErrorCount;

    private static int pendingAudio = -1;
    private static int appliedAudio = -1;
    private static boolean ticker;

    // AV1 software fallback (dav1d inside NextLib FFmpeg). The hardware AV1
    // decoder stays the default; if ExoPlayer reports a playback/decoder error
    // for an AV1 video we reopen the same item once with MediaCodec AV1
    // disabled so FfmpegVideoRenderer/libdav1d takes over. kuru_av1_software=1
    // in Settings.Global forces it from the start for debugging.
    private static volatile boolean av1SoftwareRetry;
    private static volatile boolean sawAv1Video;
    private static volatile boolean pendingSoftwareSeek;
    private static volatile long pendingSoftwareSeekMs;
    private static volatile String currentPath = "";
    /** Blu-ray ISO title chosen in the UI (-1 = automatic main title). */
    private static volatile int isoTitleIndex = -1;
    private static volatile int currentIsoTitle = -1;

    private AmbientMediaVideo() {
    }

    // ------------------------------------------------------------------
    // Unity-facing surface plumbing (called by libambient_oes.so)
    // ------------------------------------------------------------------

    /** Called from the GL render thread by the native plugin. */
    public static void onSurfaceCreated(final Surface value) {
        if (value == null)
            return;
        final Surface previous = surface;
        surface = value;
        surfaceReady = true;

        runOnMain(new Runnable() {
            @Override
            public void run() {
                final Surface current = surface;
                if (player != null && current != null) {
                    try {
                        player.setVideoSurface(current);
                    } catch (Throwable t) {
                        lastError = "surface: " + t;
                    }
                }
                // The native plugin has already released the old SurfaceTexture;
                // release the Java Surface that wrapped it after switching the
                // player over to the replacement.
                if (previous != null && previous != value && previous != current) {
                    try {
                        previous.release();
                    } catch (Throwable ignored) {
                    }
                }
            }
        });
    }

    /**
     * ExoPlayer only accepts calls from the thread it was built on. Unity's
     * game loop already runs on the Android main thread, so commands execute
     * inline there (that keeps pause/seek/close immediate); anything else,
     * such as the GL render thread, is posted.
     */
    private static void runOnMain(Runnable action) {
        if (Looper.myLooper() == Looper.getMainLooper())
            action.run();
        else
            MAIN.post(action);
    }

    public static boolean hasSurface() {
        return surfaceReady;
    }

    // ------------------------------------------------------------------
    // Commands
    // ------------------------------------------------------------------

    public static boolean open(final String path, final float initialVolume) {
        final Context context = context();
        if (context == null) {
            lastError = "no Android context";
            return false;
        }

        if (path == null || path.length() == 0) {
            lastError = "empty path";
            return false;
        }

        currentPath = path;
        currentIsoTitle = isoTitleIndex;
        AmbientIsoDataSource.resetDuration();
        hevcStreamKind = 0;
        av1SoftwareRetry = false;
        sawAv1Video = false;
        pendingSoftwareSeek = false;
        pendingSoftwareSeekMs = 0L;

        volume = clamp(initialVolume);
        speed = 1f;
        smoothScale = 1f;
        smoothVideoOnly = false;
        lastRenderedPtsUs = -1L;
        prepared = false;
        playing = false;
        ended = false;
        positionMs = 0L;
        durationMs = 0L;
        videoWidth = 0;
        videoHeight = 0;
        hasVideo = false;
        frameCount = 0L;
        resetColorState();
        containerColorProbed = false;
        frameColorProbed = false;
        lastError = "";
        pendingAudio = -1;
        appliedAudio = -1;
        mvcLogLastMs = 0L;
        mvcLastDecoded = 0L;
        mvcLastShown = 0L;
        mvcLastSkipped = 0L;
        mvcLastCalls = 0L;
        mvcClockUs = 0L;
        mvcClockLastNs = 0L;
        mvcRawLastUs = -1L;
        mvcClockInit = false;
        layerActive = false;
        layerLogLastMs = 0L;
        layerLastDecoded = 0L;
        layerLastShown = 0L;
        layerLastSkipped = 0L;
        layerLastCalls = 0L;

        try {
            AmbientMvcPlayer.configure(
                    Settings.Global.getInt(context.getContentResolver(), "kuru_mvc_threads", 0),
                    Settings.Global.getInt(context.getContentResolver(), "kuru_mvc_queue", 0),
                    Settings.Global.getInt(context.getContentResolver(),
                            "kuru_mvc_lookahead_ms", 0));
            AmbientHevcLayerPlayer.configure(
                    Settings.Global.getInt(context.getContentResolver(), "kuru_hevc_threads", 0),
                    Settings.Global.getInt(context.getContentResolver(), "kuru_hevc_queue", 0),
                    Settings.Global.getInt(context.getContentResolver(),
                            "kuru_hevc_lookahead_ms", 0));
        } catch (Throwable ignored) {
        }

        final long generation = OPEN_GENERATION.incrementAndGet();
        runOnMain(new Runnable() {
            @Override
            public void run() {
                releaseInternal();
                exoReady = false;
            }
        });

        // Remote SMB/WebDAV probes do HTTP I/O, which Android forbids on the
        // main thread (NetworkOnMainThreadException). Probe on a short-lived
        // worker, then build ExoPlayer back on MAIN.
        final int titleSelection = currentIsoTitle;
        Thread probeThread = new Thread(new Runnable() {
            @Override
            public void run() {
                boolean detected = false;
                try {
                    detected = AmbientMvcPlayer.probe(path, titleSelection);
                } catch (Throwable t) {
                    Log.w("KuruPlayer", "MVC probe unavailable: " + t);
                }
                final boolean useMvc = detected;
                int probedLayer = AmbientHevcLayerPlayer.MODE_NONE;
                if (!useMvc) {
                    try {
                        probedLayer = AmbientHevcLayerPlayer.probeMode(path);
                    } catch (Throwable t) {
                        Log.w("KuruPlayer", "HEVC layer probe unavailable: " + t);
                    }
                }
                final int layerMode = probedLayer;
                if (generation != OPEN_GENERATION.get())
                    return;
                runOnMain(new Runnable() {
                    @Override
                    public void run() {
                        if (generation != OPEN_GENERATION.get())
                            return;
                        openOnMain(path, useMvc, layerMode, titleSelection);
                    }
                });
            }
        }, "KuruMvcProbe");
        probeThread.setDaemon(true);
        probeThread.start();
        return true;
    }

    /** Builds ExoPlayer (and the MVC / layer engine when requested); must run on MAIN. */
    private static void openOnMain(final String path, boolean useMvc, int layerMode, int titleIndex) {
        final Context context = context();
        mvcActive = useMvc;
        layerActive = !useMvc && (layerMode == AmbientHevcLayerPlayer.MODE_ALPHA
                || layerMode == AmbientHevcLayerPlayer.MODE_MULTIVIEW);
        exoReady = false;
        AmbientIsoDataSource.resetDuration();
        Log.i("KuruPlayer", "open " + path + " mvc=" + mvcActive + " layer=" + (layerActive ? layerMode : 0)
                + " isoTitle=" + titleIndex);

                try {
                    AmbientRenderersFactory renderers = new AmbientRenderersFactory(context);
                    renderers.setExtensionRendererMode(
                            androidx.media3.exoplayer.DefaultRenderersFactory.EXTENSION_RENDERER_MODE_PREFER);
                    boolean forceAv1Software = av1SoftwareRetry;
                    try {
                        forceAv1Software |= Settings.Global.getInt(context.getContentResolver(),
                                "kuru_av1_software", 0) != 0;
                    } catch (Throwable ignore) {
                    }
                    renderers.setForceSoftwareAv1(forceAv1Software);
                    if (forceAv1Software)
                        Log.i("KuruPlayer", "AV1 software fallback enabled (dav1d) retry="
                                + av1SoftwareRetry);

                    DataSource.Factory upstreamDataSourceFactory =
                            new DefaultDataSource.Factory(context);
                    DefaultMediaSourceFactory mediaSourceFactory =
                            new DefaultMediaSourceFactory(context, createExtractorsFactory(path))
                                    .setDataSourceFactory(new AmbientIsoDataSource.Factory(
                                            upstreamDataSourceFactory, titleIndex));

                    ExoPlayer.Builder playerBuilder = new ExoPlayer.Builder(context, renderers)
                            .setMediaSourceFactory(mediaSourceFactory)
                            .setLoadControl(createLoadControl(useMvc));
                    if (mvcActive) {
                        // MVC video is decoded by altc264; Media3/ExoPlayer
                        // only owns the audio track and the playback clock.
                        DefaultTrackSelector selector = new DefaultTrackSelector(context);
                        selector.setParameters(selector.buildUponParameters()
                                .setTrackTypeDisabled(C.TRACK_TYPE_VIDEO, true));
                        playerBuilder.setTrackSelector(selector);
                    }
                    player = playerBuilder.build();
                    player.setAudioAttributes(
                            new androidx.media3.common.AudioAttributes.Builder()
                                    .setUsage(C.USAGE_MEDIA)
                                    .setContentType(C.AUDIO_CONTENT_TYPE_MOVIE)
                                    .build(),
                            false);
                    player.setVolume(volume);
                    applyPlaybackParameters();
                    player.addListener(new Player.Listener() {
                        @Override
                        public void onPlaybackStateChanged(int state) {
                            if (state == Player.STATE_READY) {
                                exoReady = true;
                                if (!mvcActive)
                                    prepared = true;
                            }
                            if (state == Player.STATE_ENDED)
                                ended = true;
                        }

                        @Override
                        public void onPlayerError(PlaybackException error) {
                            if (error != null && !av1SoftwareRetry && sawAv1Video) {
                                long resumeMs = positionMs;
                                try {
                                    if (player != null)
                                        resumeMs = Math.max(0L, player.getCurrentPosition());
                                } catch (Throwable ignore) {
                                }
                                av1SoftwareRetry = true;
                                pendingSoftwareSeek = true;
                                pendingSoftwareSeekMs = resumeMs;
                                lastError = "";
                                Log.w("KuruPlayer", "AV1 hardware decode failed ("
                                        + error.getMessage()
                                        + "); retrying with dav1d software decoder at "
                                        + resumeMs + " ms");
                                MAIN.post(new Runnable() {
                                    @Override
                                    public void run() {
                                        String path = currentPath;
                                        releaseInternal();
                                        openOnMain(path, false, 0, currentIsoTitle);
                                    }
                                });
                                return;
                            }
                            lastError = error == null ? "playback error" : error.getMessage();
                        }

                        @Override
                        public void onTracksChanged(Tracks tracks) {
                            if (!sawAv1Video && tracksContainAv1(tracks))
                                sawAv1Video = true;
                            hasVideo = containsVideo(tracks);
                            boolean selectedVideo = false;
                            boolean selectedAudio = false;
                            for (Tracks.Group group : tracks.getGroups()) {
                                if (!group.isSelected())
                                    continue;
                                if (group.getType() == C.TRACK_TYPE_VIDEO)
                                    selectedVideo = true;
                                else if (group.getType() == C.TRACK_TYPE_AUDIO)
                                    selectedAudio = true;
                            }
                            boolean videoOnly = selectedVideo && !selectedAudio;
                            if (videoOnly != smoothVideoOnly) {
                                smoothVideoOnly = videoOnly;
                                smoothScale = 1f;
                                lastRenderedPtsUs = -1L;
                                renderers.setVideoFrameDropsAllowed(!videoOnly);
                                Log.i("KuruPlayer", "video-only smooth clock=" + videoOnly);
                                applyPlaybackParameters();
                            }
                        }
                    });
                    player.addAnalyticsListener(new AnalyticsListener() {
                        @Override
                        public void onVideoInputFormatChanged(EventTime eventTime, Format format,
                                                               androidx.media3.exoplayer.DecoderReuseEvaluation reuse) {
                            ColorInfo info = format == null ? null : format.colorInfo;
                            updateHevcStreamKind(format);

                            if (!containerColorProbed) {
                                containerColorProbed = true;
                                Log.i("KuruPlayer", "container color info=" + info
                                        + " codec=" + (format == null ? "?" : format.codecs));
                            }

                            // Container metadata is a fallback only. Unspecified
                            // (0) or absent fields stay unknown; anything already
                            // reported by the decoder keeps winning.
                            int transfer = info == null ? -1 : info.colorTransfer;
                            int space = info == null ? -1 : info.colorSpace;
                            int range = info == null ? -1 : info.colorRange;

                            boolean transferOk = transfer > 0;
                            boolean spaceOk = space > 0;
                            boolean rangeOk = range == 1 || range == 2;

                            if (transferOk != (containerColorTransferSrc > 0)
                                    || spaceOk != (containerColorSpaceSrc > 0)
                                    || rangeOk != (containerColorRangeSrc == 1 || containerColorRangeSrc == 2)
                                    || (transferOk && transfer != containerColorTransferSrc)
                                    || (spaceOk && space != containerColorSpaceSrc)
                                    || (rangeOk && range != containerColorRangeSrc)) {
                                Log.i("KuruPlayer",
                                        "container color transfer=" + transfer
                                                + " space=" + space
                                                + " range=" + range);
                            }

                            containerColorTransferSrc = transferOk ? transfer : -1;
                            containerColorSpaceSrc = spaceOk ? space : -1;
                            containerColorRangeSrc = rangeOk ? range : -1;
                            recomputeColor();
                        }

                        @Override
                        public void onDroppedVideoFrames(EventTime eventTime, int droppedFrames,
                                                         long elapsedMs) {
                            Log.i("KuruPlayer", "video droppedFrames=" + droppedFrames
                                    + " elapsedMs=" + elapsedMs);
                        }
                    });
                    player.setVideoFrameMetadataListener(new VideoFrameMetadataListener() {
                        private long windowStartMs;
                        private int windowFrames;
                        private int windowGaps;
                        private long windowMaxGapUs;

                        @Override
                        public void onVideoFrameAboutToBeRendered(long presentationTimeUs,
                                                                   long releaseTimeNs,
                                                                   Format format,
                                                                   MediaFormat mediaFormat) {
                            frameCount++;

                            long previousPtsUs = lastRenderedPtsUs;
                            long gapUs = (previousPtsUs >= 0L && presentationTimeUs > previousPtsUs)
                                    ? presentationTimeUs - previousPtsUs : 0L;
                            if (gapUs > 500_000L) {
                                Log.i("KuruPlayer", "video frame gap "
                                        + (gapUs / 1000L) + "ms at "
                                        + (presentationTimeUs / 1000L) + "ms frame=" + frameCount);
                            }
                            if (presentationTimeUs > previousPtsUs)
                                lastRenderedPtsUs = presentationTimeUs;

                            long nowMs = SystemClock.elapsedRealtime();
                            if (windowStartMs == 0L)
                                windowStartMs = nowMs;
                            windowFrames++;
                            if (gapUs > 100_000L) {
                                windowGaps++;
                                if (gapUs > windowMaxGapUs)
                                    windowMaxGapUs = gapUs;
                            }
                            if (nowMs - windowStartMs >= 1000L) {
                                Log.i("KuruPlayer", "video pace frames=" + windowFrames
                                        + "/s gaps>100ms=" + windowGaps + " maxGap="
                                        + (windowMaxGapUs / 1000L) + "ms scale=" + smoothScale
                                        + " pos=" + positionMs + "ms pts="
                                        + (lastRenderedPtsUs / 1000L) + "ms");
                                windowStartMs = nowMs;
                                windowFrames = 0;
                                windowGaps = 0;
                                windowMaxGapUs = 0L;
                            }

                            if (mediaFormat == null)
                                return;

                            if (!frameColorProbed) {
                                frameColorProbed = true;
                                Log.i("KuruPlayer", "frame color probe"
                                        + " transferKey=" + mediaFormat.containsKey(MediaFormat.KEY_COLOR_TRANSFER)
                                        + " transfer=" + colorKey(mediaFormat, MediaFormat.KEY_COLOR_TRANSFER, -1)
                                        + " standardKey=" + mediaFormat.containsKey(MediaFormat.KEY_COLOR_STANDARD)
                                        + " standard=" + colorKey(mediaFormat, MediaFormat.KEY_COLOR_STANDARD, -1)
                                        + " rangeKey=" + mediaFormat.containsKey(MediaFormat.KEY_COLOR_RANGE)
                                        + " range=" + colorKey(mediaFormat, MediaFormat.KEY_COLOR_RANGE, -1));
                            }

                            // The container does not always carry color
                            // metadata (MKV without a Colour element, DV,
                            // bitstream-VUI-only HDR); what the codec reports
                            // on its output format is authoritative. Unknown
                            // (-1 / 0) fields keep the previous source instead
                            // of erasing it.
                            int transfer = colorKey(mediaFormat, MediaFormat.KEY_COLOR_TRANSFER, -1);
                            int space = colorKey(mediaFormat, MediaFormat.KEY_COLOR_STANDARD, -1);
                            int range = colorKey(mediaFormat, MediaFormat.KEY_COLOR_RANGE, -1);

                            boolean transferOk = transfer > 0;
                            boolean spaceOk = space > 0;
                            boolean rangeOk = range == 1 || range == 2;

                            if (transferOk != (decoderColorTransferSrc > 0)
                                    || spaceOk != (decoderColorSpaceSrc > 0)
                                    || rangeOk != (decoderColorRangeSrc == 1 || decoderColorRangeSrc == 2)
                                    || (transferOk && transfer != decoderColorTransferSrc)
                                    || (spaceOk && space != decoderColorSpaceSrc)
                                    || (rangeOk && range != decoderColorRangeSrc)) {
                                Log.i("KuruPlayer",
                                        "decoder color transfer=" + transfer
                                                + " standard=" + space
                                                + " range=" + range);
                            }

                            if (transferOk) decoderColorTransferSrc = transfer;
                            if (spaceOk) decoderColorSpaceSrc = space;
                            if (rangeOk) decoderColorRangeSrc = range;
                            recomputeColor();
                        }
                    });

                    Uri uri = path.startsWith("http://") || path.startsWith("https://")
                            || path.startsWith("content://") || path.startsWith("file://")
                            ? Uri.parse(path)
                            : Uri.fromFile(new File(path));

                    player.setMediaItem(MediaItem.fromUri(uri));

                    if (mvcActive && !AmbientMvcPlayer.open(path, titleIndex)) {
                        lastError = "MVC open failed: " + AmbientMvcPlayer.error();
                        Log.e("KuruPlayer", lastError);
                        releaseInternal();
                        return;
                    }

                    if (layerActive && !AmbientHevcLayerPlayer.open(path, layerMode)) {
                        // Fall back to the normal hardware base-layer path
                        // (ExoPlayer's video track is still enabled).
                        Log.w("KuruPlayer", "HEVC layer open failed: "
                                + AmbientHevcLayerPlayer.error() + "; using standard video path");
                        layerActive = false;
                    }

                    if (surface != null)
                        player.setVideoSurface(surface);

                    if (pendingSoftwareSeek) {
                        long resumeMs = pendingSoftwareSeekMs;
                        pendingSoftwareSeek = false;
                        pendingSoftwareSeekMs = 0L;
                        player.seekTo(resumeMs);
                    }
                    player.prepare();
                    player.play();
                } catch (Throwable t) {
                    lastError = "open: " + t;
                    releaseInternal();
                }

                startTicker();
                if (mvcActive || layerActive) {
                    mvcClockErrorCount = 0;
                    mvcClockRunning = true;
                    MAIN.removeCallbacks(MVC_CLOCK);
                    MAIN.post(MVC_CLOCK);
                }
    }

    public static void play() {
        runOnMain(new Runnable() {
            @Override
            public void run() {
                if (player != null) {
                    player.play();
                    ended = false;
                }
            }
        });
    }

    public static void pause() {
        runOnMain(new Runnable() {
            @Override
            public void run() {
                if (player != null)
                    player.pause();
            }
        });
    }

    public static void seekTo(final long milliseconds) {
        runOnMain(new Runnable() {
            @Override
            public void run() {
                if (player != null) {
                    player.seekTo(Math.max(0L, milliseconds));
                    ended = false;
                    if (smoothVideoOnly) {
                        smoothScale = 1f;
                        lastRenderedPtsUs = -1L;
                        applyPlaybackParameters();
                    }
                    if (mvcActive) {
                        long durationUs = 0L;
                        try {
                            long durationMs = player.getDuration();
                            if (durationMs <= 0L)
                                durationMs = fallbackDurationMs();
                            if (durationMs > 0)
                                durationUs = durationMs * 1000L;
                        } catch (Throwable ignored) {
                        }
                        AmbientMvcPlayer.requestSeek(Math.max(0L, milliseconds) * 1000L, durationUs);
                    }
                    if (layerActive) {
                        long durationUs = 0L;
                        try {
                            long durationMs = player.getDuration();
                            if (durationMs > 0)
                                durationUs = durationMs * 1000L;
                        } catch (Throwable ignored) {
                        }
                        AmbientHevcLayerPlayer.requestSeek(Math.max(0L, milliseconds) * 1000L, durationUs);
                    }
                }
            }
        });
    }

    public static void setSpeed(final float value) {
        speed = clampSpeed(value);
        runOnMain(new Runnable() {
            @Override
            public void run() {
                applyPlaybackParameters();
            }
        });
    }

    /** User speed multiplied by the video-only smooth clock factor. */
    private static void applyPlaybackParameters() {
        ExoPlayer current = player;
        if (current == null)
            return;
        float effective = Math.max(0.1f, speed * smoothScale);
        current.setPlaybackParameters(new PlaybackParameters(effective, 1f));
    }

    public static void setVolume(final float value) {
        volume = clamp(value);
        runOnMain(new Runnable() {
            @Override
            public void run() {
                if (player != null)
                    player.setVolume(volume);
            }
        });
    }

    public static void selectAudio(final int ordinal) {
        pendingAudio = ordinal;
    }

    public static void release() {
        OPEN_GENERATION.incrementAndGet();
        runOnMain(new Runnable() {
            @Override
            public void run() {
                releaseInternal();
            }
        });
    }

    public static String lastError() {
        return lastError;
    }

    /** Selects the Blu-ray ISO title (index in listTitles) for the next open(); -1 = auto. */
    public static void setIsoTitle(int index) {
        isoTitleIndex = index;
    }

    /**
     * Lists the Blu-ray titles/episodes of an .iso image as JSON:
     * {"ok":true,"selected":0,"titles":[{"index":0,"playlist":"00000.mpls",
     * "clip":"00000","durationMs":74783,"ssif":true}, ...]}.
     * Runs on the caller's thread (Unity calls it from a worker thread).
     */
    public static String listTitles(final String path) {
        AmbientIsoImage image = null;
        AmbientHttpSource http = null;
        RandomAccessFile raf = null;
        try {
            if (path == null || path.isEmpty())
                throw new IOException("empty path");
            String local = null;
            boolean remote = false;
            if (path.startsWith("http://") || path.startsWith("https://")) {
                remote = true;
            } else if (path.startsWith("file://")) {
                local = Uri.parse(path).getPath();
            } else if (path.startsWith("/")) {
                local = path;
            } else {
                throw new IOException("unsupported media path");
            }
            if (remote) {
                http = new AmbientHttpSource(path);
                image = new AmbientIsoImage(http, false, -1);
            } else {
                raf = new RandomAccessFile(local, "r");
                image = new AmbientIsoImage(raf, false, -1);
            }

            JSONObject root = new JSONObject();
            JSONArray titles = new JSONArray();
            for (int i = 0; i < image.titleCount(); i++) {
                AmbientIsoImage.TitleInfo t = image.titleAt(i);
                if (t == null)
                    continue;
                JSONObject item = new JSONObject();
                item.put("index", t.index);
                item.put("playlist", t.playlistName);
                item.put("clip", t.clipName);
                item.put("durationMs", t.durationMs);
                item.put("ssif", t.hasSsif());
                titles.put(item);
            }
            root.put("ok", true);
            root.put("selected", image.selectedTitleIndex());
            root.put("titles", titles);
            return root.toString();
        } catch (Throwable t) {
            try {
                JSONObject root = new JSONObject();
                root.put("ok", false);
                root.put("selected", -1);
                root.put("titles", new JSONArray());
                root.put("error", t.getMessage() == null ? t.toString() : t.getMessage());
                return root.toString();
            } catch (Throwable ignored) {
                return "{\"ok\":false,\"selected\":-1,\"titles\":[]}";
            }
        } finally {
            if (image != null) {
                try { image.close(); } catch (Throwable ignored) { }
            } else {
                if (raf != null) {
                    try { raf.close(); } catch (Throwable ignored) { }
                }
                if (http != null) {
                    try { http.close(); } catch (Throwable ignored) { }
                }
            }
        }
    }

    private static long fallbackDurationMs() {
        if (mvcActive) {
            long d = AmbientMvcPlayer.durationMs();
            if (d > 0L)
                return d;
        }
        long iso = AmbientIsoDataSource.durationMs();
        return iso > 0L ? iso : 0L;
    }

    public static boolean isPrepared() {
        return prepared;
    }

    public static boolean isPlaying() {
        return playing;
    }

    public static boolean isEnded() {
        return ended;
    }

    public static void mvcTick() {
        // Invoked from Unity's script thread every frame. ExoPlayer may only
        // be touched on the Android main looper, so the real clock runs in
        // MVC_CLOCK on MAIN; if this call happens to be on MAIN already, run
        // one extra interpolation step (uses elapsed time, harmless).
        if (Looper.myLooper() == Looper.getMainLooper())
            mvcClockStep();
    }

    public static void layerTick() {
        if (Looper.myLooper() == Looper.getMainLooper())
            mvcClockStep();
    }

    private static void mvcClockStep() {
        if (!mvcActive && !layerActive)
            return;
        ExoPlayer current = player;
        if (current == null)
            return;
        try {
            long position = current.getCurrentPosition();
            long duration = current.getDuration();
            if (duration <= 0L)
                duration = fallbackDurationMs();
            if (position < 0L)
                position = 0L;
            positionMs = position;
            if (duration > 0L)
                durationMs = duration;

            long nowNs = SystemClock.elapsedRealtimeNanos();
            long rawUs = position * 1000L;
            boolean playingNow = current.isPlaying();
            float playbackSpeed = speed;
            long clockOutUs;
            if (!playingNow) {
                clockOutUs = rawUs;
                mvcClockUs = rawUs;
                mvcClockLastNs = nowNs;
                mvcRawLastUs = rawUs;
                mvcClockInit = true;
            } else {
                if (!mvcClockInit) {
                    mvcClockUs = rawUs;
                    mvcClockLastNs = nowNs;
                    mvcRawLastUs = rawUs;
                    mvcClockInit = true;
                } else {
                    long dtNs = nowNs - mvcClockLastNs;
                    if (dtNs > 0L && dtNs < 1_000_000_000L) {
                        mvcClockUs += (long) ((double) dtNs * playbackSpeed / 1000.0);
                    }
                    mvcClockLastNs = nowNs;
                    if (rawUs != mvcRawLastUs) {
                        long errUs = rawUs - mvcClockUs;
                        if (errUs > 250_000L || errUs < -250_000L)
                            mvcClockUs = rawUs;
                        else
                            mvcClockUs += errUs / 4L;
                        mvcRawLastUs = rawUs;
                    } else if (mvcClockUs > rawUs + 250_000L) {
                        mvcClockUs = rawUs + 250_000L;
                    }
                }
                clockOutUs = mvcClockUs;
            }

            if (mvcActive)
                AmbientMvcPlayer.setClock(clockOutUs, playingNow, playbackSpeed);
            if (layerActive)
                AmbientHevcLayerPlayer.setClock(clockOutUs, playingNow, playbackSpeed);
        } catch (Throwable t) {
            if (mvcClockErrorCount++ < 3)
                Log.w("KuruPlayer", "MVC clock: " + t);
        }
    }

    private static final Runnable MVC_CLOCK = new Runnable() {
        @Override
        public void run() {
            if (!mvcClockRunning)
                return;
            if (!mvcActive && !layerActive) {
                mvcClockRunning = false;
                return;
            }
            mvcClockStep();
            MAIN.postDelayed(this, 8);
        }
    };

    public static boolean isMvc() {
        return mvcActive;
    }

    public static boolean isLayer() {
        return layerActive;
    }

    /** 0 none, 1 HEVC alpha layer, 2 MV-HEVC software stereo. */
    public static int layerMode() {
        return layerActive ? AmbientHevcLayerPlayer.mode() : 0;
    }

    /** True when the software layer engine decoded a real alpha plane. */
    public static boolean layerHasAlpha() {
        return layerActive && AmbientHevcLayerPlayer.frameHasAlpha();
    }

    /** 0 none, 1 HEVC alpha layer, 2 MV-HEVC (from container Format). */
    public static int hevcStreamKind() {
        return hevcStreamKind;
    }

    private static void updateHevcStreamKind(Format format) {
        if (format == null || format.sampleMimeType == null)
            return;
        String mime = format.sampleMimeType.toLowerCase(java.util.Locale.ROOT);
        int kind = 0;
        if (mime.equals("video/mv-hevc") || mime.equals("video/x-mvhevc")) {
            kind = 2;
        } else if (mime.equals("video/hevc") || mime.equals("video/h265")
                || mime.equals("video/x-h265")) {
            if (format.initializationData != null) {
                for (byte[] data : format.initializationData) {
                    if (data != null && hasHigherLayerParameterSet(data)) {
                        kind = 1;
                        break;
                    }
                }
            }
        }
        if (kind != 0 && kind != hevcStreamKind) {
            hevcStreamKind = kind;
            Log.i("KuruPlayer", "HEVC layer-capable stream detected kind=" + kind
                    + " mime=" + mime + (layerActive ? " (layer engine active)" : " (streaming path)"));
        }
    }

    /** HEVC hvcC/lhvC parameter sets: any SPS/PPS with nuh_layer_id > 0? */
    private static boolean hasHigherLayerParameterSet(byte[] data) {
        int n = data.length;
        if (n < 2)
            return false;
        // Raw hvcC record (Matroska CodecPrivate): configurationVersion == 1.
        if ((data[0] & 0xff) == 1 && n >= 23) {
            int numArrays = data[22] & 0xff;
            int p = 23;
            for (int i = 0; i < numArrays && p + 3 <= n; i++) {
                int nalType = data[p] & 0x3f;
                int numNalus = ((data[p + 1] & 0xff) << 8) | (data[p + 2] & 0xff);
                p += 3;
                for (int j = 0; j < numNalus && p + 2 <= n; j++) {
                    int len = ((data[p] & 0xff) << 8) | (data[p + 1] & 0xff);
                    p += 2;
                    if (len < 2 || p + len > n)
                        return false;
                    int b0 = data[p] & 0xff;
                    int b1 = data[p + 1] & 0xff;
                    int layerId = ((b0 & 1) << 5) | ((b1 >> 3) & 0x1f);
                    if (layerId > 0 && (nalType == 33 || nalType == 34 || ((b0 >> 1) & 0x3f) == 33))
                        return true;
                    p += len;
                }
            }
            return false;
        }
        // Media3 HEVC csd: Annex-B parameter-set NALs.
        int i = 0;
        while (i + 4 < n) {
            int sc = -1;
            for (int k = i; k + 3 < n; k++) {
                if (data[k] == 0 && data[k + 1] == 0) {
                    if (data[k + 2] == 1) {
                        sc = k + 3;
                        break;
                    }
                    if (data[k + 2] == 0 && data[k + 3] == 1) {
                        sc = k + 4;
                        break;
                    }
                }
            }
            if (sc < 0 || sc + 2 > n)
                break;
            int b0 = data[sc] & 0xff;
            int b1 = data[sc + 1] & 0xff;
            int type = (b0 >> 1) & 0x3f;
            int layerId = ((b0 & 1) << 5) | ((b1 >> 3) & 0x1f);
            if (layerId > 0 && (type == 33 || type == 34))
                return true;
            i = sc + 2;
        }
        return false;
    }

    public static long positionMs() {
        return positionMs;
    }

    public static long durationMs() {
        return durationMs;
    }

    /** PGS records captured by the MVC SSIF demuxer since the last call. */
    public static byte[] takeMvcPgsRecords() {
        try {
            return AmbientMvcPlayer.takePgsRecords();
        } catch (Throwable t) {
            return new byte[0];
        }
    }

    public static int videoWidth() {
        if (layerActive) {
            int w = AmbientHevcLayerPlayer.displayWidth();
            if (w > 0)
                return w;
        }
        if (mvcActive) {
            int w = AmbientMvcPlayer.displayWidth();
            if (w > 0)
                return w;
        }
        return videoWidth;
    }

    public static int videoHeight() {
        if (layerActive) {
            int h = AmbientHevcLayerPlayer.displayHeight();
            if (h > 0)
                return h;
        }
        if (mvcActive) {
            int h = AmbientMvcPlayer.displayHeight();
            if (h > 0)
                return h;
        }
        return videoHeight;
    }

    public static int renderWidth() {
        if (layerActive) {
            int w = AmbientHevcLayerPlayer.renderWidth();
            if (w > 0)
                return w;
        }
        if (mvcActive) {
            int w = AmbientMvcPlayer.renderWidth();
            if (w > 0)
                return w;
        }
        return videoWidth;
    }

    public static int renderHeight() {
        if (layerActive) {
            int h = AmbientHevcLayerPlayer.renderHeight();
            if (h > 0)
                return h;
        }
        if (mvcActive) {
            int h = AmbientMvcPlayer.renderHeight();
            if (h > 0)
                return h;
        }
        return videoHeight;
    }

    public static boolean hasVideo() {
        if (layerActive)
            return AmbientHevcLayerPlayer.displayWidth() > 0 && AmbientHevcLayerPlayer.displayHeight() > 0;
        if (mvcActive)
            return AmbientMvcPlayer.displayWidth() > 0 && AmbientMvcPlayer.displayHeight() > 0;
        return hasVideo;
    }

    public static long frameCount() {
        if (layerActive)
            return AmbientHevcLayerPlayer.frameCount();
        if (mvcActive)
            return AmbientMvcPlayer.frameCount();
        return frameCount;
    }

    public static int videoColorTransfer() {
        return videoColorTransfer;
    }

    public static int videoColorSpace() {
        return videoColorSpace;
    }

    public static int videoColorRange() {
        return videoColorRange;
    }

    public static float currentSpeed() {
        return speed;
    }

    // ------------------------------------------------------------------
    // Internals
    // ------------------------------------------------------------------

    /** Reset effective color + both sources to "unknown", SDR fallback. */
    private static void resetColorState() {
        videoColorTransfer = C.COLOR_TRANSFER_SDR;
        videoColorSpace = C.COLOR_SPACE_BT709;
        videoColorRange = C.COLOR_RANGE_LIMITED;
        containerColorTransferSrc = -1;
        containerColorSpaceSrc = -1;
        containerColorRangeSrc = -1;
        decoderColorTransferSrc = -1;
        decoderColorSpaceSrc = -1;
        decoderColorRangeSrc = -1;
    }

    /**
     * Effective per-field color = decoder if reported, else container,
     * else SDR default. Logs only when the effective result changes.
     */
    private static void recomputeColor() {
        int transfer;
        if (decoderColorTransferSrc > 0) transfer = decoderColorTransferSrc;
        else if (containerColorTransferSrc > 0) transfer = containerColorTransferSrc;
        else transfer = C.COLOR_TRANSFER_SDR;

        int space;
        if (decoderColorSpaceSrc > 0) space = decoderColorSpaceSrc;
        else if (containerColorSpaceSrc > 0) space = containerColorSpaceSrc;
        else space = C.COLOR_SPACE_BT709;

        int range;
        if (decoderColorRangeSrc == 1 || decoderColorRangeSrc == 2) range = decoderColorRangeSrc;
        else if (containerColorRangeSrc == 1 || containerColorRangeSrc == 2) range = containerColorRangeSrc;
        else range = C.COLOR_RANGE_LIMITED;

        if (transfer == videoColorTransfer && space == videoColorSpace
                && range == videoColorRange)
            return;

        videoColorTransfer = transfer;
        videoColorSpace = space;
        videoColorRange = range;
        Log.i("KuruPlayer",
                "color effective transfer=" + transfer
                        + " space=" + space
                        + " range=" + range);
    }

    private static void releaseInternal() {
        ticker = false;
        mvcClockRunning = false;
        MAIN.removeCallbacks(MVC_CLOCK);
        exoReady = false;

        if (mvcActive || AmbientMvcPlayer.isActive()) {
            try {
                AmbientMvcPlayer.close();
            } catch (Throwable ignored) {
            }
        }
        mvcActive = false;

        if (layerActive || AmbientHevcLayerPlayer.isActive()) {
            try {
                AmbientHevcLayerPlayer.close();
            } catch (Throwable ignored) {
            }
        }
        layerActive = false;
        hevcStreamKind = 0;
        layerLogLastMs = 0L;
        layerLastDecoded = 0L;
        layerLastShown = 0L;
        layerLastSkipped = 0L;
        layerLastCalls = 0L;

        if (player != null) {
            try {
                player.release();
            } catch (Throwable ignored) {
            }
            player = null;
        }

        prepared = false;
        playing = false;
        ended = false;
        positionMs = 0L;
        durationMs = 0L;
        AmbientIsoDataSource.resetDuration();
        videoWidth = 0;
        videoHeight = 0;
        hasVideo = false;
        frameCount = 0L;
        smoothScale = 1f;
        smoothVideoOnly = false;
        lastRenderedPtsUs = -1L;
        mvcLogLastMs = 0L;
        mvcLastDecoded = 0L;
        mvcLastShown = 0L;
        mvcLastSkipped = 0L;
        mvcLastCalls = 0L;
        mvcClockUs = 0L;
        mvcClockLastNs = 0L;
        mvcRawLastUs = -1L;
        mvcClockInit = false;
        resetColorState();
    }

    private static final Runnable TICK = new Runnable() {
        @Override
        public void run() {
            ExoPlayer current = player;

            if (current != null) {
                try {
                    long position = current.getCurrentPosition();
                    long duration = current.getDuration();

                    positionMs = position < 0L ? 0L : position;
                    long knownDuration = duration;
                    if (knownDuration <= 0L)
                        knownDuration = fallbackDurationMs();
                    durationMs = knownDuration < 0L ? 0L : knownDuration;
                    playing = current.isPlaying();
                    ended = current.getPlaybackState() == Player.STATE_ENDED;

                    if (mvcActive) {
                        // Clock comes from mvcTick() (every Unity frame): TICK
                        // runs at 10 Hz and must not overwrite the smoothed MVC
                        // clock with ExoPlayer's ~100 ms stepped position.
                        if (AmbientMvcPlayer.isPrepared()) {
                            int w = AmbientMvcPlayer.displayWidth();
                            int h = AmbientMvcPlayer.displayHeight();
                            if (w > 0 && h > 0) {
                                videoWidth = w;
                                videoHeight = h;
                                hasVideo = true;
                            }
                            if (exoReady)
                                prepared = true;
                        }
                        String mvcError = AmbientMvcPlayer.error();
                        if (mvcError != null && !mvcError.isEmpty()
                                && (lastError == null || lastError.isEmpty())) {
                            lastError = "MVC: " + mvcError;
                        }

                        long mvcNow = SystemClock.elapsedRealtime();
                        long dec = AmbientMvcPlayer.frameCount();
                        long shown = AmbientMvcPlayer.shownCount();
                        long skipped = AmbientMvcPlayer.blitSkipped();
                        long calls = AmbientMvcPlayer.blitCalls();
                        if (mvcLogLastMs == 0L) {
                            mvcLogLastMs = mvcNow;
                            mvcLastDecoded = dec;
                            mvcLastShown = shown;
                            mvcLastSkipped = skipped;
                            mvcLastCalls = calls;
                        } else if (mvcNow - mvcLogLastMs >= 1000L) {
                            Log.i("KuruPlayer", "MVC pace decoded=" + (dec - mvcLastDecoded)
                                    + "/s shown=" + (shown - mvcLastShown)
                                    + "/s blit=" + (calls - mvcLastCalls)
                                    + "/s skip=" + (skipped - mvcLastSkipped)
                                    + " queue=" + AmbientMvcPlayer.queuedFrames()
                                    + " pos=" + positionMs + "ms"
                                    + " err=" + AmbientMvcPlayer.errorCount());
                            mvcLogLastMs = mvcNow;
                            mvcLastDecoded = dec;
                            mvcLastShown = shown;
                            mvcLastSkipped = skipped;
                            mvcLastCalls = calls;
                        }
                    } else if (layerActive) {
                        // Software HEVC layer engine owns the picture; the
                        // smoothed clock (mvcClockStep) keeps it in sync.
                        if (AmbientHevcLayerPlayer.isPrepared()) {
                            int w = AmbientHevcLayerPlayer.displayWidth();
                            int h = AmbientHevcLayerPlayer.displayHeight();
                            if (w > 0 && h > 0) {
                                videoWidth = w;
                                videoHeight = h;
                                hasVideo = true;
                            }
                            if (exoReady)
                                prepared = true;
                        }
                        String layerError = AmbientHevcLayerPlayer.error();
                        if (layerError != null && !layerError.isEmpty()
                                && (lastError == null || lastError.isEmpty())) {
                            lastError = "HEVC layer: " + layerError;
                        }

                        long layerNow = SystemClock.elapsedRealtime();
                        long dec = AmbientHevcLayerPlayer.frameCount();
                        long shown = AmbientHevcLayerPlayer.shownCount();
                        long skipped = AmbientHevcLayerPlayer.blitSkipped();
                        long calls = AmbientHevcLayerPlayer.blitCalls();
                        if (layerLogLastMs == 0L) {
                            layerLogLastMs = layerNow;
                            layerLastDecoded = dec;
                            layerLastShown = shown;
                            layerLastSkipped = skipped;
                            layerLastCalls = calls;
                        } else if (layerNow - layerLogLastMs >= 1000L) {
                            Log.i("KuruPlayer", "layer pace decoded=" + (dec - layerLastDecoded)
                                    + "/s shown=" + (shown - layerLastShown)
                                    + "/s blit=" + (calls - layerLastCalls)
                                    + "/s skip=" + (skipped - layerLastSkipped)
                                    + " queue=" + AmbientHevcLayerPlayer.queuedFrames()
                                    + " mode=" + AmbientHevcLayerPlayer.mode()
                                    + " pos=" + positionMs + "ms"
                                    + " err=" + AmbientHevcLayerPlayer.errorCount());
                            layerLogLastMs = layerNow;
                            layerLastDecoded = dec;
                            layerLastShown = shown;
                            layerLastSkipped = skipped;
                            layerLastCalls = calls;
                        }
                    } else {
                        if (current.getPlaybackState() == Player.STATE_READY)
                            prepared = true;

                        androidx.media3.common.VideoSize size = current.getVideoSize();

                        if (size != null && size.width > 0 && size.height > 0) {
                            videoWidth = size.width;
                            videoHeight = size.height;
                            hasVideo = true;
                        }
                    }

                    if (smoothVideoOnly && current.isPlaying() && lastRenderedPtsUs > 0L) {
                        long positionUs = (position < 0L ? 0L : position) * 1000L;
                        long lagUs = positionUs - lastRenderedPtsUs;
                        float next = smoothScale;
                        if (lagUs > 150_000L) {
                            float excessMs = (lagUs - 150_000L) / 1000f;
                            next = Math.max(0.5f,
                                    smoothScale - Math.min(0.05f, 0.01f + excessMs * 0.0002f));
                        } else if (lagUs < 50_000L && smoothScale < 1f) {
                            next = Math.min(1f, smoothScale + 0.015f);
                        }
                        if (Math.abs(next - smoothScale) > 0.004f) {
                            smoothScale = next;
                            applyPlaybackParameters();
                        }
                    }

                    applyAudioSelection(current);
                } catch (Throwable t) {
                    lastError = "tick: " + t;
                }
            }

            if (ticker)
                MAIN.postDelayed(this, 100);
        }
    };

    private static void startTicker() {
        if (ticker)
            return;

        ticker = true;
        MAIN.post(TICK);
    }

    private static void applyAudioSelection(ExoPlayer current) {
        if (pendingAudio < 0 || pendingAudio == appliedAudio)
            return;

        int seen = 0;

        for (Tracks.Group group : current.getCurrentTracks().getGroups()) {
            if (group.getType() != C.TRACK_TYPE_AUDIO)
                continue;

            if (seen == pendingAudio) {
                TrackGroup mediaGroup = group.getMediaTrackGroup();
                appliedAudio = pendingAudio;
                TrackSelectionParameters parameters = current.getTrackSelectionParameters()
                        .buildUpon()
                        .setOverrideForType(new TrackSelectionOverride(mediaGroup, 0))
                        .build();
                current.setTrackSelectionParameters(parameters);
                return;
            }

            seen++;
        }
    }

    private static boolean containsVideo(Tracks tracks) {
        for (Tracks.Group group : tracks.getGroups())
            if (group.getType() == C.TRACK_TYPE_VIDEO)
                return true;

        return false;
    }

    private static float clamp(float value) {
        return value < 0f ? 0f : (value > 1f ? 1f : value);
    }

    private static int colorKey(MediaFormat format, String key, int fallback) {
        try {
            if (format != null && format.containsKey(key))
                return format.getInteger(key);
        } catch (Throwable ignored) {
        }

        return fallback;
    }

    private static float clampSpeed(float value) {
        if (value < 0.25f) return 0.25f;
        if (value > 4f) return 4f;
        return value;
    }

    /**
     * Byte-budgeted, time-hysteresis load control: 96 MB sample budget keeps
     * a 400 Mbit/s stream at ~1.9 s buffered inside the 256 MB Java heap,
     * while normal streams still buffer up to 30 s. The stock 131 MB cap
     * stalled 400 Mbit/s files; a 256 MB time-priority target OOMed.
     */
    private static LoadControl createLoadControl(boolean mvc) {
        if (mvc) {
            // MVC video runs in altc264; ExoPlayer only buffers the audio
            // track and scans the base-view TS to reach it. A deep 30 s
            // queue on a 400 Mbit/s ISO makes the loader download tens of
            // megabytes per refill over the loopback proxy, starving the
            // MVC demuxer; 3-8 s keeps audio alive without that burst.
            return new AmbientAdaptiveLoadControl(3_000_000L, 8_000_000L);
        }
        return new AmbientAdaptiveLoadControl();
    }

    /**
     * Adds the recovered fragmented-MP4 seek index in front of the standard
     * extractor set. The wrapper only claims a file when it can build a
     * usable index, so all other containers keep their normal path.
     */
    private static ExtractorsFactory createExtractorsFactory(final String path) {
        return new ExtractorsFactory() {
            @Override
            public Extractor[] createExtractors() {
                return prepend(new DefaultExtractorsFactory().createExtractors());
            }

            @Override
            public Extractor[] createExtractors(Uri uri, Map<String, List<String>> responseHeaders) {
                return prepend(new DefaultExtractorsFactory().createExtractors(uri, responseHeaders));
            }

            private Extractor[] prepend(Extractor[] defaults) {
                Extractor[] extractors = new Extractor[defaults.length + 3];
                extractors[0] = new AmbientSeekableFragmentedMp4Extractor(path);
                extractors[1] = new AmbientMatroskaExtractor();
                // Blu-ray TS audio types (TrueHD/AC3 core, E-AC-3 0x84, DTS-HD)
                // plus Media3's standard TS handling.
                extractors[2] = new androidx.media3.extractor.ts.TsExtractor(
                        0, new androidx.media3.common.util.TimestampAdjuster(0L),
                        new AmbientTsMedia.PayloadReaderFactory());
                System.arraycopy(defaults, 0, extractors, 3, defaults.length);
                return extractors;
            }
        };
    }

    private static boolean tracksContainAv1(Tracks tracks) {
        if (tracks == null)
            return false;
        try {
            for (Tracks.Group group : tracks.getGroups()) {
                if (group.getType() != C.TRACK_TYPE_VIDEO)
                    continue;
                for (int i = 0; i < group.length; i++) {
                    try {
                        androidx.media3.common.Format format = group.getTrackFormat(i);
                        if (format != null && format.sampleMimeType != null
                                && format.sampleMimeType.startsWith("video/av01"))
                            return true;
                    } catch (Throwable ignore) {
                    }
                }
            }
        } catch (Throwable ignore) {
        }
        return false;
    }

    private static Context context() {
        try {
            Class<?> unityPlayer = Class.forName("com.unity3d.player.UnityPlayer");
            Object activity = unityPlayer.getField("currentActivity").get(null);
            if (activity instanceof Context)
                return (Context) activity;
        } catch (Throwable ignored) {
        }

        return null;
    }
}
