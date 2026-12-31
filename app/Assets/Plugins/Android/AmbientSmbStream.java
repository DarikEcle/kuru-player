import android.util.Log;

import java.io.BufferedReader;
import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.io.OutputStream;
import java.net.InetAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.net.URLEncoder;
import java.nio.charset.StandardCharsets;
import java.security.SecureRandom;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.Iterator;
import java.util.List;
import java.util.Locale;
import java.util.Map;

/**
 * Loopback seekable HTTP streaming for SMB media.
 *
 * The SMB server is read with random-access SMB2 READs at the byte offsets
 * requested by ExoPlayer/Unity. Nothing is first copied to local disk. The
 * URL has only a random token; SMB path + credentials remain in process
 * memory. Bound to 127.0.0.1. HTTP Range + HEAD + Content-Length support
 * container probing, seeking, EOF tables and arbitrary ranges.
 */
public final class AmbientSmbStream {
    private static final String TAG = "AmbientSmbStream";
    private static final String PREFIX = "/smb/";
    private static final int BUFFER_BYTES = 4 << 20;
    private static final int MAX_REGISTRATIONS = 24;
    private static final SecureRandom RANDOM = new SecureRandom();
    private static final Map<String, Registration> REGISTRATIONS =
            new HashMap<String, Registration>();
    private static final long SERIAL_BASE = System.nanoTime();
    private static long serial;
    private static volatile ServerSocket server;

    private AmbientSmbStream() { }

    private static final class Registration {
        final String server;
        final String share;
        final String user;
        final String password;
        final String domain;
        final String relPath;
        final String name;
        AmbientSmb.StreamHandle handle;
        long total = -1L;
        int activeStreams;
        long lastUsedMs;

        Registration(String server, String share, String user, String password, String domain,
                String relPath, String name) {
            this.server = server == null ? "" : server;
            this.share = share == null ? "" : share;
            this.user = user == null ? "" : user;
            this.password = password == null ? "" : password;
            this.domain = domain == null ? "" : domain;
            this.relPath = relPath == null ? "" : relPath;
            this.name = name == null ? "" : name;
        }
    }

    public static synchronized String url(String server, String share, String user, String password, String domain,
            String relPath, String name) throws Exception {
        if (server == null || server.length() == 0 || share == null || share.length() == 0
                || relPath == null || relPath.length() == 0)
            throw new Exception("SMB stream needs host, share and file");

        ServerSocket active = serverSocket();

        byte[] random = new byte[16];
        RANDOM.nextBytes(random);
        String token = hex(random);
        List<AmbientSmb.StreamHandle> evicted = new ArrayList<AmbientSmb.StreamHandle>();
        synchronized (REGISTRATIONS) {
            if (REGISTRATIONS.size() >= MAX_REGISTRATIONS) {
                Iterator<Map.Entry<String, Registration>> it = REGISTRATIONS.entrySet().iterator();
                while (it.hasNext() && REGISTRATIONS.size() >= MAX_REGISTRATIONS) {
                    Registration old = it.next().getValue();
                    boolean idle;
                    AmbientSmb.StreamHandle oldHandle = null;
                    synchronized (old) {
                        idle = old.activeStreams == 0;
                        if (idle) {
                            oldHandle = old.handle;
                            old.handle = null;
                        }
                    }
                    if (!idle)
                        continue;
                    it.remove();
                    if (oldHandle != null)
                        evicted.add(oldHandle);
                }
            }
            REGISTRATIONS.put(token, new Registration(server, share, user, password, domain, relPath, name));
        }
        for (AmbientSmb.StreamHandle oldHandle : evicted) {
            try { oldHandle.close(); } catch (Throwable ignored) { }
        }

        int port = active.getLocalPort();
        long query = SERIAL_BASE + (++serial);
        String encodedName;
        try {
            encodedName = URLEncoder.encode(name == null ? "" : name, "UTF-8");
        } catch (Throwable t) {
            encodedName = "";
        }
        String loopback = "http://127.0.0.1:" + port + PREFIX + token + "?n=" + query
                + "&fn=" + encodedName;
        Log.i(TAG, "register " + server + " share=" + share + " rel=" + relPath
                + " name=" + name + " buf=" + BUFFER_BYTES + " url=" + loopback);
        return loopback;
    }

    /** Lazily opens a reusable SMB session for this registration and caches file size. */
    private static AmbientSmb.StreamHandle handleFor(Registration reg) throws Exception {
        synchronized (reg) {
            if (reg.handle == null || reg.total < 0) {
                AmbientSmb.StreamHandle old = reg.handle;
                reg.handle = null;
                if (old != null) {
                    try { old.close(); } catch (Throwable ignored) { }
                }
                AmbientSmb.StreamHandle created = AmbientSmb.openStream(reg.server, reg.share, reg.user,
                        reg.password, reg.domain, reg.relPath);
                try {
                    reg.total = created.size();
                } catch (Throwable t) {
                    try { created.close(); } catch (Throwable ignored) { }
                    throw t;
                }
                reg.handle = created;
            }
            reg.lastUsedMs = System.currentTimeMillis();
            return reg.handle;
        }
    }

    private static void resetHandle(Registration reg) {
        AmbientSmb.StreamHandle old;
        synchronized (reg) {
            old = reg.handle;
            reg.handle = null;
            reg.total = -1L;
        }
        if (old != null) {
            try { old.close(); } catch (Throwable ignored) { }
        }
    }

    private static synchronized ServerSocket serverSocket() throws Exception {
        ServerSocket active = server;
        if (active == null || active.isClosed()) {
            active = new ServerSocket(0, 32, InetAddress.getByName("127.0.0.1"));
            server = active;
            final ServerSocket listener = active;
            Thread thread = new Thread(new Runnable() {
                public void run() { acceptLoop(listener); }
            }, "AmbientSmbStream");
            thread.setDaemon(true);
            thread.start();
        }
        return active;
    }

    private static void acceptLoop(ServerSocket listener) {
        while (!listener.isClosed()) {
            final Socket socket;
            try { socket = listener.accept(); }
            catch (Throwable t) { if (listener.isClosed()) return; continue; }

            try {
                socket.setSoTimeout(30000);
                socket.setSendBufferSize(1 << 20);
                socket.setTcpNoDelay(true);
            } catch (Throwable ignored) { }

            Thread worker = new Thread(new Runnable() { public void run() { handle(socket); } }, "AmbientSmbStreamIO");
            worker.setDaemon(true);
            worker.start();
        }
    }

    private static void handle(Socket socket) {
        boolean headersSent = false;
        Registration registration = null;
        InputStream body = null;
        boolean bodyCounted = false;
        try {
            BufferedReader reader = new BufferedReader(
                    new InputStreamReader(socket.getInputStream(), StandardCharsets.ISO_8859_1));
            String requestLine = reader.readLine();
            if (requestLine == null || requestLine.length() == 0) { socket.close(); return; }

            String[] requestParts = requestLine.trim().split("\\s+");
            if (requestParts.length < 2) { sendEmpty(socket, 400, "Bad Request", 0, null); return; }

            String method = requestParts[0].toUpperCase(Locale.ROOT);
            boolean head = "HEAD".equals(method);
            if (!head && !"GET".equals(method)) { sendEmpty(socket, 405, "Method Not Allowed", 0, null); return; }

            Map<String, String> headers = new HashMap<String, String>();
            String line;
            while ((line = reader.readLine()) != null && line.length() > 0) {
                int colon = line.indexOf(':');
                if (colon > 0)
                    headers.put(line.substring(0, colon).trim().toLowerCase(Locale.ROOT),
                            line.substring(colon + 1).trim());
            }

            String target = requestParts[1];
            int query = target.indexOf('?');
            String route = query >= 0 ? target.substring(0, query) : target;
            if (!route.startsWith(PREFIX)) { sendEmpty(socket, 404, "Not Found", 0, null); return; }

            String token = route.substring(PREFIX.length());
            Registration reg;
            synchronized (REGISTRATIONS) { reg = REGISTRATIONS.get(token); }
            if (reg == null) { sendEmpty(socket, 404, "Not Found", 0, null); return; }
            registration = reg;

            AmbientSmb.StreamHandle handle;
            long total;
            try {
                handle = handleFor(reg);
                synchronized (reg) { total = reg.total; }
            } catch (Throwable t) {
                sendEmpty(socket, 404, "Not Found", 0, null);
                return;
            }
            if (total < 0) { sendEmpty(socket, 404, "Not Found", 0, null); return; }

            ByteRange range = parseRange(headers.get("range"), total);
            if (range != null && !range.valid) {
                Map<String, String> extra = new HashMap<String, String>();
                extra.put("Content-Range", "bytes */" + total);
                sendEmpty(socket, 416, "Range Not Satisfiable", 0, extra);
                return;
            }

            boolean partial = range != null;
            long start = partial ? range.start : 0;
            long end = partial ? range.end : Math.max(0, total - 1);
            long bodyLength = total == 0 ? 0 : Math.max(0, end - start + 1);
            int status = partial ? 206 : 200;
            String statusText = partial ? "Partial Content" : "OK";

            if (!head && bodyLength > 0) {
                try {
                    body = handle.openRange(start, bodyLength);
                } catch (Throwable first) {
                    resetHandle(reg);
                    try {
                        handle = handleFor(reg);
                        body = handle.openRange(start, bodyLength);
                    } catch (Throwable second) {
                        sendEmpty(socket, 502, "Bad Gateway", 0, null);
                        return;
                    }
                }
                synchronized (reg) {
                    reg.activeStreams++;
                    reg.lastUsedMs = System.currentTimeMillis();
                }
                bodyCounted = true;
            }

            OutputStream output = socket.getOutputStream();
            ByteArrayOutputStream response = new ByteArrayOutputStream();
            response.write((("HTTP/1.1 " + status + " " + statusText + "\r\n")).getBytes(StandardCharsets.ISO_8859_1));
            writeHeader(response, "Accept-Ranges", "bytes");
            writeHeader(response, "Content-Type", mimeType(reg.name));
            writeHeader(response, "Content-Length", String.valueOf(bodyLength));
            writeHeader(response, "Cache-Control", "no-store");
            writeHeader(response, "Connection", "close");
            writeHeader(response, "X-Content-Type-Options", "nosniff");
            if (partial) writeHeader(response, "Content-Range", "bytes " + start + "-" + end + "/" + total);
            response.write("\r\n".getBytes(StandardCharsets.ISO_8859_1));
            response.writeTo(output);
            output.flush();
            headersSent = true;

            if (head || bodyLength == 0) return;

            if (bodyLength > 65536L)
                Log.i(TAG, "stream " + bodyLength + " start=" + start + " partial=" + partial);

            byte[] buffer = new byte[BUFFER_BYTES];
            long remaining = bodyLength;
            long sendStartMs = System.currentTimeMillis();
            long nextProgressMs = sendStartMs + 1000L;
            long sentBytes = 0L;
            while (remaining > 0) {
                int wanted = (int) Math.min(buffer.length, remaining);
                int count = body.read(buffer, 0, wanted);
                if (count < 0) break;
                if (count == 0) continue;
                output.write(buffer, 0, count);
                sentBytes += count;
                remaining -= count;
                long nowMs = System.currentTimeMillis();
                if (nowMs >= nextProgressMs) {
                    long el = Math.max(1L, nowMs - sendStartMs);
                    Log.i(TAG, "progress " + sentBytes + "/" + bodyLength
                            + " in " + el + "ms = "
                            + Math.round(sentBytes / 1000.0 / el * 10.0) / 10.0 + " MB/s");
                    nextProgressMs = nowMs + 1000L;
                }
            }
            long sendMs = Math.max(1L, System.currentTimeMillis() - sendStartMs);
            Log.i(TAG, "send " + sentBytes + "/" + bodyLength + " start=" + start
                    + " in " + sendMs + "ms = "
                    + Math.round(sentBytes / 1000.0 / sendMs * 10.0) / 10.0 + " MB/s");
        } catch (Throwable t) {
            // Seeking/disconnects commonly cancel range reads; only pre-header
            // failures can still produce a clean HTTP error.
            if (!headersSent) {
                try { sendEmpty(socket, 500, "Internal Server Error", 0, null); } catch (Throwable ignored) { }
            }
        } finally {
            if (body != null) {
                try { body.close(); } catch (Throwable ignored) { }
            }
            if (bodyCounted && registration != null) {
                synchronized (registration) {
                    registration.activeStreams = Math.max(0, registration.activeStreams - 1);
                    registration.lastUsedMs = System.currentTimeMillis();
                }
            }
            try { socket.close(); } catch (Throwable ignored) { }
        }
    }

    private static String mimeType(String name) {
        String n = name == null ? "" : name.toLowerCase(Locale.ROOT);
        int dot = n.lastIndexOf('.');
        String ext = dot < 0 ? "" : n.substring(dot + 1);
        if ("mp4".equals(ext) || "m4v".equals(ext)) return "video/mp4";
        if ("mkv".equals(ext)) return "video/x-matroska";
        if ("webm".equals(ext)) return "video/webm";
        if ("mov".equals(ext)) return "video/quicktime";
        if ("avi".equals(ext)) return "video/x-msvideo";
        if ("3gp".equals(ext)) return "video/3gpp";
        if ("ts".equals(ext) || "m2ts".equals(ext) || "mts".equals(ext)) return "video/mp2t";
        if ("mpg".equals(ext) || "mpeg".equals(ext)) return "video/mpeg";
        if ("ogv".equals(ext)) return "video/ogg";
        if ("mp3".equals(ext)) return "audio/mpeg";
        if ("m4a".equals(ext) || "m4b".equals(ext) || "aac".equals(ext)) return "audio/mp4";
        if ("flac".equals(ext)) return "audio/flac";
        if ("wav".equals(ext)) return "audio/wav";
        if ("ogg".equals(ext) || "oga".equals(ext) || "opus".equals(ext)) return "audio/ogg";
        if ("wma".equals(ext)) return "audio/x-ms-wma";
        if ("aif".equals(ext) || "aiff".equals(ext)) return "audio/aiff";
        if ("mka".equals(ext)) return "audio/x-matroska";
        return "application/octet-stream";
    }

    private static ByteRange parseRange(String header, long total) {
        if (header == null || header.length() == 0 || total <= 0)
            return header == null || header.length() == 0 ? null : invalidRange();

        String value = header.trim().toLowerCase(Locale.ROOT);
        if (!value.startsWith("bytes=")) return null;

        String firstRange = value.substring("bytes=".length()).split(",", 2)[0].trim();
        int dash = firstRange.indexOf('-');
        if (dash < 0) return null;

        String left = firstRange.substring(0, dash).trim();
        String right = firstRange.substring(dash + 1).trim();
        try {
            if (left.length() == 0) {
                if (right.length() == 0) return invalidRange();
                long suffix = Long.parseLong(right);
                if (suffix <= 0) return invalidRange();
                long start = Math.max(0, total - suffix);
                return new ByteRange(start, total - 1, true);
            }
            long start = Long.parseLong(left);
            long end = right.length() == 0 ? total - 1 : Long.parseLong(right);
            if (start < 0 || start >= total || end < start) return invalidRange();
            end = Math.min(end, total - 1);
            return new ByteRange(start, end, true);
        } catch (NumberFormatException e) { return null; }
    }

    private static ByteRange invalidRange() { return new ByteRange(0, -1, false); }

    private static final class ByteRange {
        final long start; final long end; final boolean valid;
        ByteRange(long start, long end, boolean valid) { this.start=start; this.end=end; this.valid=valid; }
    }

    private static void sendEmpty(Socket socket, int status, String text, long contentLength,
            Map<String, String> extraHeaders) throws Exception {
        OutputStream output = socket.getOutputStream();
        ByteArrayOutputStream response = new ByteArrayOutputStream();
        response.write((("HTTP/1.1 " + status + " " + text + "\r\n")).getBytes(StandardCharsets.ISO_8859_1));
        writeHeader(response, "Content-Length", String.valueOf(contentLength));
        writeHeader(response, "Content-Type", "text/plain");
        writeHeader(response, "Connection", "close");
        writeHeader(response, "Cache-Control", "no-store");
        if (extraHeaders != null)
            for (Map.Entry<String, String> entry : extraHeaders.entrySet())
                writeHeader(response, entry.getKey(), entry.getValue());
        response.write("\r\n".getBytes(StandardCharsets.ISO_8859_1));
        response.writeTo(output);
        output.flush();
    }

    private static void writeHeader(ByteArrayOutputStream output, String name, String value) {
        byte[] bytes = ((name + ": " + value + "\r\n")).getBytes(StandardCharsets.ISO_8859_1);
        output.write(bytes, 0, bytes.length);
    }

    private static String hex(byte[] bytes) {
        char[] digits = "0123456789abcdef".toCharArray();
        char[] out = new char[bytes.length * 2];
        for (int i=0; i<bytes.length; i++) {
            int value = bytes[i] & 0xff;
            out[i*2] = digits[value >>> 4];
            out[i*2+1] = digits[value & 0x0f];
        }
        return new String(out);
    }
}
