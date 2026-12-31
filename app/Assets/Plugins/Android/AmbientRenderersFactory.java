import android.content.Context;
import android.media.MediaFormat;
import android.os.Handler;
import android.util.Log;

import androidx.media3.common.Format;
import androidx.media3.common.MimeTypes;
import androidx.media3.common.audio.AudioProcessor;
import androidx.media3.exoplayer.DefaultRenderersFactory;
import androidx.media3.exoplayer.Renderer;
import androidx.media3.exoplayer.audio.AudioSink;
import androidx.media3.exoplayer.audio.DefaultAudioSink;
import androidx.media3.exoplayer.mediacodec.MediaCodecInfo;
import androidx.media3.exoplayer.mediacodec.MediaCodecSelector;
import androidx.media3.exoplayer.mediacodec.MediaCodecUtil;
import androidx.media3.exoplayer.video.MediaCodecVideoRenderer;
import androidx.media3.exoplayer.video.VideoRendererEventListener;
import io.github.anilbeesetti.nextlib.media3ext.ffdecoder.FfmpegVideoRenderer;

import java.util.ArrayList;
import java.util.Collections;
import java.util.List;

/**
 * Renderers factory that puts the AmbientAudioProcessor into the Media3 audio
 * sink. The FFmpeg renderer (used for AC-3 / E-AC-3) still writes PCM through
 * this sink, so the EQ, reverb and limiter run for the sidecar audio too.
 *
 * <p>Video uses a subclass of {@link MediaCodecVideoRenderer}: Dolby Vision
 * streams larger than 4096 pixels cannot be started by the Quest 3 Dolby
 * decoder (c2.dolby.decoder.hevc). Their base layer is plain HEVC, so for
 * those formats the decoder query is redirected to the regular HEVC decoder
 * (c2.qti.hevc.decoder) which handles up to 7680x4320. Up to 4K Dolby Vision
 * keeps the dedicated Dolby decoder.
 */
final class AmbientRenderersFactory extends DefaultRenderersFactory {
    private static final String TAG = "KuruPlayer";
    private static final int DOLBY_VISION_HEVC_MAX_DIMENSION = 4096;
    private static final String HEVC_MIME = "video/hevc";
    private volatile DolbyVisionAwareVideoRenderer videoRenderer;
    private boolean forceSoftwareAv1;

    AmbientRenderersFactory(Context context) {
        super(context);
    }

    /**
     * Forces AV1 onto the NextLib FFmpeg/dav1d software renderer: the
     * MediaCodec selector stops offering hardware AV1 decoders so ExoPlayer
     * picks FfmpegVideoRenderer, whose patched libavcodec contains libdav1d.
     */
    void setForceSoftwareAv1(boolean force) {
        forceSoftwareAv1 = force;
    }

    /**
     * Video-only streams (no selected audio track) can let the video decoder
     * pace playback instead of dropping/skipping frames to chase the
     * standalone wall clock. Used for 400 Mbit/s HEVC where the Quest 3
     * decoder is slower than 30 fps in high-bitrate segments.
     */
    void setVideoFrameDropsAllowed(boolean allow) {
        DolbyVisionAwareVideoRenderer renderer = videoRenderer;
        if (renderer != null)
            renderer.setFrameDropsAllowed(allow);
    }

    @Override
    protected AudioSink buildAudioSink(Context context, boolean enableFloatOutput,
                                       boolean enableAudioTrackPlaybackParams) {
        return new DefaultAudioSink.Builder(context)
                .setAudioProcessors(new AudioProcessor[]{new AmbientAudioProcessor()})
                .setEnableFloatOutput(enableFloatOutput)
                .setEnableAudioTrackPlaybackParams(enableAudioTrackPlaybackParams)
                .build();
    }

    @Override
    protected void buildVideoRenderers(Context context, int extensionRendererMode,
                                       MediaCodecSelector mediaCodecSelector,
                                       boolean enableDecoderFallback, Handler eventHandler,
                                       VideoRendererEventListener eventListener,
                                       long allowedVideoJoiningTimeMs,
                                       ArrayList<Renderer> out) {
        int first = out.size();
        final MediaCodecSelector baseSelector = mediaCodecSelector;
        MediaCodecSelector selector = mediaCodecSelector;
        if (forceSoftwareAv1) {
            selector = new MediaCodecSelector() {
                @Override
                public List<MediaCodecInfo> getDecoderInfos(String mimeType,
                                                            boolean requiresSecureDecoder,
                                                            boolean requiresTunnelingDecoder)
                        throws MediaCodecUtil.DecoderQueryException {
                    if (mimeType != null && mimeType.startsWith("video/av01"))
                        return Collections.emptyList();
                    return baseSelector.getDecoderInfos(mimeType, requiresSecureDecoder,
                            requiresTunnelingDecoder);
                }
            };
        }
        super.buildVideoRenderers(context, extensionRendererMode, selector,
                enableDecoderFallback, eventHandler, eventListener,
                allowedVideoJoiningTimeMs, out);

        // Replace the primary MediaCodecVideoRenderer added by the base class
        // with our Dolby Vision aware subclass, keeping any extension video
        // renderers the base class appended. With EXTENSION_RENDERER_MODE_PREFER
        // the base class inserts VP9/AV1 extension renderers in front of the
        // MediaCodec renderer, so its index is not necessarily `first`.
        int mediaCodecIndex = -1;
        for (int i = first; i < out.size(); i++) {
            Renderer renderer = out.get(i);
            if (renderer.getClass() == MediaCodecVideoRenderer.class) {
                mediaCodecIndex = i;
                break;
            }
        }
        if (mediaCodecIndex < 0) {
            for (int i = first; i < out.size(); i++) {
                if (out.get(i) instanceof MediaCodecVideoRenderer) {
                    mediaCodecIndex = i;
                    break;
                }
            }
        }
        if (mediaCodecIndex >= 0) {
            MediaCodecVideoRenderer.Builder builder = new MediaCodecVideoRenderer.Builder(context)
                    .setCodecAdapterFactory(getCodecAdapterFactory())
                    .setMediaCodecSelector(selector)
                    .setAllowedJoiningTimeMs(allowedVideoJoiningTimeMs)
                    .setEnableDecoderFallback(enableDecoderFallback)
                    .setEventHandler(eventHandler)
                    .setEventListener(eventListener)
                    .setMaxDroppedFramesToNotify(MAX_DROPPED_VIDEO_FRAME_COUNT_TO_NOTIFY);
            DolbyVisionAwareVideoRenderer renderer = new DolbyVisionAwareVideoRenderer(builder);
            videoRenderer = renderer;
            out.set(mediaCodecIndex, renderer);
        }

        // Software video fallback for VC-1/VC-1-based WMV (no MediaCodec
        // decoder on Quest) and for AV1 when the hardware decoder fails or
        // kuru_av1_software forces it. libavcodec now carries libdav1d, so
        // FfmpegVideoRenderer claims video/av01 as well; H.264/HEVC/VP9 keep
        // using the hardware MediaCodec renderer.
        try {
            out.add(new FfmpegVideoRenderer(allowedVideoJoiningTimeMs, eventHandler,
                    eventListener, 100));
        } catch (Throwable t) {
            Log.w(TAG, "NextLib FfmpegVideoRenderer unavailable: " + t);
        }
    }

    private static boolean isLargeDolbyVision(Format format) {
        return format != null
                && MimeTypes.VIDEO_DOLBY_VISION.equals(format.sampleMimeType)
                && (format.width > DOLBY_VISION_HEVC_MAX_DIMENSION
                || format.height > DOLBY_VISION_HEVC_MAX_DIMENSION);
    }

    private static String describe(List<MediaCodecInfo> infos) {
        StringBuilder sb = new StringBuilder("[");
        for (int i = 0; i < infos.size(); i++) {
            if (i > 0) sb.append(", ");
            MediaCodecInfo info = infos.get(i);
            sb.append(info.name).append('/').append(info.codecMimeType);
        }
        return sb.append(']').toString();
    }

    private static final class DolbyVisionAwareVideoRenderer extends MediaCodecVideoRenderer {
        private volatile boolean allowFrameDrops = true;

        DolbyVisionAwareVideoRenderer(Builder builder) {
            super(builder);
        }

        void setFrameDropsAllowed(boolean allow) {
            allowFrameDrops = allow;
        }

        @Override
        protected boolean shouldDropOutputBuffer(long earlyUs, long elapsedRealtimeUs,
                                                 boolean formatChanged) {
            return allowFrameDrops
                    && super.shouldDropOutputBuffer(earlyUs, elapsedRealtimeUs, formatChanged);
        }

        @Override
        protected boolean shouldDropBuffersToKeyframe(long earlyUs, long elapsedRealtimeUs,
                                                      boolean formatChanged) {
            return allowFrameDrops
                    && super.shouldDropBuffersToKeyframe(earlyUs, elapsedRealtimeUs, formatChanged);
        }

        @Override
        protected List<MediaCodecInfo> getDecoderInfos(MediaCodecSelector mediaCodecSelector,
                                                       Format format, boolean requiresSecureDecoder)
                throws MediaCodecUtil.DecoderQueryException {
            if (isLargeDolbyVision(format)) {
                Log.i(TAG, "DV >4K " + format.width + "x" + format.height + " " + format.codecs
                        + ": querying HEVC decoders");
                Format hevcFormat = format.buildUpon()
                        .setSampleMimeType(HEVC_MIME)
                        .build();
                List<MediaCodecInfo> hevcInfos = MediaCodecUtil.getDecoderInfosSoftMatch(
                        mediaCodecSelector, hevcFormat, requiresSecureDecoder, false);
                List<MediaCodecInfo> usable = filterNonDolby(hevcInfos);
                if (!requiresSecureDecoder) {
                    List<MediaCodecInfo> nonSecure = new ArrayList<MediaCodecInfo>();
                    for (MediaCodecInfo info : usable) {
                        if (!info.secure)
                            nonSecure.add(info);
                    }
                    if (!nonSecure.isEmpty())
                        usable = nonSecure;
                }
                List<MediaCodecInfo> preferred = new ArrayList<MediaCodecInfo>();
                for (MediaCodecInfo info : usable) {
                    if (info.name == null || !info.name.contains("low_latency"))
                        preferred.add(info);
                }
                if (!preferred.isEmpty())
                    usable = preferred;
                if (!usable.isEmpty()) {
                    Log.i(TAG, "DV >4K " + format.width + "x" + format.height
                            + " routed to HEVC decoders " + describe(usable)
                            + " (dolby decoder list skipped)");
                    return usable;
                }
                Log.w(TAG, "DV >4K " + format.width + "x" + format.height
                        + " has no non-Dolby HEVC decoder, falling back to Dolby decoder query");
            }
            return super.getDecoderInfos(mediaCodecSelector, format, requiresSecureDecoder);
        }

        private static List<MediaCodecInfo> filterNonDolby(List<MediaCodecInfo> infos) {
            List<MediaCodecInfo> filtered = new ArrayList<MediaCodecInfo>();
            for (MediaCodecInfo info : infos) {
                if (info.name != null && info.name.toLowerCase().contains("dolby"))
                    continue;
                filtered.add(info);
            }
            return filtered;
        }

        @Override
        protected MediaFormat getMediaFormat(Format format, String codecMimeType,
                                             CodecMaxValues codecMaxValues, float frameRate,
                                             boolean needsReconfiguration,
                                             int tunnelingAudioSessionId) {
            MediaFormat mediaFormat = super.getMediaFormat(format, codecMimeType, codecMaxValues,
                    frameRate, needsReconfiguration, tunnelingAudioSessionId);
            if (isLargeDolbyVision(format) && HEVC_MIME.equals(codecMimeType)) {
                // The container describes a Dolby Vision codec string, so the
                // base class may put a Dolby profile id into MediaFormat.
                // c2.qti.hevc.decoder expects HEVC config (from hvcC/bitstream).
                boolean removed = false;
                try {
                    if (mediaFormat.containsKey("profile")) {
                        mediaFormat.removeKey("profile");
                        removed = true;
                    }
                    if (mediaFormat.containsKey("level"))
                        mediaFormat.removeKey("level");
                } catch (Throwable ignored) {
                }
                Log.i(TAG, "DV >4K MediaFormat " + codecMimeType + " removedProfile=" + removed
                        + " profile=" + (mediaFormat.containsKey("profile") ? "yes" : "no"));
            }
            return mediaFormat;
        }
    }
}
