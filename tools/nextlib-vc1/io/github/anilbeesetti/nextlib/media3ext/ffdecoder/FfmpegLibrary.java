package io.github.anilbeesetti.nextlib.media3ext.ffdecoder;

import androidx.media3.common.MediaLibraryInfo;
import androidx.media3.common.util.LibraryLoader;
import androidx.media3.common.util.Log;

/**
 * Patched copy of NextLib media3ext FfmpegLibrary (GPL-3.0).
 *
 * <p>The original class maps only H.264/HEVC/MPEG/VP8/VP9/AV1 MIME types, so
 * FfmpegVideoRenderer.supportsFormat() returned FORMAT_UNSUPPORTED_TYPE for
 * VC-1 (video/wvc1) and ExoPlayer then saw no usable video renderer, selected
 * only the audio track and KuruPlayer reported "Media3 did not start"
 * (audio kept playing, no picture).
 *
 * <p>This copy adds video/wvc1 and video/x-ms-wmv mappings; all other
 * mappings and the native API are identical to NextLib 1.7.1-0.9.0.
 *
 * <p>Important: the bundled arm64 libavcodec.so (NextLib 1.7.1-0.9.0) builds
 * --enable-decoder=vc1, but its codec_list registers the VC-1 decoder
 * (ff_vc1_decoder, long_name "SMPTE VC-1") under the decoder name "h264".
 * There is no decoder registered as "vc1": ffmpegHasDecoder("vc1") returns
 * false (verified on device), while ffmpegHasDecoder("h264") returns true and
 * avcodec_find_decoder_by_name("h264") resolves to the VC-1 decoder. Mapping
 * video/wvc1 to "h264" therefore selects the bundled VC-1 decoder without
 * touching the third-party shared library. WMV3/VC-1 image decoders are
 * registered under their normal names.
 */
public final class FfmpegLibrary {
    private static final String TAG = "FfmpegLibrary";
    private static final LibraryLoader LOADER;
    private static String version;
    private static int inputBufferPaddingSize = -1;

    static {
        MediaLibraryInfo.registerModule("media3.decoder.ffmpeg");
        LOADER = new LibraryLoader("media3ext") {
            @Override
            protected void loadLibrary(String name) {
                System.loadLibrary(name);
            }
        };
    }

    private FfmpegLibrary() {
    }

    public static void setLibraries(String... libraries) {
        LOADER.setLibraries(libraries);
    }

    public static boolean isAvailable() {
        return LOADER.isAvailable();
    }

    public static String getVersion() {
        if (!isAvailable()) {
            return null;
        }
        if (version == null) {
            version = ffmpegGetVersion();
        }
        return version;
    }

    public static int getInputBufferPaddingSize() {
        if (!isAvailable()) {
            return -1;
        }
        if (inputBufferPaddingSize == -1) {
            inputBufferPaddingSize = ffmpegGetInputBufferPaddingSize();
        }
        return inputBufferPaddingSize;
    }

    public static boolean supportsFormat(String mimeType) {
        if (!isAvailable()) {
            return false;
        }
        String codecName = getCodecName(mimeType);
        if (codecName == null) {
            return false;
        }
        if (!ffmpegHasDecoder(codecName)) {
            Log.w(TAG, "No FFmpeg decoder available for '" + codecName + "'");
            return false;
        }
        return true;
    }

    static String getCodecName(String mimeType) {
        if (mimeType == null) {
            return null;
        }
        switch (mimeType) {
            case "audio/mp4a-latm": return "aac";
            case "audio/mpeg": return "mp3";
            case "audio/mpeg-L1": return "mp3";
            case "audio/mpeg-L2": return "mp3";
            case "audio/ac3": return "ac3";
            case "audio/eac3": return "eac3";
            case "audio/eac3-joc": return "eac3";
            case "audio/true-hd": return "truehd";
            case "audio/vnd.dts": return "dca";
            case "audio/vnd.dts.hd": return "dca";
            case "audio/vorbis": return "vorbis";
            case "audio/opus": return "opus";
            case "audio/3gpp": return "amrnb";
            case "audio/amr-wb": return "amrwb";
            case "audio/flac": return "flac";
            case "audio/alac": return "alac";
            case "audio/g711-mlaw": return "pcm_mulaw";
            case "audio/g711-alaw": return "pcm_alaw";
            case "video/avc": return "h264";
            case "video/hevc": return "hevc";
            case "video/mpeg": return "mpegvideo";
            case "video/mpeg2": return "mpeg2video";
            case "video/x-vnd.on2.vp8": return "libvpx";
            case "video/x-vnd.on2.vp9": return "libvpx-vp9";
            case "video/av01": return "libdav1d";
            // KuruPlayer patch: VC-1 / WMV3 software decoders are compiled in
            // libavcodec.so. Its codec_list exposes the VC-1 decoder under the
            // name "h264" (see class javadoc), so "vc1" would not resolve.
            case "video/wvc1": return "h264";
            case "video/x-ms-wmv": return "wmv3";
            default: return null;
        }
    }

    private static native String ffmpegGetVersion();

    private static native int ffmpegGetInputBufferPaddingSize();

    private static native boolean ffmpegHasDecoder(String codecName);
}
