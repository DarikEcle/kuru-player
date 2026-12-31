import android.content.Context;

import org.json.JSONObject;

import java.io.BufferedInputStream;
import java.io.BufferedOutputStream;
import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;

/**
 * On-demand download manager for Mozilla Firefox Translations models
 * (MPL-2.0, Firefox Remote Settings registry snapshot 2026-09-12). One directory
 * per English-centric direction (files/translate/&lt;from&gt;-&lt;to&gt;/).
 * Actual inference is done by DuckDuckGo translate-kit (Bergamot) in
 * AmbientAutoSubs.
 */
public final class AmbientTranslateModels {
    private static final String TAG = "KuruPlayer";
    private static final String PREFS = "kuruplayer_translate";
    private static final String[] SUPPORTED = { "en", "ru", "es", "fr", "it", "pt", "ja" };

    private static final Map<String, Job> JOBS = new ConcurrentHashMap<String, Job>();

    private AmbientTranslateModels() {
    }

    private static final class Job {
        final String id = "tm" + Long.toString(System.nanoTime(), 36);
        final String from;
        final String to;
        volatile String state = "running";
        volatile String message = "Starting...";
        volatile String error = "";
        volatile int progress;
        volatile long bytes;
        volatile long total;
        volatile boolean cancelled;

        Job(String from, String to) {
            this.from = from;
            this.to = to;
        }
    }

    private static final class CancelledException extends Exception {
    }

    static boolean isSupported(String code) {
        if (code == null) return false;
        String low = code.toLowerCase(Locale.ROOT);
        for (String s : SUPPORTED) if (s.equals(low)) return true;
        return false;
    }

    static String baseCode(String code) {
        if (code == null) return "";
        String low = code.toLowerCase(Locale.ROOT);
        int dash = low.indexOf('-');
        return dash > 0 ? low.substring(0, dash) : low;
    }

    /** Row from AmbientTranslateCatalog.PAIRS for from->to, or null. */
    static String[] find(String from, String to) {
        if (from == null || to == null) return null;
        String f = baseCode(from);
        String t = baseCode(to);
        for (String[] row : AmbientTranslateCatalog.PAIRS) {
            if (row[0].equals(f) && row[1].equals(t)) return row;
        }
        return null;
    }

    static File dir(Context context, String from, String to) {
        return new File(new File(context.getApplicationContext().getFilesDir(), "translate"),
                baseCode(from) + "-" + baseCode(to));
    }

    static boolean isBundled(String from, String to) {
        return "en".equals(baseCode(from)) && "ru".equals(baseCode(to));
    }

    private static boolean filesInstalled(Context context, String from, String to) {
        String[] row = find(from, to);
        if (context == null || row == null) return false;
        File d = dir(context, from, to);
        File model = new File(d, row[2]);
        File lex = new File(d, row[5]);
        File v1 = new File(d, row[8]);
        if (!model.isFile() || model.length() != Long.parseLong(row[4])) return false;
        if (!lex.isFile() || lex.length() != Long.parseLong(row[7])) return false;
        if (!v1.isFile() || v1.length() != Long.parseLong(row[10])) return false;
        if (row[11] != null && !row[11].isEmpty()) {
            File v2 = new File(d, row[11]);
            if (!v2.isFile() || v2.length() != Long.parseLong(row[13])) return false;
        }
        return true;
    }

    static boolean isPairInstalled(Context context, String from, String to) {
        if (context == null || find(from, to) == null) return false;
        return isBundled(from, to) || filesInstalled(context, from, to);
    }

    /** Extracts the bundled en->ru Firefox model from StreamingAssets on first use. */
    private static boolean ensureBundledInstalled(Context context, String from, String to) {
        if (!isBundled(from, to)) return false;
        if (filesInstalled(context, from, to)) return true;
        String[] row = find(from, to);
        if (row == null) return false;
        File base = new File(context.getApplicationContext().getFilesDir(), "translate");
        if (!base.exists() && !base.mkdirs()) return false;
        File tmp = new File(base, "en-ru.tmp");
        deleteRecursively(tmp);
        if (!tmp.mkdirs()) return false;
        String[] names = new String[] { row[2], row[5], row[8] };
        try {
            byte[] buffer = new byte[65536];
            for (String name : names) {
                InputStream in = context.getAssets().open("translate/en-ru/" + name);
                OutputStream out = new BufferedOutputStream(new FileOutputStream(new File(tmp, name)), 65536);
                try {
                    int read;
                    while ((read = in.read(buffer)) > 0) out.write(buffer, 0, read);
                    out.flush();
                } finally {
                    try { out.close(); } catch (Throwable ignored) { }
                    try { in.close(); } catch (Throwable ignored) { }
                }
            }
            File target = dir(context, from, to);
            deleteRecursively(target);
            if (!tmp.renameTo(target)) {
                deleteRecursively(tmp);
                return false;
            }
            return true;
        } catch (Throwable t) {
            deleteRecursively(tmp);
            return false;
        }
    }

    static long pairSizeBytes(String from, String to) {
        String[] row = find(from, to);
        if (row == null) return 0L;
        long total = Long.parseLong(row[4]) + Long.parseLong(row[7]) + Long.parseLong(row[10]);
        if (row[11] != null && !row[11].isEmpty()) total += Long.parseLong(row[13]);
        return total;
    }

    /** Absolute paths for translate-kit: {model, lex, vocab1, vocab2 or ""}. */
    static String[] resolvePaths(Context context, String from, String to) {
        String[] row = find(from, to);
        if (context == null || row == null) return null;
        if (isBundled(from, to) && !filesInstalled(context, from, to))
            ensureBundledInstalled(context, from, to);
        if (!filesInstalled(context, from, to)) return null;
        File d = dir(context, from, to);
        return new String[] {
                new File(d, row[2]).getAbsolutePath(),
                new File(d, row[5]).getAbsolutePath(),
                new File(d, row[8]).getAbsolutePath(),
                (row[11] == null || row[11].isEmpty()) ? "" : new File(d, row[11]).getAbsolutePath()
        };
    }

    public static String modelStatus(Context context, String from, String to) {
        try {
            if (context == null) return errorJson("No Android activity");
            String f = baseCode(from);
            String t = baseCode(to);
            String[] row = find(f, t);
            JSONObject o = new JSONObject();
            o.put("ok", row != null);
            if (row == null) {
                o.put("error", "Unsupported translation pair: " + f + "->" + t);
                return o.toString();
            }
            o.put("from", f);
            o.put("to", t);
            o.put("installed", isPairInstalled(context, f, t));
            o.put("sizeBytes", pairSizeBytes(f, t));
            return o.toString();
        } catch (Throwable e) {
            return errorJson(messageOf(e));
        }
    }

    public static String startDownload(final Context context, String from, String to) {
        try {
            if (context == null) return errorJson("No Android activity");
            final String f = baseCode(from);
            final String t = baseCode(to);
            final String[] row = find(f, t);
            if (row == null) return errorJson("Unsupported translation pair: " + f + "->" + t);
            if (isPairInstalled(context, f, t)) return errorJson("Translation model is already installed");
            if (isBundled(f, t)) return errorJson("Translation model is built in");
            final Context app = context.getApplicationContext();
            final Job job = new Job(f, t);
            job.total = pairSizeBytes(f, t);
            JOBS.put(job.id, job);
            new Thread(new Runnable() {
                @Override
                public void run() {
                    runDownload(app, job, row);
                }
            }, "AmbientTranslateDownload").start();
            JSONObject o = new JSONObject();
            o.put("ok", true);
            o.put("jobId", job.id);
            o.put("state", job.state);
            return o.toString();
        } catch (Throwable e) {
            return errorJson(messageOf(e));
        }
    }

    private static void runDownload(Context app, Job job, String[] row) {
        try {
            File base = new File(app.getFilesDir(), "translate");
            if (!base.exists() && !base.mkdirs()) throw new IOException("cannot create translate folder");
            File tmp = new File(base, job.from + "-" + job.to + ".tmp");
            deleteRecursively(tmp);
            if (!tmp.mkdirs()) throw new IOException("cannot create temp folder");
            File target = dir(app, job.from, job.to);
            try {
                String[][] files = new String[][] {
                        { row[2], row[3], row[4] },
                        { row[5], row[6], row[7] },
                        { row[8], row[9], row[10] }
                };
                List<String[]> list = new ArrayList<String[]>();
                for (String[] x : files) list.add(x);
                if (row[11] != null && !row[11].isEmpty()) {
                    list.add(new String[] { row[11], row[12], row[13] });
                }
                long done = 0L;
                for (String[] item : list) {
                    if (job.cancelled) throw new CancelledException();
                    long expected = Long.parseLong(item[2]);
                    job.message = "Downloading " + item[0] + "...";
                    long got = download(item[1], new File(tmp, item[0]), expected, job, done);
                    done += got;
                    if (new File(tmp, item[0]).length() != expected && expected > 0)
                        throw new IOException("size mismatch: " + item[0]);
                }
                deleteRecursively(target);
                if (!tmp.renameTo(target)) throw new IOException("cannot finalize translation model");
                job.bytes = job.total;
                job.progress = 100;
                job.state = "done";
                job.message = "Installed";
            } finally {
                deleteRecursively(tmp);
            }
        } catch (CancelledException ce) {
            job.state = "cancelled";
            job.message = "Cancelled";
        } catch (Throwable e) {
            job.state = "error";
            job.error = messageOf(e);
            job.message = "Failed";
        }
    }

    private static long download(String urlText, File target, long expected, Job job, long baseDone)
            throws Exception {
        HttpURLConnection conn = null;
        InputStream in = null;
        OutputStream out = null;
        try {
            URL url = new URL(urlText);
            conn = (HttpURLConnection) url.openConnection();
            conn.setConnectTimeout(20000);
            conn.setReadTimeout(40000);
            conn.setInstanceFollowRedirects(true);
            conn.setRequestProperty("User-Agent", "KuruPlayer/1.0");
            conn.setRequestProperty("Accept-Encoding", "identity");
            int code = conn.getResponseCode();
            if (code != HttpURLConnection.HTTP_OK)
                throw new IOException("HTTP " + code + " for " + target.getName());
            in = new BufferedInputStream(conn.getInputStream(), 65536);
            out = new BufferedOutputStream(new FileOutputStream(target), 65536);
            byte[] buffer = new byte[65536];
            long readTotal = 0L;
            long lastUpdate = 0L;
            int read;
            while ((read = in.read(buffer)) > 0) {
                if (job.cancelled) throw new CancelledException();
                out.write(buffer, 0, read);
                readTotal += read;
                long now = System.currentTimeMillis();
                if (now - lastUpdate > 150L) {
                    lastUpdate = now;
                    job.bytes = baseDone + readTotal;
                    job.progress = job.total > 0
                            ? (int) Math.min(100L, job.bytes * 100L / job.total) : 0;
                }
            }
            out.flush();
            job.bytes = baseDone + readTotal;
            job.progress = job.total > 0 ? (int) Math.min(100L, job.bytes * 100L / job.total) : 0;
            return readTotal;
        } finally {
            try { if (out != null) out.close(); } catch (Throwable ignored) { }
            try { if (in != null) in.close(); } catch (Throwable ignored) { }
            if (conn != null) conn.disconnect();
        }
    }

    /**
     * Installs a translation pair from a folder on the device. The folder must
     * contain the Mozilla model files named as in the registry, e.g.
     * model.enru.intgemm.alphas.bin, lex.50.50.enru.s2t.bin, vocab.enru.spm.
     */
    public static String startImportFromFolder(final Context context, String folderPath) {
        try {
            if (context == null) return errorJson("No Android activity");
            if (folderPath == null || folderPath.trim().isEmpty())
                return errorJson("No folder selected");
            final File folder = new File(folderPath.trim());
            if (!folder.isDirectory()) return errorJson("Folder is not available");

            String code = "";
            File[] children = folder.listFiles();
            if (children != null) {
                for (File f : children) {
                    if (f == null || !f.isFile()) continue;
                    String name = f.getName().toLowerCase(Locale.ROOT);
                    if (name.startsWith("model.") && name.endsWith(".bin")) {
                        String rest = name.substring("model.".length());
                        int dot = rest.indexOf('.');
                        String candidate = dot > 0 ? rest.substring(0, dot) : "";
                        if (candidate.length() == 4) { code = candidate; break; }
                    }
                }
            }
            if (code.length() != 4)
                return errorJson("No model.<xx><yy>.intgemm...bin file found in the folder");
            String from = code.substring(0, 2);
            String to = code.substring(2, 4);
            final String[] row = find(from, to);
            if (row == null)
                return errorJson("Unsupported translation pair: " + from + "->" + to);

            final File model = new File(folder, row[2]);
            final File lex = new File(folder, row[5]);
            final File v1 = new File(folder, row[8]);
            if (!model.isFile() || !lex.isFile() || !v1.isFile())
                return errorJson("Folder must contain " + row[2] + ", " + row[5] + ", " + row[8]);
            final File v2 = (row[11] != null && !row[11].isEmpty()) ? new File(folder, row[11]) : null;
            if (v2 != null && !v2.isFile())
                return errorJson("Folder must contain " + row[11]);

            final Context app = context.getApplicationContext();
            if (isPairInstalled(app, from, to) && !filesInstalled(app, from, to))
                ensureBundledInstalled(app, from, to);
            final Job job = new Job(from, to);
            job.total = model.length() + lex.length() + v1.length() + (v2 != null ? v2.length() : 0);
            JOBS.put(job.id, job);
            new Thread(new Runnable() {
                @Override
                public void run() {
                    runImportFolder(app, job, row, model, lex, v1, v2);
                }
            }, "AmbientTranslateImport").start();
            JSONObject o = new JSONObject();
            o.put("ok", true);
            o.put("jobId", job.id);
            o.put("state", job.state);
            return o.toString();
        } catch (Throwable t) {
            return errorJson(messageOf(t));
        }
    }

    private static void runImportFolder(Context app, Job job, String[] row,
                                        File model, File lex, File v1, File v2) {
        try {
            File base = new File(app.getFilesDir(), "translate");
            if (!base.exists() && !base.mkdirs()) throw new IOException("cannot create translate folder");
            File tmp = new File(base, job.from + "-" + job.to + ".tmp");
            deleteRecursively(tmp);
            if (!tmp.mkdirs()) throw new IOException("cannot create temp folder");
            File target = dir(app, job.from, job.to);
            try {
                long done = 0L;
                File[] sources = v2 == null ? new File[] { model, lex, v1 } : new File[] { model, lex, v1, v2 };
                String[] names = v2 == null
                        ? new String[] { row[2], row[5], row[8] }
                        : new String[] { row[2], row[5], row[8], row[11] };
                for (int i = 0; i < sources.length; i++) {
                    if (job.cancelled) throw new CancelledException();
                    job.message = "Copying " + names[i] + "...";
                    InputStream in = new BufferedInputStream(new java.io.FileInputStream(sources[i]), 65536);
                    OutputStream out = new BufferedOutputStream(new FileOutputStream(new File(tmp, names[i])), 65536);
                    try {
                        byte[] buf = new byte[65536];
                        int read;
                        while ((read = in.read(buf)) > 0) {
                            if (job.cancelled) throw new CancelledException();
                            out.write(buf, 0, read);
                            done += read;
                            job.bytes = done;
                            job.progress = job.total > 0 ? (int) Math.min(100L, done * 100L / job.total) : 0;
                        }
                        out.flush();
                    } finally {
                        try { out.close(); } catch (Throwable ignored) { }
                        try { in.close(); } catch (Throwable ignored) { }
                    }
                }
                deleteRecursively(target);
                if (!tmp.renameTo(target)) throw new IOException("cannot finalize imported model");
                job.bytes = job.total;
                job.progress = 100;
                job.state = "done";
                job.message = "Installed";
            } finally {
                deleteRecursively(tmp);
            }
        } catch (CancelledException ce) {
            job.state = "cancelled";
            job.message = "Cancelled";
        } catch (Throwable e) {
            job.state = "error";
            job.error = messageOf(e);
            job.message = "Failed";
        }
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
            o.put("from", job.from);
            o.put("to", job.to);
            if (!"running".equals(job.state)) JOBS.remove(jobId);
            return o.toString();
        } catch (Throwable e) {
            return errorJson(messageOf(e));
        }
    }

    public static String cancelJob(String jobId) {
        try {
            if (jobId == null) return errorJson("No job id");
            Job job = JOBS.get(jobId);
            if (job != null) job.cancelled = true;
            return "{\"ok\":true}";
        } catch (Throwable e) {
            return errorJson(messageOf(e));
        }
    }

    private static void deleteRecursively(File file) {
        if (file == null || !file.exists()) return;
        if (file.isDirectory()) {
            File[] children = file.listFiles();
            if (children != null) for (File c : children) deleteRecursively(c);
        }
        try { file.delete(); } catch (Throwable ignored) { }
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
