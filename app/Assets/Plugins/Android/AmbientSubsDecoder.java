import android.content.Context;
import android.net.Uri;
import android.os.Handler;
import android.os.HandlerThread;
import android.os.Process;

import androidx.media3.common.AudioAttributes;
import androidx.media3.common.AuxEffectInfo;
import androidx.media3.common.C;
import androidx.media3.common.Format;
import androidx.media3.common.MediaItem;
import androidx.media3.common.MimeTypes;
import androidx.media3.common.PlaybackException;
import androidx.media3.common.PlaybackParameters;
import androidx.media3.common.Player;
import androidx.media3.common.TrackSelectionOverride;
import androidx.media3.common.TrackSelectionParameters;
import androidx.media3.common.Tracks;
import androidx.media3.datasource.DefaultDataSource;
import androidx.media3.exoplayer.DefaultRenderersFactory;
import androidx.media3.exoplayer.ExoPlayer;
import androidx.media3.exoplayer.Renderer;
import androidx.media3.exoplayer.audio.AudioSink;
import androidx.media3.exoplayer.mediacodec.MediaCodecSelector;
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory;
import androidx.media3.exoplayer.trackselection.DefaultTrackSelector;
import androidx.media3.exoplayer.video.VideoRendererEventListener;

import java.io.File;
import java.io.IOException;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.FloatBuffer;
import java.nio.ShortBuffer;
import java.util.ArrayList;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;

/**
 * Offline audio decoder for automatic subtitles through the same Media3 +
 * FFmpeg pipeline the player uses for AC-3 / E-AC-3 / DTS / TrueHD.
 *
 * <p>A dedicated ExoPlayer runs on its own background looper with a capture
 * AudioSink instead of an AudioTrack: the sink consumes decoded PCM as fast
 * as the decoder produces it (no real-time pacing, no audio focus, no sound),
 * downmixes it to mono and resamples it to 16 kHz for TinyASR. Video and text
 * tracks are disabled; the audio track is selected by ordinal, so the same
 * track the viewer chose is transcribed.
 */
final class AmbientSubsDecoder {
    private static final int TARGET_RATE = 16000;

    private AmbientSubsDecoder() {
    }

    interface Callback {
        void onPcm(float[] mono16k, int count) throws Exception;

        boolean isCancelled();

        void onProgress(long positionUs, long durationUs);
    }

    private static final class Session {
        final Context context;
        final String source;
        final int audioOrdinal;
        final Callback listener;
        final CountDownLatch done = new CountDownLatch(1);

        volatile ExoPlayer player;
        volatile Throwable error;
        volatile Throwable sinkError;
        volatile boolean cancelled;
        boolean finished;
        long durationUs = C.TIME_UNSET;
        boolean audioReady;

        Session(Context context, String source, int audioOrdinal, Callback listener) {
            this.context = context;
            this.source = source;
            this.audioOrdinal = audioOrdinal;
            this.listener = listener;
        }

        void finish(Throwable failure) {
            synchronized (this) {
                if (failure != null && error == null)
                    error = failure;
                if (finished)
                    return;
                finished = true;
            }
            done.countDown();
        }
    }

    static void decode(Context context, String source, int audioOrdinal, Callback listener)
            throws Exception {
        final Session session = new Session(context.getApplicationContext(), source, audioOrdinal, listener);
        final HandlerThread thread = new HandlerThread("AmbientSubsAudio", Process.THREAD_PRIORITY_BACKGROUND);
        thread.start();
        final Handler handler = new Handler(thread.getLooper());

        handler.post(new Runnable() {
            @Override
            public void run() {
                start(session, handler);
            }
        });

        boolean stopPosted = false;
        while (true) {
            try {
                if (session.done.await(100L, TimeUnit.MILLISECONDS))
                    break;
            } catch (InterruptedException ie) {
                // Caller thread interrupted: treat as cancellation.
                session.cancelled = true;
                break;
            }

            if (!stopPosted && (listener.isCancelled() || session.sinkError != null)) {
                stopPosted = true;
                session.cancelled = true;
                final Throwable sinkFailure = session.sinkError;
                handler.post(new Runnable() {
                    @Override
                    public void run() {
                        ExoPlayer p = session.player;
                        if (p != null) {
                            try {
                                p.stop();
                            } catch (Throwable ignored) {
                            }
                        }
                        session.finish(sinkFailure);
                    }
                });
            }
        }

        final CountDownLatch released = new CountDownLatch(1);
        handler.post(new Runnable() {
            @Override
            public void run() {
                ExoPlayer p = session.player;
                session.player = null;
                if (p != null) {
                    try {
                        p.release();
                    } catch (Throwable ignored) {
                    }
                }
                released.countDown();
            }
        });
        try {
            released.await(4L, TimeUnit.SECONDS);
        } catch (InterruptedException ignored) {
            Thread.currentThread().interrupt();
        }
        thread.quitSafely();

        Throwable failure = session.sinkError != null ? session.sinkError : session.error;
        if (failure instanceof AmbientAutoSubs.CancelledException)
            throw (AmbientAutoSubs.CancelledException) failure;
        if (listener.isCancelled() || session.cancelled)
            throw new AmbientAutoSubs.CancelledException();
        if (failure != null) {
            if (failure instanceof Exception)
                throw (Exception) failure;
            throw new IOException(failure.toString());
        }
    }

    private static void start(final Session session, final Handler handler) {
        try {
            CaptureSink sink = new CaptureSink(session);
            CaptureRenderersFactory renderers = new CaptureRenderersFactory(session.context, sink);
            renderers.setExtensionRendererMode(DefaultRenderersFactory.EXTENSION_RENDERER_MODE_PREFER);

            DefaultTrackSelector selector = new DefaultTrackSelector(session.context);
            DefaultMediaSourceFactory sources = new DefaultMediaSourceFactory(
                    session.context, AmbientMediaBridge.audioExtractorsFactory(session.source))
                    .setDataSourceFactory(new AmbientIsoDataSource.Factory(
                            new DefaultDataSource.Factory(session.context)));

            final ExoPlayer player = new ExoPlayer.Builder(session.context, renderers)
                    .setMediaSourceFactory(sources)
                    .setTrackSelector(selector)
                    .build();
            session.player = player;

            player.addListener(new Player.Listener() {
                @Override
                public void onTracksChanged(Tracks tracks) {
                    if (session.audioReady || tracks == null || tracks.getGroups().isEmpty())
                        return;
                    int seen = 0;
                    TrackSelectionParameters.Builder builder = player.getTrackSelectionParameters()
                            .buildUpon()
                            .setTrackTypeDisabled(C.TRACK_TYPE_AUDIO, false);
                    if (session.audioOrdinal >= 0) {
                        for (Tracks.Group group : tracks.getGroups()) {
                            if (group.getType() != C.TRACK_TYPE_AUDIO)
                                continue;
                            if (seen == session.audioOrdinal) {
                                builder.setOverrideForType(new TrackSelectionOverride(
                                        group.getMediaTrackGroup(), 0));
                                session.audioReady = true;
                                break;
                            }
                            seen++;
                        }
                        // If the requested ordinal is not present yet, keep
                        // audio disabled and wait for the next tracks event.
                        if (!session.audioReady)
                            return;
                    } else {
                        session.audioReady = true;
                    }
                    player.setTrackSelectionParameters(builder.build());
                }

                @Override
                public void onPlaybackStateChanged(int state) {
                    if (state == Player.STATE_ENDED)
                        session.finish(null);
                }

                @Override
                public void onPlayerError(PlaybackException error) {
                    session.finish(new IOException(error == null ? "playback error" : error.getMessage()));
                }
            });

            // Never take audio focus or make noise: the sink discards audio.
            player.setAudioAttributes(AudioAttributes.DEFAULT, false);
            player.setTrackSelectionParameters(player.getTrackSelectionParameters().buildUpon()
                    .setTrackTypeDisabled(C.TRACK_TYPE_VIDEO, true)
                    .setTrackTypeDisabled(C.TRACK_TYPE_TEXT, true)
                    .setTrackTypeDisabled(C.TRACK_TYPE_AUDIO, true)
                    .build());

            Uri uri = session.source.contains("://")
                    ? Uri.parse(session.source)
                    : Uri.fromFile(new File(session.source));
            player.setMediaItem(MediaItem.fromUri(uri));
            player.prepare();
            player.setPlayWhenReady(true);
        } catch (Throwable t) {
            session.finish(t);
        }
    }

    /**
     * Audio-only renderers factory whose sink captures PCM instead of opening
     * an AudioTrack. Extension renderers (FFmpeg audio decoder from
     * media3-ffmpeg-decoder) are loaded by DefaultRenderersFactory as usual.
     */
    private static final class CaptureRenderersFactory extends DefaultRenderersFactory {
        private final AudioSink sink;

        CaptureRenderersFactory(Context context, AudioSink sink) {
            super(context);
            this.sink = sink;
        }

        @Override
        protected AudioSink buildAudioSink(Context context, boolean enableFloatOutput,
                                           boolean enableAudioTrackPlaybackParams) {
            return sink;
        }

        @Override
        protected void buildVideoRenderers(Context context, int extensionRendererMode,
                                           MediaCodecSelector mediaCodecSelector,
                                           boolean enableDecoderFallback, Handler eventHandler,
                                           VideoRendererEventListener eventListener,
                                           long allowedVideoJoiningTimeMs,
                                           ArrayList<Renderer> out) {
            // Audio-only offline decode: no video renderers at all.
        }
    }

    /**
     * Capturing AudioSink: accepts PCM immediately (no pacing), downmixes to
     * mono and linearly resamples to 16 kHz. Playback position is derived from
     * buffer timestamps purely for progress reporting.
     */
    private static final class CaptureSink implements AudioSink {
        private final Session session;
        private AudioSink.Listener listener;
        private AudioAttributes audioAttributes = AudioAttributes.DEFAULT;
        private PlaybackParameters playbackParameters = PlaybackParameters.DEFAULT;

        private int sampleRate = 48000;
        private int channels = 2;
        private int encoding = C.ENCODING_PCM_16BIT;
        private Resampler resampler = new Resampler(48000);
        private float[] mono = new float[8192];
        private float[] out = new float[8192];
        private long positionUs = CURRENT_POSITION_NOT_SET;
        private long lastProgressUs = -1L;
        private boolean ended;
        private boolean skipSilence;

        CaptureSink(Session session) {
            this.session = session;
        }

        @Override
        public void setListener(AudioSink.Listener listener) {
            this.listener = listener;
        }

        @Override
        public boolean supportsFormat(Format format) {
            return getFormatSupport(format) != SINK_FORMAT_UNSUPPORTED;
        }

        @Override
        public int getFormatSupport(Format format) {
            if (format == null)
                return SINK_FORMAT_UNSUPPORTED;
            if (format.sampleMimeType != null && !MimeTypes.AUDIO_RAW.equals(format.sampleMimeType))
                return SINK_FORMAT_UNSUPPORTED;
            if (format.sampleRate <= 0 || format.channelCount <= 0 || format.channelCount > 16)
                return SINK_FORMAT_UNSUPPORTED;
            int enc = format.pcmEncoding == 0 ? C.ENCODING_PCM_16BIT : format.pcmEncoding;
            if (enc == C.ENCODING_PCM_16BIT || enc == C.ENCODING_PCM_FLOAT || enc == C.ENCODING_PCM_8BIT)
                return SINK_FORMAT_SUPPORTED_DIRECTLY;
            return SINK_FORMAT_UNSUPPORTED;
        }

        @Override
        public long getCurrentPositionUs(boolean sourceEnded) {
            return positionUs;
        }

        @Override
        public void configure(Format inputFormat, int specifiedBufferSize, int[] outputChannels) {
            sampleRate = inputFormat.sampleRate > 0 ? inputFormat.sampleRate : 48000;
            channels = inputFormat.channelCount > 0 ? inputFormat.channelCount : 2;
            encoding = inputFormat.pcmEncoding == 0 ? C.ENCODING_PCM_16BIT : inputFormat.pcmEncoding;
            resampler = new Resampler(sampleRate);
            positionUs = CURRENT_POSITION_NOT_SET;
            lastProgressUs = -1L;
            ended = false;
        }

        @Override
        public void play() {
        }

        @Override
        public void handleDiscontinuity() {
            resampler = new Resampler(sampleRate);
        }

        @Override
        public boolean handleBuffer(ByteBuffer buffer, long presentationTimeUs, int encodedAccessUnitCount)
                throws InitializationException, WriteException {
            if (buffer == null || !buffer.hasRemaining() || session.sinkError != null)
                return true;

            try {
                ByteBuffer b = buffer.duplicate().order(ByteOrder.LITTLE_ENDIAN);
                int bytesPer = encoding == C.ENCODING_PCM_FLOAT ? 4
                        : (encoding == C.ENCODING_PCM_8BIT ? 1 : 2);
                int frameBytes = bytesPer * channels;
                int frames = frameBytes > 0 ? b.remaining() / frameBytes : 0;
                if (frames > 0) {
                    if (mono.length < frames)
                        mono = new float[frames];
                    if (out.length < frames * 2 + 32)
                        out = new float[frames * 2 + 32];

                    if (encoding == C.ENCODING_PCM_FLOAT) {
                        FloatBuffer fb = b.asFloatBuffer();
                        for (int f = 0; f < frames; f++) {
                            float sum = 0f;
                            int base = f * channels;
                            for (int c = 0; c < channels; c++)
                                sum += fb.get(base + c);
                            mono[f] = sum / channels;
                        }
                    } else if (encoding == C.ENCODING_PCM_8BIT) {
                        for (int f = 0; f < frames; f++) {
                            float sum = 0f;
                            int base = f * channels;
                            for (int c = 0; c < channels; c++)
                                sum += ((b.get(base + c) & 0xFF) - 128) / 128f;
                            mono[f] = sum / channels;
                        }
                    } else {
                        ShortBuffer sb = b.asShortBuffer();
                        for (int f = 0; f < frames; f++) {
                            float sum = 0f;
                            int base = f * channels;
                            for (int c = 0; c < channels; c++)
                                sum += sb.get(base + c) / 32768f;
                            mono[f] = sum / channels;
                        }
                    }

                    int produced = resampler.process(mono, frames, out);
                    long baseUs = presentationTimeUs;
                    long durationUs = (long) frames * 1000000L / Math.max(1, sampleRate);
                    positionUs = baseUs + durationUs;
                    if (produced > 0 && listener != null)
                        session.listener.onPcm(out, produced);

                    long duration = session.durationUs;
                    if (duration <= 0 && session.player != null) {
                        try {
                            long ms = session.player.getDuration();
                            if (ms > 0) {
                                duration = ms * 1000L;
                                session.durationUs = duration;
                            }
                        } catch (Throwable ignored) {
                        }
                    }
                    if (positionUs - lastProgressUs >= 500000L || duration > 0 && positionUs >= duration) {
                        lastProgressUs = positionUs;
                        session.listener.onProgress(positionUs, duration);
                    }
                }
                return true;
            } catch (Throwable t) {
                session.sinkError = t;
                return true;
            }
        }

        @Override
        public void playToEndOfStream() {
            ended = true;
        }

        @Override
        public boolean isEnded() {
            return ended;
        }

        @Override
        public boolean hasPendingData() {
            return false;
        }

        @Override
        public void setPlaybackParameters(PlaybackParameters playbackParameters) {
            this.playbackParameters = playbackParameters;
        }

        @Override
        public PlaybackParameters getPlaybackParameters() {
            return playbackParameters;
        }

        @Override
        public void setSkipSilenceEnabled(boolean skipSilenceEnabled) {
            skipSilence = skipSilenceEnabled;
        }

        @Override
        public boolean getSkipSilenceEnabled() {
            return skipSilence;
        }

        @Override
        public void setAudioAttributes(AudioAttributes audioAttributes) {
            this.audioAttributes = audioAttributes;
        }

        @Override
        public AudioAttributes getAudioAttributes() {
            return audioAttributes;
        }

        @Override
        public void setAudioSessionId(int audioSessionId) {
        }

        @Override
        public void setAuxEffectInfo(AuxEffectInfo auxEffectInfo) {
        }

        @Override
        public long getAudioTrackBufferSizeUs() {
            return 0L;
        }

        @Override
        public void enableTunnelingV21() {
        }

        @Override
        public void disableTunneling() {
        }

        @Override
        public void setVolume(float volume) {
        }

        @Override
        public void pause() {
        }

        @Override
        public void flush() {
            resampler = new Resampler(sampleRate);
            ended = false;
            positionUs = CURRENT_POSITION_NOT_SET;
            lastProgressUs = -1L;
        }

        @Override
        public void reset() {
            resampler = new Resampler(sampleRate);
            ended = false;
            positionUs = CURRENT_POSITION_NOT_SET;
            lastProgressUs = -1L;
        }
    }

    /** Streaming linear resampler (same algorithm as the MediaExtractor path). */
    private static final class Resampler {
        final double step;
        double pos;
        float[] tail = new float[0];

        Resampler(int sourceRate) {
            step = Math.max(8000, sourceRate) / (double) TARGET_RATE;
        }

        int process(float[] input, int n, float[] output) {
            float[] buf = new float[tail.length + n];
            System.arraycopy(tail, 0, buf, 0, tail.length);
            System.arraycopy(input, 0, buf, tail.length, n);
            int total = buf.length;
            int outCount = 0;
            while (pos + 1.0 < total && outCount < output.length) {
                int i = (int) pos;
                double frac = pos - i;
                output[outCount++] = (float) (buf[i] * (1.0 - frac) + buf[i + 1] * frac);
                pos += step;
            }
            int keep = Math.min((int) Math.floor(pos), total);
            if (keep < total) {
                float[] nextTail = new float[total - keep];
                System.arraycopy(buf, keep, nextTail, 0, nextTail.length);
                tail = nextTail;
                pos -= keep;
            } else if (total > 0) {
                tail = new float[] { buf[total - 1] };
                pos = 0;
            } else {
                tail = new float[0];
                pos = 0;
            }
            return outCount;
        }
    }
}
