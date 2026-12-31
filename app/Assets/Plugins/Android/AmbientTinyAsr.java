import android.content.Context;
import android.content.SharedPreferences;
import android.media.AudioFormat;
import android.media.AudioRecord;
import android.media.MediaRecorder;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.BufferedInputStream;
import java.io.BufferedOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.FloatBuffer;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Comparator;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;
import java.util.zip.GZIPInputStream;

/**
 * TinyASR engine (Telegram's on-device ASR, GPL-3.0-or-later) for KuruPlayer:
 * model manager (built-in en-ru-uk pack plus downloadable multilingual packs),
 * streaming dictation with automatic spoken-language detection (tinylid), and
 * file transcription used by the self-test / captioning path.
 *
 * Native work lives in libtinyasr_bridge.so (tinyasr_jni.cpp + libtinyasr.a).
 */
public final class AmbientTinyAsr {
    public static final int STATE_IDLE = 0;
    public static final int STATE_PREPARING = 1;
    public static final int STATE_LOADING = 2;
    public static final int STATE_LISTENING = 3;
    public static final int STATE_FINISHING = 4;
    public static final int STATE_DONE = 5;
    public static final int STATE_ERROR = 6;

    private static final String TAG = "KuruPlayer";
    private static final String PREFS = "kuruplayer_tinyasr";
    private static final String KEY_CURRENT = "current_model_id";
    private static final String KEY_LANG_PREFIX = "lang_";
    private static final String BUILTIN_ID = "en-ru-uk";
    private static final int SAMPLE_RATE = 16000;
    private static final String ASSET_DIR = "tinyasr";
    private static final String MODEL_MARKER = ".ready";

    private static final Object LOCK = new Object();
    private static volatile int state = STATE_IDLE;
    private static volatile String partial = "";
    private static volatile String result = "";
    private static volatile String error = "";
    private static volatile boolean stopRequested;
    private static volatile boolean cancelRequested;
    private static volatile Thread worker;

    private static final Map<String, TinyJob> JOBS = new ConcurrentHashMap<String, TinyJob>();

    static {
        try {
            System.loadLibrary("tinyasr_bridge");
        } catch (Throwable t) {
            android.util.Log.e(TAG, "TinyASR native library failed: " + t);
        }
    }

    // ------------------------------------------------------------------ native
    static native String nativeLastError();
    static native long nativeLoad(String asrPath, String vadPath, String paraPath,
                                          String lidPath, int threads);
    static native void nativeFree(long handle);
    static native String nativeLanguages(long handle);
    static native String nativeDetect(long handle, float[] pcm, int count, String candidates);
    static native long nativeSessionNew(long handle, String lang);
    static native String nativeSessionPush(long session, float[] pcm, int count);
    static native String nativeSessionFinish(long session);
    static native void nativeSessionFree(long session);
    static native long nativeFileNew(long handle, String lang, int beam);
    static native void nativeFilePush(long file, float[] pcm, int count);
    static native void nativeFileFinish(long file);
    static native String nativeFileNext(long file);
    static native void nativeFileFree(long file);

    private AmbientTinyAsr() {
    }

    // ------------------------------------------------------------ catalog data
    private static final class CatalogSpec {
        final String id;
        final String name;
        final String language;
        final long sizeBytes;

        CatalogSpec(String id, String name, String language, long sizeBytes) {
            this.id = id;
            this.name = name;
            this.language = language;
            this.sizeBytes = sizeBytes;
        }
    }

    private static CatalogSpec pack(String id, String name, long size) {
        return new CatalogSpec(id, name, id, size);
    }

    private static final CatalogSpec[] CATALOG = {
            pack("en-ru-uk", "English / Russian / Ukrainian", 33400935L),
            pack("en-es-it-pt", "English / Spanish / Italian / Portuguese", 32201841L),
            pack("en-fa", "English / Persian", 30111631L),
            pack("en-km", "English / Khmer", 30127841L),
            pack("fr-de", "French / German", 32274593L),
            pack("nl-sv-no-da-is-af", "Dutch / Swedish / Norwegian / Danish / Icelandic / Afrikaans", 38278216L),
            pack("bg-sr-hr-bs-sl-mk", "Bulgarian / Serbian / Croatian / Bosnian / Slovenian / Macedonian", 36792926L),
            pack("pl-cs-sk", "Polish / Czech / Slovak", 31813790L),
            pack("hu-fi-et", "Hungarian / Finnish / Estonian", 37774766L),
            pack("ro-sq", "Romanian / Albanian", 36809390L),
            pack("tr-az", "Turkish / Azerbaijani", 31313514L),
            pack("kk-ky", "Kazakh / Kyrgyz", 37766871L),
            pack("ka-hy", "Georgian / Armenian", 36813389L),
            pack("lt-lv", "Lithuanian / Latvian", 36807639L),
            pack("tt-ba", "Tatar / Bashkir", 37754690L),
            pack("hi-mr-ur", "Hindi / Marathi / Urdu", 31845599L),
            pack("gu-bn-pa-si-or-as", "Gujarati / Bengali / Punjabi / Sinhala / Odia / Assamese", 38290793L),
            pack("ta-te-kn-ml", "Tamil / Telugu / Kannada / Malayalam", 38749394L),
            pack("th-lo", "Thai / Lao", 36804890L),
            pack("id-ms", "Indonesian / Malay", 31307751L),
            pack("uz", "Uzbek", 34192850L),
            pack("ku", "Kurdish", 36787172L),
            pack("am", "Amharic", 36730123L),
            pack("ar", "Arabic", 31288207L),
            pack("be", "Belarusian", 36771925L),
            pack("bn", "Bengali", 35834382L),
            pack("el", "Greek", 35845004L),
            pack("fa", "Persian", 35815700L),
            pack("he", "Hebrew", 37799563L),
            pack("ja", "Japanese", 38764152L),
            pack("ko", "Korean", 37771646L),
            pack("mn", "Mongolian", 36715471L),
            pack("my", "Burmese", 35838550L),
            pack("tg", "Tajik", 36742404L),
            pack("tk", "Turkmen", 36778359L),
            pack("vi", "Vietnamese", 36794081L),
            pack("yue", "Cantonese", 39728127L),
            pack("zh", "Chinese", 37248441L),
    };

    // -------------------------------------------------------------- dictation
    public static boolean start(Context context) {
        if (context == null) return false;
        final Context app = context.getApplicationContext();
        synchronized (LOCK) {
            if (worker != null && worker.isAlive()) return false;
            stopRequested = false;
            cancelRequested = false;
            partial = "";
            result = "";
            error = "";
            state = STATE_PREPARING;
            Thread thread = new Thread(new Runnable() {
                @Override
                public void run() {
                    runSession(app);
                }
            }, "AmbientTinyAsr");
            worker = thread;
            thread.start();
            return true;
        }
    }

    public static void stop() {
        synchronized (LOCK) {
            if (state == STATE_LISTENING) {
                stopRequested = true;
            } else if (state == STATE_PREPARING || state == STATE_LOADING) {
                cancelRequested = true;
                stopRequested = true;
            }
        }
    }

    public static void cancel() {
        synchronized (LOCK) {
            if (state == STATE_PREPARING || state == STATE_LOADING || state == STATE_LISTENING) {
                cancelRequested = true;
                stopRequested = true;
            }
        }
    }

    public static int getState() {
        return state;
    }

    public static String getPartial() {
        return partial;
    }

    public static String takeResult() {
        synchronized (LOCK) {
            if (state != STATE_DONE) return null;
            String value = result == null ? "" : result;
            result = "";
            partial = "";
            state = STATE_IDLE;
            return value;
        }
    }

    public static String takeError() {
        synchronized (LOCK) {
            if (state != STATE_ERROR) return null;
            String value = error == null ? "" : error;
            error = "";
            partial = "";
            state = STATE_IDLE;
            return value;
        }
    }

    private static void appendWords(StringBuilder sb, JSONArray words) {
        if (words == null) return;
        for (int i = 0; i < words.length(); i++) {
            JSONObject w = words.optJSONObject(i);
            if (w == null) continue;
            String text = w.optString("text", "");
            if (text.isEmpty()) continue;
            if (sb.length() > 0) {
                char last = sb.charAt(sb.length() - 1);
                char first = text.charAt(0);
                boolean punct = ".,!?;:%)]}».…".indexOf(first) >= 0 || last == '\n';
                boolean noSpace = last == ' ' || last == '\n' || first == ' ';
                if (!punct && !noSpace) sb.append(' ');
            }
            sb.append(text);
        }
    }

    private static final class DecodeState {
        final StringBuilder finals = new StringBuilder();
        String currentPartial = "";
    }

    /** Parses tinyasr session event JSON (commit / replace / partial / eou). */
    private static void parseEvents(String json, DecodeState out) {
        if (json == null || json.trim().isEmpty()) return;
        JSONArray events;
        try {
            events = new JSONArray(json);
        } catch (Throwable t) {
            return;
        }
        for (int i = 0; i < events.length(); i++) {
            JSONObject event = events.optJSONObject(i);
            if (event == null) continue;
            String type = event.optString("type", "");
            if ("commit".equals(type)) {
                appendWords(out.finals, event.optJSONArray("words"));
                out.currentPartial = "";
            } else if ("replace".equals(type)) {
                out.finals.setLength(0);
                appendWords(out.finals, event.optJSONArray("words"));
                out.currentPartial = "";
            } else if ("partial".equals(type)) {
                StringBuilder preview = new StringBuilder();
                appendWords(preview, event.optJSONArray("open"));
                String open = preview.toString();
                preview.setLength(0);
                appendWords(preview, event.optJSONArray("tail"));
                String tail = preview.toString();
                if (open.isEmpty()) out.currentPartial = tail;
                else if (tail.isEmpty()) out.currentPartial = open;
                else out.currentPartial = open + " " + tail;
            }
        }
    }

    private static String joinPreview(String finalized, String current) {
        String a = finalized == null ? "" : finalized.trim();
        String b = current == null ? "" : current.trim();
        if (a.isEmpty()) return b;
        if (b.isEmpty()) return a;
        return a + " " + b;
    }

    private static final class FloatBufferList {
        final List<float[]> chunks = new ArrayList<float[]>();
        int total = 0;

        void append(float[] data, int count) {
            if (count <= 0) return;
            float[] copy = new float[count];
            System.arraycopy(data, 0, copy, 0, count);
            chunks.add(copy);
            total += count;
        }

        float[] toArray() {
            float[] all = new float[total];
            int pos = 0;
            for (float[] chunk : chunks) {
                System.arraycopy(chunk, 0, all, pos, chunk.length);
                pos += chunk.length;
            }
            return all;
        }
    }

    private static String pickLanguage(long handle, String languages) {
        if (languages == null || languages.isEmpty()) return "";
        return languages.split(",")[0];
    }

    private static void runSession(Context context) {
        long handle = 0;
        long session = 0;
        AudioRecord recorder = null;
        DecodeState decode = new DecodeState();
        FloatBufferList detectionAudio = new FloatBufferList();
        int finalState = STATE_IDLE;
        String failure = "";
        String chosenLanguage = "";
        boolean sessionStarted = false;

        try {
            String modelId = currentModelId(context);
            File packDir = ensurePack(context, modelId);
            File shared = ensureShared(context);
            if (cancelRequested) {
                finalState = STATE_IDLE;
                return;
            }

            state = STATE_LOADING;
            String lastError = "";
            handle = nativeLoad(new File(packDir, "model.tzf").getAbsolutePath(),
                    new File(shared, "silero_vad.onnx").getAbsolutePath(),
                    new File(shared, "tinypar.tpar").getAbsolutePath(),
                    new File(shared, "tinylid.bin").getAbsolutePath(), 0);
            if (handle == 0) {
                lastError = nativeLastError();
                throw new IOException("TinyASR model load failed: " + (lastError == null ? "unknown" : lastError));
            }

            String languagesCsv = nativeLanguages(handle);
            if (languagesCsv == null) languagesCsv = "";
            String[] languages = languagesCsv.split(",");
            boolean multi = languages.length > 1;

            // A concrete language chosen in the language window skips tinylid
            // entirely. "auto" keeps the spoken-language detector.
            String languageMode = getLanguageMode(context, modelId);
            String forcedLanguage = null;
            if (multi && languageMode != null && !"auto".equals(languageMode)) {
                for (String candidate : languages) {
                    if (candidate.equalsIgnoreCase(languageMode)
                            || candidate.toLowerCase(Locale.ROOT).startsWith(
                                    languageMode.toLowerCase(Locale.ROOT) + "-")) {
                        forcedLanguage = candidate;
                        break;
                    }
                }
            }

            if (!multi || forcedLanguage != null) {
                chosenLanguage = forcedLanguage != null
                        ? forcedLanguage
                        : (languages.length > 0 ? languages[0] : "");
                session = nativeSessionNew(handle, chosenLanguage);
                if (session == 0) {
                    throw new IOException("TinyASR session failed: " + nativeLastError());
                }
                sessionStarted = true;
            }

            recorder = createRecorder();
            if (recorder == null) throw new IOException("microphone unavailable");
            recorder.startRecording();
            if (recorder.getRecordingState() != AudioRecord.RECORDSTATE_RECORDING)
                throw new IOException("microphone did not start");

            state = STATE_LISTENING;
            partial = "";

            short[] pcm16 = new short[1600]; // 100 ms
            float[] pcm = new float[1600];
            int detectEvery = SAMPLE_RATE * 5 / 2;      // first attempt at 2.5 s
            int nextDetectAt = detectEvery;
            int detectDeadline = SAMPLE_RATE * 8;       // stop trying after 8 s of audio
            int sinceDetectTry = 0;

            while (!stopRequested && !cancelRequested) {
                int count = recorder.read(pcm16, 0, pcm16.length);
                if (count < 0) throw new IOException("microphone read failed (" + count + ")");
                if (count == 0) continue;

                for (int i = 0; i < count; i++) pcm[i] = pcm16[i] / 32768.0f;

                if (!sessionStarted) {
                    detectionAudio.append(pcm, count);

                    if (detectionAudio.total >= nextDetectAt) {
                        String detected = nativeDetect(handle, detectionAudio.toArray(),
                                detectionAudio.total, languagesCsv);
                        String lang = "";
                        if (detected != null && detected.indexOf('|') > 0) {
                            lang = detected.substring(0, detected.indexOf('|'));
                        }
                        if (lang != null && !lang.isEmpty()) {
                            chosenLanguage = lang;
                            session = nativeSessionNew(handle, chosenLanguage);
                            if (session == 0) {
                                throw new IOException("TinyASR session failed: " + nativeLastError());
                            }
                            sessionStarted = true;
                            float[] all = detectionAudio.toArray();
                            parseEvents(nativeSessionPush(session, all, all.length), decode);
                            partial = joinPreview(decode.finals.toString(), decode.currentPartial);
                            detectionAudio.chunks.clear();
                            detectionAudio.total = 0;
                        } else {
                            nextDetectAt = detectionAudio.total + detectEvery;
                            if (detectionAudio.total >= detectDeadline) {
                                // No speech detected: fall back to the model's first language
                                // and keep the audio collected so far.
                                chosenLanguage = languages.length > 0 ? languages[0] : "";
                                session = nativeSessionNew(handle, chosenLanguage);
                                if (session == 0) {
                                    throw new IOException("TinyASR session failed: " + nativeLastError());
                                }
                                sessionStarted = true;
                                float[] all = detectionAudio.toArray();
                                parseEvents(nativeSessionPush(session, all, all.length), decode);
                                partial = joinPreview(decode.finals.toString(), decode.currentPartial);
                                detectionAudio.chunks.clear();
                                detectionAudio.total = 0;
                            }
                        }
                    }
                } else {
                    parseEvents(nativeSessionPush(session, pcm, count), decode);
                    partial = joinPreview(decode.finals.toString(), decode.currentPartial);
                }
            }

            if (cancelRequested) {
                finalState = STATE_IDLE;
                return;
            }

            state = STATE_FINISHING;
            float[] remaining = detectionAudio.toArray();
            if (!sessionStarted && remaining.length > 0 && handle != 0) {
                // Stopped before the detection window elapsed: detect on what we have.
                String detected = nativeDetect(handle, remaining, remaining.length, languagesCsv);
                String lang = "";
                if (detected != null && detected.indexOf('|') > 0)
                    lang = detected.substring(0, detected.indexOf('|'));
                if (lang == null || lang.isEmpty()) lang = languages.length > 0 ? languages[0] : "";
                chosenLanguage = lang;
                session = nativeSessionNew(handle, chosenLanguage);
                if (session != 0) {
                    sessionStarted = true;
                    parseEvents(nativeSessionPush(session, remaining, remaining.length), decode);
                }
            }
            if (sessionStarted) {
                parseEvents(nativeSessionFinish(session), decode);
            }

            String text = decode.finals.toString().trim();
            if (text.isEmpty()) text = decode.currentPartial == null ? "" : decode.currentPartial.trim();
            result = text;
            finalState = STATE_DONE;
        } catch (Throwable t) {
            if (cancelRequested) {
                finalState = STATE_IDLE;
            } else {
                failure = t.getMessage() == null ? t.toString() : t.getMessage();
                finalState = STATE_ERROR;
            }
        } finally {
            if (recorder != null) {
                try { recorder.stop(); } catch (Throwable ignored) { }
                try { recorder.release(); } catch (Throwable ignored) { }
            }
            if (session != 0) {
                try { nativeSessionFree(session); } catch (Throwable ignored) { }
            }
            if (handle != 0) {
                try { nativeFree(handle); } catch (Throwable ignored) { }
            }

            synchronized (LOCK) {
                if (finalState == STATE_DONE) {
                    partial = result;
                    state = STATE_DONE;
                } else if (finalState == STATE_ERROR) {
                    error = failure;
                    partial = "";
                    state = STATE_ERROR;
                } else {
                    partial = "";
                    result = "";
                    state = STATE_IDLE;
                }
                worker = null;
            }
        }
    }

    private static AudioRecord createRecorder() {
        try {
            int min = AudioRecord.getMinBufferSize(SAMPLE_RATE,
                    AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT);
            int bufferSize = Math.max(min > 0 ? min * 2 : 4096, 8192);
            AudioRecord recorder = new AudioRecord(MediaRecorder.AudioSource.VOICE_RECOGNITION,
                    SAMPLE_RATE, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT, bufferSize);
            return recorder.getState() == AudioRecord.STATE_INITIALIZED ? recorder : null;
        } catch (Throwable t) {
            try {
                AudioRecord recorder = new AudioRecord(MediaRecorder.AudioSource.MIC,
                        SAMPLE_RATE, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT, 8192);
                return recorder.getState() == AudioRecord.STATE_INITIALIZED ? recorder : null;
            } catch (Throwable ignored) {
                return null;
            }
        }
    }

    // ------------------------------------------------------------ model store
    private static File baseDir(Context context) {
        return new File(context.getFilesDir(), "tinyasr");
    }

    private static File sharedDir(Context context) {
        return new File(baseDir(context), "shared");
    }

    private static File packsDir(Context context) {
        return new File(baseDir(context), "packs");
    }

    private static File packDir(Context context, String id) {
        return new File(packsDir(context), id);
    }

    private static boolean isValidPack(File dir) {
        if (dir == null || !dir.isDirectory()) return false;
        File model = new File(dir, "model.tzf");
        return model.isFile() && model.length() > 1024L * 1024L;
    }

    private static boolean isValidPack(Context context, String id) {
        return BUILTIN_ID.equals(id) || isValidPack(packDir(context, id));
    }

    static File ensureShared(Context context) throws IOException {
        File shared = sharedDir(context);
        if (!shared.exists() && !shared.mkdirs())
            throw new IOException("cannot create TinyASR shared folder");
        copyAssetIfMissing(context, "silero_vad.onnx", new File(shared, "silero_vad.onnx"));
        copyAssetIfMissing(context, "tinylid.bin", new File(shared, "tinylid.bin"));
        copyAssetIfMissing(context, "tinypar.tpar", new File(shared, "tinypar.tpar"));
        return shared;
    }

    /**
     * Copies a StreamingAssets/tinyasr helper file into app storage. Unity's
     * Android build unpacks .gz StreamingAssets to their plain names, so try
     * the raw asset first and fall back to a gzip stream when the .gz entry is
     * still present (editor/other build pipelines).
     */
    private static void copyAssetIfMissing(Context context, String name, File target)
            throws IOException {
        if (target.isFile() && target.length() > 1000L) return;
        extractAsset(context, name, target, false);
    }

    private static void extractAsset(Context context, String name, File target, boolean checkCancel)
            throws IOException {
        if (target.getParentFile() != null && !target.getParentFile().exists()
                && !target.getParentFile().mkdirs()) {
            throw new IOException("cannot create " + target.getParentFile());
        }
        File tmp = new File(target.getParentFile(), target.getName() + ".tmp");
        InputStream in = null;
        OutputStream out = null;
        try {
            try {
                in = context.getAssets().open("tinyasr/" + name);
            } catch (IOException rawMissing) {
                InputStream gzRaw = context.getAssets().open("tinyasr/" + name + ".gz");
                in = new GZIPInputStream(new BufferedInputStream(gzRaw, 65536), 65536);
            }
            out = new BufferedOutputStream(new FileOutputStream(tmp), 65536);
            byte[] buffer = new byte[65536];
            int read;
            while ((read = in.read(buffer)) > 0) {
                if (checkCancel && cancelRequested) throw new IOException("cancelled");
                out.write(buffer, 0, read);
            }
            out.flush();
        } catch (Throwable t) {
            try { if (out != null) out.close(); } catch (Throwable ignored) { }
            try { if (in != null) in.close(); } catch (Throwable ignored) { }
            tmp.delete();
            if (t instanceof IOException) throw (IOException) t;
            throw new IOException("cannot unpack " + name + ": " + t.getMessage());
        }
        try { out.close(); } catch (Throwable ignored) { }
        try { in.close(); } catch (Throwable ignored) { }
        if (target.exists()) target.delete();
        if (!tmp.renameTo(target)) throw new IOException("cannot finalize " + target.getName());
    }

    static File ensurePack(Context context, String id) throws IOException {
        if (id == null || id.isEmpty() || !isSafeId(id)) id = BUILTIN_ID;
        File dir = packDir(context, id);
        if (isValidPack(dir)) return dir;

        if (BUILTIN_ID.equals(id)) {
            if (!dir.exists() && !dir.mkdirs()) throw new IOException("cannot create TinyASR pack folder");
            File model = new File(dir, "model.tzf");
            extractAsset(context, "en-ru-uk.tzf", model, true);
            try { new File(dir, MODEL_MARKER).createNewFile(); } catch (Throwable ignored) { }
            return dir;
        }

        throw new IOException("TinyASR model is not installed: " + id);
    }

    static String currentModelId(Context context) {
        SharedPreferences prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
        String id = prefs.getString(KEY_CURRENT, BUILTIN_ID);
        if (id == null || id.isEmpty() || !isSafeId(id)) id = BUILTIN_ID;
        if (BUILTIN_ID.equals(id)) return id;
        return isValidPack(packDir(context, id)) ? id : BUILTIN_ID;
    }

    static String[] modelLanguages(String id) {
        if (id == null || id.isEmpty()) return new String[0];
        String[] parts = id.split("-");
        List<String> out = new ArrayList<String>();
        for (String p : parts) {
            if (p != null && !p.isEmpty() && !out.contains(p.toLowerCase(Locale.ROOT)))
                out.add(p.toLowerCase(Locale.ROOT));
        }
        return out.toArray(new String[0]);
    }

    /**
     * Speech language for a TinyASR pack: "auto" (tinylid detection) or one
     * concrete language code. The first access after install picks the system
     * language: Russian -> ru, Ukrainian -> uk, otherwise English when the pack
     * has it, else auto. The choice is persisted per pack.
     */
    public static String getLanguageMode(Context context, String modelId) {
        if (context == null) return "auto";
        Context app = context.getApplicationContext();
        if (modelId == null || modelId.isEmpty() || !isSafeId(modelId)) modelId = currentModelId(app);
        String[] langs = modelLanguages(modelId);
        SharedPreferences prefs = app.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
        String key = KEY_LANG_PREFIX + modelId;
        String stored = prefs.getString(key, null);
        if (isValidLanguageMode(stored, langs)) return stored;

        String system = Locale.getDefault().getLanguage();
        if (system == null) system = "";
        system = system.toLowerCase(Locale.ROOT);
        String def = "auto";
        if (containsLanguage(langs, system)) {
            def = system;
        } else if (containsLanguage(langs, "en")) {
            def = "en";
        }
        prefs.edit().putString(key, def).apply();
        return def;
    }

    public static String getCurrentLanguageMode(Context context) {
        if (context == null) return "auto";
        return getLanguageMode(context, currentModelId(context.getApplicationContext()));
    }

    public static String setCurrentLanguageMode(Context context, String mode) {
        try {
            if (context == null) return errorJson("No Android activity");
            Context app = context.getApplicationContext();
            String modelId = currentModelId(app);
            String[] langs = modelLanguages(modelId);
            String value = mode == null ? "auto" : mode.trim().toLowerCase(Locale.ROOT);
            if (!isValidLanguageMode(value, langs))
                return errorJson("Language is not in this TinyASR pack");
            SharedPreferences prefs = app.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
            prefs.edit().putString(KEY_LANG_PREFIX + modelId, value).apply();
            JSONObject reply = new JSONObject();
            reply.put("ok", true);
            reply.put("current", value);
            reply.put("modelId", modelId);
            return reply.toString();
        } catch (Throwable t) {
            return errorJson(messageOf(t));
        }
    }

    static boolean containsLanguage(String[] langs, String code) {
        if (code == null || code.isEmpty()) return false;
        for (String l : langs) if (l.equalsIgnoreCase(code)) return true;
        return false;
    }

    static boolean isValidLanguageMode(String mode, String[] langs) {
        if (mode == null) return false;
        if ("auto".equals(mode)) return true;
        for (String l : langs) if (l.equalsIgnoreCase(mode)) return true;
        return false;
    }

    public static String listModels(Context context) {
        try {
            if (context == null) return errorJson("No Android activity");
            Context app = context.getApplicationContext();
            File base = baseDir(app);
            File packs = packsDir(app);
            if (!packs.exists()) packs.mkdirs();
            String current = currentModelId(app);
            JSONArray models = new JSONArray();

            JSONObject builtin = new JSONObject();
            builtin.put("id", BUILTIN_ID);
            builtin.put("name", "English / Russian / Ukrainian");
            builtin.put("language", "en,ru,uk");
            builtin.put("builtIn", true);
            builtin.put("current", BUILTIN_ID.equals(current));
            builtin.put("valid", true);
            File builtinDir = packDir(app, BUILTIN_ID);
            builtin.put("sizeBytes", isValidPack(builtinDir) ? directorySize(builtinDir) : catalogSize(BUILTIN_ID));
            builtin.put("source", "builtin");
            models.put(builtin);

            List<File> dirs = new ArrayList<File>();
            File[] children = packs.listFiles();
            if (children != null) {
                for (File child : children) {
                    if (child == null || !child.isDirectory()) continue;
                    String name = child.getName();
                    if (name == null || name.startsWith(".") || name.endsWith(".tmp")
                            || name.endsWith(".bak") || BUILTIN_ID.equals(name)) continue;
                    if (!isValidPack(child)) continue;
                    dirs.add(child);
                }
            }
            Collections.sort(dirs, new Comparator<File>() {
                @Override
                public int compare(File left, File right) {
                    return displayName(left.getName()).compareToIgnoreCase(displayName(right.getName()));
                }
            });
            for (File dir : dirs) {
                String id = dir.getName();
                JSONObject item = new JSONObject();
                item.put("id", id);
                item.put("name", displayName(id));
                item.put("language", id);
                item.put("builtIn", false);
                item.put("current", id.equals(current));
                item.put("valid", true);
                item.put("sizeBytes", directorySize(dir));
                item.put("source", "installed");
                models.put(item);
            }

            JSONObject reply = new JSONObject();
            reply.put("ok", true);
            reply.put("current", current);
            reply.put("baseDir", base.getAbsolutePath());
            reply.put("models", models);
            return reply.toString();
        } catch (Throwable t) {
            return errorJson(messageOf(t));
        }
    }

    public static String scanCatalog(Context context) {
        try {
            Context app = context == null ? null : context.getApplicationContext();
            String current = app == null ? BUILTIN_ID : currentModelId(app);
            JSONArray models = new JSONArray();
            for (CatalogSpec spec : CATALOG) {
                JSONObject item = new JSONObject();
                item.put("id", spec.id);
                item.put("name", spec.name);
                item.put("language", spec.language);
                item.put("url", "https://huggingface.co/TelegramMessenger/TinyASR/resolve/main/models/"
                        + spec.id + ".tzf.gz");
                item.put("sizeBytes", spec.sizeBytes);
                boolean installed = app != null && isValidPack(app, spec.id);
                item.put("installed", installed);
                item.put("current", spec.id.equals(current));
                models.put(item);
            }
            JSONObject reply = new JSONObject();
            reply.put("ok", true);
            reply.put("models", models);
            return reply.toString();
        } catch (Throwable t) {
            return errorJson(messageOf(t));
        }
    }

    public static String selectModel(Context context, String id) {
        try {
            if (context == null) return errorJson("No Android activity");
            if (isSessionActive()) return errorJson("Stop dictation first");
            if (id == null || !isSafeId(id)) return errorJson("Invalid model id");
            Context app = context.getApplicationContext();
            if (!isValidPack(app, id)) return errorJson("Model is not installed");
            SharedPreferences prefs = app.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
            prefs.edit().putString(KEY_CURRENT, id).apply();
            JSONObject reply = new JSONObject();
            reply.put("ok", true);
            reply.put("current", id);
            return reply.toString();
        } catch (Throwable t) {
            return errorJson(messageOf(t));
        }
    }

    public static String deleteModel(Context context, String id) {
        try {
            if (context == null) return errorJson("No Android activity");
            if (isSessionActive()) return errorJson("Stop dictation first");
            if (BUILTIN_ID.equals(id)) return errorJson("The built-in TinyASR pack cannot be deleted");
            if (id == null || !isSafeId(id)) return errorJson("Invalid model id");
            Context app = context.getApplicationContext();
            File target = packDir(app, id);
            if (!target.exists()) return errorJson("Model is not installed");
            deleteRecursively(target);
            if (target.exists()) return errorJson("Could not delete model");
            String current = currentModelId(app);
            if (id.equals(current)) {
                SharedPreferences prefs = app.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
                prefs.edit().putString(KEY_CURRENT, BUILTIN_ID).apply();
                current = BUILTIN_ID;
            }
            JSONObject reply = new JSONObject();
            reply.put("ok", true);
            reply.put("current", current);
            return reply.toString();
        } catch (Throwable t) {
            return errorJson(messageOf(t));
        }
    }

    // --------------------------------------------------------------- jobs
    public static String startDownload(Context context, String modelId) {
        if (context == null) return errorJson("No Android activity");
        if (isSessionActive()) return errorJson("Stop dictation before installing models");
        CatalogSpec spec = catalogById(modelId);
        if (spec == null) return errorJson("Model is not in the catalog");
        Context app = context.getApplicationContext();
        if (isValidPack(app, spec.id)) return errorJson("Model is already installed");
        TinyJob job = new TinyJob("download", spec.id);
        job.total = spec.sizeBytes;
        return launchJob(app, job, spec, null);
    }

    public static String startInstallFromPath(Context context, String path) {
        if (context == null) return errorJson("No Android activity");
        if (isSessionActive()) return errorJson("Stop dictation before installing models");
        if (path == null || path.trim().isEmpty()) return errorJson("No model path selected");
        File source = new File(path.trim());
        if (!source.isFile()) return errorJson("Pick a .tzf or .tzf.gz TinyASR model file");
        String lower = source.getName().toLowerCase(Locale.ROOT);
        if (!(lower.endsWith(".tzf") || lower.endsWith(".tzf.gz") || lower.endsWith(".gz")))
            return errorJson("Pick a .tzf or .tzf.gz TinyASR model file");
        Context app = context.getApplicationContext();
        TinyJob job = new TinyJob("import", "");
        job.total = source.length();
        return launchJob(app, job, null, source.getAbsolutePath());
    }

    public static String pollJob(String jobId) {
        try {
            if (jobId == null) return null;
            TinyJob job = JOBS.get(jobId);
            if (job == null) return null;
            JSONObject reply = new JSONObject();
            reply.put("ok", true);
            reply.put("state", job.state);
            reply.put("progress", job.progress);
            reply.put("bytes", job.bytes);
            reply.put("total", job.total);
            reply.put("modelId", job.modelId == null ? "" : job.modelId);
            reply.put("message", job.message == null ? "" : job.message);
            reply.put("error", job.error == null ? "" : job.error);
            if (!"running".equals(job.state)) JOBS.remove(jobId);
            return reply.toString();
        } catch (Throwable t) {
            return errorJson(messageOf(t));
        }
    }

    public static String cancelJob(String jobId) {
        try {
            if (jobId == null) return errorJson("No job id");
            TinyJob job = JOBS.get(jobId);
            if (job != null) job.cancelled = true;
            JSONObject reply = new JSONObject();
            reply.put("ok", true);
            return reply.toString();
        } catch (Throwable t) {
            return errorJson(messageOf(t));
        }
    }

    private static final class TinyJob {
        final String id;
        final String kind;
        String modelId;
        volatile String state = "running";
        volatile String message = "";
        volatile String error = "";
        volatile int progress;
        volatile long bytes;
        volatile long total;
        volatile boolean cancelled;

        TinyJob(String kind, String modelId) {
            this.id = "ta" + Long.toString(System.nanoTime(), 36);
            this.kind = kind;
            this.modelId = modelId == null ? "" : modelId;
        }
    }

    private static final class CancelledException extends Exception {
    }

    private static String launchJob(final Context app, final TinyJob job, final CatalogSpec spec,
                                    final String importPath) {
        try {
            JOBS.put(job.id, job);
            job.message = "Starting...";
            Thread thread = new Thread(new Runnable() {
                @Override
                public void run() {
                    runJob(app, job, spec, importPath);
                }
            }, "AmbientTinyAsrJob");
            thread.start();
            JSONObject reply = new JSONObject();
            reply.put("ok", true);
            reply.put("jobId", job.id);
            reply.put("state", job.state);
            return reply.toString();
        } catch (Throwable t) {
            JOBS.remove(job.id);
            return errorJson(messageOf(t));
        }
    }

    private static void runJob(Context app, TinyJob job, CatalogSpec spec, String importPath) {
        try {
            if ("import".equals(job.kind)) {
                runImport(app, job, new File(importPath));
            } else {
                runDownload(app, job, spec);
            }
            job.state = "done";
            job.progress = 100;
            job.message = "Installed";
        } catch (CancelledException ce) {
            job.state = "cancelled";
            job.message = "Cancelled";
        } catch (Throwable t) {
            job.state = "error";
            job.error = messageOf(t);
            job.message = "Failed";
        }
    }

    private static String idFromModelFile(String name) {
        String lower = name.toLowerCase(Locale.ROOT);
        if (lower.endsWith(".tzf.gz")) return sanitizeId(name.substring(0, name.length() - 7));
        if (lower.endsWith(".tzf")) return sanitizeId(name.substring(0, name.length() - 4));
        if (lower.endsWith(".gz")) return sanitizeId(name.substring(0, name.length() - 3));
        return sanitizeId(name);
    }

    private static void runImport(Context app, TinyJob job, File source) throws Exception {
        String id = idFromModelFile(source.getName());
        if (id.isEmpty()) throw new IOException("Cannot determine model id from file name");
        job.modelId = id;
        job.message = "Installing " + id + "...";
        ensureShared(app);
        File packs = packsDir(app);
        if (!packs.exists() && !packs.mkdirs()) throw new IOException("cannot create pack folder");
        File tmpDir = new File(packs, id + ".tmp");
        deleteRecursively(tmpDir);
        if (!tmpDir.mkdirs()) throw new IOException("cannot create temp folder");
        try {
            File model = new File(tmpDir, "model.tzf");
            String lower = source.getName().toLowerCase(Locale.ROOT);
            if (lower.endsWith(".gz")) {
                unzipGzip(source, model, job);
            } else {
                copyFile(source, model, job);
            }
            if (model.length() < 1024L * 1024L) throw new IOException("model file is too small");
            try { new File(tmpDir, MODEL_MARKER).createNewFile(); } catch (Throwable ignored) { }
            File target = packDir(app, id);
            deleteRecursively(target);
            if (!tmpDir.renameTo(target)) throw new IOException("cannot finalize import");
        } finally {
            deleteRecursively(tmpDir);
        }
    }

    private static String[] urlsFor(CatalogSpec spec) {
        return new String[] {
                "https://huggingface.co/TelegramMessenger/TinyASR/resolve/main/models/" + spec.id + ".tzf.gz",
                "https://raw.githubusercontent.com/dkaraush/tinyasr/main/models/" + spec.id + ".tzf.gz"
        };
    }

    private static void runDownload(Context app, TinyJob job, CatalogSpec spec) throws Exception {
        if (spec == null) throw new IOException("Model is not in the catalog");
        ensureShared(app);
        File packs = packsDir(app);
        if (!packs.exists() && !packs.mkdirs()) throw new IOException("cannot create pack folder");
        File tmpDir = new File(packs, spec.id + ".tmp");
        deleteRecursively(tmpDir);
        if (!tmpDir.mkdirs()) throw new IOException("cannot create temp folder");
        File gz = new File(tmpDir, spec.id + ".tzf.gz");
        try {
            Throwable last = null;
            boolean ok = false;
            for (String url : urlsFor(spec)) {
                if (job.cancelled) throw new CancelledException();
                try {
                    job.message = "Downloading " + spec.name + "...";
                    job.bytes = 0;
                    job.total = spec.sizeBytes;
                    job.progress = 0;
                    download(url, gz, job);
                    ok = true;
                    break;
                } catch (CancelledException ce) {
                    throw ce;
                } catch (Throwable t) {
                    last = t;
                    job.bytes = 0;
                    job.progress = 0;
                }
            }
            if (!ok) throw new IOException("download failed: " + messageOf(last));
            job.message = "Unpacking model...";
            File model = new File(tmpDir, "model.tzf");
            unzipGzip(gz, model, job);
            if (model.length() < 1024L * 1024L) throw new IOException("downloaded model is too small");
            try { new File(tmpDir, MODEL_MARKER).createNewFile(); } catch (Throwable ignored) { }
            File target = packDir(app, spec.id);
            deleteRecursively(target);
            if (!tmpDir.renameTo(target)) throw new IOException("cannot finalize download");
        } finally {
            deleteRecursively(tmpDir);
        }
    }

    private static void download(String urlText, File target, TinyJob job) throws Exception {
        HttpURLConnection conn = null;
        InputStream in = null;
        OutputStream out = null;
        try {
            URL url = new URL(urlText);
            conn = (HttpURLConnection) url.openConnection();
            conn.setConnectTimeout(20000);
            conn.setReadTimeout(30000);
            conn.setInstanceFollowRedirects(true);
            conn.setRequestProperty("User-Agent", "KuruPlayer/1.0");
            conn.setRequestProperty("Accept-Encoding", "identity");
            int code = conn.getResponseCode();
            if (code != HttpURLConnection.HTTP_OK) {
                throw new IOException("HTTP " + code + " from " + conn.getURL());
            }
            long declared = conn.getContentLengthLong();
            if (declared > 0) job.total = declared;
            in = new BufferedInputStream(conn.getInputStream(), 65536);
            out = new BufferedOutputStream(new FileOutputStream(target), 65536);
            byte[] buffer = new byte[65536];
            long totalRead = 0;
            long lastUpdate = 0L;
            int read;
            while ((read = in.read(buffer)) > 0) {
                if (job.cancelled) throw new CancelledException();
                out.write(buffer, 0, read);
                totalRead += read;
                long now = System.currentTimeMillis();
                if (now - lastUpdate > 150L) {
                    lastUpdate = now;
                    job.bytes = totalRead;
                    if (job.total > 0)
                        job.progress = (int) Math.min(100L, totalRead * 100L / job.total);
                }
            }
            out.flush();
            job.bytes = totalRead;
            if (job.total > 0) job.progress = (int) Math.min(100L, totalRead * 100L / job.total);
        } finally {
            try { if (out != null) out.close(); } catch (Throwable ignored) { }
            try { if (in != null) in.close(); } catch (Throwable ignored) { }
            if (conn != null) conn.disconnect();
        }
    }

    private static void unzipGzip(File source, File target, TinyJob job) throws Exception {
        InputStream raw = null;
        GZIPInputStream gz = null;
        OutputStream out = null;
        try {
            raw = new BufferedInputStream(new FileInputStream(source), 65536);
            gz = new GZIPInputStream(raw, 65536);
            out = new BufferedOutputStream(new FileOutputStream(target), 65536);
            byte[] buffer = new byte[65536];
            int read;
            while ((read = gz.read(buffer)) > 0) {
                if (job.cancelled) throw new CancelledException();
                out.write(buffer, 0, read);
            }
            out.flush();
        } finally {
            try { if (out != null) out.close(); } catch (Throwable ignored) { }
            try { if (gz != null) gz.close(); } catch (Throwable ignored) { }
            try { if (raw != null) raw.close(); } catch (Throwable ignored) { }
        }
    }

    private static void copyFile(File source, File target, TinyJob job) throws Exception {
        InputStream in = null;
        OutputStream out = null;
        try {
            in = new BufferedInputStream(new FileInputStream(source), 65536);
            out = new BufferedOutputStream(new FileOutputStream(target), 65536);
            byte[] buffer = new byte[65536];
            long copied = 0;
            int read;
            while ((read = in.read(buffer)) > 0) {
                if (job.cancelled) throw new CancelledException();
                out.write(buffer, 0, read);
                copied += read;
                if (job.total > 0) job.progress = (int) Math.min(100L, copied * 100L / job.total);
            }
            out.flush();
        } finally {
            try { if (out != null) out.close(); } catch (Throwable ignored) { }
            try { if (in != null) in.close(); } catch (Throwable ignored) { }
        }
    }

    // ------------------------------------------------------------- self test
    /**
     * Debug hook (kuruplayer.voicetest): loads the built-in pack natively and,
     * if rawPcmPath is a raw little-endian float32 16 kHz mono file, runs
     * tinylid + file transcription on it. Returns a log-friendly summary.
     */
    public static String selfTest(Context context, String rawPcmPath) {
        long handle = 0;
        long file = 0;
        try {
            if (context == null) return "no context";
            Context app = context.getApplicationContext();
            File pack = ensurePack(app, BUILTIN_ID);
            File shared = ensureShared(app);
            handle = nativeLoad(new File(pack, "model.tzf").getAbsolutePath(),
                    new File(shared, "silero_vad.onnx").getAbsolutePath(),
                    new File(shared, "tinypar.tpar").getAbsolutePath(),
                    new File(shared, "tinylid.bin").getAbsolutePath(), 0);
            if (handle == 0) return "load failed: " + nativeLastError();
            String langs = nativeLanguages(handle);
            StringBuilder out = new StringBuilder();
            out.append("loaded langs=").append(langs);
            if (rawPcmPath != null && !rawPcmPath.isEmpty()) {
                File pcmFile = new File(rawPcmPath);
                if (pcmFile.isFile()) {
                    byte[] raw = readFileBytes(pcmFile);
                    int n = raw.length / 4;
                    float[] pcm = new float[n];
                    ByteBuffer.wrap(raw).order(ByteOrder.LITTLE_ENDIAN).asFloatBuffer().get(pcm);
                    String det = nativeDetect(handle, pcm, n, langs);
                    out.append(" lid=").append(det);
                    String lang = pickLanguage(handle, langs);
                    if (det != null && det.indexOf('|') > 0)
                        lang = det.substring(0, det.indexOf('|'));
                    file = nativeFileNew(handle, lang, 4);
                    if (file != 0) {
                        int step = 16000;
                        for (int off = 0; off < n; off += step) {
                            int cnt = Math.min(step, n - off);
                            float[] chunk = new float[cnt];
                            System.arraycopy(pcm, off, chunk, 0, cnt);
                            nativeFilePush(file, chunk, cnt);
                        }
                        nativeFileFinish(file);
                        String next;
                        StringBuilder text = new StringBuilder();
                        while ((next = nativeFileNext(file)) != null) {
                            if (text.length() > 0) text.append(" | ");
                            text.append(next);
                        }
                        out.append(" lang=").append(lang).append(" file=").append(text);
                    } else {
                        out.append(" fileNew failed: ").append(nativeLastError());
                    }
                } else {
                    out.append(" pcm file missing");
                }
            }
            return out.toString();
        } catch (Throwable t) {
            return "selftest exception: " + messageOf(t);
        } finally {
            if (file != 0) try { nativeFileFree(file); } catch (Throwable ignored) { }
            if (handle != 0) try { nativeFree(handle); } catch (Throwable ignored) { }
        }
    }

    private static byte[] readFileBytes(File file) throws IOException {
        FileInputStream in = new FileInputStream(file);
        try {
            long len = file.length();
            if (len > 64L * 1024 * 1024) len = 64L * 1024 * 1024;
            byte[] data = new byte[(int) len];
            int off = 0;
            while (off < data.length) {
                int r = in.read(data, off, data.length - off);
                if (r <= 0) break;
                off += r;
            }
            if (off == data.length) return data;
            byte[] trimmed = new byte[off];
            System.arraycopy(data, 0, trimmed, 0, off);
            return trimmed;
        } finally {
            try { in.close(); } catch (Throwable ignored) { }
        }
    }

    // --------------------------------------------------------------- helpers
    private static boolean isSessionActive() {
        Thread t = worker;
        return t != null && t.isAlive();
    }

    private static CatalogSpec catalogById(String id) {
        if (id == null) return null;
        for (CatalogSpec spec : CATALOG) if (spec.id.equals(id)) return spec;
        return null;
    }

    private static long catalogSize(String id) {
        CatalogSpec spec = catalogById(id);
        return spec == null ? 0L : spec.sizeBytes;
    }

    private static String displayName(String id) {
        CatalogSpec spec = catalogById(id);
        if (spec != null) return spec.name;
        return id == null ? "" : id;
    }

    private static boolean isSafeId(String id) {
        if (id == null || id.isEmpty() || id.length() > 80) return false;
        for (int i = 0; i < id.length(); i++) {
            char c = id.charAt(i);
            boolean ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')
                    || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.';
            if (!ok) return false;
        }
        return !id.equals(".") && !id.equals("..");
    }

    private static String sanitizeId(String raw) {
        if (raw == null) return "";
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < raw.length() && sb.length() < 80; i++) {
            char c = raw.charAt(i);
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')
                    || (c >= '0' && c <= '9') || c == '-' || c == '_') {
                sb.append(Character.toLowerCase(c));
            } else if (c == ' ' || c == '.') {
                if (sb.length() > 0 && sb.charAt(sb.length() - 1) != '-') sb.append('-');
            }
        }
        return sb.toString();
    }

    private static long directorySize(File file) {
        if (file == null || !file.exists()) return 0L;
        if (file.isFile()) return file.length();
        long total = 0;
        File[] children = file.listFiles();
        if (children != null) for (File child : children) total += directorySize(child);
        return total;
    }

    private static void deleteRecursively(File file) {
        if (file == null || !file.exists()) return;
        if (file.isDirectory()) {
            File[] children = file.listFiles();
            if (children != null) for (File child : children) deleteRecursively(child);
        }
        try { file.delete(); } catch (Throwable ignored) { }
    }

    private static JSONObject okJson() throws Exception {
        JSONObject o = new JSONObject();
        o.put("ok", true);
        return o;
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
