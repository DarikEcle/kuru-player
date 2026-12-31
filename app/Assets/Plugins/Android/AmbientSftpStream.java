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
import java.util.Iterator;
import java.util.LinkedHashMap;
import java.util.Locale;
import java.util.Map;

/**
 * Loopback seekable HTTP streaming for SFTP media.
 *
 * The player reads a random-token URL on 127.0.0.1; every HTTP Range becomes
 * a fresh SFTP read starting at that byte offset on the existing SSH session.
 * Nothing is copied to local disk and profile secrets never appear here.
 */
public final class AmbientSftpStream {
    private static final String TAG = "AmbientSftpStream";
    private static final String PREFIX = "/sftp/";
    private static final int BUFFER_BYTES = 256 * 1024;
    private static final int MAX_REGISTRATIONS = 16;
    private static final SecureRandom RANDOM = new SecureRandom();
    private static final Map<String, Registration> REGISTRATIONS =
            new LinkedHashMap<String, Registration>(32, 0.75f, false);
    private static long serial;
    private static volatile ServerSocket server;

    private AmbientSftpStream() { }

    private static final class Registration {
        final String profileId;
        final String path;
        final String name;
        final long total;
        int activeStreams;
        long lastUsedMs;

        Registration(String profileId, String path, String name, long total) {
            this.profileId = profileId == null ? "" : profileId;
            this.path = path == null ? "" : path;
            this.name = name == null ? "" : name;
            this.total = total;
            this.lastUsedMs = System.currentTimeMillis();
        }
    }

    static synchronized String url(String profileId, String path, String name, long total) throws Exception {
        if (profileId == null || profileId.length() == 0 || path == null || path.length() == 0)
            throw new Exception("SFTP stream needs a profile and file");
        ServerSocket active = serverSocket();
        byte[] random = new byte[16];
        RANDOM.nextBytes(random);
        String token = hex(random);
        synchronized (REGISTRATIONS) {
            if (REGISTRATIONS.size() >= MAX_REGISTRATIONS) {
                Iterator<Map.Entry<String, Registration>> it = REGISTRATIONS.entrySet().iterator();
                while (it.hasNext() && REGISTRATIONS.size() >= MAX_REGISTRATIONS) {
                    Map.Entry<String, Registration> entry = it.next();
                    Registration old = entry.getValue();
                    synchronized (old) { if (old.activeStreams > 0) continue; }
                    it.remove();
                }
                while (REGISTRATIONS.size() >= MAX_REGISTRATIONS && !REGISTRATIONS.isEmpty()) {
                    Iterator<Map.Entry<String, Registration>> it2 = REGISTRATIONS.entrySet().iterator();
                    it2.next();
                    it2.remove();
                }
            }
            REGISTRATIONS.put(token, new Registration(profileId, path, name, total));
        }
        String encodedName;
        try {
            encodedName = URLEncoder.encode(name == null ? "" : name, "UTF-8");
        } catch (Throwable t) {
            encodedName = "";
        }
        String loopback = "http://127.0.0.1:" + active.getLocalPort() + PREFIX + token + "?n=" + (++serial)
                + "&fn=" + encodedName;
        Log.i(TAG, "register " + name + " size=" + total + " url=" + loopback);
        return loopback;
    }

    private static synchronized ServerSocket serverSocket() throws Exception {
        ServerSocket active = server;
        if (active == null || active.isClosed()) {
            active = new ServerSocket(0, 32, InetAddress.getByName("127.0.0.1"));
            server = active;
            final ServerSocket listener = active;
            Thread thread = new Thread(new Runnable() {
                public void run() { acceptLoop(listener); }
            }, "AmbientSftpStream");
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
            Thread worker = new Thread(new Runnable() {
                public void run() { handle(socket); }
            }, "AmbientSftpStreamIO");
            worker.setDaemon(true);
            worker.start();
        }
    }

    private static void handle(Socket socket) {
        boolean headersSent = false;
        Registration registration = null;
        InputStream body = null;
        boolean counted = false;
        try {
            BufferedReader reader = new BufferedReader(
                    new InputStreamReader(socket.getInputStream(), StandardCharsets.ISO_8859_1));
            String requestLine = reader.readLine();
            if (requestLine == null || requestLine.length() == 0) { socket.close(); return; }
            String[] parts = requestLine.trim().split("\\s+");
            if (parts.length < 2) { sendEmpty(socket, 400, "Bad Request", 0, null); return; }
            String method = parts[0].toUpperCase(Locale.ROOT);
            boolean head = "HEAD".equals(method);
            if (!head && !"GET".equals(method)) { sendEmpty(socket, 405, "Method Not Allowed", 0, null); return; }

            Map<String, String> headers = new LinkedHashMap<String, String>();
            String line;
            while ((line = reader.readLine()) != null && line.length() > 0) {
                int colon = line.indexOf(':');
                if (colon > 0)
                    headers.put(line.substring(0, colon).trim().toLowerCase(Locale.ROOT),
                            line.substring(colon + 1).trim());
            }

            String target = parts[1];
            int query = target.indexOf('?');
            String route = query >= 0 ? target.substring(0, query) : target;
            if (!route.startsWith(PREFIX)) { sendEmpty(socket, 404, "Not Found", 0, null); return; }
            String token = route.substring(PREFIX.length());
            Registration reg;
            synchronized (REGISTRATIONS) { reg = REGISTRATIONS.get(token); }
            if (reg == null) { sendEmpty(socket, 404, "Not Found", 0, null); return; }
            registration = reg;
            long total = reg.total;
            if (total < 0) { sendEmpty(socket, 404, "Not Found", 0, null); return; }

            ByteRange range = parseRange(headers.get("range"), total);
            if (range != null && !range.valid) {
                Map<String, String> extra = new LinkedHashMap<String, String>();
                extra.put("Content-Range", "bytes */" + total);
                sendEmpty(socket, 416, "Range Not Satisfiable", 0, extra);
                return;
            }
            boolean partial = range != null;
            long start = partial ? range.start : 0;
            long end = partial ? range.end : Math.max(0, total - 1);
            long bodyLength = total == 0 ? 0 : Math.max(0, end - start + 1);

            if (!head && bodyLength > 0) {
                body = AmbientSsh.openRange(reg.profileId, reg.path, start, bodyLength);
                synchronized (reg) {
                    reg.activeStreams++;
                    reg.lastUsedMs = System.currentTimeMillis();
                }
                counted = true;
            }

            OutputStream output = socket.getOutputStream();
            ByteArrayOutputStream response = new ByteArrayOutputStream();
            response.write((("HTTP/1.1 " + (partial ? "206 Partial Content" : "200 OK") + "\r\n"))
                    .getBytes(StandardCharsets.ISO_8859_1));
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

            byte[] buffer = new byte[BUFFER_BYTES];
            long remaining = bodyLength;
            long started = System.currentTimeMillis();
            long sent = 0;
            while (remaining > 0) {
                int wanted = (int) Math.min(buffer.length, remaining);
                int count = body.read(buffer, 0, wanted);
                if (count < 0) break;
                if (count == 0) continue;
                output.write(buffer, 0, count);
                sent += count;
                remaining -= count;
            }
            long elapsed = Math.max(1L, System.currentTimeMillis() - started);
            if (sent > 65536L)
                Log.i(TAG, "send " + sent + "/" + bodyLength + " start=" + start + " in " + elapsed
                        + "ms = " + Math.round(sent / 1000.0 / elapsed * 10.0) / 10.0 + " MB/s");
        } catch (Throwable t) {
            if (!headersSent) {
                try { sendEmpty(socket, 502, "Bad Gateway", 0, null); } catch (Throwable ignored) { }
            }
        } finally {
            if (body != null) { try { body.close(); } catch (Throwable ignored) { } }
            if (counted && registration != null) {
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
        } catch (NumberFormatException e) {
            return null;
        }
    }

    private static ByteRange invalidRange() { return new ByteRange(0, -1, false); }

    private static final class ByteRange {
        final long start, end;
        final boolean valid;
        ByteRange(long start, long end, boolean valid) {
            this.start = start; this.end = end; this.valid = valid;
        }
    }

    private static void sendEmpty(Socket socket, int status, String text, long contentLength,
            Map<String, String> extraHeaders) throws Exception {
        OutputStream output = socket.getOutputStream();
        ByteArrayOutputStream response = new ByteArrayOutputStream();
        response.write(("HTTP/1.1 " + status + " " + text + "\r\n").getBytes(StandardCharsets.ISO_8859_1));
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
        byte[] bytes = (name + ": " + value + "\r\n").getBytes(StandardCharsets.ISO_8859_1);
        output.write(bytes, 0, bytes.length);
    }

    private static String hex(byte[] bytes) {
        char[] digits = "0123456789abcdef".toCharArray();
        char[] out = new char[bytes.length * 2];
        for (int i = 0; i < bytes.length; i++) {
            int value = bytes[i] & 0xff;
            out[i * 2] = digits[value >>> 4];
            out[i * 2 + 1] = digits[value & 0x0f];
        }
        return new String(out);
    }
}
