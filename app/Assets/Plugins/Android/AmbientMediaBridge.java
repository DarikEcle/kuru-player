import android.content.Context;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.media.MediaExtractor;
import android.media.MediaFormat;
import android.media.MediaMetadataRetriever;
import android.net.Uri;
import android.os.Handler;
import android.os.Looper;
import android.os.Process;
import android.os.SystemClock;

import androidx.media3.common.AudioAttributes;
import androidx.media3.common.C;
import androidx.media3.common.MediaItem;
import androidx.media3.common.PlaybackException;
import androidx.media3.common.Player;
import androidx.media3.common.TrackGroup;
import androidx.media3.common.TrackSelectionOverride;
import androidx.media3.common.TrackSelectionParameters;
import androidx.media3.common.Tracks;
import androidx.media3.datasource.DefaultDataSource;
import androidx.media3.exoplayer.DefaultRenderersFactory;
import androidx.media3.exoplayer.ExoPlayer;
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory;
import androidx.media3.exoplayer.trackselection.DefaultTrackSelector;
import androidx.media3.extractor.DefaultExtractorsFactory;
import androidx.media3.extractor.Extractor;
import androidx.media3.extractor.ExtractorsFactory;

import java.io.File;
import java.io.FileOutputStream;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * Media plumbing that Unity's VideoPlayer does not expose:
 *
 *  - enumerate the container's audio and subtitle tracks before playback;
 *  - extract embedded text subtitles (SRT / SSA / ASS) as timed cues;
 *  - play AC-3 / E-AC-3 / TrueHD / DTS audio through ExoPlayer with the
 *    FFmpeg extension, because Unity's Android player has no decoder for
 *    those codecs. The video keeps rendering in Unity; this player is muted
 *    video + selected audio only.
 *
 * Every ExoPlayer call is posted to the Android main looper. Unity's main
 * thread has no Looper, and Media3 checks the application thread on each call,
 * so doing it directly would throw. Position/duration are cached by a small
 * ticker and read as volatile fields from C#.
 */
public final class AmbientMediaBridge {
    private static final char FIELD = '\u001f';
    private static final char RECORD = '\u001e';

    private static volatile String lastError = "";
    private static volatile String audioError = "";
    private static volatile boolean ready;
    private static volatile boolean playing;
    private static volatile boolean ended;
    private static volatile long positionMs;
    private static volatile long durationMs;
    private static volatile float speed = 1f;

    private static Handler mainHandler;
    private static ExoPlayer player;
    private static DefaultTrackSelector trackSelector;
    private static int pendingAudioOrdinal = -1;
    private static int appliedAudioOrdinal = -1;
    private static float pendingVolume = 1f;
    private static Runnable ticker;

    private static Handler handler() {
        if (mainHandler == null)
            mainHandler = new Handler(Looper.getMainLooper());
        return mainHandler;
    }

    private static Context context() {
        try {
            Class<?> unityPlayer = Class.forName("com.unity3d.player.UnityPlayer");
            Object activity = unityPlayer.getField("currentActivity").get(null);
            if (activity instanceof Context)
                return (Context) activity;
        } catch (Throwable t) {
            lastError = "context: " + t;
        }
        return null;
    }

    // ------------------------------------------------------------------
    // Track probing
    // ------------------------------------------------------------------

    /** Returns kind/index/mime/language/channels/rate/title records. */
    public static String probeTracks(String path) {
        MediaExtractor extractor = null;
        try {
            extractor = openExtractor(path);
            if (extractor == null)
                return "";

            StringBuilder out = new StringBuilder();

            int trackCount = extractor.getTrackCount();

            for (int i = 0; i < trackCount; i++) {
                MediaFormat format = extractor.getTrackFormat(i);
                String mime = safe(format.getString(MediaFormat.KEY_MIME));
                String kind = mime.startsWith("audio/") ? "A"
                        : mime.startsWith("text/") || mime.contains("subrip") || mime.contains("ssa")
                            || mime.contains("ttml") || mime.contains("pgs") || mime.contains("vobsub")
                            ? "S" : "";

                if (kind.isEmpty())
                    continue;

                int channels = format.containsKey(MediaFormat.KEY_CHANNEL_COUNT)
                        ? format.getInteger(MediaFormat.KEY_CHANNEL_COUNT) : 0;
                int rate = format.containsKey(MediaFormat.KEY_SAMPLE_RATE)
                        ? format.getInteger(MediaFormat.KEY_SAMPLE_RATE) : 0;
                String language = format.containsKey(MediaFormat.KEY_LANGUAGE)
                        ? safe(format.getString(MediaFormat.KEY_LANGUAGE)) : "";

                // MediaFormat has no title key; the UI falls back to the
                // language plus codec, which is what extractors reliably
                // expose for Matroska and MP4.
                String title = "";

                out.append(kind).append(FIELD)
                        .append(i).append(FIELD)
                        .append(mime).append(FIELD)
                        .append(language).append(FIELD)
                        .append(channels).append(FIELD)
                        .append(rate).append(FIELD)
                        .append(title).append(RECORD);
            }

            return out.toString();
        } catch (Throwable t) {
            lastError = "probe: " + t;
            return "";
        } finally {
            closeQuietly(extractor);
        }
    }

    /** MPEG-TS / M2TS / ISO track list from our own PMT scanner (all audio + PGS). */
    public static String probeTsTracks(String path) {
        return AmbientTsMedia.probeTracks(path);
    }

    /** Extracts a PGS subtitle track (by elementary PID) to a temp record file. */
    public static boolean extractPgs(String path, int pid, String outputPath) {
        return AmbientTsMedia.extractPgs(path, pid, outputPath);
    }

    /** Head orientation relative to the screen, for the binaural renderer. */
    public static void setHeadOrientation(float x, float y, float z, float w) {
        AmbientAudioProcessor.setHeadOrientation(x, y, z, w);
    }

    /**
     * Reads one text subtitle track and returns start/end/text records. End
     * times come from the next cue, capped at eight seconds, because
     * MediaExtractor does not expose per-sample duration.
     */
    public static String extractSubtitles(String path, int trackIndex) {
        MediaExtractor extractor = null;
        try {
            extractor = openExtractor(path);
            if (extractor == null)
                return "";

            MediaFormat format = extractor.getTrackFormat(trackIndex);
            String mime = safe(format.getString(MediaFormat.KEY_MIME));

            if (mime.contains("pgs") || mime.contains("vobsub") || mime.contains("ttml")
                    || mime.contains("dvb")) {
                lastError = "subtitle track is image/XML based: " + mime;
                return "";
            }

            boolean ass = mime.contains("ssa") || mime.contains("ass");
            extractor.selectTrack(trackIndex);

            List<Long> starts = new ArrayList<Long>();
            List<String> texts = new ArrayList<String>();
            ByteBuffer buffer = ByteBuffer.allocateDirect(256 * 1024);

            while (true) {
                int size = extractor.readSampleData(buffer, 0);
                if (size < 0)
                    break;

                long timeUs = extractor.getSampleTime();
                byte[] bytes = new byte[size];
                buffer.position(0);
                buffer.limit(size);
                buffer.get(bytes);

                String text = cleanSubtitle(new String(bytes, StandardCharsets.UTF_8), ass);

                if (!text.isEmpty()) {
                    starts.add(timeUs / 1000L);
                    texts.add(text);
                }

                if (!extractor.advance())
                    break;
            }

            StringBuilder out = new StringBuilder();

            for (int i = 0; i < texts.size(); i++) {
                long start = starts.get(i);
                long end;

                if (i + 1 < starts.size() && starts.get(i + 1) > start) {
                    end = starts.get(i + 1);
                    if (end - start > 8000L)
                        end = start + 8000L;
                } else {
                    end = start + 3000L;
                }

                out.append(start).append(FIELD)
                        .append(end).append(FIELD)
                        .append(texts.get(i)).append(RECORD);
            }

            return out.toString();
        } catch (Throwable t) {
            lastError = "subtitles: " + t;
            return "";
        } finally {
            closeQuietly(extractor);
        }
    }

    private static String cleanSubtitle(String raw, boolean ass) {
        String text = raw.trim();

        if (text.isEmpty())
            return "";

        if (ass) {
            if (text.startsWith("Dialogue:"))
                text = text.substring("Dialogue:".length());

            // Dialogue: ReadOrder,Layer,Style,Name,MarginL,MarginR,MarginV,Effect,Text
            int commas = 0;
            int pos = 0;
            while (pos < text.length() && commas < 9) {
                if (text.charAt(pos) == ',')
                    commas++;
                pos++;
            }

            if (commas == 9)
                text = text.substring(pos);
        }

        text = text.replace("\\N", "\n").replace("\\n", "\n").replace("\\h", " ");
        text = text.replaceAll("\\{[^}]*\\}", "");
        return text.trim();
    }

    private static MediaExtractor openExtractor(String path) {
        try {
            MediaExtractor extractor = new MediaExtractor();

            if (path.startsWith("content://")) {
                Context context = context();
                if (context == null)
                    return null;
                extractor.setDataSource(context, Uri.parse(path), null);
            } else {
                extractor.setDataSource(path);
            }

            return extractor;
        } catch (Throwable t) {
            lastError = "open: " + t;
            return null;
        }
    }

    private static void closeQuietly(MediaExtractor extractor) {
        if (extractor != null) {
            try { extractor.release(); } catch (Throwable ignore) {}
        }
    }

    private static String safe(String value) {
        return value == null ? "" : value;
    }

    // ------------------------------------------------------------------
    // ExoPlayer audio sidecar
    // ------------------------------------------------------------------

    public static boolean openAudio(final String path, final int audioOrdinal, final float volume) {
        final Context context = context();
        if (context == null) {
            audioError = "no Android context";
            return false;
        }

        audioError = "";
        lastError = "";
        ready = false;
        playing = false;
        ended = false;
        positionMs = 0L;
        durationMs = 0L;
        speed = 1f;
        pendingAudioOrdinal = audioOrdinal;
        appliedAudioOrdinal = -1;
        pendingVolume = volume;

        handler().post(new Runnable() {
            @Override
            public void run() {
                releaseInternal();

                try {
                    AmbientRenderersFactory renderers = new AmbientRenderersFactory(context);
                    // The FFmpeg extension is what decodes AC-3 / E-AC-3.
                    renderers.setExtensionRendererMode(
                            DefaultRenderersFactory.EXTENSION_RENDERER_MODE_PREFER);

                    trackSelector = new DefaultTrackSelector(context);

                    // Same extractor/ISO stack as the merged video+audio
                    // player: the sidecar must also handle Blu-ray TS/ISO
                    // DTS-HD HRA/MA, TrueHD/AC-3 and E-AC-3 stream types that
                    // the stock extractors ignore or split.
                    DefaultMediaSourceFactory audioSources =
                            new DefaultMediaSourceFactory(context, audioExtractorsFactory(path))
                                    .setDataSourceFactory(new AmbientIsoDataSource.Factory(
                                            new DefaultDataSource.Factory(context)));
                    player = new ExoPlayer.Builder(context, renderers)
                            .setMediaSourceFactory(audioSources)
                            .setTrackSelector(trackSelector)
                            .build();

                    player.setAudioAttributes(AudioAttributes.DEFAULT, true);
                    player.setPlaybackParameters(new androidx.media3.common.PlaybackParameters(speed, 1f));
                    player.setVolume(pendingVolume);
                    player.addListener(new Player.Listener() {
                        @Override
                        public void onTracksChanged(Tracks tracks) {
                            applyAudioSelection(tracks);
                        }

                        @Override
                        public void onPlaybackStateChanged(int state) {
                            ready = state == Player.STATE_READY;
                            if (state == Player.STATE_ENDED) {
                                playing = false;
                                ended = true;
                            }
                        }

                        @Override
                        public void onPlayerError(PlaybackException error) {
                            audioError = error == null ? "unknown" : error.getMessage();
                            ready = false;
                        }
                    });

                    TrackSelectionParameters.Builder parameters = player.getTrackSelectionParameters()
                            .buildUpon()
                            .setTrackTypeDisabled(C.TRACK_TYPE_VIDEO, true)
                            .setTrackTypeDisabled(C.TRACK_TYPE_TEXT, true);

                    player.setTrackSelectionParameters(parameters.build());

                    // content:// comes from the system picker; a plain path
                    // must be wrapped in a file:// URI.
                    Uri uri = path.contains("://")
                            ? Uri.parse(path)
                            : Uri.fromFile(new File(path));
                    player.setMediaItem(MediaItem.fromUri(uri));
                    player.prepare();
                    startTicker();
                } catch (Throwable t) {
                    audioError = "open: " + t;
                    releaseInternal();
                }
            }
        });

        return true;
    }

    /**
     * Extractor order for the audio-only / sidecar ExoPlayer: recovered fMP4
     * index, our Matroska extractor and our Blu-ray TS payload factory (which
     * assembles complete DTS-HD HRA/MA access units for FFmpeg's dca decoder)
     * in front of the stock extractors.
     */
    static ExtractorsFactory audioExtractorsFactory(final String path) {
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
                extractors[2] = new androidx.media3.extractor.ts.TsExtractor(
                        0, new androidx.media3.common.util.TimestampAdjuster(0L),
                        new AmbientTsMedia.PayloadReaderFactory());
                System.arraycopy(defaults, 0, extractors, 3, defaults.length);
                return extractors;
            }
        };
    }

    private static void applyAudioSelection(Tracks tracks) {
        if (player == null || pendingAudioOrdinal < 0 || pendingAudioOrdinal == appliedAudioOrdinal)
            return;

        int seen = 0;

        for (Tracks.Group group : tracks.getGroups()) {
            if (group.getType() != C.TRACK_TYPE_AUDIO)
                continue;

            if (seen == pendingAudioOrdinal) {
                TrackGroup mediaGroup = group.getMediaTrackGroup();
                appliedAudioOrdinal = pendingAudioOrdinal;
                TrackSelectionParameters parameters = player.getTrackSelectionParameters()
                        .buildUpon()
                        .setOverrideForType(new TrackSelectionOverride(mediaGroup, 0))
                        .build();
                player.setTrackSelectionParameters(parameters);
                return;
            }

            seen++;
        }
    }

    private static void startTicker() {
        stopTicker();

        ticker = new Runnable() {
            @Override
            public void run() {
                if (player == null)
                    return;

                try {
                    positionMs = player.getCurrentPosition();
                    durationMs = player.getDuration();
                    playing = player.isPlaying();
                    ready = player.getPlaybackState() == Player.STATE_READY;
                } catch (Throwable t) {
                    audioError = "tick: " + t;
                }

                handler().postDelayed(this, 100L);
            }
        };

        handler().post(ticker);
    }

    private static void stopTicker() {
        if (ticker != null) {
            handler().removeCallbacks(ticker);
            ticker = null;
        }
    }

    public static void setSpeed(final float value) {
        final float safe = clampSpeed(value);
        speed = safe;
        handler().post(new Runnable() {
            @Override
            public void run() {
                if (player == null) return;
                player.setPlaybackParameters(new androidx.media3.common.PlaybackParameters(safe, 1f));
            }
        });
    }

    private static float clampSpeed(float value) {
        if (Float.isNaN(value) || Float.isInfinite(value)) return 1f;
        return Math.max(0.25f, Math.min(4f, value));
    }

    public static float currentSpeed() { return speed; }

    public static void playAudio() {
        handler().post(new Runnable() {
            @Override
            public void run() {
                if (player != null) {
                    try {
                        ended = false;
                        playing = true;
                        player.play();
                    } catch (Throwable t) {
                        audioError = "play: " + t;
                    }
                }
            }
        });
    }

    public static void pauseAudio() {
        handler().post(new Runnable() {
            @Override
            public void run() {
                if (player != null) {
                    try {
                        player.pause();
                        playing = false;
                    } catch (Throwable t) {
                        audioError = "pause: " + t;
                    }
                }
            }
        });
    }

    public static void seekAudio(final long positionMs) {
        handler().post(new Runnable() {
            @Override
            public void run() {
                if (player != null) {
                    try {
                        ended = false;
                        player.seekTo(Math.max(0L, positionMs));
                    } catch (Throwable t) {
                        audioError = "seek: " + t;
                    }
                }
            }
        });
    }

    public static void setAudioVolume(final float volume) {
        pendingVolume = volume;

        handler().post(new Runnable() {
            @Override
            public void run() {
                if (player != null) {
                    try {
                        player.setVolume(volume);
                    } catch (Throwable ignore) {}
                }
            }
        });
    }

    /**
     * Copies the Unity audio-panel values into the PCM processor. The
     * processor runs on ExoPlayer's audio thread and reads these volatile
     * fields on every buffer, so no locking is needed here.
     */
    public static void setAudioDsp(float lowDb, float midDb, float highDb,
                                   int reverbMode, float reverbMix,
                                   float reverbSub, float reverbBass,
                                   float reverbHigh, float limiterDb) {
        AmbientAudioProcessor.lowDb = lowDb;
        AmbientAudioProcessor.midDb = midDb;
        AmbientAudioProcessor.highDb = highDb;
        AmbientAudioProcessor.reverbMode = reverbMode;
        AmbientAudioProcessor.reverbMix = reverbMix;
        AmbientAudioProcessor.reverbSub = reverbSub;
        AmbientAudioProcessor.reverbBass = reverbBass;
        AmbientAudioProcessor.reverbHigh = reverbHigh;
        AmbientAudioProcessor.limiterDb = limiterDb;
    }

    /**
     * Signed A/V audio sync offset for every Media3 path (merged video+audio,
     * AC-3/E-AC-3 sidecar and audio-only): positive = audio ahead of the
     * picture (earlier), negative = audio lags behind (later). The processor
     * stores the opposite sign internally (positive = insert silence / play
     * later), so the value is negated here. Like the DSP fields this is a
     * static volatile read by AmbientAudioProcessor on the audio thread, so
     * no lock is needed.
     */
    public static void setAudioDelay(float seconds) {
        if (Float.isNaN(seconds) || Float.isInfinite(seconds))
            seconds = 0f;
        if (seconds > 30f)
            seconds = 30f;
        else if (seconds < -30f)
            seconds = -30f;
        AmbientAudioProcessor.audioDelaySeconds = -seconds;
    }

    /** Ambisonics decoding switch for VR video (4/9/16-channel ACN/SN3D). */
    public static void setAmbisonic(boolean on) {
        AmbientAudioProcessor.ambisonicOn = on;
    }

    /**
     * Sound-from-picture switch + live placement for the Media3 pipeline.
     * Pan is -1 (picture on the left) .. +1 (right); gain attenuates with
     * distance. Called from Unity per frame while the spatial switch is on.
     */
    public static void setSpatial(boolean on, float pan, float gain) {
        AmbientAudioProcessor.spatialOn = on;
        AmbientAudioProcessor.spatialPan = pan;
        AmbientAudioProcessor.spatialGain = gain;
    }

    /** Latest processed PCM window for the music visualizer (see AmbientAudioProcessor). */
    public static float[] getAudioVisual() {
        try {
            return AmbientAudioProcessor.getAudioVisual();
        } catch (Throwable t) {
            return null;
        }
    }

    /**
     * Browser thumbnails. Frame extraction is expensive (hundreds of ms on a
     * 4K file), so it runs on two background threads and writes a small JPEG.
     * Unity only polls for the file, keeping the render thread free.
     */
    // One background worker (low priority) for duration probes and one for
    // thumbnails: heavy 4K frame grabs must never compete with XR rendering.
    private static final ExecutorService THUMBNAILS = Executors.newFixedThreadPool(2,
            new java.util.concurrent.ThreadFactory() {
                @Override
                public Thread newThread(final Runnable r) {
                    Thread t = new Thread(new Runnable() {
                        @Override
                        public void run() {
                            try {
                                android.os.Process.setThreadPriority(
                                        android.os.Process.THREAD_PRIORITY_BACKGROUND);
                            } catch (Throwable ignored) {
                            }
                            r.run();
                        }
                    }, "AmbientThumb");
                    t.setDaemon(true);
                    return t;
                }
            });

    public static void makeThumbnail(final String path, final String output,
                                     final int width, final int height) {
        final File out = new File(output);

        if (out.exists() && out.length() > 0)
            return;

        THUMBNAILS.execute(new Runnable() {
            @Override
            public void run() {
                Bitmap frame = null;

                if (path.startsWith("content://")) {
                    Context context = context();
                    if (context == null)
                        return;
                    frame = imageThumbnail(path, context, width, height);
                } else {
                    frame = imageThumbnail(path, null, width, height);
                }

                if (frame != null) {
                    FileOutputStream stream = null;
                    File tmp = new File(out.getParentFile(), out.getName() + ".tmp");
                    try {
                        File folder = out.getParentFile();
                        if (folder != null && !folder.exists())
                            folder.mkdirs();

                        stream = new FileOutputStream(tmp);
                        frame.compress(Bitmap.CompressFormat.JPEG, 82, stream);
                        stream.close();
                        stream = null;
                        if (out.exists()) out.delete();
                        if (!tmp.renameTo(out)) tmp.delete();
                    } catch (Throwable t) {
                        try { if (stream != null) stream.close(); } catch (Throwable ignore) {}
                        tmp.delete();
                        android.util.Log.w("KuruPlayer", "image thumbnail failed: " + t);
                    } finally {
                        frame.recycle();
                    }
                    return;
                }

                MediaMetadataRetriever retriever = new MediaMetadataRetriever();
                FileOutputStream stream = null;

                try {
                    if (path.startsWith("content://")) {
                        Context context = context();
                        if (context == null)
                            return;
                        retriever.setDataSource(context, Uri.parse(path));
                    } else {
                        retriever.setDataSource(path);
                    }

                    // Prefer the hardware/decoder-side scaled frame (API 27+):
                    // on a 4K clip this avoids allocating a full 8-12 MP bitmap
                    // just to shrink it to 160x90.
                    Bitmap scaled = null;
                    try {
                        scaled = retriever.getScaledFrameAtTime(-1,
                                MediaMetadataRetriever.OPTION_CLOSEST_SYNC, width, height);
                    } catch (Throwable ignored) {
                    }
                    if (scaled == null) {
                        Bitmap videoFrame = retriever.getFrameAtTime(-1,
                                MediaMetadataRetriever.OPTION_CLOSEST_SYNC);
                        if (videoFrame == null)
                            videoFrame = retriever.getFrameAtTime(0,
                                    MediaMetadataRetriever.OPTION_CLOSEST_SYNC);
                        if (videoFrame == null)
                            return;
                        scaled = fitThumbnail(videoFrame, width, height);
                        if (scaled != videoFrame)
                            videoFrame.recycle();
                    }
                    if (scaled == null)
                        return;
                    File folder = out.getParentFile();
                    if (folder != null && !folder.exists())
                        folder.mkdirs();

                    File tmp = new File(out.getParentFile(), out.getName() + ".tmp");
                    stream = new FileOutputStream(tmp);
                    scaled.compress(Bitmap.CompressFormat.JPEG, 82, stream);
                    stream.close();
                    stream = null;
                    scaled.recycle();
                    if (out.exists()) out.delete();
                    if (!tmp.renameTo(out)) tmp.delete();
                } catch (Throwable t) {
                    android.util.Log.w("KuruPlayer", "thumbnail failed: " + t);
                } finally {
                    try { if (stream != null) stream.close(); } catch (Throwable ignore) {}
                    try { retriever.release(); } catch (Throwable ignore) {}
                }
            }
        });
    }

    /**
     * Browser thumbnail for a still image. MediaMetadataRetriever is a video
     * API and fails on most JPG/PNG files, so decode the bitmap directly and
     * fit it inside the 16:9 box without stretching.
     */
    private static Bitmap imageThumbnail(String path, Context context, int width, int height) {
        try {
            if (context != null) {
                java.io.InputStream input = context.getContentResolver().openInputStream(Uri.parse(path));
                if (input == null)
                    return null;
                try {
                    Bitmap source = BitmapFactory.decodeStream(input);
                    return source == null ? null : fitThumbnail(source, width, height);
                } finally {
                    try { input.close(); } catch (Throwable ignore) {}
                }
            }

            Bitmap source = BitmapFactory.decodeFile(path);
            return source == null ? null : fitThumbnail(source, width, height);
        } catch (Throwable t) {
            return null;
        }
    }

    private static Bitmap fitThumbnail(Bitmap source, int width, int height) {
        float scale = Math.min(width / (float) source.getWidth(), height / (float) source.getHeight());
        int scaledWidth = Math.max(1, Math.round(source.getWidth() * scale));
        int scaledHeight = Math.max(1, Math.round(source.getHeight() * scale));
        Bitmap scaled = Bitmap.createScaledBitmap(source, scaledWidth, scaledHeight, true);
        if (scaled != source)
            source.recycle();
        return scaled;
    }

    /**
     * Fragment-derived duration for local fragmented MP4 files whose mvhd /
     * mehd lie (e.g. MV-HEVC samples with mehd = 150 s while the fragments
     * hold 8 s). Returns 0 for everything else.
     */
    private static long indexedDurationMs(String path) {
        try {
            AmbientMp4Index index = AmbientMp4Index.parse(path);
            if (index != null && index.isSeekable() && index.durationUs() > 0L)
                return (index.durationUs() + 500L) / 1000L;
        } catch (Throwable ignored) {
        }
        return 0L;
    }

    private static long preferIndexedDuration(long retrieverMs, long indexedMs) {
        if (indexedMs <= 0L)
            return retrieverMs;
        if (retrieverMs <= 0L)
            return indexedMs;
        long tolerance = Math.max(250L, indexedMs / 20L);
        return Math.abs(retrieverMs - indexedMs) > tolerance ? indexedMs : retrieverMs;
    }

    /** Clip length in ms from container metadata; 0 when unknown. */
    public static long durationMs(final String path) {
        long indexedMs = indexedDurationMs(path);
        MediaMetadataRetriever retriever = new MediaMetadataRetriever();

        try {
            if (path.startsWith("content://")) {
                Context context = context();
                if (context == null)
                    return indexedMs;
                retriever.setDataSource(context, Uri.parse(path));
            } else {
                retriever.setDataSource(path);
            }

            String value = retriever.extractMetadata(MediaMetadataRetriever.METADATA_KEY_DURATION);
            long retrieverMs = value != null ? Long.parseLong(value) : 0L;
            return preferIndexedDuration(retrieverMs, indexedMs);
        } catch (Throwable t) {
            return indexedMs;
        } finally {
            try { retriever.release(); } catch (Throwable ignore) {}
        }
    }

    /**
     * Same probe as {@link #durationMs} but on a worker thread, writing the
     * result into a sidecar file. The browser polls the file, so entering a
     * folder no longer blocks the render thread on MediaMetadataRetriever.
     */
    public static void writeDuration(final String path, final String output) {
        final File out = new File(output);

        if (out.exists() && out.length() > 0)
            return;

        THUMBNAILS.execute(new Runnable() {
            @Override
            public void run() {
                long indexedMs = indexedDurationMs(path);
                MediaMetadataRetriever retriever = new MediaMetadataRetriever();
                FileOutputStream stream = null;

                try {
                    long ms = indexedMs;
                    try {
                        if (path.startsWith("content://")) {
                            Context context = context();
                            if (context == null)
                                return;
                            retriever.setDataSource(context, Uri.parse(path));
                        } else {
                            retriever.setDataSource(path);
                        }

                        String value = retriever.extractMetadata(
                                MediaMetadataRetriever.METADATA_KEY_DURATION);
                        long retrieverMs = value != null ? Long.parseLong(value) : 0L;
                        ms = preferIndexedDuration(retrieverMs, indexedMs);
                    } catch (Throwable t) {
                        ms = indexedMs;
                    }

                    if (ms <= 0L)
                        return;

                    File folder = out.getParentFile();
                    if (folder != null && !folder.exists())
                        folder.mkdirs();

                    File tmp = new File(out.getParentFile(), out.getName() + ".tmp");
                    stream = new FileOutputStream(tmp);
                    stream.write(Long.toString(ms).getBytes(StandardCharsets.US_ASCII));
                    stream.close();
                    stream = null;
                    if (out.exists()) out.delete();
                    if (!tmp.renameTo(out)) tmp.delete();
                } catch (Throwable t) {
                    android.util.Log.w("KuruPlayer", "duration probe failed: " + t);
                } finally {
                    try { if (stream != null) stream.close(); } catch (Throwable ignore) {}
                    try { retriever.release(); } catch (Throwable ignore) {}
                }
            }
        });
    }

    // ------------------------------------------------------------------
    // Hang watchdog. Unity's main thread calls beat() from Update; this
    // daemon thread is independent of it, so it can still close the app
    // when a native/GPU call has wedged the render loop.
    // ------------------------------------------------------------------

    private static final Object WATCHDOG_LOCK = new Object();
    private static volatile long watchdogBeatMs;
    private static volatile int watchdogTimeoutSeconds = 25;
    private static volatile boolean watchdogRunning;
    private static Thread watchdogThread;

    public static void startWatchdog(final int timeoutSeconds) {
        synchronized (WATCHDOG_LOCK) {
            watchdogTimeoutSeconds = Math.max(8, timeoutSeconds);
            watchdogBeatMs = SystemClock.uptimeMillis();
            watchdogRunning = true;

            if (watchdogThread != null)
                return;

            watchdogThread = new Thread(new Runnable() {
                @Override
                public void run() {
                    while (true) {
                        try {
                            Thread.sleep(2000L);
                        } catch (InterruptedException ignore) {
                            return;
                        }

                        if (!watchdogRunning)
                            continue;

                        long idle = SystemClock.uptimeMillis() - watchdogBeatMs;

                        if (idle > watchdogTimeoutSeconds * 1000L) {
                            android.util.Log.e("KuruPlayer",
                                    "watchdog: main loop silent for " + idle + " ms, closing app");
                            Process.killProcess(Process.myPid());
                            return;
                        }
                    }
                }
            }, "KuruPlayerWatchdog");

            watchdogThread.setDaemon(true);
            watchdogThread.start();
        }
    }

    public static void watchdogBeat() {
        watchdogBeatMs = SystemClock.uptimeMillis();
    }

    public static void stopWatchdog() {
        watchdogRunning = false;
    }

    public static void closeAudio() {
        handler().post(new Runnable() {
            @Override
            public void run() {
                releaseInternal();
            }
        });
    }

    private static void releaseInternal() {
        stopTicker();

        if (player != null) {
            // Silence immediately and discard queued/rendered audio. Some
            // Android outputs drain briefly if release alone is called after
            // app shutdown; stop + clear removes samples still in flight.
            try { player.setVolume(0f); } catch (Throwable ignore) {}
            try { player.pause(); } catch (Throwable ignore) {}
            try { player.stop(); } catch (Throwable ignore) {}
            try { player.clearMediaItems(); } catch (Throwable ignore) {}
            try { player.release(); } catch (Throwable ignore) {}
            player = null;
        }

        trackSelector = null;
        appliedAudioOrdinal = -1;
        ready = false;
        playing = false;
        ended = false;
        positionMs = 0L;
        durationMs = 0L;
    }

    public static boolean isAudioReady() {
        return ready;
    }

    public static boolean isAudioPlaying() {
        return playing;
    }

    public static boolean isAudioEnded() {
        return ended;
    }

    public static long audioPositionMs() {
        return positionMs;
    }

    public static long audioDurationMs() {
        return durationMs;
    }

    public static String audioError() {
        return audioError == null ? "" : audioError;
    }

    public static String lastError() {
        return lastError == null ? "" : lastError;
    }
}
