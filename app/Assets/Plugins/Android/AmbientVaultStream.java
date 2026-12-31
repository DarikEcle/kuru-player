import java.io.BufferedReader;
import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.io.OutputStream;
import java.net.InetAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.security.SecureRandom;
import java.util.HashMap;
import java.util.Locale;
import java.util.Map;

/**
 * Tiny loopback, seekable streaming server for encrypted vault payloads.
 *
 * Unity's Android video player opens http(s) URLs as seekable media; unlike a
 * ContentProvider pipe, it can rewind, read container tables at EOF and request
 * arbitrary byte ranges. The local URL contains only a random token. Neither
 * the original name, source path nor 4-digit code ever appears in a URL.
 *
 * Bound to 127.0.0.1 only. Nothing is copied to disk.
 */
public final class AmbientVaultStream {
    private static final String PREFIX = "/vault/";
    private static final int BUFFER_BYTES = 256 * 1024;
    private static final SecureRandom RANDOM = new SecureRandom();
    private static final Map<String, Registration> REGISTRATIONS =
            new HashMap<String, Registration>();
    private static final long SERIAL_BASE = System.nanoTime();
    private static long serial;

    private static volatile ServerSocket server;

    private AmbientVaultStream() {
    }

    private static final class Registration {
        final File source;
        final String code;

        Registration(File source, String code) {
            this.source = source;
            this.code = code;
        }
    }

    /** Register a verified vault source and return a unique local URL. */
    public static synchronized String url(String path, String code) throws Exception {
        if (path == null || code == null || code.length() != 4)
            throw new Exception("Vault stream needs a source and 4-digit code");

        File source = new File(path).getCanonicalFile();

        if (!source.isFile())
            throw new Exception("Vault file is missing");

        boolean header = source.getName().endsWith(".a180h");
        boolean full = source.getName().endsWith(".a180");

        if (!header && !full)
            throw new Exception("Not a vault video stream");

        if (AmbientVault.codeForPath(source.getAbsolutePath(), code).length() == 0)
            throw new Exception("Wrong code for this file");

        if (AmbientVault.vaultContentLength(source) < 0)
            throw new Exception("Damaged vault header");

        ServerSocket active = server;

        if (active == null || active.isClosed()) {
            active = new ServerSocket(0, 32, InetAddress.getByName("127.0.0.1"));
            server = active;
            final ServerSocket listener = active;

            Thread thread = new Thread(new Runnable() {
                @Override
                public void run() {
                    acceptLoop(listener);
                }
            }, "AmbientVaultStream");

            thread.setDaemon(true);
            thread.start();
        }

        byte[] random = new byte[16];
        RANDOM.nextBytes(random);
        String token = hex(random);

        synchronized (REGISTRATIONS) {
            // Keep long viewing sessions bounded; old tokens are not secrets.
            if (REGISTRATIONS.size() > 128)
                REGISTRATIONS.clear();

            REGISTRATIONS.put(token, new Registration(source, code));
        }

        int port = active.getLocalPort();
        long query = SERIAL_BASE + (++serial);

        return "http://127.0.0.1:" + port + PREFIX + token + "?n=" + query;
    }

    private static void acceptLoop(ServerSocket listener) {
        while (!listener.isClosed()) {
            final Socket socket;

            try {
                socket = listener.accept();
            } catch (Throwable t) {
                if (listener.isClosed())
                    return;
                continue;
            }

            try {
                socket.setSoTimeout(30000);
            } catch (Throwable ignored) {
            }

            Thread thread = new Thread(new Runnable() {
                @Override
                public void run() {
                    handle(socket);
                }
            }, "AmbientVaultStreamIO");

            thread.setDaemon(true);
            thread.start();
        }
    }

    private static void handle(Socket socket) {
        boolean headersSent = false;

        try {
            BufferedReader reader = new BufferedReader(
                    new InputStreamReader(socket.getInputStream(), StandardCharsets.ISO_8859_1));

            String requestLine = reader.readLine();

            if (requestLine == null || requestLine.length() == 0) {
                socket.close();
                return;
            }

            String[] requestParts = requestLine.trim().split("\\s+");
            if (requestParts.length < 2) {
                sendEmpty(socket, 400, "Bad Request", 0, null);
                return;
            }

            String method = requestParts[0].toUpperCase(Locale.ROOT);
            boolean head = "HEAD".equals(method);

            if (!head && !"GET".equals(method)) {
                sendEmpty(socket, 405, "Method Not Allowed", 0, null);
                return;
            }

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

            if (!route.startsWith(PREFIX)) {
                sendEmpty(socket, 404, "Not Found", 0, null);
                return;
            }

            String token = route.substring(PREFIX.length());
            Registration registration;

            synchronized (REGISTRATIONS) {
                registration = REGISTRATIONS.get(token);
            }

            if (registration == null || !registration.source.isFile()) {
                sendEmpty(socket, 404, "Not Found", 0, null);
                return;
            }

            long total = AmbientVault.vaultContentLength(registration.source);

            if (total < 0) {
                sendEmpty(socket, 404, "Not Found", 0, null);
                return;
            }

            String rangeHeader = headers.get("range");
            ByteRange range = parseRange(rangeHeader, total);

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

            // Construct the stream before committing a successful response;
            // verifier, truncation and code failures can still become 500s.
            InputStream body = null;

            if (!head && bodyLength > 0) {
                body = AmbientVault.openVaultRange(
                        registration.source, registration.code, start, bodyLength);
            }

            OutputStream output = socket.getOutputStream();
            ByteArrayOutputStream response = new ByteArrayOutputStream();

            response.write((("HTTP/1.1 " + status + " " + statusText + "\r\n")).getBytes(StandardCharsets.ISO_8859_1));
            writeHeader(response, "Accept-Ranges", "bytes");
            writeHeader(response, "Content-Type", "application/octet-stream");
            writeHeader(response, "Content-Length", String.valueOf(bodyLength));
            writeHeader(response, "Cache-Control", "no-store");
            writeHeader(response, "Connection", "close");
            writeHeader(response, "X-Content-Type-Options", "nosniff");

            if (partial)
                writeHeader(response, "Content-Range", "bytes " + start + "-" + end + "/" + total);

            response.write("\r\n".getBytes(StandardCharsets.ISO_8859_1));
            response.writeTo(output);
            output.flush();
            headersSent = true;

            if (head || bodyLength == 0)
                return;

            try {
                byte[] buffer = new byte[BUFFER_BYTES];
                long remaining = bodyLength;

                while (remaining > 0) {
                    int wanted = (int) Math.min(buffer.length, remaining);
                    int count = body.read(buffer, 0, wanted);

                    if (count < 0)
                        break;

                    if (count == 0)
                        continue;

                    output.write(buffer, 0, count);
                    remaining -= count;
                }

                output.flush();
            } finally {
                if (body != null)
                    body.close();
            }
        } catch (Throwable t) {
            // Client disconnects are normal during seeks/probing. If headers
            // were not sent we can still return a plain server error.
            if (!headersSent) {
                try {
                    sendEmpty(socket, 500, "Internal Server Error", 0, null);
                } catch (Throwable ignored) {
                }
            }
        } finally {
            try { socket.close(); } catch (Throwable ignored) { }
        }
    }

    private static ByteRange parseRange(String header, long total) {
        if (header == null || header.length() == 0 || total <= 0)
            return header == null || header.length() == 0 ? null : invalidRange();

        String value = header.trim().toLowerCase(Locale.ROOT);

        if (!value.startsWith("bytes="))
            return null;

        String firstRange = value.substring("bytes=".length()).split(",", 2)[0].trim();
        int dash = firstRange.indexOf('-');

        if (dash < 0)
            return null;

        String left = firstRange.substring(0, dash).trim();
        String right = firstRange.substring(dash + 1).trim();

        try {
            if (left.length() == 0) {
                if (right.length() == 0)
                    return invalidRange();

                long suffix = Long.parseLong(right);

                if (suffix <= 0)
                    return invalidRange();

                long start = Math.max(0, total - suffix);
                long end = total - 1;
                return new ByteRange(start, end, true);
            }

            long start = Long.parseLong(left);
            long end = right.length() == 0 ? total - 1 : Long.parseLong(right);

            if (start < 0 || start >= total)
                return invalidRange();

            if (end < start)
                return invalidRange();

            end = Math.min(end, total - 1);
            return new ByteRange(start, end, true);
        } catch (NumberFormatException e) {
            return null;
        }
    }

    private static ByteRange invalidRange() {
        return new ByteRange(0, -1, false);
    }

    private static final class ByteRange {
        final long start;
        final long end;
        final boolean valid;

        ByteRange(long start, long end, boolean valid) {
            this.start = start;
            this.end = end;
            this.valid = valid;
        }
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

        if (extraHeaders != null) {
            for (Map.Entry<String, String> entry : extraHeaders.entrySet())
                writeHeader(response, entry.getKey(), entry.getValue());
        }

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

        for (int i = 0; i < bytes.length; i++) {
            int value = bytes[i] & 0xff;
            out[i * 2] = digits[value >>> 4];
            out[i * 2 + 1] = digits[value & 0xf];
        }

        return new String(out);
    }
}
