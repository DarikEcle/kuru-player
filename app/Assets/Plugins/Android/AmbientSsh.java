import android.util.Log;

import com.jcraft.jsch.Channel;
import com.jcraft.jsch.ChannelExec;
import com.jcraft.jsch.ChannelSftp;
import com.jcraft.jsch.ChannelShell;
import com.jcraft.jsch.JSchException;
import com.jcraft.jsch.HostKey;
import com.jcraft.jsch.HostKeyRepository;
import com.jcraft.jsch.JSch;
import com.jcraft.jsch.KeyPair;
import com.jcraft.jsch.Session;
import com.jcraft.jsch.SftpATTRS;
import com.jcraft.jsch.SftpException;
import com.jcraft.jsch.UIKeyboardInteractive;
import com.jcraft.jsch.UserInfo;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.io.OutputStream;
import java.io.OutputStreamWriter;
import java.io.Writer;
import java.nio.charset.CodingErrorAction;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.Base64;
import java.util.List;
import java.util.Map;
import java.util.Vector;
import java.util.concurrent.ConcurrentHashMap;

/**
 * SSH / SFTP engine for KuruPlayer (mwiede JSch fork).
 *
 * Sessions are kept in memory per profile id. Secrets never travel through
 * C#: they live in AmbientSshVault (Android Keystore) and are read here at
 * connect time. Host keys are verified against the fingerprint stored by the
 * profile; an unknown or changed key fails before any credential is sent and
 * reports the fingerprint so the UI can ask the user.
 *
 * Every reply is a small JSON string built by hand (q() escapes). All network
 * waits are bounded: connect has a hard deadline, shell and sftp channels have
 * connect timeouts, and dead sockets are detected by JSch server-alive probes.
 */
public final class AmbientSsh {
    private static final String TAG = "AmbientSsh";
    private static final int DEFAULT_CONNECT_MS = 4000;
    private static final int IDLE_CLOSE_MS = 180000;
    private static final int SHELL_BUFFER_MAX = 200000;
    private static final int EXEC_OUTPUT_MAX = 64000;

    private static final Map<String, Conn> CONNS = new ConcurrentHashMap<String, Conn>();

    static {
        Thread reaper = new Thread(new Runnable() {
            public void run() {
                while (true) {
                    try { Thread.sleep(30000L); } catch (InterruptedException ie) { return; }
                    long now = System.currentTimeMillis();
                    for (Map.Entry<String, Conn> e : CONNS.entrySet()) {
                        Conn c = e.getValue();
                        if (c.closed) { CONNS.remove(e.getKey(), c); continue; }
                        boolean idle;
                        synchronized (c.shellLock) { idle = !c.shellOpen; }
                        if (idle && now - c.lastUsed > IDLE_CLOSE_MS) {
                            Log.i(TAG, "idle close " + c.p.id);
                            disconnect(e.getKey());
                        }
                    }
                }
            }
        }, "KuruSshReaper");
        reaper.setDaemon(true);
        reaper.start();
    }

    private AmbientSsh() { }

    // ------------------------------------------------------------ data

    private static final class Params {
        final String id, host, user, auth, shell, expectedFp;
        final int port;

        Params(String id, String host, int port, String user, String auth, String shell, String expectedFp) {
            this.id = id == null ? "" : id;
            this.host = host;
            this.port = port;
            this.user = user;
            this.auth = auth;
            this.shell = shell;
            this.expectedFp = expectedFp == null ? "" : expectedFp;
        }

        boolean sameAs(Params o) {
            return port == o.port && host.equals(o.host) && user.equals(o.user)
                    && auth.equals(o.auth) && shell.equals(o.shell) && expectedFp.equals(o.expectedFp);
        }
    }

    private static final class Conn {
        final Params p;
        final Session session;
        final Object shellLock = new Object();
        ChannelShell shell;
        Writer shellIn;
        final StringBuilder shellOut = new StringBuilder();
        volatile boolean shellOpen;
        volatile int shellExit = -1;
        volatile long lastUsed = System.currentTimeMillis();
        volatile boolean closed;
        String home = "/";

        Conn(Params p, Session session) {
            this.p = p;
            this.session = session;
        }
    }

    private static final class HostCheckRepo implements HostKeyRepository {
        final String expected;
        String fingerprint;
        String keyType = "";
        boolean matched;
        boolean changed;

        HostCheckRepo(String expected) {
            this.expected = expected == null ? "" : expected;
        }

        public int check(String host, byte[] key) {
            fingerprint = fingerprintOf(key);
            keyType = keyTypeOf(host, key);
            matched = expected.length() > 0 && expected.equals(fingerprint);
            changed = expected.length() > 0 && !matched;
            return matched ? HostKeyRepository.OK : HostKeyRepository.NOT_INCLUDED;
        }

        public void add(HostKey hostkey, UserInfo ui) { }
        public void remove(String host, String type) { }
        public void remove(String host, String type, byte[] key) { }
        public String getKnownHostsRepositoryID() { return null; }
        public HostKey[] getHostKey() { return new HostKey[0]; }
        public HostKey[] getHostKey(String host, String type) { return new HostKey[0]; }
    }

    private static final class PasswordUserInfo implements UserInfo, UIKeyboardInteractive {
        private final String password;
        PasswordUserInfo(String password) { this.password = password == null ? "" : password; }
        public String getPassphrase() { return null; }
        public String getPassword() { return password; }
        public boolean promptPassword(String message) { return true; }
        public boolean promptPassphrase(String message) { return false; }
        public boolean promptYesNo(String message) { return true; }
        public void showMessage(String message) { }
        public String[] promptKeyboardInteractive(String destination, String name, String instruction,
                String[] prompt, boolean[] echo) {
            String[] out = new String[prompt == null ? 0 : prompt.length];
            for (int i = 0; i < out.length; i++) out[i] = password;
            return out;
        }
    }

    private static final class CapOut extends OutputStream {
        private final ByteArrayOutputStream buf = new ByteArrayOutputStream();
        private final int max;
        CapOut(int max) { this.max = max; }
        public synchronized void write(int b) { if (buf.size() < max) buf.write(b); }
        public synchronized void write(byte[] b, int off, int len) {
            int room = max - buf.size();
            if (room > 0) buf.write(b, off, Math.min(room, len));
        }
        public synchronized String text() {
            return new String(buf.toByteArray(), StandardCharsets.UTF_8);
        }
    }

    // ------------------------------------------------------------ connect

    /**
     * Opens (or reuses) a session. Expected fingerprint "" means the caller
     * has not trusted the host yet: reply carries needTrust + fingerprint and
     * nothing is authenticated.
     */
    public static synchronized String connect(String id, String host, int port, String user, String auth,
            String shell, String expectedFp, int timeoutMs) {
        long started = System.currentTimeMillis();
        host = host == null ? "" : host.trim();
        user = user == null ? "" : user.trim();
        id = id == null ? "" : id.trim();
        if (id.length() == 0) return fail("Missing profile id");
        if (host.length() == 0) return fail("Host is empty");
        if (user.length() == 0) return fail("User is empty");
        if (port <= 0 || port > 65535) port = 22;
        auth = "key".equals(auth) ? "key" : "password";
        shell = normShell(shell);
        if (timeoutMs <= 0) timeoutMs = DEFAULT_CONNECT_MS;
        if (timeoutMs > 30000) timeoutMs = 30000;
        String expected = expectedFp == null ? "" : expectedFp.trim();

        try {
            Params p = new Params(id, host, port, user, auth, shell, expected);
            Conn existing = CONNS.get(id);
            if (existing != null) {
                if (existing.p.sameAs(p) && !existing.closed && existing.session.isConnected()) {
                    existing.lastUsed = System.currentTimeMillis();
                    return "{\"ok\":true,\"fingerprint\":" + q(expected) + ",\"home\":" + q(existing.home) + ",\"reused\":true}";
                }
                disconnect(id);
            }

            JSch jsch = new JSch();
            if ("key".equals(auth)) {
                String keyText = AmbientSshVault.get(secretKey(id, "key"));
                if (keyText == null || keyText.trim().length() == 0)
                    return fail("No private key is saved for this profile");
                String phrase = AmbientSshVault.get(secretKey(id, "phrase"));
                byte[] prv = keyText.getBytes(StandardCharsets.UTF_8);
                byte[] pass = (phrase == null || phrase.length() == 0) ? null : phrase.getBytes(StandardCharsets.UTF_8);
                try {
                    jsch.addIdentity("kuru-" + id, prv, null, pass);
                } catch (Throwable t) {
                    return fail("Cannot read the private key: " + shortMessage(t));
                }
            }

            final Session session = jsch.getSession(user, host, port);
            session.setConfig("StrictHostKeyChecking", "yes");
            session.setConfig("HashKnownHosts", "no");
            HostCheckRepo repo = new HostCheckRepo(expected);
            session.setHostKeyRepository(repo);
            if ("key".equals(auth)) {
                session.setConfig("PreferredAuthentications", "publickey");
            } else {
                String password = AmbientSshVault.get(secretKey(id, "password"));
                if (password == null) password = "";
                session.setConfig("PreferredAuthentications", "password,keyboard-interactive");
                session.setPassword(password);
                session.setUserInfo(new PasswordUserInfo(password));
                try { session.setConfig("PubkeyAuthentication", "no"); } catch (Throwable ignored) { }
            }
            try {
                session.setServerAliveInterval(5000);
                session.setServerAliveCountMax(3);
            } catch (Throwable ignored) { }

            final Throwable[] error = new Throwable[1];
            final boolean[] finished = new boolean[1];
            final int connectMs = timeoutMs;
            Thread worker = new Thread(new Runnable() {
                public void run() {
                    try {
                        session.connect(connectMs);
                    } catch (Throwable t) {
                        error[0] = t;
                    } finally {
                        synchronized (finished) {
                            finished[0] = true;
                            finished.notifyAll();
                        }
                    }
                }
            }, "KuruSshConnect");
            worker.setDaemon(true);
            worker.start();
            synchronized (finished) {
                long deadline = System.currentTimeMillis() + timeoutMs + 600L;
                while (!finished[0]) {
                    long left = deadline - System.currentTimeMillis();
                    if (left <= 0) break;
                    try { finished.wait(left); } catch (InterruptedException ie) { break; }
                }
            }

            if (!finished[0] || error[0] != null) {
                boolean timedOut = !finished[0];
                try { session.disconnect(); } catch (Throwable ignored) { }
                long elapsed = System.currentTimeMillis() - started;
                if (repo.fingerprint != null && !repo.matched) {
                    Log.i(TAG, "connect " + user + "@" + host + ":" + port + " host key " +
                            (repo.changed ? "changed" : "unknown") + " in " + elapsed + "ms");
                    return "{\"ok\":false,\"needTrust\":true,\"changed\":" + (repo.changed ? "true" : "false") +
                            ",\"fingerprint\":" + q(repo.fingerprint) + ",\"keyType\":" + q(repo.keyType) +
                            ",\"knownFingerprint\":" + q(expected) + ",\"error\":" +
                            q(repo.changed ? "Host key has changed" : "Host key is not trusted yet") + "}";
                }
                String msg = friendlyError(error[0], timedOut, host, port);
                Log.i(TAG, "connect " + user + "@" + host + ":" + port + " failed in " + elapsed + "ms: " + msg);
                return fail(msg);
            }

            Conn conn = new Conn(p, session);
            String home = "/";
            ChannelSftp sftp = null;
            try {
                sftp = openSftp(session, 4000);
                String rp = sftp.realpath(".");
                if (rp != null && rp.length() > 0) home = normalizeRemote(rp);
            } catch (Throwable ignored) {
            } finally {
                if (sftp != null) { try { sftp.disconnect(); } catch (Throwable ignored2) { } }
            }
            conn.home = home;
            CONNS.put(id, conn);
            long elapsed = System.currentTimeMillis() - started;
            Log.i(TAG, "connect " + user + "@" + host + ":" + port + " ok in " + elapsed + "ms home=" + home);
            return "{\"ok\":true,\"fingerprint\":" + q(repo.fingerprint == null ? "" : repo.fingerprint) +
                    ",\"home\":" + q(home) + "}";
        } catch (Throwable t) {
            Log.w(TAG, "connect error: " + t);
            return fail(friendlyError(t, false, host, port));
        }
    }

    public static synchronized String disconnect(String id) {
        Conn c = id == null ? null : CONNS.remove(id);
        if (c == null) return "{\"ok\":true}";
        c.closed = true;
        closeShell(c);
        try { c.session.disconnect(); } catch (Throwable ignored) { }
        return "{\"ok\":true}";
    }

    public static String disconnectAll() {
        for (String id : new ArrayList<String>(CONNS.keySet())) disconnect(id);
        return "{\"ok\":true}";
    }

    // ------------------------------------------------------------ exec

    /** Runs one command through the profile's shell wrapper; returns exit code and output. */
    public static String exec(String id, String command, int timeoutMs) {
        Conn c = require(id);
        if (c == null) return fail("Not connected");
        if (command == null || command.trim().length() == 0) return fail("Empty command");
        if (timeoutMs <= 0) timeoutMs = 15000;
        if (timeoutMs > 120000) timeoutMs = 120000;
        c.lastUsed = System.currentTimeMillis();

        ChannelExec channel = null;
        CapOut out = new CapOut(EXEC_OUTPUT_MAX);
        boolean timedOut = false;
        int exit = -1;
        boolean opened = false;
        try {
            final CapOut sink = out;
            channel = (ChannelExec) openConfiguredChannel(c.session, "exec", Math.min(timeoutMs, 5000),
                    new ChannelSetup() {
                        public void apply(Channel ch) {
                            ChannelExec exec = (ChannelExec) ch;
                            exec.setCommand(wrapCommand(c.p.shell, command));
                            exec.setInputStream(null);
                            exec.setErrStream(sink, true);
                        }
                    });
            opened = true;
            final InputStream in = channel.getInputStream();
            Thread reader = new Thread(new Runnable() {
                public void run() {
                    byte[] b = new byte[4096];
                    try {
                        int n;
                        while ((n = in.read(b)) >= 0) {
                            if (n > 0) sink.write(b, 0, n);
                        }
                    } catch (Throwable ignored) { }
                }
            }, "KuruSshExecReader");
            reader.setDaemon(true);
            reader.start();
            long deadline = System.currentTimeMillis() + timeoutMs;
            while (true) {
                if (channel.isClosed()) break;
                if (System.currentTimeMillis() >= deadline) { timedOut = true; break; }
                try { Thread.sleep(20L); } catch (InterruptedException ie) { break; }
            }
            if (!timedOut) {
                try { reader.join(750L); } catch (InterruptedException ignored) { }
            }
            exit = channel.getExitStatus();
        } catch (Throwable t) {
            Log.i(TAG, "exec failed: " + shortMessage(t));
            String msg = friendlyError(t, false, c.p.host, c.p.port);
            return "{\"ok\":false,\"exit\":" + exit + ",\"timedOut\":" + timedOut + ",\"opened\":" +
                    opened + ",\"error\":" + q(msg) + ",\"output\":" + q(out.text()) + "}";
        } finally {
            if (channel != null) { try { channel.disconnect(); } catch (Throwable ignored) { } }
        }
        if (timedOut) {
            return "{\"ok\":false,\"exit\":-1,\"timedOut\":true,\"opened\":true,\"error\":\"Command timed out\"," +
                    "\"output\":" + q(out.text()) + "}";
        }
        return "{\"ok\":" + (exit == 0) + ",\"exit\":" + exit + ",\"timedOut\":false,\"opened\":true," +
                "\"error\":\"\",\"output\":" + q(out.text()) + "}";
    }

    // ------------------------------------------------------------ shell

    /** Opens a PTY shell channel; output is buffered for shellPoll. */
    public static String shellOpen(String id) {
        Conn c = require(id);
        if (c == null) return fail("Not connected");
        c.lastUsed = System.currentTimeMillis();
        synchronized (c.shellLock) {
            closeShellLocked(c);
            try {
                Channel opened = openConfiguredChannel(c.session, "shell", 5000, new ChannelSetup() {
                    public void apply(Channel ch) {
                        ChannelShell sh = (ChannelShell) ch;
                        sh.setPty(true);
                        sh.setPtyType("xterm");
                        try { sh.setPtySize(160, 40, 0, 0); } catch (Throwable ignored) { }
                        sh.setInputStream(null);
                    }
                });
                final ChannelShell channel = (ChannelShell) opened;
                final InputStream in = channel.getInputStream();
                final OutputStream rawOut = channel.getOutputStream();
                c.shell = channel;
                c.shellIn = new OutputStreamWriter(rawOut, StandardCharsets.UTF_8);
                c.shellOut.setLength(0);
                c.shellExit = -1;
                c.shellOpen = true;
                final Conn conn = c;
                Thread reader = new Thread(new Runnable() {
                    public void run() { pumpShell(conn, channel, in); }
                }, "KuruSshShell-" + id);
                reader.setDaemon(true);
                reader.start();
                try {
                    if ("cmd".equals(c.p.shell)) {
                        c.shellIn.write("chcp 65001\r\n");
                        c.shellIn.flush();
                    } else if ("powershell".equals(c.p.shell)) {
                        c.shellIn.write("[Console]::OutputEncoding=[Text.Encoding]::UTF8\r\n");
                        c.shellIn.flush();
                    }
                } catch (Throwable ignored) { }
                Log.i(TAG, "shell open " + c.p.user + "@" + c.p.host + " (" + c.p.shell + ")");
                return "{\"ok\":true}";
            } catch (Throwable t) {
                c.shellOpen = false;
                return fail(friendlyError(t, false, c.p.host, c.p.port));
            }
        }
    }

    public static String shellWrite(String id, String text) {
        Conn c = CONNS.get(id);
        if (c == null || c.closed) return fail("Not connected");
        synchronized (c.shellLock) {
            if (!c.shellOpen || c.shellIn == null) return fail("Shell is not open");
            try {
                c.shellIn.write(text == null ? "" : text);
                c.shellIn.flush();
                c.lastUsed = System.currentTimeMillis();
                return "{\"ok\":true}";
            } catch (Throwable t) {
                return fail("Shell write failed: " + shortMessage(t));
            }
        }
    }

    /** Returns output produced since the previous poll and whether the shell is still open. */
    public static String shellPoll(String id) {
        Conn c = CONNS.get(id);
        if (c == null || c.closed) return "{\"open\":false,\"exit\":-1,\"output\":\"\",\"missing\":true}";
        String out;
        boolean open;
        int exit;
        synchronized (c.shellLock) {
            out = c.shellOut.toString();
            c.shellOut.setLength(0);
            open = c.shellOpen;
            exit = c.shellExit;
        }
        return "{\"open\":" + open + ",\"exit\":" + exit + ",\"output\":" + q(out) + "}";
    }

    public static String shellClose(String id) {
        Conn c = CONNS.get(id);
        if (c != null) closeShell(c);
        return "{\"ok\":true}";
    }

    private static void closeShell(Conn c) {
        synchronized (c.shellLock) { closeShellLocked(c); }
    }

    private static void closeShellLocked(Conn c) {
        ChannelShell channel = c.shell;
        c.shell = null;
        c.shellIn = null;
        c.shellOpen = false;
        if (channel != null) {
            try { channel.disconnect(); } catch (Throwable ignored) { }
        }
    }

    private static void pumpShell(Conn c, ChannelShell channel, InputStream in) {
        int state = 0;   // 0 text, 1 ESC, 2 CSI, 3 OSC/DCS, 4 OSC after ESC, 5 charset
        boolean crPending = false;
        try {
            InputStreamReader reader = new InputStreamReader(in,
                    StandardCharsets.UTF_8.newDecoder()
                            .onMalformedInput(CodingErrorAction.REPLACE)
                            .onUnmappableCharacter(CodingErrorAction.REPLACE));
            char[] buf = new char[2048];
            int n;
            while ((n = reader.read(buf)) > 0) {
                synchronized (c.shellLock) {
                    for (int i = 0; i < n; i++) {
                        char ch = buf[i];
                        if (state == 0 && crPending) {
                            crPending = false;
                            appendShell(c, '\n');
                            if (ch == '\n') continue;
                        }
                        if (state == 1) {
                            if (ch == '[') state = 2;
                            else if (ch == ']' || ch == 'P' || ch == 'X' || ch == '^' || ch == '_') state = 3;
                            else if (ch == '(' || ch == ')' || ch == '#' || ch == '%') state = 5;
                            else state = 0;
                            continue;
                        }
                        if (state == 2) {
                            if (ch >= 0x40 && ch <= 0x7e) state = 0;
                            continue;
                        }
                        if (state == 3) {
                            if (ch == 0x07) state = 0;
                            else if (ch == 0x1b) state = 4;
                            continue;
                        }
                        if (state == 4) {
                            if (ch == '\\') state = 0;
                            else if (ch != 0x1b) state = 3;
                            continue;
                        }
                        if (state == 5) { state = 0; continue; }
                        if (ch == 0x1b) { state = 1; continue; }
                        if (ch == '\r') { crPending = true; continue; }
                        if (ch == '\n') { appendShell(c, '\n'); continue; }
                        if (ch == '\b' || ch == 0x7f) {
                            int len = c.shellOut.length();
                            if (len > 0 && c.shellOut.charAt(len - 1) != '\n') c.shellOut.setLength(len - 1);
                            continue;
                        }
                        if (ch == '\t') { appendShell(c, ' '); appendShell(c, ' '); appendShell(c, ' '); appendShell(c, ' '); continue; }
                        if (ch < 0x20) continue;
                        appendShell(c, ch);
                    }
                }
            }
            synchronized (c.shellLock) {
                if (crPending) appendShell(c, '\n');
            }
        } catch (Throwable t) {
            // channel closed or socket dropped
        } finally {
            synchronized (c.shellLock) {
                c.shellExit = channel.getExitStatus();
                c.shellOpen = false;
                c.shell = null;
                c.shellIn = null;
                try { channel.disconnect(); } catch (Throwable ignored) { }
            }
            Log.i(TAG, "shell closed " + c.p.id + " exit=" + c.shellExit);
        }
    }

    private static void appendShell(Conn c, char ch) {
        c.shellOut.append(ch);
        if (c.shellOut.length() > SHELL_BUFFER_MAX) {
            int cut = c.shellOut.length() - SHELL_BUFFER_MAX / 2;
            int nl = c.shellOut.indexOf("\n", cut);
            c.shellOut.delete(0, nl >= 0 ? nl + 1 : cut);
        }
    }

    // ------------------------------------------------------------ sftp

    /** Lists a folder; entries carry name, dir, size and mtime. */
    public static String list(String id, String path) {
        Conn c = require(id);
        if (c == null) return fail("Not connected");
        ChannelSftp sftp = null;
        try {
            sftp = openSftp(c.session, 8000);
            c.lastUsed = System.currentTimeMillis();
            String target = normalizeRemote(path);
            String canon = target;
            try { canon = normalizeRemote(sftp.realpath(target)); } catch (Throwable ignored) { }
            Vector<ChannelSftp.LsEntry> entries;
            try {
                entries = sftp.ls(escapeLast(canon));
            } catch (SftpException se) {
                if (se.id == ChannelSftp.SSH_FX_NO_SUCH_FILE) return fail("Folder not found: " + canon);
                if (se.id == ChannelSftp.SSH_FX_PERMISSION_DENIED) return fail("Permission denied: " + canon);
                throw se;
            }
            StringBuilder arr = new StringBuilder(256);
            arr.append('[');
            boolean first = true;
            for (ChannelSftp.LsEntry e : entries) {
                if (e == null) continue;
                String name = e.getFilename();
                if (name == null || name.equals(".") || name.equals("..")) continue;
                SftpATTRS a = e.getAttrs();
                boolean dir = a != null && a.isDir();
                boolean link = a != null && a.isLink();
                long size = a == null ? 0L : a.getSize();
                int mtime = a == null ? 0 : a.getMTime();
                if (link) {
                    try {
                        SftpATTRS t = sftp.stat(joinRemote(canon, name));
                        if (t != null) { dir = t.isDir(); size = t.getSize(); }
                    } catch (Throwable ignored) { }
                }
                if (!first) arr.append(',');
                first = false;
                arr.append("{\"name\":").append(q(name))
                        .append(",\"dir\":").append(dir)
                        .append(",\"link\":").append(link)
                        .append(",\"size\":").append(size)
                        .append(",\"mtime\":").append(mtime).append('}');
            }
            arr.append(']');
            c.lastUsed = System.currentTimeMillis();
            return "{\"ok\":true,\"path\":" + q(canon) + ",\"entries\":" + arr + "}";
        } catch (Throwable t) {
            return fail(friendlySftp(t, "List failed"));
        } finally {
            if (sftp != null) { try { sftp.disconnect(); } catch (Throwable ignored) { } }
        }
    }

    public static String stat(String id, String path) {
        Conn c = require(id);
        if (c == null) return fail("Not connected");
        ChannelSftp sftp = null;
        try {
            sftp = openSftp(c.session, 8000);
            c.lastUsed = System.currentTimeMillis();
            String target = normalizeRemote(path);
            SftpATTRS a;
            try {
                a = sftp.stat(target);
            } catch (SftpException se) {
                if (se.id == ChannelSftp.SSH_FX_NO_SUCH_FILE)
                    return "{\"ok\":true,\"exists\":false,\"dir\":false,\"size\":0}";
                throw se;
            }
            return "{\"ok\":true,\"exists\":true,\"dir\":" + a.isDir() + ",\"size\":" + a.getSize() + "}";
        } catch (Throwable t) {
            return fail(friendlySftp(t, "Stat failed"));
        } finally {
            if (sftp != null) { try { sftp.disconnect(); } catch (Throwable ignored) { } }
        }
    }

    public static String mkdir(String id, String path) {
        Conn c = require(id);
        if (c == null) return fail("Not connected");
        ChannelSftp sftp = null;
        try {
            sftp = openSftp(c.session, 8000);
            c.lastUsed = System.currentTimeMillis();
            sftp.mkdir(escapeLast(normalizeRemote(path)));
            return "{\"ok\":true}";
        } catch (Throwable t) {
            return fail(friendlySftp(t, "Cannot create folder"));
        } finally {
            if (sftp != null) { try { sftp.disconnect(); } catch (Throwable ignored) { } }
        }
    }

    public static String rename(String id, String from, String to) {
        Conn c = require(id);
        if (c == null) return fail("Not connected");
        ChannelSftp sftp = null;
        try {
            sftp = openSftp(c.session, 8000);
            c.lastUsed = System.currentTimeMillis();
            sftp.rename(escapeLast(normalizeRemote(from)), escapeLast(normalizeRemote(to)));
            return "{\"ok\":true}";
        } catch (Throwable t) {
            return fail(friendlySftp(t, "Rename failed"));
        } finally {
            if (sftp != null) { try { sftp.disconnect(); } catch (Throwable ignored) { } }
        }
    }

    public static String delete(String id, String path, String dirFlag) {
        Conn c = require(id);
        if (c == null) return fail("Not connected");
        ChannelSftp sftp = null;
        try {
            sftp = openSftp(c.session, 8000);
            c.lastUsed = System.currentTimeMillis();
            if ("1".equals(dirFlag)) sftp.rmdir(escapeLast(normalizeRemote(path)));
            else sftp.rm(escapeLast(normalizeRemote(path)));
            return "{\"ok\":true}";
        } catch (Throwable t) {
            return fail(friendlySftp(t, "Delete failed"));
        } finally {
            if (sftp != null) { try { sftp.disconnect(); } catch (Throwable ignored) { } }
        }
    }

    public static String download(String id, String remote, String localPath) {
        Conn c = require(id);
        if (c == null) return fail("Not connected");
        ChannelSftp sftp = null;
        try {
            java.io.File local = new java.io.File(localPath);
            java.io.File parent = local.getParentFile();
            if (parent != null) parent.mkdirs();
            sftp = openSftp(c.session, 8000);
            c.lastUsed = System.currentTimeMillis();
            sftp.get(escapeLast(normalizeRemote(remote)), localPath);
            c.lastUsed = System.currentTimeMillis();
            return "{\"ok\":true}";
        } catch (Throwable t) {
            return fail(friendlySftp(t, "Download failed"));
        } finally {
            if (sftp != null) { try { sftp.disconnect(); } catch (Throwable ignored) { } }
        }
    }

    public static String upload(String id, String localPath, String remote) {
        Conn c = require(id);
        if (c == null) return fail("Not connected");
        ChannelSftp sftp = null;
        try {
            if (!new java.io.File(localPath).exists()) return fail("Local file is missing");
            sftp = openSftp(c.session, 8000);
            c.lastUsed = System.currentTimeMillis();
            sftp.put(localPath, escapeLast(normalizeRemote(remote)));
            c.lastUsed = System.currentTimeMillis();
            return "{\"ok\":true}";
        } catch (Throwable t) {
            return fail(friendlySftp(t, "Upload failed"));
        } finally {
            if (sftp != null) { try { sftp.disconnect(); } catch (Throwable ignored) { } }
        }
    }

    /** Registers a loopback HTTP URL that streams the file with random Range reads. */
    public static String streamUrl(String id, String remote) {
        Conn c = require(id);
        if (c == null) return fail("Not connected");
        ChannelSftp sftp = null;
        try {
            String target = normalizeRemote(remote);
            sftp = openSftp(c.session, 8000);
            c.lastUsed = System.currentTimeMillis();
            SftpATTRS a = sftp.stat(target);
            if (a == null) return fail("File not found: " + target);
            if (a.isDir()) return fail("Not a file: " + target);
            long size = a.getSize();
            String name = baseName(target);
            String url = AmbientSftpStream.url(c.p.id, target, name, size);
            c.lastUsed = System.currentTimeMillis();
            Log.i(TAG, "stream " + name + " size=" + size);
            return "{\"ok\":true,\"url\":" + q(url) + ",\"size\":" + size + "}";
        } catch (Throwable t) {
            return fail(friendlySftp(t, "Cannot stream file"));
        } finally {
            if (sftp != null) { try { sftp.disconnect(); } catch (Throwable ignored) { } }
        }
    }

    /**
     * Opens a bounded read of [offset, offset + maxLength) on a dedicated SFTP
     * channel. The caller closes the stream, which disconnects the channel.
     */
    public static InputStream openRange(String id, String remote, long offset, long maxLength) throws Exception {
        Conn c = require(id);
        if (c == null) throw new IOException("Not connected");
        ChannelSftp sftp = (ChannelSftp) openConfiguredChannel(c.session, "sftp", 8000, null);
        try { sftp.setFilenameEncoding(StandardCharsets.UTF_8); } catch (Throwable ignored) { }
        try {
            InputStream in = sftp.get(escapeLast(normalizeRemote(remote)), null, Math.max(0L, offset));
            c.lastUsed = System.currentTimeMillis();
            return new SftpRangeStream(in, sftp, maxLength);
        } catch (Throwable t) {
            try { sftp.disconnect(); } catch (Throwable ignored) { }
            if (t instanceof Exception) throw (Exception) t;
            throw new IOException(String.valueOf(t));
        }
    }

    // ------------------------------------------------------------ keys

    /**
     * Generates a fresh key pair (Ed25519 by default, RSA when asked) and
     * returns it as text: the private key in OpenSSH format (encrypted with
     * the passphrase when one is given) plus the one-line public key in
     * authorized_keys format. C# stages the private key and stores it in the
     * Keystore vault only when the profile is saved.
     */
    public static String generateKey(String type, String passphrase, String comment) {
        try {
            int kind = "rsa".equalsIgnoreCase(type) ? KeyPair.RSA : KeyPair.ED25519;
            KeyPair kp = KeyPair.genKeyPair(new JSch(), kind);
            String cmt = comment == null ? "" : comment.trim();
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] pass = (passphrase == null || passphrase.length() == 0)
                    ? null : passphrase.getBytes(StandardCharsets.UTF_8);
            kp.writeOpenSSHv1PrivateKey(out, pass);
            String privateKey = new String(out.toByteArray(), StandardCharsets.UTF_8);
            // Self-check: the exported text must load back with the same passphrase.
            KeyPair check = loadPrivateKey(privateKey, passphrase);
            if (check == null) return fail("Key generation self-check failed");
            String publicKey = publicKeyLine(check, cmt);
            String keyType = check.getKeyTypeString();
            Log.i(TAG, "generated " + keyType + " key (" + (pass != null ? "encrypted" : "no passphrase") + ")");
            return "{\"ok\":true,\"type\":" + q(keyType) + ",\"privateKey\":" + q(privateKey) +
                    ",\"publicKey\":" + q(publicKey) + "}";
        } catch (Throwable t) {
            Log.w(TAG, "generateKey failed: " + shortMessage(t));
            return fail("Key generation failed: " + shortMessage(t));
        }
    }

    /** Derives the authorized_keys line from a private key passed in directly (staged draft key). */
    public static String publicKeyOf(String privateKey, String passphrase, String comment) {
        try {
            KeyPair kp = loadPrivateKey(privateKey, passphrase);
            if (kp == null) return fail("No private key");
            String cmt = comment == null ? "" : comment.trim();
            return "{\"ok\":true,\"type\":" + q(kp.getKeyTypeString()) + ",\"publicKey\":" +
                    q(publicKeyLine(kp, cmt)) + ",\"fingerprint\":" + q(kp.getFingerPrint()) + "}";
        } catch (Throwable t) {
            return fail(friendlyKeyError(t));
        }
    }

    /** Derives the authorized_keys line for the private key saved in the vault for this profile. */
    public static String profilePublicKey(String profileId, String comment) {
        String prv = AmbientSshVault.get(secretKey(profileId, "key"));
        if (prv == null || prv.trim().length() == 0) return fail("No private key is saved for this profile");
        String phrase = AmbientSshVault.get(secretKey(profileId, "phrase"));
        return publicKeyOf(prv, phrase == null ? "" : phrase, comment);
    }

    private static KeyPair loadPrivateKey(String privateKey, String passphrase) throws Exception {
        if (privateKey == null || privateKey.trim().length() == 0) return null;
        KeyPair kp = KeyPair.load(new JSch(), privateKey.getBytes(StandardCharsets.UTF_8), null);
        if (kp == null) throw new IOException("Unsupported private key");
        if (kp.isEncrypted()) {
            boolean ok = passphrase != null && passphrase.length() > 0
                    && kp.decrypt(passphrase.getBytes(StandardCharsets.UTF_8));
            if (!ok) throw new IOException("Wrong passphrase or the key is encrypted");
        }
        return kp;
    }

    private static String publicKeyLine(KeyPair kp, String comment) {
        byte[] blob = kp.getPublicKeyBlob();
        String type = kp.getKeyTypeString();
        String b64 = Base64.getEncoder().encodeToString(blob == null ? new byte[0] : blob);
        String cmt = comment == null ? "" : comment.trim();
        return cmt.length() == 0 ? type + " " + b64 : type + " " + b64 + " " + cmt;
    }

    private static String friendlyKeyError(Throwable t) {
        String low = allMessages(t).toLowerCase();
        if (low.contains("passphrase") || low.contains("decrypt") || low.contains("encrypted"))
            return "Cannot read the private key: wrong passphrase or the key is encrypted";
        String m = shortMessage(t);
        return "Cannot read the private key" + (m.length() > 0 ? ": " + m : "");
    }

    // ------------------------------------------------------------ helpers

    private static final class SftpRangeStream extends InputStream {
        private final InputStream in;
        private final ChannelSftp sftp;
        private long remaining;
        private boolean closed;

        SftpRangeStream(InputStream in, ChannelSftp sftp, long maxLength) {
            this.in = in;
            this.sftp = sftp;
            this.remaining = maxLength < 0 ? Long.MAX_VALUE : maxLength;
        }

        public int read() throws IOException {
            byte[] one = new byte[1];
            int n = read(one, 0, 1);
            return n < 0 ? -1 : (one[0] & 0xff);
        }

        public int read(byte[] b, int off, int len) throws IOException {
            if (closed) return -1;
            if (len == 0) return 0;
            if (remaining <= 0) return -1;
            int want = (int) Math.min((long) len, remaining);
            int n = in.read(b, off, want);
            if (n < 0) return -1;
            remaining -= n;
            return n;
        }

        public void close() {
            if (closed) return;
            closed = true;
            try { in.close(); } catch (Throwable ignored) { }
            try { sftp.disconnect(); } catch (Throwable ignored) { }
        }
    }

    private static Conn require(String id) {
        Conn c = id == null ? null : CONNS.get(id);
        if (c == null || c.closed || !c.session.isConnected()) return null;
        return c;
    }

    private interface ChannelSetup {
        void apply(Channel ch) throws Exception;
    }

    private static ChannelSftp openSftp(Session session, int timeoutMs) throws Exception {
        ChannelSftp sftp = (ChannelSftp) openConfiguredChannel(session, "sftp", timeoutMs, null);
        try { sftp.setFilenameEncoding(StandardCharsets.UTF_8); } catch (Throwable ignored) { }
        return sftp;
    }

    /**
     * Opens and configures a channel. On the Quest, JSch's timed connect has
     * been seen to give up almost immediately with "channel is not opened."
     * while the server does confirm the channel a few milliseconds later.
     * When that happens long before the deadline, a fresh channel is opened
     * with JSch's polling connect (timeout 0), which keeps waiting for the
     * confirmation in 10 ms steps instead of returning on the first wake-up.
     */
    private static Channel openConfiguredChannel(Session session, String type, int timeoutMs,
            ChannelSetup setup) throws Exception {
        long started = System.currentTimeMillis();
        Channel channel = session.openChannel(type);
        if (channel == null) throw new IOException(type + " channel is unavailable");
        if (setup != null) setup.apply(channel);
        try {
            channel.connect(timeoutMs);
            return channel;
        } catch (JSchException e) {
            long took = System.currentTimeMillis() - started;
            String msg = e.getMessage() == null ? "" : e.getMessage();
            try { channel.disconnect(); } catch (Throwable ignored) { }
            boolean early = took < Math.max(1500L, timeoutMs / 2L);
            if (!early || !msg.contains("channel is not opened")) throw e;
            Log.w(TAG, "channel " + type + " open gave up after " + took + "ms, retrying in polling mode");
            Channel second = session.openChannel(type);
            if (second == null) throw e;
            if (setup != null) setup.apply(second);
            second.connect(0);
            return second;
        }
    }

    private static String wrapCommand(String shell, String command) {
        if ("powershell".equals(shell)) {
            String script = "[Console]::OutputEncoding=[Text.Encoding]::UTF8; " + command +
                    "; if ($LASTEXITCODE -ne $null) { exit $LASTEXITCODE } elseif ($?) { exit 0 } else { exit 1 }";
            String encoded = Base64.getEncoder().encodeToString(script.getBytes(StandardCharsets.UTF_16LE));
            return "powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded;
        }
        if ("cmd".equals(shell)) {
            return "chcp 65001 >nul & " + command;
        }
        return command;
    }

    private static String normShell(String shell) {
        if ("powershell".equals(shell)) return "powershell";
        if ("cmd".equals(shell)) return "cmd";
        return "posix";
    }

    private static String secretKey(String id, String kind) {
        return "ssh." + id + "." + kind;
    }

    static String normalizeRemote(String path) {
        String p = path == null ? "" : path.replace('\\', '/').trim();
        if (p.length() == 0) return "/";
        StringBuilder sb = new StringBuilder(p.length() + 1);
        if (p.charAt(0) != '/') sb.append('/');
        char prev = 0;
        for (int i = 0; i < p.length(); i++) {
            char ch = p.charAt(i);
            if (ch == '/' && prev == '/') continue;
            sb.append(ch);
            prev = ch;
        }
        while (sb.length() > 1 && sb.charAt(sb.length() - 1) == '/') sb.setLength(sb.length() - 1);
        return sb.toString();
    }

    static String joinRemote(String dir, String name) {
        String d = dir == null ? "" : dir;
        String n = name == null ? "" : name;
        if (d.length() == 0 || d.endsWith("/")) return d + n;
        return d + "/" + n;
    }

    private static String baseName(String path) {
        String p = path == null ? "" : path;
        int slash = p.lastIndexOf('/');
        return slash < 0 ? p : p.substring(slash + 1);
    }

    /** JSch treats * and ? (and backslash) in the last path segment as glob syntax. */
    private static String escapeLast(String path) {
        if (path == null) return "";
        int slash = path.lastIndexOf('/');
        String dir = slash < 0 ? "" : path.substring(0, slash + 1);
        String base = slash < 0 ? path : path.substring(slash + 1);
        if (base.indexOf('*') < 0 && base.indexOf('?') < 0 && base.indexOf('\\') < 0) return path;
        StringBuilder sb = new StringBuilder(dir.length() + base.length() + 4);
        sb.append(dir);
        for (int i = 0; i < base.length(); i++) {
            char ch = base.charAt(i);
            if (ch == '*' || ch == '?' || ch == '\\') sb.append('\\');
            sb.append(ch);
        }
        return sb.toString();
    }

    private static String fingerprintOf(byte[] key) {
        try {
            MessageDigest md = MessageDigest.getInstance("SHA-256");
            return "SHA256:" + Base64.getEncoder().withoutPadding().encodeToString(md.digest(key));
        } catch (Throwable t) {
            return "";
        }
    }

    private static String keyTypeOf(String host, byte[] key) {
        try { return new HostKey(host == null ? "" : host, key).getType(); }
        catch (Throwable ignored) { }
        try {
            if (key != null && key.length > 4) {
                int len = ((key[0] & 0xff) << 24) | ((key[1] & 0xff) << 16) | ((key[2] & 0xff) << 8) | (key[3] & 0xff);
                if (len > 0 && len < 64 && 4 + len <= key.length)
                    return new String(key, 4, len, StandardCharsets.US_ASCII);
            }
        } catch (Throwable ignored) { }
        return "";
    }

    private static String friendlyError(Throwable t, boolean timedOut, String host, int port) {
        if (t == null) return timedOut ? "Connection timed out" : "Connection failed";
        String raw = allMessages(t);
        String low = raw.toLowerCase();
        if (timedOut || low.contains("timed out") || low.contains("timeout"))
            return "Connection timed out (" + host + ":" + port + ")";
        if (low.contains("auth fail") || low.contains("auth cancel") || low.contains("userauth"))
            return "Authentication failed: wrong user, password or key";
        if (low.contains("unknownhost") || low.contains("name or service not known") || low.contains("no such host"))
            return "Host not found: " + host;
        if (low.contains("connection refused") || low.contains("connectexception"))
            return "Connection refused (" + host + ":" + port + ")";
        if (low.contains("no route to host") || low.contains("network is unreachable"))
            return "Host is unreachable: " + host;
        if (low.contains("invalid privatekey") || low.contains("private key") || low.contains("passphrase"))
            return "Private key rejected: " + shortMessage(t);
        if (low.contains("identities") || low.contains("auth"))
            return "Authentication failed: wrong user, password or key";
        String m = shortMessage(t);
        return m.length() == 0 ? "Connection failed" : m;
    }

    private static String friendlySftp(Throwable t, String prefix) {
        if (t == null) return prefix;
        String raw = allMessages(t);
        String low = raw.toLowerCase();
        if (low.contains("session is down") || low.contains("not connected") || low.contains("connection is closed"))
            return "Session is closed: reconnect to the server";
        if (low.contains("permission denied")) return prefix + ": permission denied";
        if (low.contains("no such file")) return prefix + ": no such file or folder";
        if (low.contains("failure")) {
            String m = shortMessage(t);
            return prefix + ": " + (m.length() > 0 ? m : "operation failed");
        }
        String m = shortMessage(t);
        return prefix + (m.length() > 0 ? ": " + m : "");
    }

    private static String shortMessage(Throwable t) {
        if (t == null) return "";
        String m = t.getMessage();
        if (m == null || m.length() == 0) m = t.getClass().getSimpleName();
        int nl = m.indexOf('\n');
        if (nl > 0) m = m.substring(0, nl);
        if (m.startsWith("com.jcraft.jsch.")) {
            int colon = m.indexOf(':');
            if (colon > 0) m = m.substring(colon + 1).trim();
        }
        if (m.length() > 200) m = m.substring(0, 200);
        return m;
    }

    private static String allMessages(Throwable t) {
        StringBuilder sb = new StringBuilder();
        int guard = 0;
        while (t != null && guard++ < 6) {
            sb.append(t.getClass().getName()).append(": ").append(t.getMessage()).append(' ');
            t = t.getCause();
        }
        return sb.toString();
    }

    private static String fail(String message) {
        return "{\"ok\":false,\"error\":" + q(message == null ? "" : message) + "}";
    }

    static String q(String s) {
        if (s == null) return "\"\"";
        StringBuilder sb = new StringBuilder(s.length() + 16);
        sb.append('"');
        for (int i = 0; i < s.length(); i++) {
            char ch = s.charAt(i);
            switch (ch) {
                case '"': sb.append("\\\""); break;
                case '\\': sb.append("\\\\"); break;
                case '\n': sb.append("\\n"); break;
                case '\r': sb.append("\\r"); break;
                case '\t': sb.append("\\t"); break;
                case '\b': sb.append("\\b"); break;
                case '\f': sb.append("\\f"); break;
                default:
                    if (ch < 0x20 || ch == 0x2028 || ch == 0x2029) {
                        sb.append(String.format("\\u%04x", (int) ch));
                    } else {
                        sb.append(ch);
                    }
            }
        }
        sb.append('"');
        return sb.toString();
    }
}
