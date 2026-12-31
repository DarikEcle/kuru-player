import java.io.UnsupportedEncodingException;
import java.net.URLDecoder;
import java.util.Locale;

/** URL helpers shared by remote file hints (SMB/WebDAV loopback proxies). */
final class AmbientRemote {
    private AmbientRemote() {
    }

    static boolean isHttp(String path) {
        if (path == null)
            return false;
        String lower = path.toLowerCase(Locale.ROOT);
        return lower.startsWith("http://") || lower.startsWith("https://");
    }

    static boolean isLocalPath(String path) {
        return path != null && path.length() > 0 && path.charAt(0) == '/'
                && !path.startsWith("//");
    }

    /** Original file name carried by the loopback proxy query (?fn=), else URL path. */
    static String fileName(String url) {
        if (url == null)
            return "";
        int q = url.indexOf('?');
        if (q >= 0) {
            String query = url.substring(q + 1);
            String[] parts = query.split("&");
            for (String part : parts) {
                int eq = part.indexOf('=');
                if (eq <= 0)
                    continue;
                String key = part.substring(0, eq);
                if ("fn".equals(key) || "name".equals(key)) {
                    String value = part.substring(eq + 1);
                    try {
                        return URLDecoder.decode(value, "UTF-8");
                    } catch (UnsupportedEncodingException | IllegalArgumentException e) {
                        return value;
                    }
                }
            }
        }
        String clean = url;
        int cut = clean.indexOf('#');
        if (cut >= 0)
            clean = clean.substring(0, cut);
        cut = clean.indexOf('?');
        if (cut >= 0)
            clean = clean.substring(0, cut);
        int slash = clean.lastIndexOf('/');
        String seg = slash >= 0 ? clean.substring(slash + 1) : clean;
        try {
            return URLDecoder.decode(seg, "UTF-8");
        } catch (UnsupportedEncodingException | IllegalArgumentException e) {
            return seg;
        }
    }

    static boolean looksIso(String url) {
        return fileName(url).toLowerCase(Locale.ROOT).endsWith(".iso");
    }

    /**
     * TorrServe/TorrServer local stream URL shape:
     * http://127.0.0.1:8090/stream/<encoded name>?link=<hash>&index=N&play.
     * Blind preflight probes (HEAD/Range GET, MKV sample sniffing) on such a
     * URL start a second torrent reader and can stall/fail the real open, so
     * the MVC probe skips these URLs; normal playback still goes through
     * Media3/ExoPlayer.
     */
    static boolean looksTorrServe(String url) {
        if (url == null)
            return false;
        String lower = url.toLowerCase(Locale.ROOT);
        if (!lower.startsWith("http://") && !lower.startsWith("https://"))
            return false;
        return lower.contains("/stream/") && lower.contains("link=");
    }

    static boolean looksMkv(String url) {
        return fileName(url).toLowerCase(Locale.ROOT).endsWith(".mkv");
    }

    static boolean looksM2ts(String url) {
        String lower = fileName(url).toLowerCase(Locale.ROOT);
        return lower.endsWith(".m2ts") || lower.endsWith(".mts");
    }

    static boolean looksTransportStream(String url) {
        String lower = fileName(url).toLowerCase(Locale.ROOT);
        return lower.endsWith(".m2ts") || lower.endsWith(".mts") || lower.endsWith(".ts");
    }
}
