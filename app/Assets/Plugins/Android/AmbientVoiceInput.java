import android.content.Context;
import android.content.SharedPreferences;
import android.content.res.AssetFileDescriptor;
import android.media.AudioFormat;
import android.media.AudioRecord;
import android.media.MediaRecorder;
import android.util.Log;

import org.json.JSONArray;
import org.json.JSONObject;
import org.vosk.Model;
import org.vosk.Recognizer;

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
import java.util.ArrayList;
import java.util.Collections;
import java.util.Comparator;
import java.util.Enumeration;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.UUID;
import java.util.concurrent.ConcurrentHashMap;
import java.util.zip.ZipEntry;
import java.util.zip.ZipFile;
import java.util.zip.ZipInputStream;

/**
 * Offline dictation for KuruPlayer using Vosk.
 *
 * <p>The built-in Russian model (vosk-model-small-ru-0.22) lives in APK
 * assets and is unpacked on the first press. Additional lightweight models
 * can be downloaded from the Vosk catalog or installed from a user folder
 * (.zip or unpacked model directory); they are stored under
 * files/vosk/&lt;model-id&gt;. Only the selected model is loaded for a session
 * and all native resources + the microphone are released before DONE / IDLE.
 */
public final class AmbientVoiceInput {
    public static final int STATE_IDLE = 0;
    public static final int STATE_PREPARING = 1;
    public static final int STATE_LOADING = 2;
    public static final int STATE_LISTENING = 3;
    public static final int STATE_FINISHING = 4;
    public static final int STATE_DONE = 5;
    public static final int STATE_ERROR = 6;

    private static final String TAG = "KuruPlayer";
    private static final String MODEL_NAME = "vosk-model-small-ru-0.22";
    private static final String MODEL_ASSET = MODEL_NAME + ".zip";
    private static final String MODEL_MARKER = ".ready";
    private static final int SAMPLE_RATE = 16000;
    private static final String PREFS = "kuruplayer_voice";
    private static final String KEY_CURRENT = "current_model_id";
    private static final String KEY_ENGINE = "voice_engine";
    private static final String ENGINE_VOSK = "vosk";
    private static final String ENGINE_TINYASR = "tinyasr";
    private static volatile String cachedEngine = null;

    private static final Object LOCK = new Object();
    private static volatile int state = STATE_IDLE;
    private static volatile String partial = "";
    private static volatile String result = "";
    private static volatile String error = "";
    private static volatile boolean stopRequested;
    private static volatile boolean cancelRequested;
    private static volatile Thread worker;

    private static final Map<String, Job> JOBS = new ConcurrentHashMap<String, Job>();

    private static final class CatalogSpec {
        final String id;
        final String name;
        final String language;
        final String url;
        final long sizeBytes;
        final String[] mirrors;

        CatalogSpec(String id, String name, String language, String url, long sizeBytes, String... mirrors) {
            this.id = id;
            this.name = name;
            this.language = language;
            this.url = url;
            this.sizeBytes = sizeBytes;
            this.mirrors = mirrors == null ? new String[0] : mirrors;
        }
    }

    // alphacephei.com is unreachable on some networks (connection timeout), so
    // every model also has a Hugging Face mirror stored first in the attempt
    // list. The first group is an unmodified official-zip mirror; the older
    // rhasspy zips have the flat Kaldi layout, which installZip normalizes into
    // am/, conf/ and graph/ before Vosk loads it.
    private static final String HF_OFFICIAL =
            "https://huggingface.co/datasets/nadaraun/vosk-models/resolve/main/";
    private static final String HF_RHASSPY =
            "https://huggingface.co/rhasspy/vosk-models/resolve/main/";

    private static final CatalogSpec[] CATALOG = {
            new CatalogSpec("vosk-model-small-en-us-0.15", "English (US)", "en",
                    "https://alphacephei.com/vosk/models/vosk-model-small-en-us-0.15.zip", 40L * 1024 * 1024,
                    HF_OFFICIAL + "vosk-model-small-en-us-0.15.zip"),
            new CatalogSpec("vosk-model-small-de-0.15", "German", "de",
                    "https://alphacephei.com/vosk/models/vosk-model-small-de-0.15.zip", 45L * 1024 * 1024,
                    HF_OFFICIAL + "vosk-model-small-de-0.15.zip"),
            new CatalogSpec("vosk-model-small-fr-0.22", "French", "fr",
                    "https://alphacephei.com/vosk/models/vosk-model-small-fr-0.22.zip", 41L * 1024 * 1024,
                    HF_OFFICIAL + "vosk-model-small-fr-0.22.zip"),
            new CatalogSpec("vosk-model-small-es-0.42", "Spanish", "es",
                    "https://alphacephei.com/vosk/models/vosk-model-small-es-0.42.zip", 39L * 1024 * 1024,
                    HF_OFFICIAL + "vosk-model-small-es-0.42.zip"),
            new CatalogSpec("vosk-model-small-it-0.22", "Italian", "it",
                    "https://alphacephei.com/vosk/models/vosk-model-small-it-0.22.zip", 48L * 1024 * 1024,
                    HF_OFFICIAL + "vosk-model-small-it-0.22.zip"),
            new CatalogSpec("vosk-model-small-pt-0.3", "Portuguese", "pt",
                    "https://alphacephei.com/vosk/models/vosk-model-small-pt-0.3.zip", 31L * 1024 * 1024,
                    HF_OFFICIAL + "vosk-model-small-pt-0.3.zip"),
            new CatalogSpec("vosk-model-small-nl-0.22", "Dutch", "nl",
                    "https://alphacephei.com/vosk/models/vosk-model-small-nl-0.22.zip", 39L * 1024 * 1024,
                    HF_RHASSPY + "nl/vosk-model-small-nl-0.22.zip"),
            new CatalogSpec("vosk-model-small-pl-0.22", "Polish", "pl",
                    "https://alphacephei.com/vosk/models/vosk-model-small-pl-0.22.zip", 50L * 1024 * 1024,
                    HF_OFFICIAL + "vosk-model-small-pl-0.22.zip"),
            new CatalogSpec("vosk-model-small-tr-0.3", "Turkish", "tr",
                    "https://alphacephei.com/vosk/models/vosk-model-small-tr-0.3.zip", 35L * 1024 * 1024,
                    HF_RHASSPY + "tr/vosk-model-small-tr-0.3.zip"),
            new CatalogSpec("vosk-model-small-cs-0.4-rhasspy", "Czech", "cs",
                    "https://alphacephei.com/vosk/models/vosk-model-small-cs-0.4-rhasspy.zip", 35L * 1024 * 1024,
                    HF_RHASSPY + "cs/vosk-model-small-cs-0.4-rhasspy.zip"),
            new CatalogSpec("vosk-model-small-uk-v3-nano", "Ukrainian", "uk",
                    "https://alphacephei.com/vosk/models/vosk-model-small-uk-v3-nano.zip", 73L * 1024 * 1024,
                    HF_RHASSPY + "uk/vosk-model-small-uk-v3-small.zip"),
            new CatalogSpec("vosk-model-small-cn-0.22", "Chinese", "zh",
                    "https://alphacephei.com/vosk/models/vosk-model-small-cn-0.22.zip", 42L * 1024 * 1024,
                    HF_OFFICIAL + "vosk-model-small-cn-0.22.zip"),
            new CatalogSpec("vosk-model-small-ja-0.22", "Japanese", "ja",
                    "https://alphacephei.com/vosk/models/vosk-model-small-ja-0.22.zip", 48L * 1024 * 1024,
                    HF_OFFICIAL + "vosk-model-small-ja-0.22.zip"),
            new CatalogSpec("vosk-model-small-ko-0.22", "Korean", "ko",
                    "https://alphacephei.com/vosk/models/vosk-model-small-ko-0.22.zip", 82L * 1024 * 1024,
                    HF_RHASSPY + "ko/vosk-model-small-ko-0.22.zip"),
            new CatalogSpec("vosk-model-small-vn-0.4", "Vietnamese", "vi",
                    "https://alphacephei.com/vosk/models/vosk-model-small-vn-0.4.zip", 32L * 1024 * 1024,
                    HF_RHASSPY + "vi/vosk-model-small-vn-0.4.zip"),
            new CatalogSpec("vosk-model-small-hi-0.22", "Hindi", "hi",
                    "https://alphacephei.com/vosk/models/vosk-model-small-hi-0.22.zip", 42L * 1024 * 1024,
                    HF_RHASSPY + "hi/vosk-model-small-hi-0.22.zip"),
            new CatalogSpec("vosk-model-small-ca-0.4", "Catalan", "ca",
                    "https://alphacephei.com/vosk/models/vosk-model-small-ca-0.4.zip", 42L * 1024 * 1024,
                    HF_RHASSPY + "ca/vosk-model-small-ca-0.4.zip"),
    };

    private static final String[][] LANGUAGE_ALIASES = {
            { "ru", "Russian" }, { "en", "English" }, { "de", "German" },
            { "fr", "French" }, { "es", "Spanish" }, { "it", "Italian" },
            { "pt", "Portuguese" }, { "nl", "Dutch" }, { "pl", "Polish" },
            { "tr", "Turkish" }, { "cs", "Czech" }, { "uk", "Ukrainian" },
            { "cn", "Chinese" }, { "zh", "Chinese" }, { "ja", "Japanese" },
            { "ko", "Korean" }, { "vn", "Vietnamese" }, { "vi", "Vietnamese" },
            { "hi", "Hindi" }, { "ca", "Catalan" }, { "fa", "Persian" },
            { "ar", "Arabic" }, { "el", "Greek" }, { "sv", "Swedish" },
            { "fi", "Finnish" }, { "ro", "Romanian" }, { "hu", "Hungarian" },
            { "tt", "Tatar" }, { "ba", "Bashkir" },
    };

    private AmbientVoiceInput() {
    }

    // ------------------------------------------------------------------ engine
    /** Returns "vosk" or "tinyasr". TinyASR is the default engine. */
    public static String getEngine(Context context) {
        if (context == null) return cachedEngine == null ? ENGINE_TINYASR : cachedEngine;
        Context app = context.getApplicationContext();
        SharedPreferences prefs = app.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
        String engine = prefs.getString(KEY_ENGINE, ENGINE_TINYASR);
        if (!ENGINE_VOSK.equals(engine)) engine = ENGINE_TINYASR;
        cachedEngine = engine;
        return engine;
    }

    public static String setEngine(Context context, String engine) {
        try {
            if (context == null) return errorJson("No Android activity");
            if (isSessionActive()) return errorJson("Stop dictation first");
            Context app = context.getApplicationContext();
            String value = ENGINE_VOSK.equalsIgnoreCase(engine) ? ENGINE_VOSK : ENGINE_TINYASR;
            SharedPreferences prefs = app.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
            prefs.edit().putString(KEY_ENGINE, value).apply();
            cachedEngine = value;
            JSONObject reply = new JSONObject();
            reply.put("ok", true);
            reply.put("engine", value);
            return reply.toString();
        } catch (Throwable t) {
            return errorJson(messageOf(t));
        }
    }

    private static boolean isTinyAsr(Context context) {
        return ENGINE_TINYASR.equals(getEngine(context));
    }

    /**
     * Current speech language setting: for TinyASR "auto" or a pack language
     * code (ru/en/uk...); for Vosk the single language of the installed model.
     */
    public static String getLanguageMode(Context context) {
        if (context == null) return "auto";
        if (isTinyAsr(context)) return AmbientTinyAsr.getCurrentLanguageMode(context);
        String id = currentModelId(context.getApplicationContext());
        if (id == null || id.isEmpty()) return "auto";
        String code = languageCodeForId(id);
        return code == null || code.isEmpty() ? "auto" : code;
    }

    public static String setLanguageMode(Context context, String mode) {
        if (context == null) return errorJson("No Android activity");
        if (!isTinyAsr(context)) return errorJson("Language selection is available for TinyASR packs");
        return AmbientTinyAsr.setCurrentLanguageMode(context, mode);
    }

    private static String activeEngine() {
        String engine = cachedEngine;
        if (engine == null) engine = ENGINE_TINYASR;
        return engine;
    }

    // ------------------------------------------------------------------ session
    /** Starts a dictation session with the currently selected model. */
    public static boolean start(Context context) {
        if (context == null) return false;
        final Context appContext = context.getApplicationContext();
        if (ENGINE_TINYASR.equals(getEngine(appContext)))
            return AmbientTinyAsr.start(appContext);
        cachedEngine = ENGINE_VOSK;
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
                    runSession(appContext);
                }
            }, "AmbientVoiceInput");
            worker = thread;
            thread.start();
            return true;
        }
    }

    /** Stops recording and produces the final text. */
    public static void stop() {
        if (ENGINE_TINYASR.equals(activeEngine())) {
            AmbientTinyAsr.stop();
            return;
        }
        synchronized (LOCK) {
            if (state == STATE_LISTENING) {
                stopRequested = true;
            } else if (state == STATE_PREPARING || state == STATE_LOADING) {
                cancelRequested = true;
                stopRequested = true;
            }
        }
    }

    /** Aborts the session without producing text. */
    public static void cancel() {
        if (ENGINE_TINYASR.equals(activeEngine())) {
            AmbientTinyAsr.cancel();
            return;
        }
        synchronized (LOCK) {
            if (state == STATE_PREPARING || state == STATE_LOADING || state == STATE_LISTENING) {
                cancelRequested = true;
                stopRequested = true;
            }
        }
    }

    public static int getState() {
        if (ENGINE_TINYASR.equals(activeEngine())) return AmbientTinyAsr.getState();
        return state;
    }

    /** Preview while listening: finalized utterances plus the live partial. */
    public static String getPartial() {
        if (ENGINE_TINYASR.equals(activeEngine())) return AmbientTinyAsr.getPartial();
        return partial;
    }

    /** Returns the recognized text and resets DONE to IDLE, or null. */
    public static String takeResult() {
        if (ENGINE_TINYASR.equals(activeEngine())) return AmbientTinyAsr.takeResult();
        synchronized (LOCK) {
            if (state != STATE_DONE) return null;
            String value = result == null ? "" : result;
            result = "";
            partial = "";
            state = STATE_IDLE;
            return value;
        }
    }

    /** Returns the last failure and resets ERROR to IDLE, or null. */
    public static String takeError() {
        if (ENGINE_TINYASR.equals(activeEngine())) return AmbientTinyAsr.takeError();
        synchronized (LOCK) {
            if (state != STATE_ERROR) return null;
            String value = error == null ? "" : error;
            error = "";
            partial = "";
            state = STATE_IDLE;
            return value;
        }
    }

    // ------------------------------------------------------------------ models
    public static String listModels(Context context) {
        try {
            if (context == null) return errorJson("No Android activity");
            if (isTinyAsr(context)) return AmbientTinyAsr.listModels(context);
            Context app = context.getApplicationContext();
            File base = baseDir(app);
            if (!base.exists()) base.mkdirs();
            String current = currentModelId(app);
            JSONArray models = new JSONArray();

            List<File> dirs = new ArrayList<File>();
            File[] children = base.listFiles();
            if (children != null) {
                for (File child : children) {
                    if (child == null || !child.isDirectory()) continue;
                    String name = child.getName();
                    if (name == null || name.startsWith(".") || name.endsWith(".tmp")
                            || name.endsWith(".bak"))
                        continue;
                    if (!isValidModel(child)) continue;
                    dirs.add(child);
                }
            }
            Collections.sort(dirs, new Comparator<File>() {
                @Override
                public int compare(File left, File right) {
                    return displayNameForId(left.getName())
                            .compareToIgnoreCase(displayNameForId(right.getName()));
                }
            });
            for (File dir : dirs) {
                String id = dir.getName();
                String language = languageCodeForId(id);
                JSONObject item = new JSONObject();
                item.put("id", id);
                item.put("name", displayNameForId(id));
                item.put("language", language);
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

    /** Returns the built-in lightweight catalog with installed flags. */
    public static String scanCatalog(Context context) {
        try {
            if (context != null && isTinyAsr(context)) return AmbientTinyAsr.scanCatalog(context);
            Context app = context == null ? null : context.getApplicationContext();
            File base = app == null ? null : baseDir(app);
            String current = app == null ? "" : currentModelId(app);
            JSONArray models = new JSONArray();
            for (CatalogSpec spec : CATALOG) {
                JSONObject item = new JSONObject();
                item.put("id", spec.id);
                item.put("name", spec.name);
                item.put("language", spec.language);
                item.put("url", spec.url);
                item.put("sizeBytes", spec.sizeBytes);
                boolean installed = base != null && isValidModel(new File(base, spec.id));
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
            if (isTinyAsr(context)) return AmbientTinyAsr.selectModel(context, id);
            if (isSessionActive()) return errorJson("Stop dictation first");
            if (id == null || !isSafeId(id)) return errorJson("Invalid model id");
            Context app = context.getApplicationContext();
            if (!isValidModel(new File(baseDir(app), id)))
                return errorJson("Model is not installed");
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
            if (isTinyAsr(context)) return AmbientTinyAsr.deleteModel(context, id);
            if (isSessionActive()) return errorJson("Stop dictation first");
            if (id == null || !isSafeId(id)) return errorJson("Invalid model id");
            Context app = context.getApplicationContext();
            File base = baseDir(app);
            File target = new File(base, id);
            if (!isInside(target, base)) return errorJson("Invalid model path");
            if (!target.exists()) return errorJson("Model is not installed");
            deleteRecursively(target);
            if (target.exists()) return errorJson("Could not delete model");
            deleteRecursively(new File(base, id + ".tmp"));
            deleteRecursively(new File(base, id + ".bak"));
            String current = currentModelId(app);
            if (id.equals(current)) {
                SharedPreferences prefs = app.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
                prefs.edit().remove(KEY_CURRENT).apply();
                current = currentModelId(app);
            }
            JSONObject reply = new JSONObject();
            reply.put("ok", true);
            reply.put("current", current);
            return reply.toString();
        } catch (Throwable t) {
            return errorJson(messageOf(t));
        }
    }

    // ------------------------------------------------------------------ model jobs
    public static String startDownload(Context context, String modelId) {
        if (context == null) return errorJson("No Android activity");
        if (isTinyAsr(context)) return AmbientTinyAsr.startDownload(context, modelId);
        if (isSessionActive()) return errorJson("Stop dictation before installing models");
        CatalogSpec spec = catalogById(modelId);
        if (spec == null) return errorJson("Model is not in the catalog");
        Context app = context.getApplicationContext();
        File target = new File(baseDir(app), spec.id);
        if (isValidModel(target))
            return errorJson("Model is already installed");
        Job job = new Job("download", spec.id);
        return launchJob(app, job, spec, null);
    }

    public static String startInstallFromPath(Context context, String path) {
        if (context == null) return errorJson("No Android activity");
        if (isTinyAsr(context)) return AmbientTinyAsr.startInstallFromPath(context, path);
        if (isSessionActive()) return errorJson("Stop dictation before installing models");
        if (path == null || path.trim().isEmpty()) return errorJson("No model path selected");
        File source = new File(path.trim());
        if (!source.exists()) return errorJson("Path does not exist");
        Context app = context.getApplicationContext();
        File base = baseDir(app);
        try {
            if (isInside(source.getCanonicalFile(), base.getCanonicalFile()))
                return errorJson("Model is already inside the app folder");
        } catch (Throwable ignored) {
        }
        String lower = source.getName().toLowerCase(Locale.ROOT);
        if (!source.isDirectory() && !(source.isFile() && lower.endsWith(".zip")))
            return errorJson("Pick a .zip archive or a Vosk model folder");
        Job job = new Job("import", "");
        return launchJob(app, job, null, source.getAbsolutePath());
    }

    public static String pollJob(String jobId) {
        try {
            if (jobId == null) return errorJson("No job id");
            Job job = JOBS.get(jobId);
            if (job == null) {
                String tiny = AmbientTinyAsr.pollJob(jobId);
                return tiny != null ? tiny : errorJson("Job not found");
            }
            JSONObject reply = new JSONObject();
            reply.put("ok", true);
            reply.put("state", job.state);
            reply.put("progress", job.progress);
            reply.put("bytes", job.bytes);
            reply.put("total", job.total);
            reply.put("modelId", job.modelId == null ? "" : job.modelId);
            reply.put("message", job.message == null ? "" : job.message);
            reply.put("error", job.error == null ? "" : job.error);
            if (!"running".equals(job.state))
                JOBS.remove(jobId);
            return reply.toString();
        } catch (Throwable t) {
            return errorJson(messageOf(t));
        }
    }

    public static String cancelJob(String jobId) {
        try {
            if (jobId == null) return errorJson("No job id");
            Job job = JOBS.get(jobId);
            if (job != null) job.cancelled = true;
            AmbientTinyAsr.cancelJob(jobId);
            JSONObject reply = new JSONObject();
            reply.put("ok", true);
            return reply.toString();
        } catch (Throwable t) {
            return errorJson(messageOf(t));
        }
    }

    private static final class Job {
        final String id = UUID.randomUUID().toString();
        final String kind;
        volatile String modelId;
        volatile String state = "running";
        volatile int progress;
        volatile long bytes;
        volatile long total;
        volatile String message = "";
        volatile String error = "";
        volatile boolean cancelled;

        Job(String kind, String modelId) {
            this.kind = kind;
            this.modelId = modelId == null ? "" : modelId;
        }
    }

    private static final class CancelledException extends Exception {
    }

    private static String launchJob(final Context app, final Job job, final CatalogSpec spec,
                                    final String importPath) {
        try {
            JOBS.put(job.id, job);
            Thread thread = new Thread(new Runnable() {
                @Override
                public void run() {
                    runJob(app, job, spec, importPath);
                }
            }, "AmbientVoiceModel");
            thread.setDaemon(true);
            thread.start();
            JSONObject reply = new JSONObject();
            reply.put("ok", true);
            reply.put("jobId", job.id);
            return reply.toString();
        } catch (Throwable t) {
            JOBS.remove(job.id);
            return errorJson(messageOf(t));
        }
    }

    private static void runJob(Context context, Job job, CatalogSpec spec, String importPath) {
        try {
            File base = baseDir(context);
            if (!base.exists() && !base.mkdirs())
                throw new IOException("Cannot create model folder");
            String installedId;
            if ("download".equals(job.kind)) {
                if (spec == null) throw new IOException("Unknown model");
                installedId = downloadSpec(base, spec, job);
            } else {
                File source = new File(importPath);
                if (!source.exists()) throw new IOException("Source no longer exists");
                if (source.isDirectory()) {
                    installedId = installDirectory(base, source, job, 0, 100, true);
                } else {
                    installedId = installZip(base, source, "", job, 0, 100, true);
                }
            }
            if (job.cancelled) throw new CancelledException();
            job.modelId = installedId == null ? "" : installedId;
            job.progress = 100;
            job.message = "Installed: " + displayNameForId(job.modelId);
            job.state = "done";
        } catch (CancelledException ce) {
            job.state = "cancelled";
            job.message = "Cancelled";
        } catch (Throwable t) {
            job.state = "error";
            job.error = messageOf(t);
            job.message = "Install failed";
            Log.e(TAG, "voice model job: " + t);
        }
    }

    private static String downloadSpec(File base, CatalogSpec spec, Job job) throws Exception {
        List<String> sources = new ArrayList<String>();
        for (String mirror : spec.mirrors) {
            if (mirror != null && !mirror.isEmpty()) sources.add(mirror);
        }
        if (spec.url != null && !spec.url.isEmpty()) sources.add(spec.url);
        if (sources.isEmpty()) throw new IOException("No download URL for model");

        Throwable lastError = null;
        for (int i = 0; i < sources.size(); i++) {
            if (job.cancelled) throw new CancelledException();
            String source = sources.get(i);
            try {
                Log.i(TAG, "voice model download: " + spec.id + " from " + source);
                return downloadFromSource(source, base, spec, job);
            } catch (CancelledException ce) {
                throw ce;
            } catch (Throwable t) {
                lastError = t;
                Log.w(TAG, "voice model download failed from " + source + ": " + messageOf(t));
                if (job.cancelled) throw new CancelledException();
                if (i + 1 < sources.size()) {
                    job.message = "Mirror unavailable, trying another server...";
                    job.progress = 0;
                }
            }
        }
        throw new IOException("Could not connect to a model server: " + messageOf(lastError));
    }

    private static String downloadFromSource(String source, File base, CatalogSpec spec, Job job)
            throws Exception {
        File downloadDir = new File(base, ".downloads");
        if (!downloadDir.exists() && !downloadDir.mkdirs())
            throw new IOException("Cannot create download folder");
        File part = new File(downloadDir, spec.id + ".part");
        File zipFile = new File(downloadDir, spec.id + ".zip");
        deleteRecursively(part);
        deleteRecursively(zipFile);
        HttpURLConnection connection = null;
        InputStream input = null;
        OutputStream output = null;
        try {
            connection = (HttpURLConnection) new URL(source).openConnection();
            connection.setConnectTimeout(12000);
            connection.setReadTimeout(15000);
            connection.setInstanceFollowRedirects(true);
            connection.setUseCaches(false);
            connection.setRequestProperty("Accept-Encoding", "identity");
            connection.setRequestProperty("User-Agent", "KuruPlayer/1.0");
            int code = connection.getResponseCode();
            if (code < 200 || code >= 300)
                throw new IOException("Download HTTP " + code);
            long total = connection.getContentLengthLong();
            if (total <= 0L) total = spec.sizeBytes;
            job.total = total;
            job.bytes = 0L;
            job.progress = 0;
            job.message = "Downloading " + spec.name + "...";
            input = connection.getInputStream();
            output = new BufferedOutputStream(new FileOutputStream(part), 65536);
            byte[] buffer = new byte[65536];
            int read;
            while ((read = input.read(buffer)) > 0) {
                if (job.cancelled) throw new CancelledException();
                output.write(buffer, 0, read);
                job.bytes += read;
                if (total > 0L)
                    job.progress = (int) Math.min(70L, job.bytes * 70L / total);
            }
            output.flush();
            closeQuietly(output);
            output = null;
            closeQuietly(input);
            input = null;
            if (job.cancelled) throw new CancelledException();
            if (job.bytes <= 0L) throw new IOException("Downloaded file is empty");
            if (!part.renameTo(zipFile))
                throw new IOException("Cannot store downloaded archive");

            job.message = "Extracting " + spec.name + "...";
            job.progress = 72;
            String installed = installZip(base, zipFile, spec.id, job, 72, 99, false);
            Log.i(TAG, "voice model installed: " + installed + " (" + job.bytes + " bytes from " + source + ")");
            return installed;
        } finally {
            closeQuietly(output);
            closeQuietly(input);
            if (connection != null) {
                try { connection.disconnect(); } catch (Throwable ignored) { }
            }
            deleteRecursively(part);
            deleteRecursively(zipFile);
        }
    }

    private static String installDirectory(File base, File source, Job job,
                                           int progressStart, int progressEnd,
                                           boolean deleteSource) throws Exception {
        String id = sanitizeId(source.getName());
        File temp = new File(base, ".import-" + shortId());
        deleteRecursively(temp);
        if (!temp.mkdirs()) throw new IOException("Cannot create temporary model folder");
        try {
            long total = directorySize(source);
            job.total = total;
            job.bytes = 0L;
            job.progress = progressStart;
            job.message = "Copying " + displayNameForId(id) + "...";
            copyDirectory(source, temp, job, total, progressStart, progressEnd);
            if (job.cancelled) throw new CancelledException();
            normalizeFlatModel(temp);
            if (!isValidModel(temp))
                throw new IOException("Folder is not a Vosk model (am/final.mdl, conf/model.conf, graph/HCLr.fst missing)");
            finalizeModel(base, temp, id);
            job.progress = progressEnd;
            if (deleteSource) deleteRecursively(source);
            return id;
        } finally {
            deleteRecursively(temp);
        }
    }

    private static String installZip(File base, File zipFile, String preferredId, Job job,
                                     int progressStart, int progressEnd,
                                     boolean deleteSource) throws Exception {
        File temp = new File(base, ".import-" + shortId());
        deleteRecursively(temp);
        if (!temp.mkdirs()) throw new IOException("Cannot create temporary model folder");
        ZipFile zip = null;
        try {
            zip = new ZipFile(zipFile);
            String prefix = findZipPrefix(zip);
            String id = preferredId == null || preferredId.isEmpty()
                    ? idFromPrefix(prefix, zipFile)
                    : sanitizeId(preferredId);
            long total = zipUncompressedSize(zip, prefix);
            job.total = total;
            job.bytes = 0L;
            job.progress = progressStart;
            job.message = "Extracting " + displayNameForId(id) + "...";
            extractZipEntries(zip, prefix, temp, job, progressStart, progressEnd, total);
            if (job.cancelled) throw new CancelledException();
            normalizeFlatModel(temp);
            if (!isValidModel(temp))
                throw new IOException("Archive is not a Vosk model (am/final.mdl, conf/model.conf, graph/HCLr.fst missing)");
            finalizeModel(base, temp, id);
            job.progress = progressEnd;
            if (deleteSource) {
                try { zipFile.delete(); } catch (Throwable ignored) { }
            }
            return id;
        } finally {
            if (zip != null) {
                try { zip.close(); } catch (Throwable ignored) { }
            }
            deleteRecursively(temp);
        }
    }

    private static String findZipPrefix(ZipFile zip) {
        // Standard layout first: <prefix>/am/final.mdl.
        Enumeration<? extends ZipEntry> entries = zip.entries();
        while (entries.hasMoreElements()) {
            ZipEntry entry = entries.nextElement();
            String name = normalizeZipName(entry.getName());
            if (name.isEmpty()) continue;
            int marker = name.lastIndexOf("am/final.mdl");
            if (marker >= 0 && (marker == 0 || name.charAt(marker - 1) == '/')) {
                return name.substring(0, marker);
            }
        }
        // Flat layout (rhasspy mirror): <prefix>/final.mdl with HCLr.fst,
        // mfcc.conf and ivector/ next to it. normalizeFlatModel() repacks it.
        entries = zip.entries();
        while (entries.hasMoreElements()) {
            ZipEntry entry = entries.nextElement();
            String name = normalizeZipName(entry.getName());
            if (name.isEmpty() || !name.endsWith("/final.mdl") || name.endsWith("am/final.mdl"))
                continue;
            int slash = name.lastIndexOf('/');
            String before = slash > 0 ? name.substring(0, slash) : "";
            if (!before.endsWith("/am") && !before.contains("/am/"))
                return name.substring(0, slash + 1);
        }
        return "";
    }

    /**
     * Older Vosk zips (the rhasspy mirror) keep the Kaldi files flat:
     * final.mdl, HCLr.fst, Gr.fst, mfcc.conf, word_boundary.int in one folder.
     * Vosk's Java Model expects the split layout am/, conf/, graph/ used by
     * the official archives, so move the files there and add the standard
     * model.conf when the archive has none.
     */
    private static void normalizeFlatModel(File dir) throws IOException {
        if (isValidModel(dir)) return;
        File flatMdl = new File(dir, "final.mdl");
        if (!flatMdl.isFile()) return;
        File am = ensureDir(dir, "am");
        File conf = ensureDir(dir, "conf");
        File graph = ensureDir(dir, "graph");
        File phones = ensureDir(graph, "phones");
        moveInto(flatMdl, new File(am, "final.mdl"));
        for (String name : new String[] { "mfcc.conf", "model.conf" }) {
            File f = new File(dir, name);
            if (f.isFile()) moveInto(f, new File(conf, name));
        }
        File modelConf = new File(conf, "model.conf");
        if (!modelConf.isFile()) {
            writeText(modelConf,
                    "--min-active=200\n" +
                    "--max-active=3000\n" +
                    "--beam=10.0\n" +
                    "--lattice-beam=2.0\n" +
                    "--acoustic-scale=1.0\n" +
                    "--frame-subsampling-factor=3\n" +
                    "--endpoint.silence-phones=1:2:3:4:5:6:7:8:9:10\n" +
                    "--endpoint.rule2.min-trailing-silence=0.5\n" +
                    "--endpoint.rule3.min-trailing-silence=1.0\n" +
                    "--endpoint.rule4.min-trailing-silence=2.0\n");
        }
        for (String name : new String[] { "HCLr.fst", "Gr.fst", "words.txt", "phones.txt", "disambig_tid.int" }) {
            File f = new File(dir, name);
            if (f.isFile()) moveInto(f, new File(graph, name));
        }
        File wordBoundary = new File(dir, "word_boundary.int");
        if (wordBoundary.isFile())
            moveInto(wordBoundary, new File(phones, "word_boundary.int"));
        Log.i(TAG, "voice model normalized from flat layout: " + dir.getAbsolutePath());
    }

    private static File ensureDir(File parent, String name) throws IOException {
        File dir = new File(parent, name);
        if (!dir.exists() && !dir.mkdirs())
            throw new IOException("Cannot create " + dir);
        return dir;
    }

    private static void moveInto(File source, File target) throws IOException {
        if (target.exists()) deleteRecursively(target);
        File parent = target.getParentFile();
        if (parent != null && !parent.exists() && !parent.mkdirs())
            throw new IOException("Cannot create " + parent);
        if (source.renameTo(target)) return;
        InputStream in = null;
        OutputStream out = null;
        try {
            in = new BufferedInputStream(new FileInputStream(source), 65536);
            out = new BufferedOutputStream(new FileOutputStream(target), 65536);
            byte[] buffer = new byte[65536];
            int read;
            while ((read = in.read(buffer)) > 0) out.write(buffer, 0, read);
        } finally {
            closeQuietly(out);
            closeQuietly(in);
        }
        source.delete();
    }

    private static void writeText(File file, String text) throws IOException {
        FileOutputStream out = null;
        try {
            out = new FileOutputStream(file);
            out.write(text.getBytes("UTF-8"));
        } finally {
            closeQuietly(out);
        }
    }

    private static String idFromPrefix(String prefix, File zipFile) {
        if (prefix != null && !prefix.isEmpty()) {
            String trimmed = prefix;
            while (trimmed.endsWith("/")) trimmed = trimmed.substring(0, trimmed.length() - 1);
            int slash = trimmed.lastIndexOf('/');
            String leaf = slash >= 0 ? trimmed.substring(slash + 1) : trimmed;
            if (!leaf.isEmpty()) return sanitizeId(leaf);
        }
        return sanitizeId(zipFile.getName());
    }

    private static long zipUncompressedSize(ZipFile zip, String prefix) {
        long total = 0L;
        Enumeration<? extends ZipEntry> entries = zip.entries();
        while (entries.hasMoreElements()) {
            ZipEntry entry = entries.nextElement();
            if (entry.isDirectory()) continue;
            String name = normalizeZipName(entry.getName());
            if (name.isEmpty() || name.startsWith("__MACOSX/") || name.endsWith(".DS_Store"))
                continue;
            if (prefix != null && !prefix.isEmpty()) {
                if (!name.startsWith(prefix)) continue;
            }
            long size = entry.getSize();
            if (size > 0L) total += size;
        }
        return total;
    }

    private static void extractZipEntries(ZipFile zip, String prefix, File target,
                                          Job job, int progressStart, int progressEnd,
                                          long total) throws Exception {
        String root = target.getCanonicalPath() + File.separator;
        Enumeration<? extends ZipEntry> entries = zip.entries();
        byte[] buffer = new byte[65536];
        while (entries.hasMoreElements()) {
            if (job.cancelled) throw new CancelledException();
            ZipEntry entry = entries.nextElement();
            String name = normalizeZipName(entry.getName());
            if (prefix != null && !prefix.isEmpty()) {
                if (!name.startsWith(prefix)) continue;
                name = name.substring(prefix.length());
            }
            if (name.isEmpty() || name.startsWith("__MACOSX/") || name.endsWith(".DS_Store"))
                continue;
            if (name.startsWith("/") || name.contains(".."))
                continue;
            File out = new File(target, name);
            String canonical = out.getCanonicalPath();
            if (!canonical.equals(target.getCanonicalPath()) && !canonical.startsWith(root))
                continue;
            if (entry.isDirectory()) {
                if (!out.exists() && !out.mkdirs())
                    throw new IOException("Cannot create " + out);
                continue;
            }
            File parent = out.getParentFile();
            if (parent != null && !parent.exists() && !parent.mkdirs())
                throw new IOException("Cannot create " + parent);
            InputStream in = null;
            OutputStream os = null;
            try {
                in = new BufferedInputStream(zip.getInputStream(entry), 65536);
                os = new BufferedOutputStream(new FileOutputStream(out), 65536);
                int read;
                while ((read = in.read(buffer)) > 0) {
                    if (job.cancelled) throw new CancelledException();
                    os.write(buffer, 0, read);
                    job.bytes += read;
                    if (total > 0L)
                        job.progress = progressStart + (int) Math.min(progressEnd - progressStart,
                                job.bytes * (progressEnd - progressStart) / total);
                }
            } finally {
                closeQuietly(os);
                closeQuietly(in);
            }
        }
    }

    private static void copyDirectory(File source, File target, Job job, long total,
                                      int progressStart, int progressEnd) throws Exception {
        File[] children = source.listFiles();
        if (children == null) return;
        if (!target.exists() && !target.mkdirs())
            throw new IOException("Cannot create " + target);
        for (File child : children) {
            if (job.cancelled) throw new CancelledException();
            String name = child.getName();
            if (".ready".equals(name) || ".DS_Store".equals(name)) continue;
            File out = new File(target, name);
            if (child.isDirectory()) {
                copyDirectory(child, out, job, total, progressStart, progressEnd);
            } else if (child.isFile()) {
                InputStream in = null;
                OutputStream os = null;
                try {
                    in = new BufferedInputStream(new FileInputStream(child), 65536);
                    os = new BufferedOutputStream(new FileOutputStream(out), 65536);
                    byte[] buffer = new byte[65536];
                    int read;
                    while ((read = in.read(buffer)) > 0) {
                        if (job.cancelled) throw new CancelledException();
                        os.write(buffer, 0, read);
                        job.bytes += read;
                        if (total > 0L)
                            job.progress = progressStart + (int) Math.min(progressEnd - progressStart,
                                    job.bytes * (progressEnd - progressStart) / total);
                    }
                } finally {
                    closeQuietly(os);
                    closeQuietly(in);
                }
            }
        }
    }

    private static void finalizeModel(File base, File tempDir, String id) throws IOException {
        if (!base.exists() && !base.mkdirs())
            throw new IOException("Cannot create model folder");
        writeMarker(tempDir);
        File target = new File(base, id);
        File backup = new File(base, id + ".bak");
        deleteRecursively(backup);
        if (target.exists()) {
            if (!target.renameTo(backup))
                throw new IOException("Cannot replace existing model " + id);
        }
        if (!tempDir.renameTo(target)) {
            if (backup.exists()) backup.renameTo(target);
            throw new IOException("Cannot move model into app folder");
        }
        deleteRecursively(backup);
    }

    private static void writeMarker(File dir) throws IOException {
        FileOutputStream marker = new FileOutputStream(new File(dir, MODEL_MARKER));
        try {
            marker.write('1');
        } finally {
            closeQuietly(marker);
        }
    }

    // ------------------------------------------------------------------ current session
    private static boolean isSessionActive() {
        Thread t = worker;
        return t != null && t.isAlive();
    }

    private static void runSession(Context context) {
        Model model = null;
        Recognizer recognizer = null;
        AudioRecord recorder = null;
        StringBuilder finals = new StringBuilder();
        int finalState = STATE_IDLE;
        String failure = "";

        try {
            String modelId = currentModelId(context);
            if (modelId == null || modelId.isEmpty())
                throw new IOException("No Vosk model installed. Open Speech input language and install a Vosk model.");
            File modelDir = new File(baseDir(context), modelId);
            if (!isValidModel(modelDir))
                throw new IOException("Selected Vosk model is not installed: " + modelId);
            if (cancelRequested) {
                finalState = STATE_IDLE;
                return;
            }

            state = STATE_LOADING;
            model = new Model(modelDir.getAbsolutePath());
            if (cancelRequested) {
                finalState = STATE_IDLE;
                return;
            }

            recognizer = new Recognizer(model, SAMPLE_RATE);
            if (cancelRequested) {
                finalState = STATE_IDLE;
                return;
            }

            recorder = createRecorder();
            if (recorder == null) throw new IOException("microphone unavailable");
            recorder.startRecording();
            if (recorder.getRecordingState() != AudioRecord.RECORDSTATE_RECORDING)
                throw new IOException("microphone did not start");

            state = STATE_LISTENING;
            partial = "";

            byte[] buffer = new byte[4096];
            while (!stopRequested && !cancelRequested) {
                int count = recorder.read(buffer, 0, buffer.length);
                if (count < 0) throw new IOException("microphone read failed (" + count + ")");
                if (count == 0) continue;

                boolean endOfUtterance = recognizer.acceptWaveForm(buffer, count);
                if (endOfUtterance) {
                    appendChunk(finals, extractText(recognizer.getResult(), "text"));
                }
                String current = extractText(recognizer.getPartialResult(), "partial");
                partial = joinPreview(finals.toString(), current);
            }

            if (cancelRequested) {
                finalState = STATE_IDLE;
                return;
            }

            state = STATE_FINISHING;
            try {
                appendChunk(finals, extractText(recognizer.getFinalResult(), "text"));
            } catch (Throwable finalError) {
                // Keep complete utterances collected before the failure.
            }
            result = finals.toString().trim();
            finalState = STATE_DONE;
        } catch (Throwable t) {
            if (cancelRequested) {
                finalState = STATE_IDLE;
            } else {
                failure = t.getMessage() == null ? t.toString() : t.getMessage();
                finalState = STATE_ERROR;
            }
        } finally {
            // Release every native resource and microphone before the UI can
            // observe DONE / IDLE / ERROR, so idle never holds the model.
            if (recorder != null) {
                try { recorder.stop(); } catch (Throwable ignored) { }
                try { recorder.release(); } catch (Throwable ignored) { }
            }
            if (recognizer != null) {
                try { recognizer.close(); } catch (Throwable ignored) { }
            }
            if (model != null) {
                try { model.close(); } catch (Throwable ignored) { }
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

    private static File ensureBuiltinModel(Context context) throws IOException {
        File base = baseDir(context);
        File modelDir = new File(base, MODEL_NAME);
        File marker = new File(modelDir, MODEL_MARKER);
        if (marker.isFile() && isValidModel(modelDir)) {
            return modelDir;
        }

        File tempDir = new File(base, MODEL_NAME + ".tmp");
        deleteRecursively(tempDir);
        if (!base.exists() && !base.mkdirs())
            throw new IOException("cannot create model folder");
        if (!tempDir.mkdirs())
            throw new IOException("cannot create model temp folder");

        ZipInputStream zip = null;
        try {
            InputStream raw = context.getAssets().open(MODEL_ASSET);
            zip = new ZipInputStream(new BufferedInputStream(raw, 65536));
            byte[] buffer = new byte[65536];
            ZipEntry entry;
            String prefix = MODEL_NAME + "/";
            while ((entry = zip.getNextEntry()) != null) {
                if (cancelRequested) throw new IOException("cancelled");

                String name = entry.getName().replace('\\', '/');
                if (name.startsWith(prefix)) name = name.substring(prefix.length());
                if (name.length() == 0) {
                    zip.closeEntry();
                    continue;
                }
                if (name.startsWith("/") || name.contains("..")) {
                    zip.closeEntry();
                    continue;
                }

                File out = new File(tempDir, name);
                if (entry.isDirectory()) {
                    if (!out.exists() && !out.mkdirs())
                        throw new IOException("cannot create " + out);
                } else {
                    File parent = out.getParentFile();
                    if (parent != null && !parent.exists() && !parent.mkdirs())
                        throw new IOException("cannot create " + parent);
                    OutputStream fos = new FileOutputStream(out);
                    try {
                        int read;
                        while ((read = zip.read(buffer)) > 0) {
                            if (cancelRequested) throw new IOException("cancelled");
                            fos.write(buffer, 0, read);
                        }
                    } finally {
                        try { fos.close(); } catch (Throwable ignored) { }
                    }
                }
                zip.closeEntry();
            }
        } finally {
            if (zip != null) {
                try { zip.close(); } catch (Throwable ignored) { }
            }
        }

        if (cancelRequested) throw new IOException("cancelled");
        deleteRecursively(modelDir);
        if (!tempDir.renameTo(modelDir))
            throw new IOException("cannot finalize model folder");
        writeMarker(modelDir);
        return modelDir;
    }

    // ------------------------------------------------------------------ helpers
    private static Context appContext(Context context) {
        return context.getApplicationContext();
    }

    private static File baseDir(Context context) {
        return new File(appContext(context).getFilesDir(), "vosk");
    }

    private static String currentModelId(Context context) {
        SharedPreferences prefs = appContext(context).getSharedPreferences(PREFS, Context.MODE_PRIVATE);
        File base = baseDir(context);
        String id = prefs.getString(KEY_CURRENT, "");
        if (id != null && isSafeId(id) && isValidModel(new File(base, id))) return id;

        // No built-in Vosk model is bundled any more: fall back to the first
        // installed model, or to an empty id when none is installed.
        File[] children = base.listFiles();
        if (children != null) {
            List<File> valid = new ArrayList<File>();
            for (File child : children) {
                if (child != null && child.isDirectory() && !child.getName().startsWith(".")
                        && isValidModel(child)) valid.add(child);
            }
            Collections.sort(valid, new Comparator<File>() {
                @Override
                public int compare(File left, File right) {
                    return left.getName().compareToIgnoreCase(right.getName());
                }
            });
            if (!valid.isEmpty()) return valid.get(0).getName();
        }
        return "";
    }

    private static CatalogSpec catalogById(String id) {
        if (id == null) return null;
        for (CatalogSpec spec : CATALOG) {
            if (spec.id.equals(id)) return spec;
        }
        return null;
    }

    private static String displayNameForId(String id) {
        if (id == null) return "";
        CatalogSpec spec = catalogById(id);
        if (spec != null) return spec.name;
        String language = languageCodeForId(id);
        for (String[] alias : LANGUAGE_ALIASES) {
            if (alias[0].equals(language)) return alias[1];
        }
        return id;
    }

    private static String languageCodeForId(String id) {
        if (id == null) return "";
        CatalogSpec spec = catalogById(id);
        if (spec != null) return spec.language;
        String low = id.toLowerCase(Locale.ROOT);
        for (String[] alias : LANGUAGE_ALIASES) {
            String code = alias[0];
            if (low.equals("vosk-model-small-" + code) || low.startsWith("vosk-model-small-" + code + "-")
                    || low.contains("-" + code + "-") || low.endsWith("-" + code)) {
                return code;
            }
        }
        return "";
    }

    private static boolean isSafeId(String id) {
        if (id == null || id.isEmpty() || ".".equals(id) || "..".equals(id)) return false;
        for (int i = 0; i < id.length(); i++) {
            char c = id.charAt(i);
            boolean ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')
                    || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-';
            if (!ok) return false;
        }
        return !id.startsWith(".");
    }

    private static String sanitizeId(String raw) {
        String value = raw == null ? "" : raw.trim();
        int slash = Math.max(value.lastIndexOf('/'), value.lastIndexOf('\\'));
        if (slash >= 0 && slash + 1 < value.length()) value = value.substring(slash + 1);
        if (value.toLowerCase(Locale.ROOT).endsWith(".zip"))
            value = value.substring(0, value.length() - 4);
        StringBuilder out = new StringBuilder();
        for (int i = 0; i < value.length(); i++) {
            char c = value.charAt(i);
            boolean ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')
                    || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-';
            out.append(ok ? c : '_');
        }
        String result = out.toString();
        while (result.startsWith(".")) result = result.substring(1);
        if (result.isEmpty()) result = "imported-model";
        if (result.length() > 96) result = result.substring(0, 96);
        return result;
    }

    private static String shortId() {
        return UUID.randomUUID().toString().replace("-", "").substring(0, 10);
    }

    private static boolean isValidModel(File dir) {
        return dir != null && dir.isDirectory()
                && new File(dir, "am/final.mdl").isFile()
                && new File(dir, "conf/model.conf").isFile()
                && new File(dir, "graph/HCLr.fst").isFile();
    }

    private static boolean isInside(File target, File base) throws IOException {
        String root = base.getCanonicalPath();
        String path = target.getCanonicalPath();
        return path.equals(root) || path.startsWith(root + File.separator);
    }

    private static long builtinAssetSize(Context context) {
        AssetFileDescriptor fd = null;
        try {
            fd = context.getAssets().openFd(MODEL_ASSET);
            return fd.getLength();
        } catch (Throwable ignored) {
            return 0L;
        } finally {
            if (fd != null) {
                try { fd.close(); } catch (Throwable ignored) { }
            }
        }
    }

    private static long directorySize(File file) {
        if (file == null || !file.exists()) return 0L;
        if (file.isFile()) return Math.max(0L, file.length());
        long total = 0L;
        File[] children = file.listFiles();
        if (children != null) {
            for (File child : children) total += directorySize(child);
        }
        return total;
    }

    private static String normalizeZipName(String name) {
        if (name == null) return "";
        String value = name.replace('\\', '/');
        while (value.startsWith("/")) value = value.substring(1);
        return value;
    }

    private static void deleteRecursively(File file) {
        if (file == null || !file.exists()) return;
        File[] children = file.listFiles();
        if (children != null) {
            for (File child : children) deleteRecursively(child);
        }
        file.delete();
    }

    private static JSONObject okJson() {
        JSONObject reply = new JSONObject();
        try { reply.put("ok", true); } catch (Throwable ignored) { }
        return reply;
    }

    private static String errorJson(String message) {
        JSONObject reply = new JSONObject();
        try {
            reply.put("ok", false);
            reply.put("error", message == null ? "error" : message);
        } catch (Throwable ignored) { }
        return reply.toString();
    }

    private static String messageOf(Throwable t) {
        if (t == null) return "error";
        String message = t.getMessage();
        return message == null || message.isEmpty() ? t.getClass().getSimpleName() : message;
    }

    private static void closeQuietly(InputStream in) {
        if (in != null) {
            try { in.close(); } catch (Throwable ignored) { }
        }
    }

    private static void closeQuietly(OutputStream out) {
        if (out != null) {
            try { out.close(); } catch (Throwable ignored) { }
        }
    }

    private static AudioRecord createRecorder() {
        int min = AudioRecord.getMinBufferSize(
                SAMPLE_RATE, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT);
        int bufferSize = Math.max(8192, min > 0 ? min * 2 : 8192);
        int[] sources = {
                MediaRecorder.AudioSource.VOICE_RECOGNITION,
                MediaRecorder.AudioSource.MIC
        };
        for (int source : sources) {
            AudioRecord record = null;
            try {
                record = new AudioRecord(source, SAMPLE_RATE,
                        AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT, bufferSize);
                if (record.getState() == AudioRecord.STATE_INITIALIZED) return record;
                record.release();
            } catch (Throwable t) {
                if (record != null) {
                    try { record.release(); } catch (Throwable ignored) { }
                }
            }
        }
        return null;
    }

    private static String extractText(String json, String key) {
        if (json == null) return "";
        try {
            JSONObject object = new JSONObject(json);
            String value = object.optString(key, "");
            return value == null ? "" : value.trim();
        } catch (Throwable t) {
            return "";
        }
    }

    private static void appendChunk(StringBuilder builder, String chunk) {
        if (chunk == null) return;
        chunk = chunk.trim();
        if (chunk.length() == 0) return;
        if (builder.length() > 0) builder.append(' ');
        builder.append(chunk);
    }

    private static String joinPreview(String finalized, String current) {
        String a = finalized == null ? "" : finalized.trim();
        String b = current == null ? "" : current.trim();
        if (a.length() == 0) return b;
        if (b.length() == 0) return a;
        return a + " " + b;
    }
}
