import android.content.Context;
import android.content.SharedPreferences;
import android.media.AudioFormat;
import android.media.MediaCodec;
import android.media.MediaExtractor;
import android.media.MediaFormat;
import android.net.Uri;

import com.duckduckgo.translatekit.LanguageResult;
import com.duckduckgo.translatekit.ModelSpec;
import com.duckduckgo.translatekit.TranslateKit;
import com.duckduckgo.translatekit.TranslationModel;
import com.duckduckgo.translatekit.TranslationResult;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.BufferedReader;
import java.io.BufferedWriter;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStreamReader;
import java.io.OutputStreamWriter;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.FloatBuffer;
import java.nio.ShortBuffer;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.HashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;

/**
 * Automatic subtitles and their translation for local video files.
 *
 *  1. The audio track is decoded by MediaExtractor/MediaCodec, downmixed to
 *     16 kHz mono float PCM and streamed into TinyASR's full-context file
 *     transcriber (word timestamps -> SRT cues). The spoken language is
 *     detected with tinylid when the TinyASR pack is in Auto mode.
 *  2. Optional translation goes through Firefox Translations / Bergamot
 *     models (Mozilla, MPL-2.0) loaded by DuckDuckGo translate-kit. All pairs
 *     are English-centric: xx->en->yy is pivoted through English.
 */
public final class AmbientAutoSubs {
    private static final String TAG = "KuruPlayer";
    private static final int SAMPLE_RATE = 16000;
    private static final String SUB_PREFS = "kuruplayer_autosubs";
    private static final String KEY_SUB_MODEL = "sub_model";
    private static final String KEY_SUB_LANG_PREFIX = "sublang_";
    private static final String BUILTIN_MODEL = "en-ru-uk";
    private static final Map<String, Job> JOBS = new ConcurrentHashMap<String, Job>();

    private AmbientAutoSubs() {
    }

    // ------------------------------------------- subtitle search language
    // Stored separately from the keyboard/dictation TinyASR settings: changing
    // the subtitle language never alters the Mic language and vice versa.

    private static File packsRoot(Context app) {
        return new File(new File(app.getFilesDir(), "tinyasr"), "packs");
    }

    private static boolean subModelInstalled(Context app, String id) {
        if (id == null || id.isEmpty()) return false;
        if (BUILTIN_MODEL.equals(id)) return true;
        File model = new File(new File(packsRoot(app), id), "model.tzf");
        return model.isFile() && model.length() > 1024L * 1024L;
    }

    private static String subModelId(Context app) {
        SharedPreferences prefs = app.getSharedPreferences(SUB_PREFS, Context.MODE_PRIVATE);
        String id = prefs.getString(KEY_SUB_MODEL, BUILTIN_MODEL);
        if (!subModelInstalled(app, id)) id = BUILTIN_MODEL;
        return id;
    }

    private static String getSubLanguage(Context app, String modelId) {
        SharedPreferences prefs = app.getSharedPreferences(SUB_PREFS, Context.MODE_PRIVATE);
        String[] langs = AmbientTinyAsr.modelLanguages(modelId);
        String key = KEY_SUB_LANG_PREFIX + modelId;
        String stored = prefs.getString(key, null);
        if (isValidSubLanguage(stored, langs)) return stored;

        String system = Locale.getDefault().getLanguage();
        if (system == null) system = "";
        system = system.toLowerCase(Locale.ROOT);
        String def = "auto";
        if (containsSub(langs, system)) def = system;
        else if (containsSub(langs, "en")) def = "en";
        prefs.edit().putString(key, def).apply();
        return def;
    }

    private static boolean containsSub(String[] langs, String code) {
        if (code == null || code.isEmpty()) return false;
        for (String l : langs) if (l.equalsIgnoreCase(code)) return true;
        return false;
    }

    private static boolean isValidSubLanguage(String mode, String[] langs) {
        if (mode == null) return false;
        if ("auto".equals(mode)) return true;
        return containsSub(langs, mode);
    }

    private static String subStateJson(Context app) throws Exception {
        String model = subModelId(app);
        String lang = getSubLanguage(app, model);
        JSONObject o = new JSONObject();
        o.put("ok", true);
        o.put("model", model);
        o.put("language", lang);
        return o.toString();
    }

    public static String getSubtitleLanguageState(Context context) {
        try {
            if (context == null) return errorJson("No Android activity");
            return subStateJson(context.getApplicationContext());
        } catch (Throwable t) {
            return errorJson(messageOf(t));
        }
    }

    public static String cycleSubtitleLanguage(Context context) {
        try {
            if (context == null) return errorJson("No Android activity");
            Context app = context.getApplicationContext();
            List<String> models = new ArrayList<String>();
            models.add(BUILTIN_MODEL);
            List<String> others = new ArrayList<String>();
            File[] children = packsRoot(app).listFiles();
            if (children != null) {
                for (File child : children) {
                    if (child != null && child.isDirectory() && !BUILTIN_MODEL.equals(child.getName())
                            && subModelInstalled(app, child.getName()))
                        others.add(child.getName());
                }
            }
            java.util.Collections.sort(others);
            models.addAll(others);

            List<String> optModels = new ArrayList<String>();
            List<String> optLangs = new ArrayList<String>();
            for (String model : models) {
                String[] langs = AmbientTinyAsr.modelLanguages(model);
                if (BUILTIN_MODEL.equals(model)) {
                    optModels.add(model);
                    optLangs.add("auto");
                }
                for (String lang : langs) {
                    optModels.add(model);
                    optLangs.add(lang);
                }
            }
            if (optModels.isEmpty())
                return errorJson("No TinyASR language packs installed");

            String curModel = subModelId(app);
            String curLang = getSubLanguage(app, curModel);
            int index = -1;
            for (int i = 0; i < optModels.size(); i++) {
                if (optModels.get(i).equals(curModel) && optLangs.get(i).equals(curLang)) {
                    index = i;
                    break;
                }
            }
            int next = (index + 1) % optModels.size();
            String nextModel = optModels.get(next);
            String nextLang = optLangs.get(next);
            SharedPreferences prefs = app.getSharedPreferences(SUB_PREFS, Context.MODE_PRIVATE);
            prefs.edit().putString(KEY_SUB_MODEL, nextModel)
                    .putString(KEY_SUB_LANG_PREFIX + nextModel, nextLang).apply();
            return subStateJson(app);
        } catch (Throwable t) {
            return errorJson(messageOf(t));
        }
    }

    static final class Job {
        final String id = "as" + Long.toString(System.nanoTime(), 36);
        final String kind;
        volatile String state = "running";
        volatile String message = "Starting...";
        volatile String error = "";
        volatile String missingModels = "";
        volatile int progress;
        volatile long bytes;
        volatile long total;
        volatile boolean cancelled;
        volatile String sourceLang = "";
        volatile String targetLang = "";
        volatile String originalSrt = "";
        volatile String translatedSrt = "";
        volatile String cuesJson = "";
        volatile String sourceKey = "";
        volatile int cueCount;
        // Selected audio track ordinal (0-based among audio tracks, -1 = first).
        int audioOrdinal = -1;
        // Live subtitles: transcribe PCM pushed by the playing ExoPlayer instead
        // of decoding the file a second time.
        boolean live;
        double startOffsetSeconds;

        Job(String kind) {
            this.kind = kind;
        }
    }

    static final class CancelledException extends Exception {
        CancelledException() {
            super("Cancelled");
        }
    }

    /** Persistent translation pipeline (one or two Bergamot models) for streaming. */
    private static final class StreamingTranslator {
        final String from;
        final String to;
        final List<TranslationModel> models = new ArrayList<TranslationModel>();

        StreamingTranslator(String from, String to) {
            this.from = from;
            this.to = to;
        }

        List<String> translate(List<String> texts) {
            List<String> current = new ArrayList<String>(texts);
            for (int i = 0; i < models.size(); i++) {
                TranslationModel model = models.get(i);
                List<String> next = new ArrayList<String>();
                try {
                    List<TranslationResult> res = model.translate(current, false);
                    for (int k = 0; k < current.size(); k++) {
                        String out = (res != null && k < res.size() && res.get(k) != null)
                                ? res.get(k).getText() : null;
                        next.add(out == null ? current.get(k) : out);
                    }
                } catch (Throwable t) {
                    next.addAll(current);
                }
                current = next;
            }
            return current;
        }

        void close() {
            for (int i = 0; i < models.size(); i++) {
                try { models.get(i).close(); } catch (Throwable ignored) { }
            }
            models.clear();
        }
    }

    /** Returns null when the pair is identical or a model is not installed. */
    private static StreamingTranslator openStreamingTranslator(Context app, String fromLang, String toLang)
            throws Exception {
        String f = AmbientTranslateModels.baseCode(fromLang);
        String t = AmbientTranslateModels.baseCode(toLang);
        if (f.isEmpty() || t.isEmpty() || f.equals(t)) return null;
        if (!isTranslatable(f) || !isTranslatable(t)) return null;
        List<String[]> hops = hopPairs(f, t);
        for (String[] hop : hops) {
            if (!AmbientTranslateModels.isPairInstalled(app, hop[0], hop[1])) return null;
        }
        TranslateKit.INSTANCE.init(app);
        StreamingTranslator translator = new StreamingTranslator(f, t);
        try {
            for (String[] hop : hops) {
                String[] paths = AmbientTranslateModels.resolvePaths(app, hop[0], hop[1]);
                if (paths == null) throw new IOException("Translation model missing: " + hop[0] + "->" + hop[1]);
                List<String> vocabs = new ArrayList<String>();
                vocabs.add(paths[2]);
                if (paths[3] != null && !paths[3].isEmpty()) vocabs.add(paths[3]);
                ModelSpec spec = new ModelSpec(hop[0], hop[1], paths[0], vocabs, paths[1], null, 2);
                TranslationModel model = TranslateKit.INSTANCE.loadModel(spec);
                if (model == null) throw new IOException("Cannot load translation model " + hop[0] + "->" + hop[1]);
                translator.models.add(model);
            }
        } catch (Throwable err) {
            translator.close();
            if (err instanceof Exception) throw (Exception) err;
            throw new IOException(messageOf(err));
        }
        return translator;
    }

    private static final class Cue {
        double start;
        double end;
        String text;

        Cue(double start, double end, String text) {
            this.start = start;
            this.end = end;
            this.text = text;
        }
    }

    private static final class FloatSink {
        final List<float[]> chunks = new ArrayList<float[]>();
        int total;

        void add(float[] data, int count) {
            if (count <= 0) return;
            float[] copy = new float[count];
            System.arraycopy(data, 0, copy, 0, count);
            chunks.add(copy);
            total += count;
        }

        float[] all() {
            float[] out = new float[total];
            int pos = 0;
            for (float[] chunk : chunks) {
                System.arraycopy(chunk, 0, out, pos, chunk.length);
                pos += chunk.length;
            }
            return out;
        }

        void clear() {
            chunks.clear();
            total = 0;
        }
    }

    // ------------------------------------------------------------------ jobs
    private static boolean isRemoteSource(String source) {
        if (source == null) return false;
        String low = source.toLowerCase(Locale.ROOT);
        return low.startsWith("http://") || low.startsWith("https://") || low.startsWith("content://");
    }

    public static String startGenerate(final Context context, final String filePath, final String targetLang) {
        return startGenerate(context, filePath, targetLang, "");
    }

    /**
     * Starts auto subtitles for a local file, a local loopback-proxy URL
     * (SMB / NFS / WebDAV / media servers) or a direct HTTP(S) URL (HTTP /
     * TorrServe). cacheKey (optional) keeps the output folder stable for a
     * network source whose proxy URL token changes between sessions.
     */
    public static String startGenerate(final Context context, final String filePath,
                                       final String targetLang, final String cacheKey) {
        return startGenerate(context, filePath, targetLang, cacheKey, -1);
    }

    /**
     * Starts offline auto subtitles for a file or stream. audioOrdinal selects
     * the audio track (same ordinal as the player's track list; -1 = first).
     * Audio is decoded through Media3 + FFmpeg, so AC-3 / E-AC-3 / DTS / TrueHD
     * work the same way as in playback.
     */
    public static String startGenerate(final Context context, final String filePath,
                                       final String targetLang, final String cacheKey,
                                       final int audioOrdinal) {
        try {
            if (context == null) return errorJson("No Android activity");
            if (filePath == null || filePath.trim().isEmpty()) return errorJson("No video file");
            final String source = filePath.trim();
            if (!isRemoteSource(source)) {
                final File local = new File(source);
                if (!local.isFile()) return errorJson("Source file is not available");
            }
            final Context app = context.getApplicationContext();
            final Job job = new Job("generate");
            job.targetLang = normalizeLang(targetLang);
            job.sourceKey = cacheKey == null ? "" : cacheKey.trim();
            job.audioOrdinal = audioOrdinal;
            JOBS.put(job.id, job);
            new Thread(new Runnable() {
                @Override
                public void run() {
                    runGenerate(app, job, source);
                }
            }, "AmbientAutoSubs").start();
            return startReply(job);
        } catch (Throwable t) {
            return errorJson(messageOf(t));
        }
    }

    // ------------------------------------------------------------ live mode
    // The playing Media3 pipeline (AmbientAudioProcessor) already decodes the
    // selected audio track, including codecs the platform lacks (AC-3 / DTS /
    // TrueHD). While live captions are on it pushes the raw decoded PCM into
    // this single-producer/single-consumer ring; a worker thread resamples,
    // feeds TinyASR and publishes cues progressively. The audio thread never
    // blocks: it only writes mono floats and advances a counter.

    private static final int LIVE_RING = 1 << 19; // 524288 mono floats (~10.9 s @ 48 kHz)
    private static final int LIVE_MASK = LIVE_RING - 1;
    private static final float[] liveRing = new float[LIVE_RING];
    private static volatile long liveWrite;
    private static volatile long liveRead;
    private static volatile int liveSampleRate = 48000;
    public static volatile boolean liveCaptureEnabled;
    private static volatile Job liveJob;

    /** Called from the Media3 audio thread before DSP; must stay lock-free. */
    public static void pushLivePcm(float[] interleaved, int frames, int channels, int sampleRate) {
        if (!liveCaptureEnabled || interleaved == null || frames <= 0 || channels <= 0)
            return;
        if (sampleRate > 0)
            liveSampleRate = sampleRate;
        long w = liveWrite;
        int mask = LIVE_MASK;
        for (int f = 0; f < frames; f++) {
            int base = f * channels;
            float sum = 0f;
            for (int c = 0; c < channels; c++)
                sum += interleaved[base + c];
            liveRing[(int) ((w + f) & mask)] = channels > 1 ? sum / channels : sum;
        }
        liveWrite = w + frames;
    }

    /** Main-side snapshot of the ring; drops the oldest data if the worker lags. */
    private static int readLive(float[] dst) {
        long w = liveWrite;
        long r = liveRead;
        long avail = w - r;
        if (avail > LIVE_RING)
            r = w - LIVE_RING;
        int n = (int) Math.min(dst.length, avail);
        if (n <= 0) {
            liveRead = r;
            return 0;
        }
        int mask = LIVE_MASK;
        for (int i = 0; i < n; i++)
            dst[i] = liveRing[(int) ((r + i) & mask)];
        liveRead = r + n;
        return n;
    }

    /**
     * Starts live captions from the currently playing audio. startOffsetSeconds
     * is the playback position when capture starts, so cue timestamps match the
     * film even when live captions are switched on midway. cacheKey only names
     * the output folder. audioOrdinal is informational (the playing pipeline
     * already decodes the chosen track).
     */
    public static String startLiveGenerate(final Context context, final String targetLang,
                                           final String cacheKey, final double startOffsetSeconds,
                                           final int audioOrdinal) {
        try {
            if (context == null) return errorJson("No Android activity");
            final Context app = context.getApplicationContext();
            final Job previous = liveJob;
            if (previous != null)
                previous.cancelled = true;

            final Job job = new Job("live");
            job.live = true;
            job.targetLang = normalizeLang(targetLang);
            job.sourceKey = cacheKey == null ? "" : cacheKey.trim();
            job.startOffsetSeconds = Math.max(0.0, startOffsetSeconds);
            job.audioOrdinal = audioOrdinal;
            liveJob = job;
            JOBS.put(job.id, job);

            // Drop any stale audio from the previous live job, then start
            // capturing immediately: the ring holds audio that plays while
            // TinyASR is still loading, so timestamps match startOffsetSeconds.
            liveRead = liveWrite;
            liveCaptureEnabled = true;
            new Thread(new Runnable() {
                @Override
                public void run() {
                    runLive(app, job);
                }
            }, "AmbientAutoSubsLive").start();
            return startReply(job);
        } catch (Throwable t) {
            return errorJson(messageOf(t));
        }
    }

    public static String startTranslate(final Context context, final String cuesJsonPath,
                                        final String outSrtPath, final String sourceLang,
                                        final String targetLang) {
        try {
            if (context == null) return errorJson("No Android activity");
            if (cuesJsonPath == null || cuesJsonPath.isEmpty()) return errorJson("Generate subtitles first");
            final Context app = context.getApplicationContext();
            final Job job = new Job("translate");
            job.sourceLang = normalizeLang(sourceLang);
            job.targetLang = normalizeLang(targetLang);
            job.cuesJson = cuesJsonPath;
            JOBS.put(job.id, job);
            new Thread(new Runnable() {
                @Override
                public void run() {
                    runTranslateJob(app, job, new File(cuesJsonPath), new File(outSrtPath),
                            job.sourceLang, job.targetLang);
                }
            }, "AmbientAutoSubsTr").start();
            return startReply(job);
        } catch (Throwable t) {
            return errorJson(messageOf(t));
        }
    }

    private static String startReply(Job job) throws Exception {
        JSONObject o = new JSONObject();
        o.put("ok", true);
        o.put("jobId", job.id);
        o.put("state", job.state);
        return o.toString();
    }

    public static String pollJob(String jobId) {
        try {
            if (jobId == null) return null;
            Job job = JOBS.get(jobId);
            if (job == null) return null;
            JSONObject o = new JSONObject();
            o.put("ok", true);
            o.put("state", job.state);
            o.put("progress", job.progress);
            o.put("bytes", job.bytes);
            o.put("total", job.total);
            o.put("message", job.message == null ? "" : job.message);
            o.put("error", job.error == null ? "" : job.error);
            o.put("missingModels", job.missingModels == null ? "" : job.missingModels);
            o.put("sourceLang", job.sourceLang == null ? "" : job.sourceLang);
            o.put("targetLang", job.targetLang == null ? "" : job.targetLang);
            o.put("originalSrt", job.originalSrt == null ? "" : job.originalSrt);
            o.put("translatedSrt", job.translatedSrt == null ? "" : job.translatedSrt);
            o.put("cuesJson", job.cuesJson == null ? "" : job.cuesJson);
            o.put("cueCount", job.cueCount);
            if (!"running".equals(job.state)) JOBS.remove(jobId);
            return o.toString();
        } catch (Throwable t) {
            return errorJson(messageOf(t));
        }
    }

    public static String cancelJob(String jobId) {
        try {
            if (jobId == null) return errorJson("No job id");
            Job job = JOBS.get(jobId);
            if (job != null) job.cancelled = true;
            return "{\"ok\":true}";
        } catch (Throwable t) {
            return errorJson(messageOf(t));
        }
    }

    // -------------------------------------------------------------- generate
    private static final class PcmSink implements PcmConsumer {
        final Context app;
        final Job job;
        final String[] languages;
        final String languagesCsv;
        final String forcedLanguage;
        final File outDir;
        File liveSrt;
        long lastLiveWriteNs;
        int lastLiveCount;
        long handle;
        long file;
        boolean started;
        String sourceLang = "";
        final FloatSink initial = new FloatSink();
        final List<Cue> cues = new ArrayList<Cue>();
        StreamingTranslator translator;
        final List<Cue> translatedCues = new ArrayList<Cue>();
        File liveTranslated;
        int translatedUpTo;
        // Live captions start mid-film: shift TinyASR's zero-based cue times
        // by the playback position at which capture began.
        double offsetSeconds;
        // Language detection needs a short sample; live mode keeps this small
        // so the first captions appear quickly (30 s for offline generation).
        int detectSamples = SAMPLE_RATE * 30;
        int decodedSamples;

        PcmSink(Context app, Job job, long handle, String[] languages, String languagesCsv,
                String forcedLanguage, File outDir) {
            this.app = app;
            this.job = job;
            this.handle = handle;
            this.languages = languages;
            this.languagesCsv = languagesCsv;
            this.forcedLanguage = forcedLanguage;
            this.outDir = outDir;
        }

        public void accept(float[] pcm, int count) throws Exception {
            if (count <= 0) return;
            decodedSamples += count;
            job.bytes += count * 4L;
            if (!started) {
                initial.add(pcm, count);
                if (initial.total >= detectSamples) begin();
            } else {
                pushToFile(pcm, count);
            }
        }

        private void begin() throws Exception {
            if (started) return;
            float[] all = initial.all();
            if (forcedLanguage != null && !forcedLanguage.isEmpty()) {
                sourceLang = forcedLanguage;
            } else {
                String det = AmbientTinyAsr.nativeDetect(handle, all, all.length, languagesCsv);
                String lang = "";
                if (det != null && det.indexOf('|') > 0) lang = det.substring(0, det.indexOf('|'));
                if (lang == null || lang.isEmpty()) {
                    lang = languages.length > 0 ? languages[0] : "en";
                }
                sourceLang = lang;
            }
            job.sourceLang = sourceLang;
            job.message = "Transcribing (" + sourceLang + ")...";
            liveSrt = new File(outDir, "live_" + safe(sourceLang) + ".srt");
            job.originalSrt = liveSrt.getAbsolutePath();
            String target = job.targetLang;
            if (!target.isEmpty() && !target.equals(normalizeLang(sourceLang))
                    && isTranslatable(sourceLang) && isTranslatable(target)
                    && missingPairs(app, sourceLang, target).isEmpty()) {
                try {
                    translator = openStreamingTranslator(app, sourceLang, target);
                } catch (Throwable ignored) {
                    translator = null;
                }
                if (translator != null) {
                    liveTranslated = new File(outDir, "live_translated_" + safe(target) + ".srt");
                    job.translatedSrt = liveTranslated.getAbsolutePath();
                    job.message = "Transcribing + translating (" + sourceLang + "→" + target + ")...";
                }
            }
            file = AmbientTinyAsr.nativeFileNew(handle, sourceLang, 4);
            if (file == 0) throw new IOException("TinyASR file session failed: " + AmbientTinyAsr.nativeLastError());
            started = true;
            initial.clear();
            pushToFile(all, all.length);
        }

        private void pushToFile(float[] pcm, int count) throws Exception {
            int offset = 0;
            while (offset < count) {
                if (job.cancelled) throw new CancelledException();
                int n = Math.min(16000, count - offset);
                float[] chunk = pcm;
                if (offset != 0 || n != pcm.length) {
                    chunk = new float[n];
                    System.arraycopy(pcm, offset, chunk, 0, n);
                }
                AmbientTinyAsr.nativeFilePush(file, chunk, n);
                offset += n;
                drainFile();
            }
        }

        private void drainFile() {
            String next;
            while ((next = AmbientTinyAsr.nativeFileNext(file)) != null) {
                int before = cues.size();
                parseSegment(next, cues);
                if (offsetSeconds != 0.0) {
                    for (int i = before; i < cues.size(); i++) {
                        cues.get(i).start += offsetSeconds;
                        cues.get(i).end += offsetSeconds;
                    }
                }
            }
            job.cueCount = cues.size();
            // Progressive subtitles: publish the ready cues while the rest of
            // the file is still being decoded/transcribed.
            if (liveSrt != null && cues.size() != lastLiveCount) {
                long now = System.nanoTime();
                if (lastLiveWriteNs == 0L || now - lastLiveWriteNs > 350_000_000L) {
                    try {
                        writeSrt(liveSrt, cues);
                        lastLiveWriteNs = now;
                        lastLiveCount = cues.size();
                        job.originalSrt = liveSrt.getAbsolutePath();
                    } catch (Throwable ignored) {
                    }
                }
            }

            // Streaming translation: translate only the newly finished cues,
            // keeping the loaded Bergamot pipeline alive across batches.
            if (translator != null && cues.size() > translatedUpTo) {
                try {
                    List<String> batch = new ArrayList<String>();
                    for (int i = translatedUpTo; i < cues.size(); i++) batch.add(cues.get(i).text);
                    List<String> out = translator.translate(batch);
                    for (int i = translatedUpTo; i < cues.size(); i++) {
                        Cue src = cues.get(i);
                        int k = i - translatedUpTo;
                        translatedCues.add(new Cue(src.start, src.end,
                                k < out.size() ? out.get(k) : src.text));
                    }
                    translatedUpTo = cues.size();
                    if (liveTranslated != null) {
                        writeSrt(liveTranslated, translatedCues);
                        job.translatedSrt = liveTranslated.getAbsolutePath();
                    }
                } catch (Throwable ignored) {
                    // Stop using the streaming pipeline for this job; the final
                    // pass falls back to a full translation after transcription.
                    try { translator.close(); } catch (Throwable ignored2) { }
                    translator = null;
                }
            }
        }

        void finish() throws Exception {
            if (!started) {
                if (initial.total == 0) throw new IOException("No audio found in this file");
                begin();
            }
            AmbientTinyAsr.nativeFileFinish(file);
            drainFile();
            if (liveSrt != null && !cues.isEmpty()) {
                try {
                    writeSrt(liveSrt, cues);
                    lastLiveCount = cues.size();
                    job.originalSrt = liveSrt.getAbsolutePath();
                } catch (Throwable ignored) {
                }
            }
            job.cueCount = cues.size();
            if (translator != null) {
                try { translator.close(); } catch (Throwable ignored) { }
                translator = null;
            }
        }
    }

    private static void runGenerate(Context app, Job job, String source) {
        long handle = 0;
        long file = 0;
        try {
            String modelId = subModelId(app);
            File packDir = AmbientTinyAsr.ensurePack(app, modelId);
            File shared = AmbientTinyAsr.ensureShared(app);
            job.message = "Loading TinyASR...";
            job.progress = 1;
            handle = AmbientTinyAsr.nativeLoad(
                    new File(packDir, "model.tzf").getAbsolutePath(),
                    new File(shared, "silero_vad.onnx").getAbsolutePath(),
                    new File(shared, "tinypar.tpar").getAbsolutePath(),
                    new File(shared, "tinylid.bin").getAbsolutePath(), 0);
            if (handle == 0) throw new IOException("TinyASR load failed: " + AmbientTinyAsr.nativeLastError());

            String languagesCsv = AmbientTinyAsr.nativeLanguages(handle);
            if (languagesCsv == null) languagesCsv = "";
            String[] languages = languagesCsv.isEmpty() ? new String[0] : languagesCsv.split(",");
            String mode = getSubLanguage(app, modelId);
            String forced = null;
            if (languages.length > 1 && mode != null && !"auto".equals(mode)) {
                for (String lang : languages) {
                    if (lang.equalsIgnoreCase(mode)
                            || lang.toLowerCase(Locale.ROOT).startsWith(mode.toLowerCase(Locale.ROOT) + "-")) {
                        forced = lang;
                        break;
                    }
                }
            } else if (languages.length == 1) {
                forced = languages[0];
            }

            String sourceKey = job.sourceKey == null || job.sourceKey.isEmpty() ? source : job.sourceKey;
            File outDir = new File(new File(app.getFilesDir(), "autosubs"), hashName(sourceKey));
            if (!outDir.exists() && !outDir.mkdirs()) throw new IOException("cannot create autosubs folder");
            PcmSink sink = new PcmSink(app, job, handle, languages, languagesCsv, forced, outDir);
            job.message = isRemoteSource(source) ? "Decoding network audio..." : "Decoding audio...";
            decodeAudio(app, source, job, job.audioOrdinal, sink);
            file = sink.file;
            sink.finish();
            List<Cue> cues = sink.cues;
            if (cues.isEmpty()) throw new IOException("No speech recognized");

            File originalSrt = new File(outDir, "original_" + safe(sink.sourceLang) + ".srt");
            File cuesJson = new File(outDir, "cues.json");
            writeSrt(originalSrt, cues);
            writeCuesJson(cuesJson, cues);
            job.originalSrt = originalSrt.getAbsolutePath();
            job.cuesJson = cuesJson.getAbsolutePath();
            job.sourceLang = sink.sourceLang;
            job.cueCount = cues.size();
            job.progress = 80;

            // Optional translation if a target was requested in the same job.
            String target = job.targetLang;
            if (!target.isEmpty() && !target.equals(normalizeLang(sink.sourceLang))) {
                String missing = missingPairs(app, sink.sourceLang, target);
                if (!missing.isEmpty()) {
                    job.missingModels = missing;
                    job.message = "Subtitles ready; translation model needed: " + missing;
                } else if (isTranslatable(sink.sourceLang) && isTranslatable(target)) {
                    File translated = new File(outDir, "translated_" + safe(target) + ".srt");
                    if (sink.translatedCues.size() >= cues.size() && !cues.isEmpty()) {
                        // Already translated progressively while decoding.
                        writeSrt(translated, sink.translatedCues);
                        job.translatedSrt = translated.getAbsolutePath();
                    } else {
                        job.message = "Translating...";
                        List<String> texts = new ArrayList<String>();
                        for (Cue c : cues) texts.add(c.text);
                        List<String> out = translateAll(app, texts, sink.sourceLang, target, job, 80, 100);
                        List<Cue> tr = new ArrayList<Cue>();
                        for (int i = 0; i < cues.size(); i++) {
                            Cue c = cues.get(i);
                            tr.add(new Cue(c.start, c.end, i < out.size() ? out.get(i) : c.text));
                        }
                        writeSrt(translated, tr);
                        job.translatedSrt = translated.getAbsolutePath();
                    }
                } else {
                    job.missingModels = "unsupported:" + sink.sourceLang + "->" + target;
                }
            }
            job.progress = 100;
            job.state = "done";
            job.message = "Auto subtitles ready: " + cues.size() + " cues";
        } catch (CancelledException ce) {
            job.state = "cancelled";
            job.message = "Cancelled";
        } catch (Throwable t) {
            job.state = "error";
            job.error = messageOf(t);
            job.message = "Failed";
        } finally {
            if (file != 0) try { AmbientTinyAsr.nativeFileFree(file); } catch (Throwable ignored) { }
            if (handle != 0) try { AmbientTinyAsr.nativeFree(handle); } catch (Throwable ignored) { }
        }
    }

    /**
     * Live captions: consumes PCM pushed by the playing Media3 pipeline
     * (AmbientAudioProcessor.pushLivePcm), resamples it to 16 kHz and streams
     * it into TinyASR. Cues are published while playback continues; the job
     * stops when cancelled by the user (button / file change / seek restart).
     */
    private static void runLive(Context app, Job job) {
        long handle = 0;
        long file = 0;
        try {
            String modelId = subModelId(app);
            File packDir = AmbientTinyAsr.ensurePack(app, modelId);
            File shared = AmbientTinyAsr.ensureShared(app);
            job.message = "Loading TinyASR...";
            job.progress = 1;
            handle = AmbientTinyAsr.nativeLoad(
                    new File(packDir, "model.tzf").getAbsolutePath(),
                    new File(shared, "silero_vad.onnx").getAbsolutePath(),
                    new File(shared, "tinypar.tpar").getAbsolutePath(),
                    new File(shared, "tinylid.bin").getAbsolutePath(), 0);
            if (handle == 0) throw new IOException("TinyASR load failed: " + AmbientTinyAsr.nativeLastError());

            String languagesCsv = AmbientTinyAsr.nativeLanguages(handle);
            if (languagesCsv == null) languagesCsv = "";
            String[] languages = languagesCsv.isEmpty() ? new String[0] : languagesCsv.split(",");
            String mode = getSubLanguage(app, modelId);
            String forced = null;
            if (languages.length > 1 && mode != null && !"auto".equals(mode)) {
                for (String lang : languages) {
                    if (lang.equalsIgnoreCase(mode)
                            || lang.toLowerCase(Locale.ROOT).startsWith(mode.toLowerCase(Locale.ROOT) + "-")) {
                        forced = lang;
                        break;
                    }
                }
            } else if (languages.length == 1) {
                forced = languages[0];
            }

            String sourceKey = job.sourceKey == null || job.sourceKey.isEmpty()
                    ? ("live:" + job.id) : job.sourceKey;
            File outDir = new File(new File(app.getFilesDir(), "autosubs"), hashName(sourceKey));
            if (!outDir.exists() && !outDir.mkdirs()) throw new IOException("cannot create autosubs folder");
            PcmSink sink = new PcmSink(app, job, handle, languages, languagesCsv, forced, outDir);
            sink.offsetSeconds = job.startOffsetSeconds;
            sink.detectSamples = SAMPLE_RATE * 4;
            job.message = "Listening...";

            float[] raw = new float[8192];
            float[] out = new float[8192];
            LinearResampler resampler = null;
            int lastRate = -1;
            while (!job.cancelled) {
                int got = readLive(raw);
                if (got <= 0) {
                    try {
                        Thread.sleep(20L);
                    } catch (InterruptedException ie) {
                        break;
                    }
                    continue;
                }
                int rate = liveSampleRate;
                if (rate < 8000) rate = 48000;
                if (resampler == null || rate != lastRate) {
                    resampler = new LinearResampler(rate);
                    lastRate = rate;
                }
                if (out.length < got * 2 + 32)
                    out = new float[got * 2 + 32];
                int produced = resampler.process(raw, got, out);
                if (produced > 0)
                    sink.accept(out, produced);
            }

            // Flush the last partial phrase before closing the session.
            if (sink.started || sink.initial.total > 0)
                sink.finish();
            file = sink.file;
            List<Cue> cues = sink.cues;
            if (!cues.isEmpty()) {
                File originalSrt = new File(outDir, "original_" + safe(sink.sourceLang) + ".srt");
                File cuesJson = new File(outDir, "cues.json");
                writeSrt(originalSrt, cues);
                writeCuesJson(cuesJson, cues);
                job.originalSrt = originalSrt.getAbsolutePath();
                job.cuesJson = cuesJson.getAbsolutePath();
                job.sourceLang = sink.sourceLang;
                job.cueCount = cues.size();
                if (!sink.translatedCues.isEmpty()) {
                    File translated = new File(outDir, "translated_" + safe(job.targetLang) + ".srt");
                    writeSrt(translated, sink.translatedCues);
                    job.translatedSrt = translated.getAbsolutePath();
                }
                String target = job.targetLang;
                if (!target.isEmpty() && !target.equals(normalizeLang(sink.sourceLang))) {
                    String missing = missingPairs(app, sink.sourceLang, target);
                    if (!missing.isEmpty()) job.missingModels = missing;
                }
                job.progress = 100;
                job.state = "done";
                job.message = "Live subtitles stopped: " + cues.size() + " cues";
            } else {
                job.state = "cancelled";
                job.message = "Live subtitles stopped";
            }
        } catch (CancelledException ce) {
            job.state = "cancelled";
            job.message = "Live subtitles stopped";
        } catch (Throwable t) {
            job.state = "error";
            job.error = messageOf(t);
            job.message = "Live subtitles failed";
        } finally {
            if (liveJob == job) {
                liveCaptureEnabled = false;
                liveJob = null;
            }
            if (file != 0) try { AmbientTinyAsr.nativeFileFree(file); } catch (Throwable ignored) { }
            if (handle != 0) try { AmbientTinyAsr.nativeFree(handle); } catch (Throwable ignored) { }
        }
    }

    // -------------------------------------------------------------- translate
    private static String detectLanguageOfText(Context app, String text) {
        try {
            if (text == null || text.trim().isEmpty()) return "";
            TranslateKit.INSTANCE.init(app);
            String sample = text.length() > 4000 ? text.substring(0, 4000) : text;
            LanguageResult result = TranslateKit.INSTANCE.detectLanguage(sample);
            if (result == null || result.getLanguage() == null) return "";
            return AmbientTranslateModels.baseCode(result.getLanguage());
        } catch (Throwable t) {
            return "";
        }
    }

    /** Detects the language of subtitle text (CLD2 inside translate-kit). */
    public static String detectSubtitleLanguage(Context context, String text) {
        try {
            Context app = context == null ? null : context.getApplicationContext();
            String lang = detectLanguageOfText(app, text);
            JSONObject o = new JSONObject();
            o.put("ok", true);
            o.put("language", lang == null ? "" : lang);
            return o.toString();
        } catch (Throwable t) {
            return errorJson(messageOf(t));
        }
    }

    private static void runTranslateJob(Context app, Job job, File cuesJson, File outSrt,
                                        String sourceLang, String targetLang) {
        try {
            List<Cue> cues = readCuesJson(cuesJson);
            if (cues.isEmpty()) throw new IOException("No cues to translate");
            String src = normalizeLang(sourceLang);
            if (src.isEmpty()) {
                StringBuilder all = new StringBuilder();
                for (Cue c : cues) {
                    if (all.length() > 4000) break;
                    all.append(c.text).append(' ');
                }
                src = detectLanguageOfText(app, all.toString());
            }
            if (!isTranslatable(src) || !isTranslatable(targetLang))
                throw new IOException("Translation supports: ru, en, es, fr, it, pt, ja (detected: " +
                        (src.isEmpty() ? "?" : src) + ")");
            if (src.equals(normalizeLang(targetLang)))
                throw new IOException("Subtitles are already in the target language");
            sourceLang = src;
            job.sourceLang = normalizeLang(sourceLang);
            job.targetLang = normalizeLang(targetLang);
            job.cueCount = cues.size();
            String missing = missingPairs(app, job.sourceLang, job.targetLang);
            if (!missing.isEmpty()) {
                job.missingModels = missing;
                throw new IOException("Translation model is not installed: " + missing);
            }
            if (outSrt.getParentFile() != null) outSrt.getParentFile().mkdirs();
            StreamingTranslator translator = openStreamingTranslator(app, job.sourceLang, job.targetLang);
            if (translator == null) throw new IOException("Translation model is not installed: " + missing);

            // Progressive translation: each chunk is written to the output SRT
            // immediately, so the UI can show translated cues while later ones
            // are still being translated.
            List<Cue> tr = new ArrayList<Cue>();
            int chunk = 8;
            try {
                for (int off = 0; off < cues.size(); off += chunk) {
                    if (job.cancelled) throw new CancelledException();
                    int end = Math.min(cues.size(), off + chunk);
                    List<String> batch = new ArrayList<String>();
                    for (int i = off; i < end; i++) batch.add(cues.get(i).text);
                    List<String> out = translator.translate(batch);
                    for (int i = off; i < end; i++) {
                        Cue c = cues.get(i);
                        int k = i - off;
                        tr.add(new Cue(c.start, c.end, k < out.size() ? out.get(k) : c.text));
                    }
                    writeSrt(outSrt, tr);
                    job.translatedSrt = outSrt.getAbsolutePath();
                    job.progress = (int) Math.min(99L, end * 100L / Math.max(1, cues.size()));
                    job.message = "Translating " + job.sourceLang + "→" + job.targetLang + "...";
                }
            } finally {
                translator.close();
            }
            job.cueCount = tr.size();
            job.progress = 100;
            job.state = "done";
            job.message = "Translated: " + tr.size() + " cues";
        } catch (CancelledException ce) {
            job.state = "cancelled";
            job.message = "Cancelled";
        } catch (Throwable t) {
            job.state = "error";
            job.error = messageOf(t);
            job.message = "Failed";
        }
    }

    private static List<String[]> hopPairs(String from, String to) {
        List<String[]> hops = new ArrayList<String[]>();
        if (from.equals(to)) return hops;
        if (from.equals("en")) {
            hops.add(new String[] { "en", to });
        } else if (to.equals("en")) {
            hops.add(new String[] { from, "en" });
        } else {
            hops.add(new String[] { from, "en" });
            hops.add(new String[] { "en", to });
        }
        return hops;
    }

    private static boolean isTranslatable(String code) {
        return AmbientTranslateModels.isSupported(AmbientTranslateModels.baseCode(code));
    }

    private static String missingPairs(Context app, String from, String to) {
        String f = AmbientTranslateModels.baseCode(from);
        String t = AmbientTranslateModels.baseCode(to);
        if (!isTranslatable(f) || !isTranslatable(t)) return "unsupported:" + f + "->" + t;
        StringBuilder missing = new StringBuilder();
        for (String[] hop : hopPairs(f, t)) {
            if (!AmbientTranslateModels.isPairInstalled(app, hop[0], hop[1])) {
                if (missing.length() > 0) missing.append(',');
                missing.append(hop[0]).append("->").append(hop[1]);
            }
        }
        return missing.toString();
    }

    private static List<String> translateAll(Context app, List<String> texts, String from, String to,
                                             Job job, int progressFrom, int progressTo) throws Exception {
        String f = AmbientTranslateModels.baseCode(from);
        String t = AmbientTranslateModels.baseCode(to);
        List<String> current = new ArrayList<String>(texts);
        List<String[]> hops = hopPairs(f, t);
        if (hops.isEmpty()) return current;

        TranslateKit.INSTANCE.init(app);
        int hopIndex = 0;
        for (String[] hop : hops) {
            String[] paths = AmbientTranslateModels.resolvePaths(app, hop[0], hop[1]);
            if (paths == null) throw new IOException("Translation model missing: " + hop[0] + "->" + hop[1]);
            List<String> vocabs = new ArrayList<String>();
            vocabs.add(paths[2]);
            if (paths[3] != null && !paths[3].isEmpty()) vocabs.add(paths[3]);
            ModelSpec spec = new ModelSpec(hop[0], hop[1], paths[0], vocabs, paths[1], null, 2);
            TranslationModel model = TranslateKit.INSTANCE.loadModel(spec);
            if (model == null) throw new IOException("Cannot load translation model " + hop[0] + "->" + hop[1]);
            try {
                List<String> next = new ArrayList<String>();
                int chunk = 16;
                for (int off = 0; off < current.size(); off += chunk) {
                    if (job.cancelled) throw new CancelledException();
                    int end = Math.min(current.size(), off + chunk);
                    List<String> part = current.subList(off, end);
                    List<TranslationResult> res = model.translate(part, false);
                    for (int k = 0; k < part.size(); k++) {
                        String text = (res != null && k < res.size() && res.get(k) != null)
                                ? res.get(k).getText() : part.get(k);
                        next.add(text == null ? "" : text);
                    }
                    float frac = (off + (end - off)) / (float) Math.max(1, current.size());
                    job.progress = progressFrom + (int) ((progressTo - progressFrom) *
                            ((hopIndex + frac) / Math.max(1, hops.size())));
                    job.message = "Translating " + hop[0] + "→" + hop[1] + "...";
                }
                current = next;
            } finally {
                try { model.close(); } catch (Throwable ignored) { }
            }
            hopIndex++;
        }
        return current;
    }

    // ------------------------------------------------------------- PCM decode
    private interface PcmConsumer {
        void accept(float[] pcm, int count) throws Exception;
    }

    private static final class LinearResampler {
        final double step;
        double pos;
        float[] tail = new float[0];

        LinearResampler(int sourceRate) {
            step = sourceRate / (double) SAMPLE_RATE;
        }

        int process(float[] mono, int n, float[] out) {
            float[] buf = new float[tail.length + n];
            System.arraycopy(tail, 0, buf, 0, tail.length);
            System.arraycopy(mono, 0, buf, tail.length, n);
            int total = buf.length;
            int outCount = 0;
            while (pos + 1.0 < total && outCount < out.length) {
                int i = (int) pos;
                double frac = pos - i;
                out[outCount++] = (float) (buf[i] * (1.0 - frac) + buf[i + 1] * frac);
                pos += step;
            }
            int keep = Math.min((int) Math.floor(pos), total);
            if (keep < total) {
                float[] nextTail = new float[total - keep];
                System.arraycopy(buf, keep, nextTail, 0, nextTail.length);
                tail = nextTail;
                pos -= keep;
            } else {
                // keep the last sample so interpolation can continue across chunks
                if (total > 0) {
                    tail = new float[] { buf[total - 1] };
                    pos = 0;
                } else {
                    tail = new float[0];
                    pos = 0;
                }
            }
            return outCount;
        }
    }

    /**
     * Decodes the selected audio track of the source to 16 kHz mono PCM for
     * TinyASR. The primary path is Media3 ExoPlayer + the bundled FFmpeg audio
     * decoder (the same pipeline that plays AC-3 / E-AC-3 / DTS / TrueHD), with
     * an offline capture sink that decodes as fast as the CPU allows. The old
     * platform MediaExtractor / MediaCodec decoder is kept as a fallback for
     * unusual containers that Media3 cannot open.
     */
    private static void decodeAudio(Context context, final String source, final Job job,
                                    int audioOrdinal, final PcmConsumer consumer) throws Exception {
        final long[] consumed = {0L};
        try {
            AmbientSubsDecoder.decode(context, source, audioOrdinal, new AmbientSubsDecoder.Callback() {
                @Override
                public void onPcm(float[] pcm, int count) throws Exception {
                    if (count <= 0) return;
                    consumed[0] += count;
                    consumer.accept(pcm, count);
                }

                @Override
                public boolean isCancelled() {
                    return job.cancelled;
                }

                @Override
                public void onProgress(long positionUs, long durationUs) {
                    if (durationUs > 0) {
                        job.total = (long) (durationUs / 1000000.0 * SAMPLE_RATE) * 4L;
                        long totalSamples = (long) (durationUs / 1000000.0 * SAMPLE_RATE);
                        long doneSamples = job.bytes / 4L;
                        int pct = totalSamples > 0
                                ? (int) Math.min(70L, 5L + doneSamples * 70L / totalSamples) : 30;
                        job.progress = Math.max(job.progress, pct);
                    }
                }
            });
            if (consumed[0] <= 0)
                throw new IOException("No audio data decoded");
        } catch (CancelledException ce) {
            throw ce;
        } catch (Exception ex) {
            if (job.cancelled)
                throw new CancelledException();
            if (consumed[0] > 0)
                throw ex;
            android.util.Log.w(TAG, "Auto-subs Media3 decode failed, trying platform decoder: "
                    + messageOf(ex));
            job.message = isRemoteSource(source) ? "Decoding network audio..." : "Decoding audio...";
            decodeAudioLegacy(context, source, job, consumer);
        }
    }

    private static void decodeAudioLegacy(Context context, String source, Job job,
                                          PcmConsumer consumer) throws Exception {
        MediaExtractor extractor = new MediaExtractor();
        MediaCodec codec = null;
        try {
            if (isRemoteSource(source)) {
                // Loopback proxy URLs (SMB/NFS/WebDAV/media servers) and direct
                // HTTP/TorrServe URLs: MediaExtractor streams over HTTP Range
                // without downloading the whole file first.
                Map<String, String> headers = new HashMap<String, String>();
                extractor.setDataSource(context, Uri.parse(source), headers);
            } else {
                extractor.setDataSource(source);
            }
            int track = -1;
            MediaFormat format = null;
            for (int i = 0; i < extractor.getTrackCount(); i++) {
                MediaFormat f = extractor.getTrackFormat(i);
                String mime = f.getString(MediaFormat.KEY_MIME);
                if (mime != null && mime.startsWith("audio/")) {
                    track = i;
                    format = f;
                    break;
                }
            }
            if (track < 0 || format == null) throw new IOException("No audio track in this file");
            extractor.selectTrack(track);
            String mime = format.getString(MediaFormat.KEY_MIME);
            long durationUs = format.containsKey(MediaFormat.KEY_DURATION)
                    ? format.getLong(MediaFormat.KEY_DURATION) : -1L;
            if (durationUs > 0) job.total = (long) (durationUs / 1000000.0 * SAMPLE_RATE) * 4L;
            int sampleRate = format.getInteger(MediaFormat.KEY_SAMPLE_RATE);
            int channels = format.getInteger(MediaFormat.KEY_CHANNEL_COUNT);
            int pcmEncoding = format.containsKey(MediaFormat.KEY_PCM_ENCODING)
                    ? format.getInteger(MediaFormat.KEY_PCM_ENCODING) : AudioFormat.ENCODING_PCM_16BIT;

            codec = MediaCodec.createDecoderByType(mime);
            codec.configure(format, null, null, 0);
            codec.start();

            LinearResampler resampler = new LinearResampler(sampleRate);
            float[] mono = new float[8192];
            float[] resampled = new float[8192];
            boolean inputDone = false;
            boolean outputDone = false;
            MediaCodec.BufferInfo info = new MediaCodec.BufferInfo();
            long lastProgressSamples = 0;

            while (!outputDone) {
                if (job.cancelled) throw new CancelledException();
                if (!inputDone) {
                    int inIdx = codec.dequeueInputBuffer(10000);
                    if (inIdx >= 0) {
                        ByteBuffer ib = codec.getInputBuffer(inIdx);
                        int size = extractor.readSampleData(ib, 0);
                        if (size < 0) {
                            codec.queueInputBuffer(inIdx, 0, 0, 0, MediaCodec.BUFFER_FLAG_END_OF_STREAM);
                            inputDone = true;
                        } else {
                            long pts = extractor.getSampleTime();
                            codec.queueInputBuffer(inIdx, 0, size, pts, 0);
                            extractor.advance();
                        }
                    }
                }

                int outIdx = codec.dequeueOutputBuffer(info, 10000);
                if (outIdx == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) {
                    MediaFormat outFmt = codec.getOutputFormat();
                    if (outFmt.containsKey(MediaFormat.KEY_SAMPLE_RATE)) {
                        int newRate = outFmt.getInteger(MediaFormat.KEY_SAMPLE_RATE);
                        if (newRate != sampleRate && newRate > 0) {
                            sampleRate = newRate;
                            resampler = new LinearResampler(sampleRate);
                        }
                    }
                    if (outFmt.containsKey(MediaFormat.KEY_CHANNEL_COUNT))
                        channels = Math.max(1, outFmt.getInteger(MediaFormat.KEY_CHANNEL_COUNT));
                    if (outFmt.containsKey(MediaFormat.KEY_PCM_ENCODING))
                        pcmEncoding = outFmt.getInteger(MediaFormat.KEY_PCM_ENCODING);
                } else if (outIdx >= 0) {
                    ByteBuffer ob = codec.getOutputBuffer(outIdx);
                    if (ob != null && info.size > 0) {
                        ob.position(info.offset);
                        ob.limit(info.offset + info.size);
                        int frames;
                        if (pcmEncoding == AudioFormat.ENCODING_PCM_FLOAT) {
                            FloatBuffer fb = ob.order(ByteOrder.LITTLE_ENDIAN).asFloatBuffer();
                            int total = fb.remaining();
                            frames = total / channels;
                            if (frames > mono.length) mono = new float[frames];
                            for (int f = 0; f < frames; f++) {
                                float sum = 0;
                                for (int c = 0; c < channels; c++) sum += fb.get(f * channels + c);
                                mono[f] = sum / channels;
                            }
                        } else {
                            ShortBuffer sb = ob.order(ByteOrder.LITTLE_ENDIAN).asShortBuffer();
                            int total = sb.remaining();
                            frames = total / channels;
                            if (frames > mono.length) mono = new float[frames];
                            for (int f = 0; f < frames; f++) {
                                float sum = 0;
                                for (int c = 0; c < channels; c++) sum += sb.get(f * channels + c);
                                mono[f] = (sum / channels) / 32768.0f;
                            }
                        }
                        int produced = resampler.process(mono, frames, resampled);
                        if (produced > 0) consumer.accept(resampled, produced);
                    }
                    codec.releaseOutputBuffer(outIdx, false);
                    if ((info.flags & MediaCodec.BUFFER_FLAG_END_OF_STREAM) != 0) outputDone = true;
                }

                long doneSamples = job.bytes / 4L;
                if (durationUs > 0 && (job.bytes - lastProgressSamples) > 32000) {
                    lastProgressSamples = job.bytes;
                    long totalSamples = (long) (durationUs / 1000000.0 * SAMPLE_RATE);
                    int pct = totalSamples > 0
                            ? (int) Math.min(70L, 5L + (doneSamples * 70L / totalSamples)) : 30;
                    job.progress = Math.max(job.progress, pct);
                }
            }
        } finally {
            if (codec != null) {
                try { codec.stop(); } catch (Throwable ignored) { }
                try { codec.release(); } catch (Throwable ignored) { }
            }
            try { extractor.release(); } catch (Throwable ignored) { }
        }
    }

    // -------------------------------------------------------- cues / segments
    private static void parseSegment(String json, List<Cue> cues) {
        if (json == null) return;
        JSONArray words;
        try {
            words = new JSONArray(json);
        } catch (Throwable t) {
            return;
        }
        if (words.length() == 0) return;
        List<String> texts = new ArrayList<String>();
        List<Double> starts = new ArrayList<Double>();
        List<Double> ends = new ArrayList<Double>();
        for (int i = 0; i < words.length(); i++) {
            JSONObject w = words.optJSONObject(i);
            if (w == null) continue;
            String text = w.optString("text", "");
            if (text.isEmpty()) continue;
            texts.add(text);
            starts.add(w.optDouble("start", 0));
            ends.add(w.optDouble("end", 0));
        }
        if (texts.isEmpty()) return;

        StringBuilder sb = new StringBuilder();
        double cueStart = starts.get(0);
        double lastEnd = ends.get(0);
        int wordsInCue = 0;
        for (int i = 0; i < texts.size(); i++) {
            String text = texts.get(i);
            double st = starts.get(i);
            double en = ends.get(i);
            double maxEnd = Math.max(lastEnd, en);
            boolean tooLong = sb.length() > 0 && (sb.length() + text.length() + 1 > 84 || maxEnd - cueStart > 6.5);
            if (tooLong) {
                cues.add(new Cue(cueStart, Math.max(lastEnd, cueStart + 0.2), sb.toString().trim()));
                sb.setLength(0);
                cueStart = st;
                wordsInCue = 0;
            }
            if (sb.length() > 0) {
                char last = sb.charAt(sb.length() - 1);
                char first = text.charAt(0);
                boolean punct = ".,!?;:%)]}».…".indexOf(first) >= 0 || last == '\n' || last == ' ';
                if (!punct) sb.append(' ');
            }
            sb.append(text);
            lastEnd = en;
            wordsInCue++;
        }
        if (wordsInCue > 0 && sb.length() > 0) {
            cues.add(new Cue(cueStart, Math.max(lastEnd, cueStart + 0.2), sb.toString().trim()));
        }
    }

    private static void writeSrt(File file, List<Cue> cues) throws IOException {
        if (file.getParentFile() != null) file.getParentFile().mkdirs();
        File tmp = new File(file.getParentFile(), file.getName() + ".tmp");
        BufferedWriter w = new BufferedWriter(new OutputStreamWriter(
                new FileOutputStream(tmp), StandardCharsets.UTF_8));
        try {
            for (int i = 0; i < cues.size(); i++) {
                Cue c = cues.get(i);
                w.write(Integer.toString(i + 1));
                w.newLine();
                w.write(formatSrtTime(c.start) + " --> " + formatSrtTime(c.end));
                w.newLine();
                w.write(c.text == null ? "" : c.text);
                w.newLine();
                w.newLine();
            }
        } finally {
            try { w.close(); } catch (Throwable ignored) { }
        }
        // On Android/Linux rename replaces the target atomically, so a reader
        // never observes a missing or half-written SRT.
        if (!tmp.renameTo(file)) {
            if (file.exists()) file.delete();
            if (!tmp.renameTo(file)) {
                tmp.delete();
                throw new IOException("cannot finalize " + file.getName());
            }
        }
    }

    private static String formatSrtTime(double seconds) {
        long ms = Math.max(0L, Math.round(seconds * 1000.0));
        long h = ms / 3600000L;
        long m = (ms / 60000L) % 60L;
        long s = (ms / 1000L) % 60L;
        long rem = ms % 1000L;
        return String.format(Locale.US, "%02d:%02d:%02d,%03d", h, m, s, rem);
    }

    private static void writeCuesJson(File file, List<Cue> cues) throws Exception {
        JSONArray arr = new JSONArray();
        for (Cue c : cues) {
            JSONObject o = new JSONObject();
            o.put("start", c.start);
            o.put("end", c.end);
            o.put("text", c.text == null ? "" : c.text);
            arr.put(o);
        }
        try (OutputStreamWriter w = new OutputStreamWriter(new FileOutputStream(file), StandardCharsets.UTF_8)) {
            w.write(arr.toString());
        }
    }

    private static List<Cue> readCuesJson(File file) throws Exception {
        StringBuilder sb = new StringBuilder();
        try (BufferedReader r = new BufferedReader(new InputStreamReader(
                new FileInputStream(file), StandardCharsets.UTF_8))) {
            String line;
            while ((line = r.readLine()) != null) sb.append(line);
        }
        JSONArray arr = new JSONArray(sb.toString());
        List<Cue> cues = new ArrayList<Cue>();
        for (int i = 0; i < arr.length(); i++) {
            JSONObject o = arr.optJSONObject(i);
            if (o == null) continue;
            cues.add(new Cue(o.optDouble("start", 0), o.optDouble("end", 0), o.optString("text", "")));
        }
        return cues;
    }

    // ---------------------------------------------------------------- helpers
    private static String normalizeLang(String code) {
        if (code == null) return "";
        String low = code.trim().toLowerCase(Locale.ROOT);
        if (low.equals("off") || low.equals("none") || low.equals("auto")) return "";
        return AmbientTranslateModels.baseCode(low);
    }

    private static String safe(String value) {
        if (value == null) return "x";
        return value.replaceAll("[^a-zA-Z0-9_-]", "_");
    }

    private static String hashName(String key) {
        long h = 1125899906842597L;
        for (int i = 0; i < key.length(); i++) h = 31 * h + key.charAt(i);
        return "v" + Long.toHexString(h & 0x7fffffffffffffffL);
    }

    private static String errorJson(String message) {
        try {
            JSONObject o = new JSONObject();
            o.put("ok", false);
            o.put("error", message == null ? "error" : message);
            return o.toString();
        } catch (Throwable t) {
            return "{\"ok\":false,\"error\":\"error\"}";
        }
    }

    private static String messageOf(Throwable t) {
        if (t == null) return "unknown error";
        String m = t.getMessage();
        return m == null || m.isEmpty() ? t.toString() : m;
    }
}
