import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.InterfaceAddress;
import java.net.NetworkInterface;
import java.net.Socket;
import java.security.Security;
import java.util.ArrayList;
import java.util.Collections;
import java.util.EnumSet;
import java.util.HashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.ThreadFactory;
import java.util.concurrent.TimeUnit;

import com.hierynomus.msdtyp.AccessMask;
import com.hierynomus.msfscc.FileAttributes;
import com.hierynomus.msfscc.fileinformation.FileIdBothDirectoryInformation;
import com.hierynomus.msfscc.fileinformation.FileStandardInformation;
import com.hierynomus.mssmb2.SMB2CreateDisposition;
import com.hierynomus.mssmb2.SMB2CreateOptions;
import com.hierynomus.mssmb2.SMB2Dialect;
import com.hierynomus.mssmb2.SMB2ImpersonationLevel;
import com.hierynomus.mssmb2.SMB2ShareAccess;
import com.hierynomus.mssmb2.SMBApiException;
import com.hierynomus.smbj.SMBClient;
import com.hierynomus.smbj.SmbConfig;
import com.hierynomus.smbj.auth.AuthenticationContext;
import com.hierynomus.smbj.connection.Connection;
import com.hierynomus.smbj.session.Session;
import com.hierynomus.smbj.share.DiskEntry;
import com.hierynomus.smbj.share.DiskShare;
import com.hierynomus.smbj.share.NamedPipe;
import com.hierynomus.smbj.share.PipeShare;

import org.json.JSONArray;
import org.json.JSONObject;

/**
 * SMB2/3 client for KuruPlayer, built on SMBJ (Apache License 2.0).
 * Local network only; credentials are passed in per call and kept in memory
 * by the caller. Every public method returns a JSON result and never throws.
 */
public final class AmbientSmb {

    private AmbientSmb() { }

    static {
        try { Security.addProvider(new org.bouncycastle.jce.provider.BouncyCastleProvider()); }
        catch (Throwable ignore) { }
    }

    // ------------------------------------------------------------------ config
    /**
     * SMB2.1 only, no DFS, no encryption and no required signing. Home NAS and
     * Windows shares all speak SMB2.1; staying off the SMB3 sealing/encryption
     * and DFS referral code avoids the least tested SMBJ paths on Android.
     */
    private static SmbConfig buildConfig() {
        try {
            return SmbConfig.builder()
                    .withDialects(SMB2Dialect.SMB_2_1, SMB2Dialect.SMB_2_0_2)
                    .withDfsEnabled(false)
                    .withEncryptData(false)
                    .withSigningRequired(false)
                    .withReadBufferSize(1 << 20)   // match 1 MiB app reads; SMBJ still honors server max_read
                    .withTimeout(12, java.util.concurrent.TimeUnit.SECONDS)
                    .build();
        } catch (Throwable t) {
            android.util.Log.e("AmbientSmb", "config fallback", t);
            return SmbConfig.createDefaultConfig();
        }
    }

    private static final SmbConfig CONFIG = buildConfig();

    // Async share copy. The Unity side keeps every JNI call on its own thread;
    // only the actual file transfer runs on a Java worker thread.
    private static final java.util.concurrent.ConcurrentHashMap<String, DownloadJob> DOWNLOAD_JOBS =
            new java.util.concurrent.ConcurrentHashMap<>();

    private static final class DownloadJob {
        volatile boolean done;
        volatile String result;
        volatile long bytesCopied;
        volatile long totalBytes;
        volatile long startedAtMs;
        volatile String phase = "copy";
    }

    public static String configInfo() {
        return "smb2.1/2.0.2, dfs off, encryption off, signing optional, timeout 12s";
    }

    // ------------------------------------------------------------------ logging
    private static android.content.Context context() {
        try {
            Class<?> up = Class.forName("com.unity3d.player.UnityPlayer");
            Object activity = up.getField("currentActivity").get(null);
            if (activity instanceof android.content.Context)
                return (android.content.Context) activity;
        } catch (Throwable ignore) { }
        return null;
    }

    private static String fullStack(Throwable t) {
        if (t == null) return "error";
        java.io.StringWriter sw = new java.io.StringWriter();
        java.io.PrintWriter pw = new java.io.PrintWriter(sw);
        try { t.printStackTrace(pw); } catch (Throwable ignore) { }
        pw.flush();
        return sw.toString();
    }

    /** Logs the full stack to logcat and to a file we can pull over adb. */
    private static void logError(String operation, Throwable t) {
        String full = fullStack(t);
        android.util.Log.e("AmbientSmb", "OP " + operation + " FAILED\n" + full);
        try {
            android.content.Context ctx = context();
            if (ctx == null) return;
            File dir = ctx.getExternalFilesDir(null);
            if (dir == null) return;
            if (!dir.exists()) dir.mkdirs();
            File f = new File(dir, "ambient_smb_error.txt");
            if (f.length() > 256 * 1024) f.delete();
            FileOutputStream os = new FileOutputStream(f, true);
            try {
                String head = "\n===== " + new java.util.Date() + "  op=" + operation + "\n";
                os.write(head.getBytes("UTF-8"));
                os.write(full.getBytes("UTF-8"));
            } finally {
                try { os.close(); } catch (Throwable ignore) { }
            }
        } catch (Throwable ignore) { }
    }

    private static String lastErrorFilePath() {
        android.content.Context ctx = context();
        if (ctx == null) return "";
        File dir = ctx.getExternalFilesDir(null);
        return dir == null ? "" : new File(dir, "ambient_smb_error.txt").getAbsolutePath();
    }

    // ------------------------------------------------------------------ conn
    private static final class Conn implements AutoCloseable {
        SMBClient client;
        Connection connection;
        Session session;
        DiskShare share;

        public void close() {
            try { if (share != null) share.close(); } catch (Throwable t) { }
            try { if (session != null) session.close(); } catch (Throwable t) { }
            try { if (connection != null) connection.close(); } catch (Throwable t) { }
            try { if (client != null) client.close(); } catch (Throwable t) { }
        }
    }

    private static Conn connect(String server, String shareName, String user, String password, String domain)
            throws Exception {
        Conn c = new Conn();
        c.client = new SMBClient(CONFIG);
        String host = server == null ? "" : server.trim();
        int port = 445;
        int colon = host.lastIndexOf(':');
        if (colon > 0 && host.indexOf(':') == colon && colon + 1 < host.length()) {
            try {
                int parsed = Integer.parseInt(host.substring(colon + 1));
                if (parsed > 0 && parsed <= 65535) {
                    port = parsed;
                    host = host.substring(0, colon);
                }
            } catch (NumberFormatException ignored) {
            }
        }
        c.connection = port == 445 ? c.client.connect(host) : c.client.connect(host, port);
        c.session = c.connection.authenticate(authContext(user, password, domain));
        c.share = (DiskShare) c.session.connectShare(shareName);
        return c;
    }

    /**
     * Empty user means the default attempt requested by the player: log in as
     * "guest" with no password. An explicit user/password overrides it.
     */
    private static AuthenticationContext authContext(String user, String password, String domain) {
        String u = user == null ? "" : user.trim();
        String p = password == null ? "" : password;
        String d = domain == null ? "" : domain;
        if (u.isEmpty()) u = "guest";
        return new AuthenticationContext(u, p.toCharArray(), d);
    }

    private static boolean isAuthFailure(Throwable t) {
        Throwable cur = t;
        for (int depth = 0; cur != null && depth < 8; depth++) {
            if (cur instanceof SMBApiException) {
                long code = ((SMBApiException) cur).getStatusCode() & 0xffffffffL;
                if (code == 0xc000006dL || code == 0xc0000022L || code == 0xc0000064L
                        || code == 0xc000006eL || code == 0xc0000072L || code == 0xc0000224L
                        || code == 0xc0000071L || code == 0xc000015bL)
                    return true;
            }
            String m = cur.getMessage();
            if (m != null) {
                String up = m.toUpperCase(java.util.Locale.ROOT);
                if (up.contains("LOGON_FAILURE") || up.contains("ACCESS_DENIED")
                        || up.contains("ACCOUNT_DISABLED") || up.contains("ACCOUNT_RESTRICTION")
                        || up.contains("NO_SUCH_USER") || up.contains("PASSWORD_EXPIRED")
                        || up.contains("PASSWORD_MUST_CHANGE"))
                    return true;
            }
            cur = cur.getCause();
        }
        return false;
    }

    // ------------------------------------------------------------------ paths
    private static String normRel(String p) {
        if (p == null) return "";
        p = p.replace('/', '\\');
        while (p.startsWith("\\")) p = p.substring(1);
        while (p.endsWith("\\")) p = p.substring(0, p.length() - 1);
        return p;
    }

    private static String dirOf(String rel) {
        int i = rel.lastIndexOf('\\');
        return i < 0 ? "" : rel.substring(0, i);
    }

    // ------------------------------------------------------------------ json
    private static JSONObject ok(Object payload) {
        JSONObject o = new JSONObject();
        try { o.put("ok", true); } catch (Throwable t) { }
        return o;
    }

    private static String err(String message) {
        JSONObject o = new JSONObject();
        try { o.put("ok", false); o.put("error", message == null ? "error" : message); }
        catch (Throwable t) { return "{\"ok\":false}"; }
        return o.toString();
    }

    private static String messageOf(Throwable t) {
        String m = t == null ? "" : t.getMessage();
        if (m == null || m.isEmpty()) m = t == null ? "error" : t.getClass().getSimpleName();
        return m;
    }


    /** Error message plus the first relevant stack frames, for on-screen diagnostics. */
    private static String detail(Throwable t) {
        if (t == null) return "error";
        StringBuilder sb = new StringBuilder(messageOf(t));
        sb.append('\n').append(t.getClass().getSimpleName());
        StackTraceElement[] st = t.getStackTrace();
        int shown = 0;
        if (st != null) {
            for (StackTraceElement e : st) {
                String cn = e.getClassName();
                if (cn.startsWith("com.hierynomus") || cn.startsWith("AmbientSmb")
                        || cn.startsWith("org.bouncycastle") || cn.startsWith("java.util")
                        || cn.startsWith("javax.crypto") || cn.startsWith("java.security")) {
                    sb.append("\n at ").append(cn).append('.').append(e.getMethodName())
                            .append(" (").append(e.getFileName()).append(':').append(e.getLineNumber()).append(')');
                    if (++shown >= 8) break;
                }
            }
            if (shown == 0) {
                for (StackTraceElement e : st) {
                    sb.append("\n at ").append(e.toString());
                    if (++shown >= 5) break;
                }
            }
        }
        Throwable cause = t.getCause();
        for (int level = 0; cause != null && level < 2; level++) {
            sb.append("\ncause: ").append(cause.getClass().getSimpleName())
                    .append(": ").append(messageOf(cause));
            StackTraceElement[] cst = cause.getStackTrace();
            int cshown = 0;
            if (cst != null) {
                for (StackTraceElement e : cst) {
                    String cn = e.getClassName();
                    if (cn.startsWith("com.hierynomus") || cn.startsWith("java.util")
                            || cn.startsWith("javax.crypto") || cn.startsWith("org.bouncycastle")) {
                        sb.append("\n   at ").append(e);
                        if (++cshown >= 3) break;
                    }
                }
            }
            cause = cause.getCause();
        }
        String path = lastErrorFilePath();
        if (path != null && path.length() > 0)
            sb.append("\nlog file: ").append(path);
        return sb.toString();
    }
    // ------------------------------------------------------------------ list
    public static String list(String server, String shareName, String user, String password, String domain,
            String path) {
        try (Conn c = connect(server, shareName, user, password, domain)) {
            String rel = normRel(path);
            List<FileIdBothDirectoryInformation> infos = c.share.list(rel);
            JSONArray entries = new JSONArray();
            long dirFlag = FileAttributes.FILE_ATTRIBUTE_DIRECTORY.getValue();
            for (FileIdBothDirectoryInformation info : infos) {
                String name = info.getFileName();
                if (name == null || name.equals(".") || name.equals("..")) continue;
                JSONObject e = new JSONObject();
                e.put("name", name);
                e.put("isDirectory", (info.getFileAttributes() & dirFlag) != 0);
                e.put("size", info.getEndOfFile());
                entries.put(e);
            }
            JSONObject reply = ok(null);
            reply.put("entries", entries);
            return reply.toString();
        } catch (Throwable t) {
            logError("smb", t); return err(detail(t));
        }
    }

    public static boolean fileExists(String server, String shareName, String user, String password, String domain,
            String path) {
        try (Conn c = connect(server, shareName, user, password, domain)) {
            return c.share.fileExists(normRel(path));
        } catch (Throwable t) {
            return false;
        }
    }

    public static boolean folderExists(String server, String shareName, String user, String password, String domain,
            String path) {
        try (Conn c = connect(server, shareName, user, password, domain)) {
            String rel = normRel(path);
            return rel.isEmpty() || c.share.folderExists(rel);
        } catch (Throwable t) {
            return false;
        }
    }

    // ------------------------------------------------------------------ copy
    public static long fileSize(String server, String shareName, String user, String password, String domain,
            String relPath) throws Exception {
        try (Conn c = connect(server, shareName, user, password, domain)) {
            String rel = normRel(relPath);
            com.hierynomus.smbj.share.File remote = c.share.openFile(
                    rel,
                    EnumSet.of(AccessMask.GENERIC_READ),
                    EnumSet.noneOf(FileAttributes.class), SMB2ShareAccess.ALL,
                    SMB2CreateDisposition.FILE_OPEN,
                    EnumSet.of(SMB2CreateOptions.FILE_NON_DIRECTORY_FILE));
            try {
                return remote.getFileInformation(FileStandardInformation.class).getEndOfFile();
            } finally {
                try { remote.close(); } catch (Throwable ignore) { }
            }
        }
    }

    /** Sequential bounded read at remoteOffset; one Conn per HTTP Range request. */
    public static InputStream openRange(String server, String shareName, String user, String password, String domain,
            String relPath, long offset, long maxLength) throws Exception {
        Conn c = null;
        com.hierynomus.smbj.share.File remote = null;
        try {
            c = connect(server, shareName, user, password, domain);
            String rel = normRel(relPath);
            remote = c.share.openFile(
                    rel,
                    EnumSet.of(AccessMask.GENERIC_READ),
                    EnumSet.noneOf(FileAttributes.class), SMB2ShareAccess.ALL,
                    SMB2CreateDisposition.FILE_OPEN,
                    EnumSet.of(SMB2CreateOptions.FILE_NON_DIRECTORY_FILE));
            return new SmbRangeInputStream(c, remote, Math.max(0L, offset), maxLength, true);
        } catch (Throwable t) {
            try { if (remote != null) remote.close(); } catch (Throwable ignore) { }
            try { if (c != null) c.close(); } catch (Throwable ignore) { }
            if (t instanceof Exception) throw (Exception) t;
            if (t instanceof Error) throw (Error) t;
            throw new Exception(t);
        }
    }

    public static String streamUrl(String server, String shareName, String user, String password, String domain,
            String relPath) throws Exception {
        String name = relPath == null ? "" : relPath;
        int slash = Math.max(name.lastIndexOf('/'), name.lastIndexOf('\\'));
        if (slash >= 0 && slash + 1 < name.length()) name = name.substring(slash + 1);
        return AmbientSmbStream.url(server, shareName, user, password, domain, relPath, name);
    }

    /** Long-lived SMB connection for loopback streaming; reconnects are handled by the caller. */
    public static final class StreamHandle implements AutoCloseable {
        private final Conn conn;
        private final String relPath;
        private volatile boolean closed;

        StreamHandle(Conn conn, String relPath) {
            this.conn = conn;
            this.relPath = relPath;
        }

        public long size() throws Exception {
            if (closed) throw new java.io.IOException("SMB stream closed");
            com.hierynomus.smbj.share.File remote = conn.share.openFile(
                    relPath,
                    EnumSet.of(AccessMask.GENERIC_READ),
                    EnumSet.noneOf(FileAttributes.class), SMB2ShareAccess.ALL,
                    SMB2CreateDisposition.FILE_OPEN,
                    EnumSet.of(SMB2CreateOptions.FILE_NON_DIRECTORY_FILE));
            try {
                return remote.getFileInformation(FileStandardInformation.class).getEndOfFile();
            } finally {
                try { remote.close(); } catch (Throwable ignore) { }
            }
        }

        public InputStream openRange(long offset, long maxLength) throws Exception {
            if (closed) throw new java.io.IOException("SMB stream closed");
            com.hierynomus.smbj.share.File remote = conn.share.openFile(
                    relPath,
                    EnumSet.of(AccessMask.GENERIC_READ),
                    EnumSet.noneOf(FileAttributes.class), SMB2ShareAccess.ALL,
                    SMB2CreateDisposition.FILE_OPEN,
                    EnumSet.of(SMB2CreateOptions.FILE_NON_DIRECTORY_FILE));
            return new SmbRangeInputStream(conn, remote, Math.max(0L, offset), maxLength, false);
        }

        @Override
        public void close() {
            if (closed) return;
            closed = true;
            conn.close();
        }
    }

    /** Opens one SMB session/share that can serve many sequential range requests. */
    public static StreamHandle openStream(String server, String shareName, String user, String password,
                                          String domain, String relPath) throws Exception {
        Conn c = null;
        try {
            c = connect(server, shareName, user, password, domain);
            return new StreamHandle(c, normRel(relPath));
        } catch (Throwable t) {
            try { if (c != null) c.close(); } catch (Throwable ignore) { }
            if (t instanceof Exception) throw (Exception) t;
            if (t instanceof Error) throw (Error) t;
            throw new Exception(t);
        }
    }

    private static final class SmbRangeInputStream extends InputStream {
        private Conn conn;
        private com.hierynomus.smbj.share.File remote;
        private final boolean closeConn;
        private long fileOffset;
        private long remaining;
        private final byte[] single = new byte[1];

        SmbRangeInputStream(Conn conn, com.hierynomus.smbj.share.File remote, long offset,
                            long maxLength, boolean closeConn) {
            this.conn = conn;
            this.remote = remote;
            this.closeConn = closeConn;
            this.fileOffset = Math.max(0L, offset);
            this.remaining = maxLength;   // server clamps to total; -1 means rest
        }

        public int read() throws java.io.IOException {
            int n = read(single, 0, 1);
            return n < 0 ? -1 : (single[0] & 0xff);
        }

        public int read(byte[] buffer, int bufferOffset, int length) throws java.io.IOException {
            if (buffer == null) throw new NullPointerException();
            if (bufferOffset < 0 || length < 0 || bufferOffset + length > buffer.length)
                throw new IndexOutOfBoundsException();
            if (length == 0) return 0;
            if (remote == null || remaining == 0) return -1;

            int wanted = length;
            if (remaining > 0 && (long) wanted > remaining) wanted = (int) remaining;

            int count;
            try {
                count = com.hierynomus.smbj.share.AmbientSmbPipeline.read(
                        remote, fileOffset, buffer, bufferOffset, wanted, 1 << 20, 4);
            } catch (Throwable t) {
                throw new java.io.IOException(t.getMessage() == null ? t.getClass().getSimpleName() : t.getMessage(), t);
            }

            if (count <= 0) return -1;
            fileOffset += count;
            if (remaining > 0) remaining -= count;
            return count;
        }

        public void close() {
            try { if (remote != null) remote.close(); } catch (Throwable ignore) { }
            if (closeConn) {
                try { if (conn != null) conn.close(); } catch (Throwable ignore) { }
            }
            remote = null;
            if (closeConn) conn = null;
        }
    }

    /**
     * Kick off a share copy. Returns {"ok":true,"jobId":N}; poll
     * {@link #downloadResult}. No Unity/JNI calls happen on the worker.
     */
    public static String downloadAsync(String server, String shareName, String user, String password, String domain,
            String relPath, String localOut) {
        final String jobId = java.util.UUID.randomUUID().toString();
        final DownloadJob job = new DownloadJob();
        job.startedAtMs = System.currentTimeMillis();
        DOWNLOAD_JOBS.put(jobId, job);
        try {
            Thread worker = new Thread(new Runnable() {
                public void run() {
                    String result;
                    try {
                        result = download(server, shareName, user, password, domain, relPath, localOut, job);
                    } catch (Throwable t) {
                        logError("smb", t);
                        result = err(detail(t));
                    }
                    job.result = result;
                    job.done = true;
                }
            }, "AmbientSmbDownload");
            worker.setDaemon(true);
            worker.start();
        } catch (Throwable t) {
            DOWNLOAD_JOBS.remove(jobId);
            logError("smb", t);
            return err(detail(t));
        }

        JSONObject o = ok(null);
        try { o.put("jobId", jobId); } catch (Throwable t) { }
        return o.toString();
    }

    /** Pending: {"ok":true,"done":false}; finished: {"ok":true,"done":true,"result":<download reply>}. */
    public static String downloadResult(String jobId) {
        try {
            if (jobId == null) return err("No download job id");
            DownloadJob job = DOWNLOAD_JOBS.get(jobId);
            if (job == null) return err("Unknown download job");
            if (!job.done) {
                JSONObject pending = ok(null);
                pending.put("done", false);
                pending.put("bytes", job.bytesCopied);
                pending.put("total", job.totalBytes);
                pending.put("elapsedMs", Math.max(0L, System.currentTimeMillis() - job.startedAtMs));
                pending.put("phase", job.phase == null ? "copy" : job.phase);
                return pending.toString();
            }
            DOWNLOAD_JOBS.remove(jobId);
            JSONObject done = ok(null);
            done.put("done", true);
            done.put("result", job.result == null ? err("Download produced no reply") : job.result);
            return done.toString();
        } catch (Throwable t) {
            logError("smb", t);
            return err(detail(t));
        }
    }

    public static String download(String server, String shareName, String user, String password, String domain,
            String relPath, String localOut) {
        return download(server, shareName, user, password, domain, relPath, localOut, null);
    }

    public static String download(String server, String shareName, String user, String password, String domain,
            String relPath, String localOut, DownloadJob progress) {
        try (Conn c = connect(server, shareName, user, password, domain)) {
            String rel = normRel(relPath);
            com.hierynomus.smbj.share.File remote = c.share.openFile(
                    rel,
                    EnumSet.of(AccessMask.GENERIC_READ),
                    EnumSet.noneOf(FileAttributes.class), SMB2ShareAccess.ALL,
                    SMB2CreateDisposition.FILE_OPEN,
                    EnumSet.of(SMB2CreateOptions.FILE_NON_DIRECTORY_FILE));
            File out = new File(localOut);
            File parent = out.getParentFile();
            if (parent != null) parent.mkdirs();

            if (progress != null) {
                progress.phase = "copy";
                try {
                    progress.totalBytes = remote.getFileInformation(FileStandardInformation.class).getEndOfFile();
                } catch (Throwable sizeError) { progress.totalBytes = 0; }
            }

            try (InputStream in = remote.getInputStream(); OutputStream os = new FileOutputStream(out)) {
                byte[] buf = new byte[1 << 20];   // 1 MiB reads; SMBJ chunks on the wire
                int n;
                while ((n = in.read(buf)) != -1) {
                    os.write(buf, 0, n);
                    if (progress != null) progress.bytesCopied += n;
                }
                os.flush();
            } finally {
                try { remote.close(); } catch (Throwable t) { }
            }
            if (progress != null && progress.totalBytes <= 0) progress.totalBytes = progress.bytesCopied;
            JSONObject o = ok(null);
            return o.toString();
        } catch (Throwable t) {
            logError("smb", t); return err(detail(t));
        }
    }

    public static String upload(String server, String shareName, String user, String password, String domain,
            String relPath, String localIn) {
        try (Conn c = connect(server, shareName, user, password, domain)) {
            String rel = normRel(relPath);
            // create parent directories inside the share
            String dir = dirOf(rel);
            if (!dir.isEmpty() && !c.share.folderExists(dir)) mkdirs(c.share, dir);

            com.hierynomus.smbj.share.File remote = c.share.openFile(
                    rel,
                    EnumSet.of(AccessMask.GENERIC_WRITE, AccessMask.DELETE),
                    EnumSet.noneOf(FileAttributes.class), SMB2ShareAccess.ALL,
                    SMB2CreateDisposition.FILE_OVERWRITE_IF,
                    EnumSet.of(SMB2CreateOptions.FILE_NON_DIRECTORY_FILE));
            try (InputStream in = new FileInputStream(new File(localIn)); OutputStream os = remote.getOutputStream()) {
                byte[] buf = new byte[1 << 16];
                int n;
                while ((n = in.read(buf)) != -1) os.write(buf, 0, n);
            } finally {
                try { remote.close(); } catch (Throwable t) { }
            }
            JSONObject o = ok(null);
            return o.toString();
        } catch (Throwable t) {
            logError("smb", t); return err(detail(t));
        }
    }

    private static void mkdirs(DiskShare share, String dir) {
        String[] parts = dir.split("\\\\");
        StringBuilder sb = new StringBuilder();
        for (String p : parts) {
            if (p.isEmpty()) continue;
            if (sb.length() > 0) sb.append('\\');
            sb.append(p);
            try {
                String d = sb.toString();
                if (!share.folderExists(d)) share.mkdir(d);
            } catch (Throwable t) { }
        }
    }

    // ------------------------------------------------------------------ ops
    public static String deleteFile(String server, String shareName, String user, String password, String domain,
            String relPath) {
        try (Conn c = connect(server, shareName, user, password, domain)) {
            c.share.rm(normRel(relPath));
            JSONObject o = ok(null);
            return o.toString();
        } catch (Throwable t) {
            logError("smb", t); return err(detail(t));
        }
    }

    public static String rename(String server, String shareName, String user, String password, String domain,
            String relPath, String newName) {
        try (Conn c = connect(server, shareName, user, password, domain)) {
            String rel = normRel(relPath);
            String dir = dirOf(rel);
            String prefix = dir.isEmpty() ? "" : dir + "\\";

            DiskEntry entry = c.share.openFile(
                    rel,
                    EnumSet.of(AccessMask.DELETE, AccessMask.FILE_READ_ATTRIBUTES, AccessMask.FILE_WRITE_ATTRIBUTES),
                    EnumSet.noneOf(FileAttributes.class), SMB2ShareAccess.ALL,
                    SMB2CreateDisposition.FILE_OPEN,
                    EnumSet.of(SMB2CreateOptions.FILE_NON_DIRECTORY_FILE));
            String targetName = newName == null ? "" : newName.replace('/', '\\');
            while (targetName.startsWith("\\")) targetName = targetName.substring(1);

            String[] candidates = new String[] {
                    targetName,                    // new name inside current directory
                    prefix + targetName,           // full share-relative destination
                    "\\" + prefix + targetName,    // leading backslash variant
                    "\\" + targetName
            };

            Throwable last = null;
            try {
                for (String candidate : candidates) {
                    if (candidate.isEmpty()) continue;
                    try {
                        entry.rename(candidate, false);
                        JSONObject o = ok(null);
                        return o.toString();
                    } catch (Throwable t) {
                        last = t;
                    }
                }
                // last resort: copy + remove (keeps rename working on servers
                // that reject server-side rename targets)
                String srcRel = rel;
                String dstRel = prefix + targetName;
                boolean okCopy = copyInShare(c, srcRel, dstRel);
                if (okCopy) {
                    c.share.rm(srcRel);
                    JSONObject o = ok(null);
                    return o.toString();
                }
                return err(detail(last));
            } finally {
                try { entry.close(); } catch (Throwable t) { }
            }
        } catch (Throwable t) {
            logError("smb", t); return err(detail(t));
        }
    }

    private static boolean copyInShare(Conn c, String srcRel, String dstRel) {
        try {
            com.hierynomus.smbj.share.File src = c.share.openFile(srcRel, EnumSet.of(AccessMask.GENERIC_READ),
                    EnumSet.noneOf(FileAttributes.class), SMB2ShareAccess.ALL, SMB2CreateDisposition.FILE_OPEN,
                    EnumSet.of(SMB2CreateOptions.FILE_NON_DIRECTORY_FILE));
            com.hierynomus.smbj.share.File dst = c.share.openFile(dstRel, EnumSet.of(AccessMask.GENERIC_WRITE),
                    EnumSet.noneOf(FileAttributes.class), SMB2ShareAccess.ALL, SMB2CreateDisposition.FILE_OVERWRITE_IF,
                    EnumSet.of(SMB2CreateOptions.FILE_NON_DIRECTORY_FILE));
            try (InputStream in = src.getInputStream(); OutputStream os = dst.getOutputStream()) {
                byte[] buf = new byte[1 << 16];
                int n;
                while ((n = in.read(buf)) != -1) os.write(buf, 0, n);
            } finally {
                try { src.close(); } catch (Throwable t) { }
                try { dst.close(); } catch (Throwable t) { }
            }
            return true;
        } catch (Throwable t) {
            return false;
        }
    }


    private static final String[] DEFAULT_SHARE_CANDIDATES = new String[] {
            "Users", "Public", "Public Share", "Shared", "Share", "Shares",
            "Downloads", "Download", "Videos", "Video", "Movies", "Movie",
            "Media", "Data", "Home", "home", "Files", "File", "LAN", "share",
            "SharedFolder", "storage", "tmp", "temp", "Documents", "Music",
            "Photos", "Pictures", "Zona Downloads", "download", "Movies", "Arturia",
            "kury", "video", "videos", "movies", "public", "smb", "root", "C$", "ADMIN$"
    };

    // SRVSVC NetrShareEnumAll over the srvsvc named pipe (DCE/RPC, NDR32,
    // opnum 15, SHARE_INFO_1). This is what gives the real share list shown by
    // Explorer instead of guessing a handful of common folder names. The
    // PDUs are fixed little-endian NDR blobs; call_id is patched to 2 for the
    // request. If a server blocks the pipe, probeShares falls back to the
    // candidate scan below.
    private static final byte[] SRVSVC_BIND = hexBytes(
            "05000b03100000004800000001000000b810b810000000000100000000000100" +
            "c84f324b7016d30112785a47bf6ee18803000000045d888aeb1cc9119fe80800" +
            "2b10486002000000");
    private static final byte[] SRVSVC_ENUM_REQUEST = hexBytes(
            "05000003100000004c000000010000003400000000000f0082f1000001000000" +
            "00000000010000000000abab0100000001000000d8fc00000000000000000000" +
            "ffffffff12b1000000000000");

    private static byte[] hexBytes(String s) {
        String clean = s == null ? "" : s.replace(" ", "");
        byte[] out = new byte[clean.length() / 2];
        for (int i = 0; i < out.length; i++) {
            out[i] = (byte) Integer.parseInt(clean.substring(i * 2, i * 2 + 2), 16);
        }
        return out;
    }

    private static int le16(byte[] b, int o) {
        return (b[o] & 0xff) | ((b[o + 1] & 0xff) << 8);
    }

    private static int le32(byte[] b, int o) {
        return (b[o] & 0xff) | ((b[o + 1] & 0xff) << 8)
                | ((b[o + 2] & 0xff) << 16) | ((b[o + 3] & 0xff) << 24);
    }

    private static byte[] enumShareRequest() {
        byte[] req = SRVSVC_ENUM_REQUEST.clone();
        req[12] = 2;   // call_id for the request after bind (call_id 1)
        return req;
    }

    private static List<String> enumerateShares(Session session) throws Exception {
        PipeShare ipc = null;
        NamedPipe pipe = null;
        try {
            com.hierynomus.smbj.share.Share sh = session.connectShare("IPC$");
            if (!(sh instanceof PipeShare)) {
                try { if (sh != null) sh.close(); } catch (Throwable ignored) { }
                throw new IOException("IPC$ is not a pipe share");
            }
            ipc = (PipeShare) sh;
            pipe = ipc.open("srvsvc", SMB2ImpersonationLevel.Impersonation,
                    EnumSet.of(AccessMask.GENERIC_READ, AccessMask.GENERIC_WRITE),
                    EnumSet.noneOf(FileAttributes.class), SMB2ShareAccess.ALL,
                    SMB2CreateDisposition.FILE_OPEN,
                    EnumSet.of(SMB2CreateOptions.FILE_NON_DIRECTORY_FILE));
            byte[] bindAck = pipe.transact(SRVSVC_BIND);
            if (bindAck == null || bindAck.length < 24 || (bindAck[2] & 0xff) != 12)
                throw new IOException("srvsvc bind failed");
            byte[] resp = pipe.transact(enumShareRequest());
            resp = collectRpcResponse(pipe, resp);
            return parseShareEnumResponse(resp);
        } finally {
            try { if (pipe != null) pipe.close(); } catch (Throwable ignored) { }
            try { if (ipc != null) ipc.close(); } catch (Throwable ignored) { }
        }
    }

    /** Join DCE/RPC response fragments into one PDU (header + contiguous stub). */
    private static byte[] collectRpcResponse(NamedPipe pipe, byte[] first) throws Exception {
        if (first == null || first.length < 24)
            throw new IOException("Empty srvsvc response");
        int flags = first[3] & 0xff;
        if ((flags & 0x02) != 0) return first;   // PFC_LAST_FRAG
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        int fragLen = le16(first, 8);
        int authLen = le16(first, 10);
        int end = Math.min(first.length, fragLen > 0 ? fragLen : first.length);
        out.write(first, 0, Math.min(end, 24));
        int payloadEnd = Math.max(24, end - authLen);
        if (payloadEnd > end) payloadEnd = end;
        if (payloadEnd > 24) out.write(first, 24, payloadEnd - 24);
        for (int guard = 0; guard < 64 && (flags & 0x02) == 0; guard++) {
            byte[] buf = new byte[65536];
            int n = pipe.read(buf);
            if (n < 24) break;
            flags = buf[3] & 0xff;
            int nfrag = le16(buf, 8);
            int nauth = le16(buf, 10);
            int nend = Math.min(n, nfrag > 0 ? nfrag : n);
            int npayloadEnd = Math.max(24, nend - nauth);
            if (npayloadEnd > nend) npayloadEnd = nend;
            if (npayloadEnd > 24) out.write(buf, 24, npayloadEnd - 24);
        }
        byte[] merged = out.toByteArray();
        if (merged.length >= 10) {
            merged[8] = (byte) (merged.length & 0xff);
            merged[9] = (byte) ((merged.length >> 8) & 0xff);
        }
        return merged;
    }

    private static int readWstr(byte[] b, int pos, int end, int ptr,
            Map<Integer, String> strings) {
        if (ptr == 0 || strings.containsKey(ptr)) return pos;
        if (pos + 12 > end) return pos;
        int actual = le32(b, pos + 8);
        if (actual < 0 || actual > 4096) return pos;
        int bytes = actual * 2;
        if (pos + 12 + bytes > end) return pos;
        String s = new String(b, pos + 12, bytes, java.nio.charset.StandardCharsets.UTF_16LE);
        int zero = s.indexOf('\0');
        if (zero >= 0) s = s.substring(0, zero);
        strings.put(ptr, s);
        return (pos + 12 + bytes + 3) & ~3;
    }

    private static List<String> parseShareEnumResponse(byte[] b) throws Exception {
        if (b == null || b.length < 48 || (b[0] & 0xff) != 5)
            throw new IOException("Invalid srvsvc response");
        int ptype = b[2] & 0xff;
        if (ptype == 3) {
            int status = b.length >= 28 ? le32(b, b.length - 4) : 0;
            throw new IOException("srvsvc fault 0x" + Integer.toHexString(status));
        }
        if (ptype != 2) throw new IOException("Unexpected RPC type " + ptype);
        int fragLen = le16(b, 8);
        int authLen = le16(b, 10);
        int end = Math.min(b.length, fragLen > 0 ? fragLen : b.length) - authLen;
        if (end < 48) throw new IOException("Short srvsvc response");
        int s = 24;
        int level = le32(b, s);
        int tag = le32(b, s + 4);
        int entries = le32(b, s + 12);
        if (level != 1 || tag != 1 || entries < 0 || entries > 4096)
            throw new IOException("Unexpected share enum layout");
        int entriesStart = s + 24;
        if (entriesStart + entries * 12 > end)
            throw new IOException("Truncated share enum array");
        int[] namePtr = new int[entries];
        int[] shareType = new int[entries];
        int[] remarkPtr = new int[entries];
        for (int i = 0; i < entries; i++) {
            int o = entriesStart + i * 12;
            namePtr[i] = le32(b, o);
            shareType[i] = le32(b, o + 4);
            remarkPtr[i] = le32(b, o + 8);
        }
        Map<Integer, String> strings = new HashMap<Integer, String>();
        int pos = entriesStart + entries * 12;
        for (int i = 0; i < entries; i++) {
            pos = readWstr(b, pos, end, namePtr[i], strings);
            pos = readWstr(b, pos, end, remarkPtr[i], strings);
        }
        List<String> out = new ArrayList<String>();
        for (int i = 0; i < entries; i++) {
            String name = strings.get(namePtr[i]);
            int type = shareType[i];
            if (name == null || name.isEmpty() || name.endsWith("$")) continue;
            // low 2 bits: 0 = disk share; skip printers/devices/IPC
            if ((type & 0xffff) != 0) continue;
            out.add(name);
        }
        return out;
    }

    public static String probeShares(String server, String user, String password, String domain,
            String[] candidates) {
        JSONArray found = new JSONArray();
        String error = "";
        String method = "";
        boolean authRequired = false;

        SMBClient client = null;
        Connection connection = null;
        Session session = null;
        try {
            client = new SMBClient(CONFIG);
            connection = client.connect(server);
            session = connection.authenticate(authContext(user, password, domain));

            List<String> listed = null;
            try {
                listed = enumerateShares(session);
                method = "srvsvc";
            } catch (Throwable enumError) {
                android.util.Log.w("AmbientSmb", "srvsvc share enum failed, using candidate scan: "
                        + messageOf(enumError));
            }

            if (listed != null) {
                for (String name : listed) found.put(name);
            } else {
                method = "candidates";
                List<String> todo = new ArrayList<String>();
                if (candidates != null && candidates.length > 0) {
                    for (String c : candidates) if (c != null && !c.isEmpty()) todo.add(c);
                } else {
                    for (String c : DEFAULT_SHARE_CANDIDATES) todo.add(c);
                }
                for (String name : todo) {
                    DiskShare share = null;
                    try {
                        Object sh = session.connectShare(name);
                        if (sh instanceof DiskShare) {
                            share = (DiskShare) sh;
                            if (share.folderExists("")) found.put(name);
                        }
                    } catch (Throwable t) {
                        // share does not exist / no permission
                    } finally {
                        if (share != null) { try { share.close(); } catch (Throwable t) { } }
                    }
                }
            }
        } catch (Throwable t) {
            authRequired = isAuthFailure(t);
            logError("probeShares", t);
            error = detail(t);
        } finally {
            try { if (session != null) session.close(); } catch (Throwable t) { }
            try { if (connection != null) connection.close(); } catch (Throwable t) { }
            try { if (client != null) client.close(); } catch (Throwable t) { }
        }

        JSONObject reply = new JSONObject();
        try {
            reply.put("ok", error.isEmpty());
            if (!error.isEmpty()) reply.put("error", error);
            reply.put("shares", found);
            reply.put("method", method);
            reply.put("authRequired", authRequired);
        } catch (Throwable t) { logError("smb", t); return err(detail(t)); }
        android.util.Log.i("AmbientSmb", "probeShares " + server + " method=" + method
                + " shares=" + found.length() + (error.isEmpty() ? "" : " error=" + error));
        return reply.toString();
    }
    // ------------------------------------------------------------------ nsd
    public static String discoverSmb(int timeoutMs) {
        JSONArray found = new JSONArray();
        String error = "";

        android.content.Context context;
        try {
            Class<?> unityPlayer = Class.forName("com.unity3d.player.UnityPlayer");
            Object activity = unityPlayer.getField("currentActivity").get(null);
            if (activity == null) return err("No Android activity");
            context = (android.content.Context) activity;
        } catch (Throwable t) {
            logError("smb", t); return err(detail(t));
        }

        // mDNS only finds hosts that announce _smb._tcp (NAS/Samba often do,
        // stock Windows usually does not). Probe TCP 445 on the local /24 in
        // parallel, then merge both lists by address.
        final List<String> scannedHosts = Collections.synchronizedList(new ArrayList<String>());
        Thread portScan = new Thread(new Runnable() {
            @Override
            public void run() {
                try { scanLanSmbHosts(scannedHosts); } catch (Throwable ignored) { }
            }
        }, "AmbientSmbLanScan");
        portScan.setDaemon(true);
        portScan.start();

        android.net.nsd.NsdManager nsd =
                (android.net.nsd.NsdManager) context.getSystemService(android.content.Context.NSD_SERVICE);

        String nsdError = "";
        int mdnsFailure = 0;
        if (nsd != null) {
            Object multicastLock = null;
            try {
                android.net.wifi.WifiManager wifi =
                        (android.net.wifi.WifiManager) context.getApplicationContext()
                                .getSystemService(android.content.Context.WIFI_SERVICE);
                if (wifi != null) {
                    android.net.wifi.WifiManager.MulticastLock lock = wifi.createMulticastLock("kuruplayer_smb");
                    lock.setReferenceCounted(true);
                    lock.acquire();
                    multicastLock = lock;
                }
            } catch (Throwable t) { }

            final List<android.net.nsd.NsdServiceInfo> services =
                    Collections.synchronizedList(new ArrayList<android.net.nsd.NsdServiceInfo>());
            final int[] discoveryFailure = new int[] { 0 };
            final Resolver resolver = new Resolver(nsd, services);
            final android.net.nsd.NsdManager.DiscoveryListener listener =
                    new android.net.nsd.NsdManager.DiscoveryListener() {
                        public void onDiscoveryStarted(String serviceType) { }
                        public void onDiscoveryStopped(String serviceType) { }
                        public void onServiceFound(android.net.nsd.NsdServiceInfo serviceInfo) {
                            resolver.enqueue(serviceInfo);
                        }
                        public void onServiceLost(android.net.nsd.NsdServiceInfo serviceInfo) { }
                        public void onStartDiscoveryFailed(String serviceType, int errorCode) {
                            discoveryFailure[0] = errorCode;
                        }
                        public void onStopDiscoveryFailed(String serviceType, int errorCode) { }
                    };

            try {
                nsd.discoverServices("_smb._tcp", android.net.nsd.NsdManager.PROTOCOL_DNS_SD, listener);
                long wait = timeoutMs <= 0 ? 4000 : timeoutMs;
                Thread.sleep(wait);
                try { nsd.stopServiceDiscovery(listener); } catch (Throwable t) { }
                Thread.sleep(400);   // let pending resolves finish

                synchronized (services) {
                    for (android.net.nsd.NsdServiceInfo s : services) {
                        JSONObject o = new JSONObject();
                        String name = s.getServiceName() == null ? "" : s.getServiceName();
                        String host = "";
                        String address = "";
                        int port = s.getPort();
                        try {
                            if (s.getHost() != null) {
                                host = s.getHost().getHostName();
                                address = s.getHost().getHostAddress();
                            }
                        } catch (Throwable t) { }
                        if (address == null || address.isEmpty()) address = host;
                        if (port == 0) port = 445;
                        try {
                            o.put("name", name);
                            o.put("host", host);
                            o.put("address", address);
                            o.put("port", port);
                            found.put(o);
                        } catch (Throwable t) { }
                    }
                }
            } catch (Throwable t) {
                logError("discover", t);
                nsdError = detail(t);
            } finally {
                if (multicastLock != null) {
                    try { ((android.net.wifi.WifiManager.MulticastLock) multicastLock).release(); }
                    catch (Throwable t) { }
                }
            }
            mdnsFailure = discoveryFailure[0];
        } else {
            nsdError = "NsdManager unavailable";
        }

        int mdnsCount = found.length();
        try { portScan.join(2600L); } catch (InterruptedException ignored) { }
        List<String> scanned = new ArrayList<String>();
        synchronized (scannedHosts) { scanned.addAll(scannedHosts); }
        for (String ip : scanned) {
            if (containsDeviceAddress(found, ip))
                continue;
            String name = netbiosName(ip);
            if (name == null || name.length() == 0)
                name = ip;
            try {
                JSONObject o = new JSONObject();
                o.put("name", name);
                o.put("host", ip);
                o.put("address", ip);
                o.put("port", 445);
                found.put(o);
            } catch (Throwable ignored) { }
        }
        android.util.Log.i("AmbientSmb", "discover: mdns=" + mdnsCount + " port445=" + scanned.size()
                + " total=" + found.length()
                + (nsdError.isEmpty() ? "" : " nsdError=" + nsdError));

        JSONObject reply = new JSONObject();
        try {
            reply.put("ok", error.isEmpty());
            if (!error.isEmpty()) reply.put("error", error);
            if (error.isEmpty() && found.length() == 0) {
                String hint;
                if (!nsdError.isEmpty())
                    hint = "mDNS failed (" + nsdError + "); no SMB host answered on TCP 445 in the local subnet.";
                else if (mdnsFailure != 0)
                    hint = "mDNS discovery failed with code " + mdnsFailure +
                            "; no SMB host answered on TCP 445 in the local subnet.";
                else
                    hint = "No SMB hosts found by mDNS or local TCP 445 scan.";
                reply.put("hint", hint);
            }
            reply.put("devices", found);
        } catch (Throwable t) { logError("smb", t); return err(detail(t)); }
        return reply.toString();
    }

    private static boolean containsDeviceAddress(JSONArray devices, String address) {
        if (devices == null || address == null || address.isEmpty())
            return false;
        for (int i = 0; i < devices.length(); i++) {
            JSONObject o = devices.optJSONObject(i);
            if (o == null) continue;
            String a = o.optString("address", "");
            String h = o.optString("host", "");
            if (address.equalsIgnoreCase(a) || address.equalsIgnoreCase(h))
                return true;
        }
        return false;
    }

    /** Probe TCP 445 for every IPv4 host in the local /24 block(s). */
    private static void scanLanSmbHosts(List<String> out) {
        final Set<String> hosts = new LinkedHashSet<String>();
        try {
            java.util.Enumeration<NetworkInterface> interfaces = NetworkInterface.getNetworkInterfaces();
            while (interfaces != null && interfaces.hasMoreElements()) {
                NetworkInterface ni = interfaces.nextElement();
                if (!ni.isUp() || ni.isLoopback())
                    continue;
                List<InterfaceAddress> addresses = ni.getInterfaceAddresses();
                if (addresses == null)
                    continue;
                for (InterfaceAddress ia : addresses) {
                    InetAddress address = ia == null ? null : ia.getAddress();
                    if (!(address instanceof Inet4Address) || address.isLoopbackAddress()
                            || !address.isSiteLocalAddress())
                        continue;
                    byte[] raw = address.getAddress();
                    int a = raw[0] & 0xff;
                    int b = raw[1] & 0xff;
                    int c = raw[2] & 0xff;
                    int self = raw[3] & 0xff;
                    for (int last = 1; last <= 254; last++) {
                        if (last == self)
                            continue;
                        hosts.add(a + "." + b + "." + c + "." + last);
                    }
                }
            }
        } catch (Throwable t) {
            return;
        }
        if (hosts.isEmpty())
            return;

        final List<String> open = Collections.synchronizedList(new ArrayList<String>());
        int threads = Math.min(48, hosts.size());
        ExecutorService pool = Executors.newFixedThreadPool(threads, new ThreadFactory() {
            @Override
            public Thread newThread(Runnable r) {
                Thread t = new Thread(r, "AmbientSmbProbe");
                t.setDaemon(true);
                return t;
            }
        });
        try {
            for (final String ip : hosts) {
                pool.execute(new Runnable() {
                    @Override
                    public void run() {
                        if (isTcpOpen(ip, 445, 300))
                            open.add(ip);
                    }
                });
            }
            pool.shutdown();
            try { pool.awaitTermination(2500L, TimeUnit.MILLISECONDS); }
            catch (InterruptedException ignored) { }
        } finally {
            pool.shutdownNow();
        }
        List<String> result;
        synchronized (open) { result = new ArrayList<String>(open); }
        Collections.sort(result, new java.util.Comparator<String>() {
            @Override
            public int compare(String left, String right) {
                return lastOctet(left) - lastOctet(right);
            }
        });
        out.addAll(result);
    }

    private static int lastOctet(String ip) {
        int dot = ip == null ? -1 : ip.lastIndexOf('.');
        try { return dot < 0 ? 0 : Integer.parseInt(ip.substring(dot + 1)); }
        catch (Throwable ignored) { return 0; }
    }

    private static boolean isTcpOpen(String ip, int port, int timeoutMs) {
        Socket socket = new Socket();
        try {
            socket.connect(new InetSocketAddress(ip, port), timeoutMs);
            return true;
        } catch (Throwable ignored) {
            return false;
        } finally {
            try { socket.close(); } catch (Throwable ignored) { }
        }
    }

    /** Best-effort NetBIOS node-status name query (UDP 137). */
    private static String netbiosName(String ip) {
        DatagramSocket socket = null;
        try {
            socket = new DatagramSocket();
            socket.setSoTimeout(250);
            byte[] request = new byte[50];
            request[0] = (byte) 0x82;
            request[1] = (byte) 0x2b;
            request[5] = 1;   // one question
            request[12] = 0x20;
            int pos = 13;
            for (int i = 0; i < 16; i++) {
                int ch = i == 0 ? '*' : 0;
                request[pos++] = (byte) ('A' + ((ch >> 4) & 0x0f));
                request[pos++] = (byte) ('A' + (ch & 0x0f));
            }
            request[pos++] = 0;
            request[pos++] = 0x00;
            request[pos++] = 0x21;   // NBSTAT
            request[pos++] = 0x00;
            request[pos++] = 0x01;   // IN

            InetAddress address = InetAddress.getByName(ip);
            socket.send(new DatagramPacket(request, request.length, address, 137));
            byte[] response = new byte[1024];
            DatagramPacket packet = new DatagramPacket(response, response.length);
            socket.receive(packet);
            int length = packet.getLength();
            byte[] data = packet.getData();
            if (length < 12)
                return "";
            int questions = ((data[4] & 0xff) << 8) | (data[5] & 0xff);
            int answers = ((data[6] & 0xff) << 8) | (data[7] & 0xff);
            if (answers <= 0)
                return "";
            int off = 12;
            for (int i = 0; i < questions; i++) {
                off = skipDnsName(data, length, off);
                if (off < 0 || off + 4 > length)
                    return "";
                off += 4;
            }
            off = skipDnsName(data, length, off);
            if (off < 0 || off + 10 > length)
                return "";
            int type = ((data[off] & 0xff) << 8) | (data[off + 1] & 0xff);
            int rdLength = ((data[off + 8] & 0xff) << 8) | (data[off + 9] & 0xff);
            off += 10;
            if (type != 0x21 || rdLength < 1 || off + rdLength > length)
                return "";
            int count = data[off] & 0xff;
            int entry = off + 1;
            String best = "";
            for (int i = 0; i < count && entry + 18 <= off + rdLength; i++, entry += 18) {
                int suffix = data[entry + 15] & 0xff;
                int flags = ((data[entry + 16] & 0xff) << 8) | (data[entry + 17] & 0xff);
                if ((flags & 0x8000) != 0 || (suffix != 0x00 && suffix != 0x20))
                    continue;
                StringBuilder name = new StringBuilder();
                for (int j = 0; j < 15; j++) {
                    int ch = data[entry + j] & 0xff;
                    if (ch == 0 || ch == 32)
                        break;
                    name.append((char) ch);
                }
                String candidate = name.toString().trim();
                if (candidate.length() > best.length())
                    best = candidate;
            }
            return best;
        } catch (Throwable ignored) {
            return "";
        } finally {
            if (socket != null) {
                try { socket.close(); } catch (Throwable ignored) { }
            }
        }
    }

    private static int skipDnsName(byte[] data, int length, int offset) {
        int guard = 0;
        while (offset >= 0 && offset < length && guard++ < 128) {
            int label = data[offset] & 0xff;
            if (label == 0)
                return offset + 1;
            if ((label & 0xc0) == 0xc0)
                return offset + 2;
            offset += 1 + label;
        }
        return -1;
    }

    /** Serialized NsdManager resolving, one service at a time. */
    private static final class Resolver {
        private final android.net.nsd.NsdManager nsd;
        private final List<android.net.nsd.NsdServiceInfo> out;
        private final java.util.Queue<android.net.nsd.NsdServiceInfo> pending =
                new java.util.concurrent.ConcurrentLinkedQueue<android.net.nsd.NsdServiceInfo>();
        private final java.util.concurrent.atomic.AtomicBoolean resolving =
                new java.util.concurrent.atomic.AtomicBoolean(false);

        Resolver(android.net.nsd.NsdManager nsd, List<android.net.nsd.NsdServiceInfo> out) {
            this.nsd = nsd;
            this.out = out;
        }

        void enqueue(android.net.nsd.NsdServiceInfo info) {
            if (info == null) return;
            pending.add(info);
            tryResolve();
        }

        private void tryResolve() {
            if (!resolving.compareAndSet(false, true)) return;
            final android.net.nsd.NsdServiceInfo info = pending.poll();
            if (info == null) { resolving.set(false); return; }
            try {
                nsd.resolveService(info, new android.net.nsd.NsdManager.ResolveListener() {
                    public void onResolveFailed(android.net.nsd.NsdServiceInfo serviceInfo, int errorCode) {
                        addResolved(out, serviceInfo == null ? info : serviceInfo);
                        resolving.set(false);
                        tryResolve();
                    }
                    public void onServiceResolved(android.net.nsd.NsdServiceInfo serviceInfo) {
                        addResolved(out, serviceInfo);
                        resolving.set(false);
                        tryResolve();
                    }
                });
            } catch (Throwable t) {
                addResolved(out, info);
                resolving.set(false);
                tryResolve();
            }
        }
    }

    private static void addResolved(List<android.net.nsd.NsdServiceInfo> services,
            android.net.nsd.NsdServiceInfo serviceInfo) {
        if (serviceInfo == null) return;
        String name = serviceInfo.getServiceName() == null ? "" : serviceInfo.getServiceName();
        synchronized (services) {
            for (android.net.nsd.NsdServiceInfo s : services) {
                if (name.equals(s.getServiceName())) return;
            }
            services.add(serviceInfo);
        }
    }
}
