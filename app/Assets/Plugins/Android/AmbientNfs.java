import android.util.Log;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Collections;
import java.util.HashMap;
import java.util.Iterator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.atomic.AtomicBoolean;

/**
 * NFSv3 over TCP client for KuruPlayer, implemented with ONC RPC / XDR
 * directly (no third-party NFS library). The client talks to rpcbind on 111,
 * mountd (MOUNT v3) for export discovery / mounting, and nfsd (NFS v3) for
 * file operations. All network I/O runs on a dedicated worker thread, so the
 * Unity main thread never trips NetworkOnMainThreadException.
 */
public final class AmbientNfs {
    private static final String TAG = "AmbientNfs";

    private static final int RPC_VERSION = 2;
    private static final int PMAP_PROG = 100000;
    private static final int PMAP_VERS = 2;
    private static final int PMAP_GETPORT = 3;
    private static final int MOUNT_PROG = 100005;
    private static final int MOUNT_VERS = 3;
    private static final int MOUNT_MNT = 1;
    private static final int MOUNT_DUMP = 2;
    private static final int MOUNT_UMNT = 3;
    private static final int MOUNT_EXPORT = 5;
    private static final int NFS_PROG = 100003;
    private static final int NFS_VERS = 3;
    private static final int NFS_GETATTR = 1;
    private static final int NFS_READ = 6;
    private static final int NFS_WRITE = 7;
    private static final int NFS_CREATE = 8;
    private static final int NFS_MKDIR = 9;
    private static final int NFS_REMOVE = 12;
    private static final int NFS_RMDIR = 13;
    private static final int NFS_RENAME = 14;
    private static final int NFS_READDIR = 16;
    private static final int NFS_READDIRPLUS = 17;
    private static final int NFS_COMMIT = 21;

    private static final int IPPROTO_TCP = 6;
    private static final int FH_MAX = 128;
    private static final int RPC_TIMEOUT_MS = 20000;
    private static final int MAX_RPC_RECORD = 16 << 20;
    private static final int MAX_SESSIONS = 6;
    private static final long EXPORT_CACHE_MS = 30000L;

    private static final Object CACHE_LOCK = new Object();
    private static final LinkedHashMap<String, Session> SESSIONS =
            new LinkedHashMap<String, Session>(8, 0.75f, true);
    private static final HashMap<String, ExportCache> EXPORTS = new HashMap<String, ExportCache>();
    private static final ConcurrentHashMap<String, DownloadJob> DOWNLOAD_JOBS =
            new ConcurrentHashMap<String, DownloadJob>();

    private AmbientNfs() { }

    // ------------------------------------------------------------------ jobs

    private static final class DownloadJob {
        volatile boolean done;
        volatile String result;
        volatile long bytesCopied;
        volatile long totalBytes;
        volatile long startedAtMs;
        volatile String phase = "copy";
    }

    private static final class ExportCache {
        final List<String> exports;
        final long stampMs;
        ExportCache(List<String> exports, long stampMs) {
            this.exports = exports;
            this.stampMs = stampMs;
        }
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

    private static void logError(String operation, Throwable t) {
        String full = fullStack(t);
        try { Log.e(TAG, "OP " + operation + " FAILED\n" + full); } catch (Throwable ignore) { }
        try {
            android.content.Context ctx = context();
            if (ctx == null) return;
            File dir = ctx.getExternalFilesDir(null);
            if (dir == null) return;
            if (!dir.exists()) dir.mkdirs();
            File f = new File(dir, "ambient_nfs_error.txt");
            if (f.length() > 256 * 1024) f.delete();
            FileOutputStream os = new FileOutputStream(f, true);
            try {
                String head = "\n===== " + new java.util.Date() + "  op=" + operation + "\n";
                os.write(head.getBytes(StandardCharsets.UTF_8));
                os.write(full.getBytes(StandardCharsets.UTF_8));
            } finally {
                try { os.close(); } catch (Throwable ignore) { }
            }
        } catch (Throwable ignore) { }
    }

    private static String lastErrorFilePath() {
        android.content.Context ctx = context();
        if (ctx == null) return "";
        File dir = ctx.getExternalFilesDir(null);
        return dir == null ? "" : new File(dir, "ambient_nfs_error.txt").getAbsolutePath();
    }

    private static String messageOf(Throwable t) {
        String m = t == null ? "" : t.getMessage();
        if (m == null || m.isEmpty()) m = t == null ? "error" : t.getClass().getSimpleName();
        return m;
    }

    private static String detail(Throwable t) {
        if (t == null) return "error";
        StringBuilder sb = new StringBuilder(messageOf(t));
        Throwable cause = t.getCause();
        for (int level = 0; cause != null && level < 2; level++) {
            String cm = messageOf(cause);
            if (!sb.toString().contains(cm)) sb.append("\ncause: ").append(cm);
            cause = cause.getCause();
        }
        String path = lastErrorFilePath();
        if (path != null && path.length() > 0) sb.append("\nlog file: ").append(path);
        return sb.toString();
    }

    // ------------------------------------------------------------------ json

    private static JSONObject ok() {
        JSONObject o = new JSONObject();
        try { o.put("ok", true); } catch (Throwable ignore) { }
        return o;
    }

    private static String err(String message) {
        JSONObject o = new JSONObject();
        try { o.put("ok", false); o.put("error", message == null ? "error" : message); }
        catch (Throwable t) { return "{\"ok\":false,\"error\":\"json error\"}"; }
        return o.toString();
    }

    // ------------------------------------------------------------------ XDR

    private static final class XdrOut {
        private byte[] buf = new byte[256];
        private int len;

        private void ensure(int add) {
            if (len + add <= buf.length) return;
            int cap = buf.length;
            while (cap < len + add) cap <<= 1;
            byte[] next = new byte[cap];
            System.arraycopy(buf, 0, next, 0, len);
            buf = next;
        }

        void u32(int v) {
            ensure(4);
            buf[len++] = (byte) (v >>> 24);
            buf[len++] = (byte) (v >>> 16);
            buf[len++] = (byte) (v >>> 8);
            buf[len++] = (byte) v;
        }

        void u64(long v) {
            u32((int) (v >>> 32));
            u32((int) v);
        }

        void bool(boolean v) { u32(v ? 1 : 0); }

        void fixed(byte[] b, int off, int count) {
            ensure(count + 3);
            System.arraycopy(b, off, buf, len, count);
            len += count;
            int pad = (4 - (count & 3)) & 3;
            for (int i = 0; i < pad; i++) buf[len++] = 0;
        }

        void opaque(byte[] b) {
            if (b == null) b = new byte[0];
            u32(b.length);
            fixed(b, 0, b.length);
        }

        void str(String s) {
            if (s == null) s = "";
            opaque(s.getBytes(StandardCharsets.UTF_8));
        }

        void raw(byte[] b) {
            if (b == null || b.length == 0) return;
            ensure(b.length);
            System.arraycopy(b, 0, buf, len, b.length);
            len += b.length;
        }

        byte[] toByteArray() {
            byte[] out = new byte[len];
            System.arraycopy(buf, 0, out, 0, len);
            return out;
        }
    }

    private static final class XdrIn {
        private final byte[] buf;
        private final int end;
        private int pos;

        XdrIn(byte[] buf) { this(buf, 0, buf == null ? 0 : buf.length); }
        XdrIn(byte[] buf, int off, int length) {
            this.buf = buf == null ? new byte[0] : buf;
            this.pos = off;
            this.end = Math.min(this.buf.length, off + length);
        }

        private void need(int n) throws IOException {
            if (n < 0 || pos + n > end) throw new IOException("Truncated RPC reply");
        }

        int u32() throws IOException {
            need(4);
            int v = ((buf[pos] & 0xff) << 24) | ((buf[pos + 1] & 0xff) << 16)
                    | ((buf[pos + 2] & 0xff) << 8) | (buf[pos + 3] & 0xff);
            pos += 4;
            return v;
        }

        long u64() throws IOException {
            long hi = u32() & 0xffffffffL;
            long lo = u32() & 0xffffffffL;
            return (hi << 32) | lo;
        }

        boolean bool() throws IOException { return u32() != 0; }

        void skip(int n) throws IOException {
            need(n);
            pos += n;
        }

        byte[] fixed(int n) throws IOException {
            need(n);
            byte[] out = new byte[n];
            System.arraycopy(buf, pos, out, 0, n);
            pos += n;
            return out;
        }

        byte[] opaque(int max) throws IOException {
            long n = u32() & 0xffffffffL;
            if (n > max) throw new IOException("RPC opaque too large: " + n + " > " + max);
            byte[] out = fixed((int) n);
            int pad = (4 - ((int) n & 3)) & 3;
            if (pad > 0) skip(pad);
            return out;
        }

        String str(int max) throws IOException {
            return new String(opaque(max), StandardCharsets.UTF_8);
        }
    }

    private static final class Fattr {
        int type;
        int mode;
        int nlink;
        long size;
        long fileid;
        long mtimeSec;
        long mtimeNsec;
    }

    private static Fattr readFattr(XdrIn r) throws IOException {
        Fattr a = new Fattr();
        a.type = r.u32();
        a.mode = r.u32();
        a.nlink = r.u32();
        r.u32();                 // uid
        r.u32();                 // gid
        a.size = r.u64();
        r.u64();                 // used
        r.u64();                 // rdev (specdata3 = 2 x u32)
        r.u64();                 // fsid
        a.fileid = r.u64();
        r.u64();                 // atime
        a.mtimeSec = r.u32() & 0xffffffffL;
        a.mtimeNsec = r.u32() & 0xffffffffL;
        r.u64();                 // ctime
        return a;
    }

    private static void skipFattr(XdrIn r) throws IOException {
        r.skip(84);
    }

    private static Fattr readPostOpAttr(XdrIn r) throws IOException {
        return r.bool() ? readFattr(r) : null;
    }

    private static void skipPostOpAttr(XdrIn r) throws IOException {
        if (r.bool()) skipFattr(r);
    }

    private static void skipWccData(XdrIn r) throws IOException {
        if (r.bool()) r.skip(24);   // pre_op_attr: size(8) + mtime(8) + ctime(8)
        if (r.bool()) skipFattr(r); // post_op_attr
    }

    // ------------------------------------------------------------------ RPC

    private static final class NfsStatusException extends IOException {
        final int status;
        NfsStatusException(String op, int status) {
            super(op + ": " + nfsError(status) + " (NFS3ERR " + status + ")");
            this.status = status;
        }
    }

    private static final class RpcClient implements AutoCloseable {
        final String host;
        final int port;
        final int uid;
        final int gid;
        final boolean authSys;
        private Socket socket;
        private InputStream in;
        private OutputStream out;
        private int nextXid = (int) (System.nanoTime() & 0x3fffffff);

        RpcClient(String host, int port, int uid, int gid, boolean authSys) {
            this.host = host;
            this.port = port;
            this.uid = uid;
            this.gid = gid;
            this.authSys = authSys;
        }

        void connect(int timeoutMs) throws IOException {
            Socket s = new Socket();
            try {
                s.connect(new InetSocketAddress(host, port), timeoutMs);
                s.setSoTimeout(timeoutMs);
                s.setTcpNoDelay(true);
                s.setKeepAlive(true);
                socket = s;
                in = s.getInputStream();
                out = s.getOutputStream();
            } catch (IOException e) {
                try { s.close(); } catch (Throwable ignore) { }
                throw new IOException("NFS connection to " + host + ":" + port + " failed: " + messageOf(e), e);
            }
        }

        boolean isConnected() {
            return socket != null && socket.isConnected() && !socket.isClosed();
        }

        @Override
        public void close() {
            Socket s = socket;
            socket = null;
            in = null;
            out = null;
            if (s != null) { try { s.close(); } catch (Throwable ignore) { } }
        }

        private static byte[] authSysBody(int uid, int gid) {
            XdrOut a = new XdrOut();
            a.u32(0);                 // stamp
            a.str("kuruplayer");      // machinename
            a.u32(uid);
            a.u32(gid);
            a.u32(1);                 // auxiliary gids
            a.u32(gid);
            return a.toByteArray();
        }

        private byte[] readRecord() throws IOException {
            ByteArrayOutputStream acc = new ByteArrayOutputStream(1024);
            while (true) {
                byte[] h = new byte[4];
                readFully(h, 0, 4);
                int mark = ((h[0] & 0xff) << 24) | ((h[1] & 0xff) << 16)
                        | ((h[2] & 0xff) << 8) | (h[3] & 0xff);
                boolean last = (mark & 0x80000000) != 0;
                int len = mark & 0x7fffffff;
                if (len < 0 || acc.size() + len > MAX_RPC_RECORD)
                    throw new IOException("RPC reply too large (" + len + " bytes)");
                if (len > 0) {
                    byte[] chunk = new byte[len];
                    readFully(chunk, 0, len);
                    acc.write(chunk, 0, len);
                }
                if (last) break;
            }
            return acc.toByteArray();
        }

        private void readFully(byte[] buf, int off, int count) throws IOException {
            int got = 0;
            while (got < count) {
                int n = in.read(buf, off + got, count - got);
                if (n < 0) throw new IOException("NFS server closed the RPC connection");
                got += n;
            }
        }

        synchronized XdrIn call(int prog, int vers, int proc, byte[] args) throws IOException {
            if (!isConnected()) throw new IOException("NFS RPC connection is closed");
            nextXid++;
            if (nextXid <= 0) nextXid = 1;
            int xid = nextXid;
            XdrOut msg = new XdrOut();
            msg.u32(xid);
            msg.u32(0);           // CALL
            msg.u32(RPC_VERSION);
            msg.u32(prog);
            msg.u32(vers);
            msg.u32(proc);
            if (authSys) {
                byte[] cred = authSysBody(uid, gid);
                msg.u32(1);       // AUTH_SYS
                msg.u32(cred.length);
                msg.raw(cred);
            } else {
                msg.u32(0);       // AUTH_NONE
                msg.u32(0);
            }
            msg.u32(0);           // verifier AUTH_NONE
            msg.u32(0);
            if (args != null) msg.raw(args);
            byte[] body = msg.toByteArray();
            byte[] header = new byte[4];
            int mark = 0x80000000 | body.length;
            header[0] = (byte) (mark >>> 24);
            header[1] = (byte) (mark >>> 16);
            header[2] = (byte) (mark >>> 8);
            header[3] = (byte) mark;
            try {
                out.write(header);
                out.write(body);
                out.flush();
                byte[] reply = readRecord();
                return parseReply(reply, xid, prog, proc);
            } catch (IOException e) {
                close();
                throw e;
            }
        }

        private static XdrIn parseReply(byte[] reply, int expectXid, int prog, int proc) throws IOException {
            XdrIn r = new XdrIn(reply);
            int xid = r.u32();
            if (xid != expectXid) throw new IOException("RPC xid mismatch");
            int msgType = r.u32();
            if (msgType != 1) throw new IOException("RPC reply has wrong message type " + msgType);
            int replyStat = r.u32();
            if (replyStat == 1) {
                int reject = r.u32();
                String why = reject == 0 ? "RPC version mismatch" : "RPC call rejected";
                throw new IOException("NFS RPC denied: " + why);
            }
            if (replyStat != 0) throw new IOException("NFS RPC reply status " + replyStat);
            r.u32();              // verifier flavor
            r.opaque(400);        // verifier body
            int acceptStat = r.u32();
            if (acceptStat != 0) {
                String why;
                if (acceptStat == 1) why = "program unavailable";
                else if (acceptStat == 2) why = "program version mismatch";
                else if (acceptStat == 3) why = "procedure unavailable";
                else if (acceptStat == 4) why = "garbage arguments";
                else if (acceptStat == 5) why = "system error";
                else why = "accept status " + acceptStat;
                throw new IOException("NFS RPC failed: " + why + " (prog " + prog + " proc " + proc + ")");
            }
            return r;
        }
    }

    private static int getPort(String host, int prog, int vers) throws IOException {
        RpcClient pm = new RpcClient(host, 111, 0, 0, false);
        try {
            pm.connect(RPC_TIMEOUT_MS);
            XdrOut args = new XdrOut();
            args.u32(prog);
            args.u32(vers);
            args.u32(IPPROTO_TCP);
            args.u32(0);
            XdrIn r = pm.call(PMAP_PROG, PMAP_VERS, PMAP_GETPORT, args.toByteArray());
            int port = r.u32();
            if (port <= 0 || port > 65535)
                throw new IOException("rpcbind on " + host + " has no TCP port for program "
                        + prog + " v" + vers + " (is NFSv3 enabled?)");
            return port;
        } finally {
            pm.close();
        }
    }

    // ------------------------------------------------------------------ status

    private static String mountError(int status) {
        switch (status) {
            case 1: return "permission denied by mountd";
            case 2: return "export not found";
            case 5: return "I/O error in mountd";
            case 13: return "access denied";
            case 20: return "not a directory";
            case 22: return "invalid export path";
            case 63: return "export path too long";
            case 10004: return "mount protocol not supported";
            case 10006: return "mountd server fault";
            default: return "mount status " + status;
        }
    }

    private static String nfsError(int status) {
        switch (status) {
            case 1: return "permission denied";
            case 2: return "file or folder not found";
            case 5: return "I/O error";
            case 6: return "no such device or address";
            case 13: return "access denied (check export permissions, uid/gid or root_squash)";
            case 17: return "file already exists";
            case 20: return "not a directory";
            case 21: return "is a directory";
            case 22: return "invalid argument";
            case 27: return "file too large";
            case 28: return "no space left on device";
            case 30: return "read-only file system";
            case 31: return "too many links";
            case 63: return "name too long";
            case 66: return "directory not empty";
            case 70: return "stale file handle (reconnect)";
            case 71: return "remote server error";
            case 10001: return "bad file handle";
            case 10002: return "not synchronized";
            case 10003: return "bad cookie";
            case 10004: return "operation not supported by server";
            case 10005: return "reply buffer too small";
            case 10006: return "server fault";
            case 10007: return "bad type";
            case 10008: return "server busy (try again)";
            default: return "server status " + status;
        }
    }

    private static boolean retryableStatus(int status) {
        return status == 70 || status == 10001 || status == 10002;
    }

    // ------------------------------------------------------------------ paths

    private static String normalizeAbsPath(String p) {
        if (p == null) return "/";
        p = p.replace('\\', '/').trim();
        while (p.indexOf("//") >= 0) p = p.replace("//", "/");
        if (p.isEmpty()) return "/";
        if (!p.startsWith("/")) p = "/" + p;
        while (p.length() > 1 && p.endsWith("/")) p = p.substring(0, p.length() - 1);
        return p;
    }

    private static String normalizeExport(String e) {
        if (e == null) return "";
        e = e.replace('\\', '/').trim();
        while (e.indexOf("//") >= 0) e = e.replace("//", "/");
        if (e.isEmpty()) return "";
        if (!e.startsWith("/")) e = "/" + e;
        while (e.length() > 1 && e.endsWith("/")) e = e.substring(0, e.length() - 1);
        return e;
    }

    private static boolean pathWithin(String absPath, String export) {
        if ("/".equals(export)) return true;
        return absPath.equals(export) || absPath.startsWith(export + "/");
    }

    private static String relWithin(String absPath, String export) {
        if ("/".equals(export)) return absPath.length() <= 1 ? "" : absPath.substring(1);
        if (absPath.length() == export.length()) return "";
        if (absPath.length() > export.length() + 1 && absPath.startsWith(export + "/"))
            return absPath.substring(export.length() + 1);
        return "";
    }

    private static int parseId(String value, int def) {
        if (value == null) return def;
        String s = value.trim();
        if (s.isEmpty()) return def;
        try {
            long v = Long.parseLong(s);
            if (v < 0L || v > 0xffffffffL) return def;
            return (int) v;
        } catch (Throwable ignore) {
            return def;
        }
    }

    private static String fileNameOf(String absPath) {
        String p = normalizeAbsPath(absPath);
        int slash = p.lastIndexOf('/');
        return slash < 0 ? p : p.substring(slash + 1);
    }

    private static String parentPathOf(String absPath) {
        String p = normalizeAbsPath(absPath);
        int slash = p.lastIndexOf('/');
        if (slash <= 0) return "/";
        return p.substring(0, slash);
    }

    private static String baseName(String name) {
        String n = name == null ? "" : name.replace('\\', '/');
        int slash = n.lastIndexOf('/');
        if (slash >= 0) n = n.substring(slash + 1);
        return n;
    }

    // ------------------------------------------------------------------ mount / exports

    private static List<String> parseExports(RpcClient mount) throws IOException {
        XdrOut args = new XdrOut();
        XdrIn r = mount.call(MOUNT_PROG, MOUNT_VERS, MOUNT_EXPORT, args.toByteArray());
        // MOUNT3 EXPORT returns exportlist directly (no status field).
        List<String> out = new ArrayList<String>();
        boolean more = r.bool();
        int guard = 0;
        while (more && guard++ < 4096) {
            String dir = normalizeExport(r.str(4096));
            if (!dir.isEmpty() && !out.contains(dir)) out.add(dir);
            boolean group = r.bool();
            int gguard = 0;
            while (group && gguard++ < 4096) {
                r.str(4096);
                group = r.bool();
            }
            more = r.bool();
        }
        return out;
    }

    private static List<String> parseDump(RpcClient mount) throws IOException {
        XdrOut args = new XdrOut();
        XdrIn r = mount.call(MOUNT_PROG, MOUNT_VERS, MOUNT_DUMP, args.toByteArray());
        // MOUNT3 DUMP returns mountlist directly (no status field).
        List<String> out = new ArrayList<String>();
        boolean more = r.bool();
        int guard = 0;
        while (more && guard++ < 4096) {
            String dir = normalizeExport(r.str(4096));
            r.str(4096);   // hostname
            if (!dir.isEmpty() && !out.contains(dir)) out.add(dir);
            more = r.bool();
        }
        return out;
    }

    private static List<String> exportsFor(String host, int uid, int gid) throws IOException {
        String cacheKey = host.toLowerCase(Locale.ROOT) + "|" + uid + "|" + gid;
        synchronized (CACHE_LOCK) {
            ExportCache c = EXPORTS.get(cacheKey);
            if (c != null && System.currentTimeMillis() - c.stampMs <= EXPORT_CACHE_MS)
                return new ArrayList<String>(c.exports);
        }

        int mountPort = getPort(host, MOUNT_PROG, MOUNT_VERS);
        RpcClient mount = new RpcClient(host, mountPort, uid, gid, true);
        List<String> list = null;
        String firstError = null;
        try {
            mount.connect(RPC_TIMEOUT_MS);
            try {
                list = parseExports(mount);
            } catch (Throwable t) {
                firstError = messageOf(t);
            }
            if (list == null || list.isEmpty()) {
                try {
                    List<String> dumped = parseDump(mount);
                    if (dumped != null && !dumped.isEmpty()) list = dumped;
                } catch (Throwable t) {
                    if (firstError == null) firstError = messageOf(t);
                }
            }
            if (list == null) {
                throw new IOException(firstError == null ? "Cannot list NFS exports" : firstError);
            }
        } finally {
            mount.close();
        }

        Collections.sort(list, String.CASE_INSENSITIVE_ORDER);
        synchronized (CACHE_LOCK) {
            EXPORTS.put(cacheKey, new ExportCache(new ArrayList<String>(list), System.currentTimeMillis()));
        }
        return list;
    }

    private static void rememberExport(String host, int uid, int gid, String export) {
        String cacheKey = host.toLowerCase(Locale.ROOT) + "|" + uid + "|" + gid;
        String norm = normalizeExport(export);
        if (norm.isEmpty()) return;
        synchronized (CACHE_LOCK) {
            ExportCache old = EXPORTS.get(cacheKey);
            if (old == null) return;
            // Keep the server's full list; only ensure the mounted export is on it.
            if (!old.exports.contains(norm)) old.exports.add(norm);
        }
    }

    private static String findExport(String host, String absPath, int uid, int gid) throws IOException {
        List<String> exports = exportsFor(host, uid, gid);
        String best = null;
        for (String e : exports) {
            String norm = normalizeExport(e);
            if (norm.isEmpty() || !pathWithin(absPath, norm)) continue;
            if (best == null || norm.length() > best.length()) best = norm;
        }
        if (best == null) {
            StringBuilder sb = new StringBuilder();
            sb.append("No NFS export matches ").append(absPath);
            if (!exports.isEmpty()) {
                sb.append(". Exports on ").append(host).append(": ");
                for (int i = 0; i < exports.size(); i++) {
                    if (i > 0) sb.append(", ");
                    sb.append(exports.get(i));
                }
            } else {
                sb.append(". The server exported no folders to this client.");
            }
            throw new IOException(sb.toString());
        }
        return best;
    }

    private static byte[] mountExport(String host, String exportRoot, int uid, int gid) throws IOException {
        int mountPort = getPort(host, MOUNT_PROG, MOUNT_VERS);
        RpcClient mount = new RpcClient(host, mountPort, uid, gid, true);
        try {
            mount.connect(RPC_TIMEOUT_MS);
            XdrOut args = new XdrOut();
            args.str(exportRoot);
            XdrIn r = mount.call(MOUNT_PROG, MOUNT_VERS, MOUNT_MNT, args.toByteArray());
            int status = r.u32();
            if (status != 0)
                throw new IOException("NFS mount of " + exportRoot + " denied: " + mountError(status));
            byte[] fh = r.opaque(FH_MAX);
            if (fh == null || fh.length == 0)
                throw new IOException("NFS mount of " + exportRoot + " returned an empty file handle");
            return fh;
        } finally {
            mount.close();
        }
    }

    // ------------------------------------------------------------------ session

    private static final class Lookup {
        final byte[] fh;
        final Fattr attrs;
        Lookup(byte[] fh, Fattr attrs) { this.fh = fh; this.attrs = attrs; }
    }

    private static final class ReadResult {
        final byte[] data;
        final boolean eof;
        ReadResult(byte[] data, boolean eof) { this.data = data; this.eof = eof; }
    }

    private static final class DirEntry {
        final String name;
        final boolean isDirectory;
        final long size;
        DirEntry(String name, boolean isDirectory, long size) {
            this.name = name; this.isDirectory = isDirectory; this.size = size;
        }
    }

    private static final class ListResult {
        final String exportRoot;
        final List<DirEntry> entries;
        ListResult(String exportRoot, List<DirEntry> entries) {
            this.exportRoot = exportRoot; this.entries = entries;
        }
    }

    private static final class Session implements AutoCloseable {
        final String host;
        final int uid;
        final int gid;
        final String exportRoot;
        final int nfsPort;
        final byte[] rootFh;
        final String key;
        RpcClient rpc;
        volatile long lastUsedMs;
        volatile int readMax = 1 << 20;
        volatile int writeMax = 512 << 10;

        Session(String host, int uid, int gid, String exportRoot, int nfsPort, byte[] rootFh) {
            this.host = host;
            this.uid = uid;
            this.gid = gid;
            this.exportRoot = exportRoot;
            this.nfsPort = nfsPort;
            this.rootFh = rootFh;
            this.key = host.toLowerCase(Locale.ROOT) + "|" + uid + "|" + gid + "|" + exportRoot;
            this.lastUsedMs = System.currentTimeMillis();
        }

        void ensureRpc() throws IOException {
            if (rpc != null && rpc.isConnected()) return;
            closeRpc();
            RpcClient c = new RpcClient(host, nfsPort, uid, gid, true);
            c.connect(RPC_TIMEOUT_MS);
            rpc = c;
        }

        void closeRpc() {
            RpcClient c = rpc;
            rpc = null;
            if (c != null) c.close();
        }

        @Override
        public void close() { closeRpc(); }

        private static Lookup parseLookupReply(XdrIn r, String what) throws IOException {
            int status = r.u32();
            if (status != 0) throw new NfsStatusException(what, status);
            byte[] fh = r.opaque(FH_MAX);
            Fattr attrs = readPostOpAttr(r);
            skipPostOpAttr(r);   // directory attributes
            return new Lookup(fh, attrs);
        }

        Lookup lookup(byte[] dirFh, String name) throws IOException {
            ensureRpc();
            XdrOut args = new XdrOut();
            args.opaque(dirFh);
            args.str(name);
            XdrIn r = rpc.call(NFS_PROG, NFS_VERS, 3, args.toByteArray()); // LOOKUP
            Lookup lk = parseLookupReply(r, "LOOKUP " + name);
            if (lk.attrs == null)
                lk = new Lookup(lk.fh, getAttr(lk.fh));
            return lk;
        }

        Fattr getAttr(byte[] fh) throws IOException {
            ensureRpc();
            XdrOut args = new XdrOut();
            args.opaque(fh);
            XdrIn r = rpc.call(NFS_PROG, NFS_VERS, NFS_GETATTR, args.toByteArray());
            int status = r.u32();
            if (status != 0) throw new NfsStatusException("GETATTR", status);
            return readFattr(r);
        }

        Lookup lookupRelative(String rel) throws IOException {
            byte[] cur = rootFh;
            Fattr attrs = null;
            String clean = rel == null ? "" : rel.replace('\\', '/');
            String[] parts = clean.split("/");
            for (String part : parts) {
                if (part == null || part.isEmpty() || ".".equals(part)) continue;
                Lookup lk = lookup(cur, part);
                cur = lk.fh;
                attrs = lk.attrs;
            }
            if (attrs == null) attrs = getAttr(cur);
            return new Lookup(cur, attrs);
        }

        Lookup lookupAbsolute(String absPath) throws IOException {
            String norm = normalizeAbsPath(absPath);
            return lookupRelative(relWithin(norm, exportRoot));
        }

        int readOnce(byte[] fh, long offset, int count, ReadResult[] out, byte[] buf) throws IOException {
            XdrOut args = new XdrOut();
            args.opaque(fh);
            args.u64(offset);
            args.u32(count);
            XdrIn r = rpc.call(NFS_PROG, NFS_VERS, NFS_READ, args.toByteArray());
            int status = r.u32();
            if (status != 0) throw new NfsStatusException("READ", status);
            skipPostOpAttr(r);   // file attributes
            r.u32();             // count
            boolean eof = r.bool();
            byte[] data = r.opaque(8 << 20);
            if (data.length > count) {
                byte[] cut = new byte[count];
                System.arraycopy(data, 0, cut, 0, count);
                data = cut;
            }
            out[0] = new ReadResult(data, eof);
            return data.length;
        }

        ReadResult read(byte[] fh, long offset, int count) throws IOException {
            ensureRpc();
            int ask = Math.max(1, Math.min(count, readMax));
            while (true) {
                try {
                    ReadResult[] out = new ReadResult[1];
                    readOnce(fh, offset, ask, out, null);
                    return out[0];
                } catch (NfsStatusException e) {
                    if ((e.status == 22 || e.status == 27) && ask > 8192) {
                        ask = Math.max(4096, ask / 2);
                        readMax = ask;
                        continue;
                    }
                    throw e;
                }
            }
        }

        private int writeOnce(byte[] fh, long offset, byte[] data, int dataOff, int len) throws IOException {
            XdrOut args = new XdrOut();
            args.opaque(fh);
            args.u64(offset);
            args.u32(len);
            args.u32(2);   // FILE_SYNC
            args.opaque(slice(data, dataOff, len));
            XdrIn r = rpc.call(NFS_PROG, NFS_VERS, NFS_WRITE, args.toByteArray());
            int status = r.u32();
            if (status != 0) throw new NfsStatusException("WRITE", status);
            skipWccData(r);
            int written = r.u32();
            r.u32();       // committed
            r.skip(8);     // write verifier
            return written;
        }

        int write(byte[] fh, long offset, byte[] data, int dataOff, int len) throws IOException {
            ensureRpc();
            int chunk = Math.max(1, Math.min(len, writeMax));
            while (true) {
                try {
                    return writeOnce(fh, offset, data, dataOff, chunk);
                } catch (NfsStatusException e) {
                    if ((e.status == 22 || e.status == 27) && chunk > 16384) {
                        chunk = Math.max(8192, chunk / 2);
                        writeMax = chunk;
                        continue;
                    }
                    throw e;
                }
            }
        }

        private static byte[] slice(byte[] data, int off, int len) {
            byte[] out = new byte[len];
            System.arraycopy(data, off, out, 0, len);
            return out;
        }

        private Lookup createFile(byte[] dirFh, String name) throws IOException {
            ensureRpc();
            XdrOut args = new XdrOut();
            args.opaque(dirFh);
            args.str(name);
            args.u32(0);          // UNCHECKED
            writeSattr(args, 0644, 0);
            XdrIn r = rpc.call(NFS_PROG, NFS_VERS, NFS_CREATE, args.toByteArray());
            int status = r.u32();
            if (status != 0) throw new NfsStatusException("CREATE " + name, status);
            byte[] fh = null;
            Fattr attrs = null;
            if (r.bool()) fh = r.opaque(FH_MAX);
            if (r.bool()) attrs = readFattr(r);
            skipWccData(r);
            if (fh == null || fh.length == 0) {
                Lookup lk = lookup(dirFh, name);
                return lk;
            }
            return new Lookup(fh, attrs);
        }

        private Lookup mkdir(byte[] dirFh, String name) throws IOException {
            ensureRpc();
            XdrOut args = new XdrOut();
            args.opaque(dirFh);
            args.str(name);
            writeSattr(args, 0755, 0);
            XdrIn r = rpc.call(NFS_PROG, NFS_VERS, NFS_MKDIR, args.toByteArray());
            int status = r.u32();
            if (status != 0) throw new NfsStatusException("MKDIR " + name, status);
            byte[] fh = null;
            Fattr attrs = null;
            if (r.bool()) fh = r.opaque(FH_MAX);
            if (r.bool()) attrs = readFattr(r);
            skipWccData(r);
            if (fh == null || fh.length == 0) {
                Lookup lk = lookup(dirFh, name);
                return lk;
            }
            return new Lookup(fh, attrs);
        }

        private int remove(byte[] dirFh, String name, boolean dir) throws IOException {
            ensureRpc();
            XdrOut args = new XdrOut();
            args.opaque(dirFh);
            args.str(name);
            XdrIn r = rpc.call(NFS_PROG, NFS_VERS, dir ? NFS_RMDIR : NFS_REMOVE, args.toByteArray());
            int status = r.u32();
            if (status == 0) skipWccData(r);
            return status;
        }

        private int rename(byte[] fromDir, String fromName, byte[] toDir, String toName) throws IOException {
            ensureRpc();
            XdrOut args = new XdrOut();
            args.opaque(fromDir);
            args.str(fromName);
            args.opaque(toDir);
            args.str(toName);
            XdrIn r = rpc.call(NFS_PROG, NFS_VERS, NFS_RENAME, args.toByteArray());
            int status = r.u32();
            if (status == 0) skipWccData(r);
            return status;
        }

        private void commit(byte[] fh) {
            try {
                XdrOut args = new XdrOut();
                args.opaque(fh);
                args.u64(0);
                args.u32(0);
                XdrIn r = rpc.call(NFS_PROG, NFS_VERS, NFS_COMMIT, args.toByteArray());
                int status = r.u32();
                if (status == 0) {
                    skipWccData(r);
                    r.skip(8);
                }
            } catch (Throwable ignore) { }
        }

        private Lookup ensureDirPath(byte[] start, String[] parts, int count, boolean create) throws IOException {
            byte[] cur = start;
            Fattr attrs = null;
            for (int i = 0; i < count; i++) {
                String part = parts[i];
                if (part == null || part.isEmpty() || ".".equals(part)) continue;
                Lookup lk;
                try {
                    lk = lookup(cur, part);
                } catch (NfsStatusException e) {
                    if (!create || e.status != 2) throw e;
                    lk = mkdir(cur, part);
                }
                cur = lk.fh;
                attrs = lk.attrs;
            }
            if (attrs == null) attrs = getAttr(cur);
            return new Lookup(cur, attrs);
        }

        /** Resolve the parent directory of absPath, optionally creating missing parents. */
        Lookup parentForWrite(String absPath, boolean create) throws IOException {
            String norm = normalizeAbsPath(absPath);
            String rel = relWithin(norm, exportRoot);
            if (rel.isEmpty())
                throw new IOException("Cannot write directly at the NFS export root: " + norm);
            int slash = rel.lastIndexOf('/');
            String parentRel = slash < 0 ? "" : rel.substring(0, slash);
            if (parentRel.isEmpty()) return new Lookup(rootFh, getAttr(rootFh));
            return ensureDirPath(rootFh, parentRel.split("/"), parentRel.split("/").length, create);
        }

        private void writeSattr(XdrOut out, int mode, long size) {
            out.bool(true);       // set_mode
            out.u32(mode & 07777);
            out.bool(false);      // set_uid
            out.bool(false);      // set_gid
            out.bool(true);       // set_size
            out.u64(size);
            out.u32(0);           // set_atime: DONT_CHANGE
            out.u32(0);           // set_mtime: DONT_CHANGE
        }

        private List<DirEntry> readDirPlus(byte[] dirFh) throws IOException {
            List<DirEntry> entries = new ArrayList<DirEntry>();
            long cookie = 0L;
            byte[] verf = new byte[8];
            int pages = 0;
            while (pages++ < 4096) {
                XdrOut args = new XdrOut();
                args.opaque(dirFh);
                args.u64(cookie);
                args.fixed(verf, 0, 8);
                args.u32(8192);    // dircount
                args.u32(32768);   // maxcount
                XdrIn r = rpc.call(NFS_PROG, NFS_VERS, NFS_READDIRPLUS, args.toByteArray());
                int status = r.u32();
                if (status != 0) throw new NfsStatusException("READDIRPLUS", status);
                if (r.bool()) skipFattr(r);
                verf = r.fixed(8);
                boolean more = r.bool();
                long pageLastCookie = cookie;
                int countOnPage = 0;
                while (more) {
                    r.u64();                 // fileid
                    String name = r.str(4096);
                    long entryCookie = r.u64();
                    Fattr attrs = null;
                    byte[] entryFh = null;
                    if (r.bool()) attrs = readFattr(r);
                    if (r.bool()) entryFh = r.opaque(FH_MAX);
                    if (!".".equals(name) && !"..".equals(name) && !name.isEmpty()) {
                        if (attrs == null) {
                            if (entryFh != null) {
                                try { attrs = getAttr(entryFh); }
                                catch (Throwable ignore) { }
                            }
                            if (attrs == null) {
                                try { Lookup lk = lookup(dirFh, name); attrs = lk.attrs; }
                                catch (Throwable ignore) { }
                            }
                        }
                        boolean isDir = attrs != null && attrs.type == 2;
                        long size = attrs != null ? attrs.size : 0L;
                        entries.add(new DirEntry(name, isDir, size));
                    }
                    pageLastCookie = entryCookie;
                    countOnPage++;
                    more = r.bool();     // nextentry
                }
                boolean eof = r.bool();
                if (eof || countOnPage == 0) break;
                cookie = pageLastCookie;
            }
            return entries;
        }

        private List<DirEntry> readDirBasic(byte[] dirFh) throws IOException {
            List<DirEntry> entries = new ArrayList<DirEntry>();
            long cookie = 0L;
            byte[] verf = new byte[8];
            int pages = 0;
            while (pages++ < 4096) {
                XdrOut args = new XdrOut();
                args.opaque(dirFh);
                args.u64(cookie);
                args.fixed(verf, 0, 8);
                args.u32(32768);
                XdrIn r = rpc.call(NFS_PROG, NFS_VERS, NFS_READDIR, args.toByteArray());
                int status = r.u32();
                if (status != 0) throw new NfsStatusException("READDIR", status);
                if (r.bool()) skipFattr(r);
                verf = r.fixed(8);
                boolean more = r.bool();
                long pageLastCookie = cookie;
                int countOnPage = 0;
                List<String> names = new ArrayList<String>();
                while (more) {
                    r.u64();                 // fileid
                    String name = r.str(4096);
                    long entryCookie = r.u64();
                    if (!".".equals(name) && !"..".equals(name) && !name.isEmpty())
                        names.add(name);
                    pageLastCookie = entryCookie;
                    countOnPage++;
                    more = r.bool();
                }
                boolean eof = r.bool();
                for (String name : names) {
                    boolean isDir = false;
                    long size = 0L;
                    try {
                        Lookup lk = lookup(dirFh, name);
                        isDir = lk.attrs != null && lk.attrs.type == 2;
                        size = lk.attrs != null ? lk.attrs.size : 0L;
                    } catch (Throwable ignore) { }
                    entries.add(new DirEntry(name, isDir, size));
                }
                if (eof || countOnPage == 0) break;
                cookie = pageLastCookie;
            }
            return entries;
        }

        List<DirEntry> readDirectory(byte[] dirFh) throws IOException {
            try {
                return readDirPlus(dirFh);
            } catch (NfsStatusException e) {
                if (e.status == 10004 || e.status == 22 || e.status == 10005 || e.status == 10007)
                    return readDirBasic(dirFh);
                throw e;
            }
        }
    }

    private static Session sessionFor(String host, String absPath, int uid, int gid) throws IOException {
        String norm = normalizeAbsPath(absPath);
        String exportRoot = findExport(host, norm, uid, gid);
        String key = host.toLowerCase(Locale.ROOT) + "|" + uid + "|" + gid + "|" + exportRoot;
        synchronized (CACHE_LOCK) {
            Session cached = SESSIONS.get(key);
            if (cached != null) {
                cached.lastUsedMs = System.currentTimeMillis();
                return cached;
            }
        }
        int nfsPort = getPort(host, NFS_PROG, NFS_VERS);
        byte[] rootFh = mountExport(host, exportRoot, uid, gid);
        Session created = new Session(host, uid, gid, exportRoot, nfsPort, rootFh);
        try {
            created.ensureRpc();
        } catch (IOException e) {
            created.close();
            throw e;
        }
        rememberExport(host, uid, gid, exportRoot);
        synchronized (CACHE_LOCK) {
            Session existing = SESSIONS.get(key);
            if (existing != null) {
                existing.lastUsedMs = System.currentTimeMillis();
                created.close();
                return existing;
            }
            SESSIONS.put(key, created);
            evictSessionsLocked();
        }
        return created;
    }

    private static void evictSessionsLocked() {
        while (SESSIONS.size() > MAX_SESSIONS) {
            Iterator<Map.Entry<String, Session>> it = SESSIONS.entrySet().iterator();
            if (!it.hasNext()) break;
            Session oldest = it.next().getValue();
            it.remove();
            try { oldest.close(); } catch (Throwable ignore) { }
        }
    }

    private static void invalidate(Session s) {
        if (s == null) return;
        synchronized (CACHE_LOCK) {
            Session cur = SESSIONS.get(s.key);
            if (cur == s) SESSIONS.remove(s.key);
        }
        try { s.close(); } catch (Throwable ignore) { }
    }

    private static boolean retryableFailure(Session s, Throwable t) {
        if (t instanceof NfsStatusException)
            return retryableStatus(((NfsStatusException) t).status);
        if (t instanceof IOException) {
            if (s == null || s.rpc == null || !s.rpc.isConnected()) return true;
        }
        return false;
    }

    private static String hostOfArg(String host) throws IOException {
        String h = host == null ? "" : host.trim();
        if (h.isEmpty()) throw new IOException("NFS host is empty");
        return h;
    }

    private interface SessionOp<T> {
        T run(Session s) throws Exception;
    }

    private static <T> T withSession(String host, String absPath, int uid, int gid, SessionOp<T> op) throws Exception {
        String h = hostOfArg(host);
        Session s = sessionFor(h, absPath, uid, gid);
        try {
            return op.run(s);
        } catch (Throwable t) {
            if (retryableFailure(s, t)) {
                invalidate(s);
                Session fresh = sessionFor(h, absPath, uid, gid);
                return op.run(fresh);
            }
            if (t instanceof Exception) throw (Exception) t;
            if (t instanceof Error) throw (Error) t;
            throw new Exception(t);
        }
    }

    private static ListResult listCore(Session s, String absPath) throws Exception {
        String norm = normalizeAbsPath(absPath);
        Lookup dir = s.lookupAbsolute(norm);
        if (dir.attrs != null && dir.attrs.type != 2)
            throw new IOException("Not a directory: " + norm);
        List<DirEntry> entries = s.readDirectory(dir.fh);
        return new ListResult(s.exportRoot, entries);
    }

    // ------------------------------------------------------------------ worker

    private interface Work<T> {
        T run() throws Exception;
    }

    private static <T> T onWorker(final String op, final Work<T> work, long timeoutMs) throws Exception {
        final Object[] result = new Object[1];
        final Throwable[] error = new Throwable[1];
        Thread thread = new Thread(new Runnable() {
            public void run() {
                try { result[0] = work.run(); }
                catch (Throwable t) { error[0] = t; }
            }
        }, "AmbientNfs-" + op);
        thread.setDaemon(true);
        thread.start();
        try {
            if (timeoutMs <= 0) thread.join();
            else thread.join(timeoutMs);
        } catch (InterruptedException e) {
            Thread.currentThread().interrupt();
            throw new IOException("NFS " + op + " interrupted");
        }
        if (thread.isAlive()) {
            thread.interrupt();
            throw new IOException("NFS " + op + " timed out");
        }
        if (error[0] != null) {
            if (error[0] instanceof Exception) throw (Exception) error[0];
            if (error[0] instanceof Error) throw (Error) error[0];
            throw new Exception(error[0]);
        }
        @SuppressWarnings("unchecked")
        T value = (T) result[0];
        return value;
    }

    // ------------------------------------------------------------------ list / exists

    public static String list(final String host, final String absPath, final String uidStr, final String gidStr) {
        try {
            final int uid = parseId(uidStr, 0);
            final int gid = parseId(gidStr, 0);
            ListResult res = onWorker("list", new Work<ListResult>() {
                public ListResult run() throws Exception {
                    return withSession(host, absPath, uid, gid, new SessionOp<ListResult>() {
                        public ListResult run(Session s) throws Exception { return listCore(s, absPath); }
                    });
                }
            }, 45000L);
            JSONArray entries = new JSONArray();
            for (DirEntry e : res.entries) {
                JSONObject o = new JSONObject();
                o.put("name", e.name);
                o.put("isDirectory", e.isDirectory);
                o.put("size", e.size);
                entries.put(o);
            }
            JSONObject reply = ok();
            reply.put("export", res.exportRoot);
            reply.put("entries", entries);
            return reply.toString();
        } catch (Throwable t) {
            logError("list", t);
            return err(detail(t));
        }
    }

    private static boolean exists(final String host, final String absPath, final String uidStr,
            final String gidStr, final boolean wantDir) {
        try {
            final int uid = parseId(uidStr, 0);
            final int gid = parseId(gidStr, 0);
            Boolean res = onWorker("exists", new Work<Boolean>() {
                public Boolean run() throws Exception {
                    return withSession(host, absPath, uid, gid, new SessionOp<Boolean>() {
                        public Boolean run(Session s) throws Exception {
                            Lookup lk = s.lookupAbsolute(absPath);
                            boolean isDir = lk.attrs != null && lk.attrs.type == 2;
                            return wantDir ? isDir : !isDir;
                        }
                    });
                }
            }, 30000L);
            return res != null && res.booleanValue();
        } catch (Throwable t) {
            return false;
        }
    }

    public static boolean fileExists(String host, String absPath, String uid, String gid) {
        return exists(host, absPath, uid, gid, false);
    }

    public static boolean folderExists(String host, String absPath, String uid, String gid) {
        return exists(host, absPath, uid, gid, true);
    }

    public static long fileSize(String host, String absPath, String uidStr, String gidStr) {
        try {
            final int uid = parseId(uidStr, 0);
            final int gid = parseId(gidStr, 0);
            Long res = onWorker("size", new Work<Long>() {
                public Long run() throws Exception {
                    return withSession(host, absPath, uid, gid, new SessionOp<Long>() {
                        public Long run(Session s) throws Exception {
                            Lookup lk = s.lookupAbsolute(absPath);
                            return lk.attrs == null ? 0L : lk.attrs.size;
                        }
                    });
                }
            }, 30000L);
            return res == null ? -1L : res.longValue();
        } catch (Throwable t) {
            return -1L;
        }
    }

    // ------------------------------------------------------------------ loopback stream

    public static String streamUrl(String host, String absPath, String uid, String gid) throws Exception {
        String h = hostOfArg(host);
        String norm = normalizeAbsPath(absPath);
        String name = fileNameOf(norm);
        int uidValue = parseId(uid, 0);
        int gidValue = parseId(gid, 0);
        return AmbientNfsStream.url(h, norm, uidValue, gidValue, name);
    }

    /** Long-lived lazy NFS session for loopback streaming; ranges share the session. */
    public static final class StreamHandle implements AutoCloseable {
        private final String host;
        private final String absPath;
        private final int uid;
        private final int gid;
        private volatile boolean closed;
        private Session session;
        private Lookup file;

        StreamHandle(String host, String absPath, int uid, int gid) {
            this.host = host;
            this.absPath = absPath;
            this.uid = uid;
            this.gid = gid;
        }

        private synchronized Lookup resolve() throws Exception {
            if (closed) throw new IOException("NFS stream closed");
            try {
                if (session == null) session = sessionFor(host, absPath, uid, gid);
                session.ensureRpc();
                file = session.lookupAbsolute(absPath);
                return file;
            } catch (Throwable t) {
                if (retryableFailure(session, t)) {
                    Session old = session;
                    session = null;
                    file = null;
                    if (old != null) invalidate(old);
                    session = sessionFor(host, absPath, uid, gid);
                    session.ensureRpc();
                    file = session.lookupAbsolute(absPath);
                    return file;
                }
                if (t instanceof Exception) throw (Exception) t;
                if (t instanceof Error) throw (Error) t;
                throw new Exception(t);
            }
        }

        public long size() throws Exception {
            Lookup lk = resolve();
            return lk.attrs == null ? -1L : lk.attrs.size;
        }

        public InputStream openRange(long offset, long maxLength) throws Exception {
            Lookup lk = resolve();
            if (lk.attrs != null && lk.attrs.type == 2)
                throw new IOException("Path is a directory: " + absPath);
            return new NfsRangeInputStream(this, session, lk.fh, Math.max(0L, offset), maxLength);
        }

        void markBroken(Session s) {
            synchronized (this) {
                if (s != null && s == session) {
                    session = null;
                    file = null;
                    try { s.close(); } catch (Throwable ignore) { }
                }
            }
        }

        @Override
        public void close() {
            closed = true;
            Session s;
            synchronized (this) {
                s = session;
                session = null;
                file = null;
            }
            if (s != null) invalidate(s);
        }
    }

    private static final class NfsRangeInputStream extends InputStream {
        private final StreamHandle owner;
        private final Session session;
        private final byte[] fh;
        private long offset;
        private long remaining;
        private boolean eof;
        private boolean closed;
        private final byte[] single = new byte[1];

        NfsRangeInputStream(StreamHandle owner, Session session, byte[] fh, long offset, long maxLength) {
            this.owner = owner;
            this.session = session;
            this.fh = fh;
            this.offset = offset;
            this.remaining = maxLength;   // -1 means to EOF
            this.eof = false;
        }

        @Override
        public int read() throws IOException {
            int n = read(single, 0, 1);
            return n < 0 ? -1 : (single[0] & 0xff);
        }

        @Override
        public int read(byte[] buffer, int bufferOffset, int length) throws IOException {
            if (buffer == null) throw new NullPointerException();
            if (bufferOffset < 0 || length < 0 || bufferOffset + length > buffer.length)
                throw new IndexOutOfBoundsException();
            if (length == 0) return 0;
            if (closed || eof || remaining == 0) return -1;

            int wanted = length;
            if (remaining > 0 && (long) wanted > remaining) wanted = (int) remaining;
            wanted = Math.min(wanted, 1 << 20);
            try {
                ReadResult rr = session.read(fh, offset, wanted);
                byte[] data = rr.data;
                if (data == null || data.length == 0) {
                    eof = true;
                    return -1;
                }
                int n = Math.min(data.length, wanted);
                System.arraycopy(data, 0, buffer, bufferOffset, n);
                offset += n;
                if (remaining > 0) remaining = Math.max(0L, remaining - n);
                if (rr.eof && n < wanted) eof = true;
                return n;
            } catch (IOException e) {
                owner.markBroken(session);
                throw e;
            }
        }

        @Override
        public void close() {
            closed = true;
        }
    }

    /// Open a lazy NFS stream handle. No network I/O happens until size()/openRange().
    public static StreamHandle openStream(String host, String absPath, String uidStr, String gidStr) throws Exception {
        String h = hostOfArg(host);
        String norm = normalizeAbsPath(absPath);
        if ("/".equals(norm)) throw new IOException("NFS stream needs a file path");
        int uid = parseId(uidStr, 0);
        int gid = parseId(gidStr, 0);
        return new StreamHandle(h, norm, uid, gid);
    }

    // ------------------------------------------------------------------ download / upload

    private static String downloadCore(String host, String absPath, int uid, int gid, String localOut,
            DownloadJob progress) throws Exception {
        final File outFile = new File(localOut);
        File parent = outFile.getParentFile();
        if (parent != null) parent.mkdirs();
        final DownloadJob job = progress;
        return withSession(host, absPath, uid, gid, new SessionOp<String>() {
            public String run(Session s) throws Exception {
                Lookup lk = s.lookupAbsolute(absPath);
                if (lk.attrs != null && lk.attrs.type == 2)
                    throw new IOException("Path is a directory: " + absPath);
                long total = lk.attrs == null ? 0L : lk.attrs.size;
                if (job != null) {
                    job.phase = "copy";
                    job.totalBytes = total;
                }
                long off = 0L;
                long remaining = total;
                try (FileOutputStream os = new FileOutputStream(outFile)) {
                    while (remaining > 0L) {
                        int ask = (int) Math.min(1 << 20, remaining);
                        ReadResult rr = s.read(lk.fh, off, ask);
                        int n = rr.data == null ? 0 : rr.data.length;
                        if (n <= 0) break;
                        os.write(rr.data, 0, n);
                        off += n;
                        remaining -= n;
                        if (job != null) job.bytesCopied += n;
                        if (rr.eof) break;
                    }
                    os.flush();
                }
                if (job != null && job.totalBytes <= 0L) job.totalBytes = job.bytesCopied;
                return ok().toString();
            }
        });
    }

    public static String downloadAsync(final String host, final String absPath, final String uidStr,
            final String gidStr, final String localOut) {
        final String jobId = java.util.UUID.randomUUID().toString();
        final DownloadJob job = new DownloadJob();
        job.startedAtMs = System.currentTimeMillis();
        DOWNLOAD_JOBS.put(jobId, job);
        final int uid = parseId(uidStr, 0);
        final int gid = parseId(gidStr, 0);
        try {
            Thread worker = new Thread(new Runnable() {
                public void run() {
                    String result;
                    try {
                        result = downloadCore(host, absPath, uid, gid, localOut, job);
                    } catch (Throwable t) {
                        logError("download", t);
                        result = err(detail(t));
                    }
                    job.result = result;
                    job.done = true;
                }
            }, "AmbientNfsDownload");
            worker.setDaemon(true);
            worker.start();
        } catch (Throwable t) {
            DOWNLOAD_JOBS.remove(jobId);
            logError("download", t);
            return err(detail(t));
        }
        JSONObject o = ok();
        try { o.put("jobId", jobId); } catch (Throwable ignore) { }
        return o.toString();
    }

    public static String downloadResult(String jobId) {
        try {
            if (jobId == null) return err("No download job id");
            DownloadJob job = DOWNLOAD_JOBS.get(jobId);
            if (job == null) return err("Unknown download job");
            if (!job.done) {
                JSONObject pending = ok();
                pending.put("done", false);
                pending.put("bytes", job.bytesCopied);
                pending.put("total", job.totalBytes);
                pending.put("elapsedMs", Math.max(0L, System.currentTimeMillis() - job.startedAtMs));
                pending.put("phase", job.phase == null ? "copy" : job.phase);
                return pending.toString();
            }
            DOWNLOAD_JOBS.remove(jobId);
            JSONObject done = ok();
            done.put("done", true);
            done.put("result", job.result == null ? err("Download produced no reply") : job.result);
            return done.toString();
        } catch (Throwable t) {
            logError("downloadResult", t);
            return err(detail(t));
        }
    }

    public static String download(final String host, final String absPath, final String uidStr,
            final String gidStr, final String localOut) {
        try {
            final int uid = parseId(uidStr, 0);
            final int gid = parseId(gidStr, 0);
            return onWorker("download", new Work<String>() {
                public String run() throws Exception {
                    return downloadCore(host, absPath, uid, gid, localOut, null);
                }
            }, 0L);
        } catch (Throwable t) {
            logError("download", t);
            return err(detail(t));
        }
    }

    public static String upload(final String host, final String absPath, final String uidStr,
            final String gidStr, final String localIn) {
        try {
            final int uid = parseId(uidStr, 0);
            final int gid = parseId(gidStr, 0);
            return onWorker("upload", new Work<String>() {
                public String run() throws Exception {
                    final File inFile = new File(localIn);
                    if (!inFile.isFile()) throw new IOException("Local file not found: " + localIn);
                    return withSession(host, absPath, uid, gid, new SessionOp<String>() {
                        public String run(Session s) throws Exception {
                            String norm = normalizeAbsPath(absPath);
                            String name = fileNameOf(norm);
                            if (name.isEmpty())
                                throw new IOException("NFS file name is empty");
                            Lookup parent = s.parentForWrite(norm, true);
                            Lookup target = s.createFile(parent.fh, name);
                            long off = 0L;
                            boolean needCommit = false;
                            byte[] buf = new byte[512 << 10];
                            try (FileInputStream in = new FileInputStream(inFile)) {
                                int n;
                                while ((n = in.read(buf)) != -1) {
                                    if (n == 0) continue;
                                    int done = 0;
                                    while (done < n) {
                                        int chunk = n - done;
                                        int w = s.write(target.fh, off + done, buf, done, chunk);
                                        if (w <= 0) throw new IOException("NFS server wrote 0 bytes");
                                        done += w;
                                        if (w < chunk) needCommit = true;
                                    }
                                    off += n;
                                }
                            }
                            if (needCommit) s.commit(target.fh);
                            return ok().toString();
                        }
                    });
                }
            }, 0L);
        } catch (Throwable t) {
            logError("upload", t);
            return err(detail(t));
        }
    }

    // ------------------------------------------------------------------ ops

    public static String deleteFile(final String host, final String absPath, final String uidStr,
            final String gidStr) {
        try {
            final int uid = parseId(uidStr, 0);
            final int gid = parseId(gidStr, 0);
            onWorker("delete", new Work<String>() {
                public String run() throws Exception {
                    return withSession(host, absPath, uid, gid, new SessionOp<String>() {
                        public String run(Session s) throws Exception {
                            String norm = normalizeAbsPath(absPath);
                            String name = fileNameOf(norm);
                            if (name.isEmpty())
                                throw new IOException("Cannot delete the NFS export root");
                            Lookup parent = s.parentForWrite(norm, false);
                            int status = s.remove(parent.fh, name, false);
                            if (status == 21) {   // ISDIR -> try RMDIR
                                status = s.remove(parent.fh, name, true);
                            }
                            if (status != 0) throw new NfsStatusException("REMOVE " + name, status);
                            return ok().toString();
                        }
                    });
                }
            }, 45000L);
            return ok().toString();
        } catch (Throwable t) {
            logError("delete", t);
            return err(detail(t));
        }
    }

    public static String rename(final String host, final String absPath, final String uidStr,
            final String gidStr, final String newName) {
        try {
            final int uid = parseId(uidStr, 0);
            final int gid = parseId(gidStr, 0);
            final String toName = baseName(newName);
            if (toName.isEmpty()) return err("Empty name");
            onWorker("rename", new Work<String>() {
                public String run() throws Exception {
                    return withSession(host, absPath, uid, gid, new SessionOp<String>() {
                        public String run(Session s) throws Exception {
                            String norm = normalizeAbsPath(absPath);
                            String fromName = fileNameOf(norm);
                            if (fromName.isEmpty())
                                throw new IOException("Cannot rename the NFS export root");
                            Lookup parent = s.parentForWrite(norm, false);
                            int status = s.rename(parent.fh, fromName, parent.fh, toName);
                            if (status != 0) throw new NfsStatusException("RENAME", status);
                            return ok().toString();
                        }
                    });
                }
            }, 45000L);
            return ok().toString();
        } catch (Throwable t) {
            logError("rename", t);
            return err(detail(t));
        }
    }

    public static String probeExports(final String host, final String uidStr, final String gidStr) {
        try {
            final String h = hostOfArg(host);
            final int uid = parseId(uidStr, 0);
            final int gid = parseId(gidStr, 0);
            List<String> exports = onWorker("exports", new Work<List<String>>() {
                public List<String> run() throws Exception {
                    synchronized (CACHE_LOCK) { EXPORTS.remove(h.toLowerCase(Locale.ROOT) + "|" + uid + "|" + gid); }
                    return exportsFor(h, uid, gid);
                }
            }, 45000L);
            JSONArray arr = new JSONArray();
            for (String e : exports) arr.put(e);
            JSONObject reply = ok();
            reply.put("exports", arr);
            if (exports.isEmpty()) reply.put("hint", "No NFS exports announced by " + h + ".");
            return reply.toString();
        } catch (Throwable t) {
            logError("probeExports", t);
            return err(detail(t));
        }
    }

    // ------------------------------------------------------------------ NSD discovery

    public static String discoverNfs(int timeoutMs) {
        JSONArray found = new JSONArray();
        String error = "";

        android.content.Context context;
        try {
            Class<?> unityPlayer = Class.forName("com.unity3d.player.UnityPlayer");
            Object activity = unityPlayer.getField("currentActivity").get(null);
            if (activity == null) return err("No Android activity");
            context = (android.content.Context) activity;
        } catch (Throwable t) {
            logError("discover", t);
            return err(detail(t));
        }

        android.net.nsd.NsdManager nsd =
                (android.net.nsd.NsdManager) context.getSystemService(android.content.Context.NSD_SERVICE);
        if (nsd == null) return err("NsdManager unavailable");

        Object multicastLock = null;
        try {
            android.net.wifi.WifiManager wifi =
                    (android.net.wifi.WifiManager) context.getApplicationContext()
                            .getSystemService(android.content.Context.WIFI_SERVICE);
            if (wifi != null) {
                android.net.wifi.WifiManager.MulticastLock lock = wifi.createMulticastLock("kuruplayer_nfs");
                lock.setReferenceCounted(true);
                lock.acquire();
                multicastLock = lock;
            }
        } catch (Throwable ignore) { }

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
            nsd.discoverServices("_nfs._tcp", android.net.nsd.NsdManager.PROTOCOL_DNS_SD, listener);
            long wait = timeoutMs <= 0 ? 4000 : timeoutMs;
            Thread.sleep(wait);
            try { nsd.stopServiceDiscovery(listener); } catch (Throwable ignore) { }
            Thread.sleep(400);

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
                    } catch (Throwable ignore) { }
                    if (address == null || address.isEmpty()) address = host;
                    if (port == 0) port = 2049;
                    try {
                        o.put("name", name);
                        o.put("host", host);
                        o.put("address", address);
                        o.put("port", port);
                        found.put(o);
                    } catch (Throwable ignore) { }
                }
            }
        } catch (Throwable t) {
            logError("discover", t);
            error = detail(t);
        } finally {
            if (multicastLock != null) {
                try { ((android.net.wifi.WifiManager.MulticastLock) multicastLock).release(); }
                catch (Throwable ignore) { }
            }
        }

        JSONObject reply = new JSONObject();
        try {
            reply.put("ok", error.isEmpty());
            if (!error.isEmpty()) reply.put("error", error);
            if (error.isEmpty() && found.length() == 0) {
                reply.put("hint", discoveryFailure[0] != 0
                        ? ("mDNS discovery failed with code " + discoveryFailure[0])
                        : "No devices announce _nfs._tcp on this network.");
            }
            reply.put("devices", found);
        } catch (Throwable t) {
            logError("discover", t);
            return err(detail(t));
        }
        return reply.toString();
    }

    /** Serialized NsdManager resolving, one service at a time. */
    private static final class Resolver {
        private final android.net.nsd.NsdManager nsd;
        private final List<android.net.nsd.NsdServiceInfo> out;
        private final java.util.Queue<android.net.nsd.NsdServiceInfo> pending =
                new java.util.concurrent.ConcurrentLinkedQueue<android.net.nsd.NsdServiceInfo>();
        private final AtomicBoolean resolving = new AtomicBoolean(false);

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
