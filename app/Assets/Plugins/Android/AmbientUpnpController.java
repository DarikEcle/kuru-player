import org.cybergarage.upnp.Action;
import org.cybergarage.upnp.Argument;
import org.cybergarage.upnp.Device;
import org.cybergarage.upnp.DeviceList;
import org.cybergarage.upnp.Service;
import org.cybergarage.upnp.std.av.controller.MediaController;
import org.cybergarage.upnp.std.av.renderer.AVTransport;
import org.cybergarage.xml.Node;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.BufferedInputStream;
import java.io.InputStream;
import java.net.DatagramPacket;
import java.net.HttpURLConnection;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.MulticastSocket;
import java.net.NetworkInterface;
import java.net.SocketTimeoutException;
import java.net.URL;
import java.util.ArrayList;
import java.util.Enumeration;
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.List;

/**
 * UPnP Digital Media Controller (DMC).
 *
 * Discovery is done with a plain SSDP M-SEARCH on every IPv4 interface,
 * independently of CyberLink's ControlPoint. That stack only adds devices
 * whose SSDP packet is "upnp:rootdevice" and it opens its sockets before
 * Android has finished bringing Wi-Fi up, which is why Windows Media Player
 * Sharing was never listed even though phone UPnP apps found it.
 *
 * Once a LOCATION is known the description is parsed into a CyberLink
 * Device, so browsing (ContentDirectory) and casting (AVTransport) still use
 * the well-tested CyberLink actions. The receiver in AmbientUpnpRenderer
 * keeps working independently, so the app stays a full DMC + DMR endpoint.
 */
public final class AmbientUpnpController {
    private static final String TAG = "AmbientDmc";

    private static final String MEDIA_SERVER = "urn:schemas-upnp-org:device:MediaServer:1";
    private static final String MEDIA_RENDERER = "urn:schemas-upnp-org:device:MediaRenderer:1";
    private static final String AVT_SERVICE = "urn:schemas-upnp-org:service:AVTransport:1";
    private static final String CD_SERVICE = "urn:schemas-upnp-org:service:ContentDirectory:1";
    private static final String SSDP_HOST = "239.255.255.250";
    private static final int SSDP_PORT = 1900;

    // Browse/cast helper. It is deliberately not "started": its ControlPoint
    // sockets are not needed, only browseDirectChildren()/the Device actions.
    private static MediaController controller;

    private static volatile boolean running;
    private static Thread discoveryThread;
    private static android.net.wifi.WifiManager.MulticastLock multicastLock;

    private static final Object deviceLock = new Object();
    private static final LinkedHashMap<String, Device> servers = new LinkedHashMap<>();
    private static final LinkedHashMap<String, Device> renderers = new LinkedHashMap<>();
    private static final HashMap<String, Long> seenLocations = new HashMap<>();
    private static volatile int responseCount;
    private static volatile String localAddresses = "";
    private static volatile String discoveryNote = "";
    private static volatile long searchRequestedAt;
    private static volatile String lastError = "";

    // Every remote-control SOAP call and every transport-state poll for the
    // selected renderer runs on one worker thread, one at a time and in the
    // order the user issued them. CyberLink's Service.getAction() returns
    // shared Action/Argument objects; calling them from overlapping threads
    // (a tap, the 2 s status poll and a cast all at once) corrupts arguments
    // and output values, which showed up as buttons that "sometimes do not
    // press" and files that do not switch on the TV.
    private static final Object workerLock = new Object();
    private static final java.util.ArrayDeque<ControlCommand> controlQueue =
            new java.util.ArrayDeque<>();
    private static Thread workerThread;
    private static int workerGeneration;
    private static String pendingSnapshotUdn = null;
    private static String snapshotTargetUdn = "";
    private static volatile long lastControlEndedAt = 0L;
    private static volatile String lastControlResult = null;
    // True only after the worker has both run the command and refreshed the
    // transport snapshot, so a result read by the UI never comes with a
    // pre-command snapshot.
    private static volatile boolean controlResultReady = false;
    private static java.util.concurrent.ExecutorService browseExecutor;

    private static final class ControlCommand {
        final String actionName;
        final String udn;
        final Runnable work;
        final long enqueuedAt;

        ControlCommand(String actionName, String udn, Runnable work) {
            this.actionName = actionName == null ? "" : actionName;
            this.udn = udn == null ? "" : udn;
            this.work = work;
            this.enqueuedAt = System.currentTimeMillis();
        }
    }

    // One browse job at a time: the UI never issues a second browse until the
    // previous one has been collected, so a token is enough.
    private static int browseToken = -1;
    private static boolean browseDone = false;
    private static String browseResult = null;

    private AmbientUpnpController() { }

    public static synchronized boolean start() {
        if (running) return true;
        try {
            // CyberLink's bundled JaxpParser asks the DOM factory for the
            // "secure-processing" feature, which Android's XML stack does not
            // implement: every description then failed with
            // ParserConfigurationException and the device list stayed empty
            // even though SSDP replies arrived. Install our own pull parser
            // before any Device is constructed.
            try {
                org.cybergarage.upnp.UPnP.setXMLParser(new AndroidParser());
            } catch (Throwable parserError) {
                log("parser install failed " + parserError);
            }
            try {
                if (System.getProperty(org.cybergarage.upnp.UPnP.XML_CLASS_PROPERTTY) == null)
                    System.setProperty(org.cybergarage.upnp.UPnP.XML_CLASS_PROPERTTY,
                            "AmbientUpnpController$AndroidParser");
            } catch (Throwable ignore) { }

            // Android drops multicast traffic unless a MulticastLock is held.
            acquireMulticastLock();

            controller = new MediaController();
            running = true;
            responseCount = 0;
            discoveryNote = "";
            startControlWorker();
            browseExecutor = java.util.concurrent.Executors.newSingleThreadExecutor(
                    new java.util.concurrent.ThreadFactory() {
                        public Thread newThread(Runnable runnable) {
                            Thread thread = new Thread(runnable, "AmbientDmcBrowse");
                            thread.setDaemon(true);
                            return thread;
                        }
                    });

            discoveryThread = new Thread(new Runnable() {
                public void run() { discoverLoop(); }
            }, "AmbientUpnpDiscovery");
            discoveryThread.setDaemon(true);
            discoveryThread.start();

            log("discovery started");
            return true;
        } catch (Throwable t) {
            lastError = t.getClass().getSimpleName() + ": " + t.getMessage();
            log("start failed " + fullStack(t));
            running = false;
            releaseMulticastLock();
            return false;
        }
    }

    public static synchronized void stop() {
        running = false;
        if (discoveryThread != null) {
            try { discoveryThread.interrupt(); } catch (Throwable ignore) { }
            discoveryThread = null;
        }
        controller = null;
        synchronized (workerLock) {
            workerGeneration++;
            controlQueue.clear();
            pendingSnapshotUdn = null;
            transportSnapshot = "";
            snapshotTargetUdn = "";
            lastControlResult = null;
            controlResultReady = false;
            if (workerThread != null) {
                try { workerThread.interrupt(); } catch (Throwable ignore) { }
                workerThread = null;
            }
            workerLock.notifyAll();
        }
        if (browseExecutor != null) {
            try { browseExecutor.shutdownNow(); } catch (Throwable ignore) { }
            browseExecutor = null;
        }
        browseToken = -1;
        browseDone = false;
        browseResult = null;
        synchronized (deviceLock) {
            servers.clear();
            renderers.clear();
            seenLocations.clear();
        }
        releaseMulticastLock();
    }

    private static void startControlWorker() {
        synchronized (workerLock) {
            workerGeneration++;
            final int generation = workerGeneration;
            controlQueue.clear();
            pendingSnapshotUdn = null;
            transportSnapshot = "";
            snapshotTargetUdn = "";
            lastControlResult = null;
            controlResultReady = false;
            workerThread = new Thread(new Runnable() {
                public void run() { controlWorkerLoop(generation); }
            }, "AmbientDmcControl");
            workerThread.setDaemon(true);
            workerThread.start();
        }
    }

    public static synchronized boolean isRunning() { return running; }
    public static synchronized String lastError() { return lastError == null ? "" : lastError; }

    /** Ask the discovery loop to run a fresh M-SEARCH immediately. */
    public static void search() {
        searchRequestedAt = System.currentTimeMillis();
    }

    // ------------------------------------------------------------ discovery

    private static void discoverLoop() {
        while (running) {
            long cycleStart = System.currentTimeMillis();
            try {
                List<NetworkInterface> nics = ipv4Interfaces();
                if (nics.isEmpty()) {
                    discoveryNote = "No IPv4 network interface";
                } else {
                    StringBuilder ips = new StringBuilder();
                    for (NetworkInterface ni : nics) {
                        InetAddress ip = firstIpv4(ni);
                        if (ip == null) continue;
                        if (ips.length() > 0) ips.append(", ");
                        ips.append(ip.getHostAddress());
                    }
                    localAddresses = ips.toString();

                    for (NetworkInterface ni : nics) {
                        if (!running) break;
                        pollInterface(ni);
                    }
                }
            } catch (Throwable t) {
                discoveryNote = t.getClass().getSimpleName() + ": " + t.getMessage();
                log("discovery cycle failed " + t);
            }

            // Wait ~4 s, but wake up early when Rescan was pressed.
            while (running && System.currentTimeMillis() - cycleStart < 4000L &&
                    searchRequestedAt <= cycleStart) {
                try { Thread.sleep(150); } catch (InterruptedException ignore) { break; }
            }
        }
    }

    private static void pollInterface(NetworkInterface ni) {
        MulticastSocket socket = null;
        try {
            InetAddress ip = firstIpv4(ni);
            if (ip == null) return;

            socket = new MulticastSocket(new InetSocketAddress(ip, 0));
            socket.setReuseAddress(true);
            socket.setNetworkInterface(ni);
            socket.setTimeToLive(2);
            socket.setSoTimeout(250);

            InetAddress group = InetAddress.getByName(SSDP_HOST);
            byte[][] requests = new byte[][] {
                    searchPacket("ssdp:all"),
                    searchPacket("upnp:rootdevice"),
                    searchPacket(MEDIA_SERVER),
                    searchPacket(MEDIA_RENDERER)
            };

            for (byte[] request : requests) {
                // Two sends per target: the first multicast datagram is
                // routinely lost while Wi-Fi wakes up.
                for (int i = 0; i < 2; i++) {
                    socket.send(new DatagramPacket(request, request.length, group, SSDP_PORT));
                }
            }

            long until = System.currentTimeMillis() + 3000L;
            byte[] buffer = new byte[4096];

            while (running && System.currentTimeMillis() < until) {
                DatagramPacket packet = new DatagramPacket(buffer, buffer.length);
                try {
                    socket.receive(packet);
                } catch (SocketTimeoutException timeout) {
                    continue;
                } catch (Throwable receiveError) {
                    log("SSDP receive failed " + receiveError);
                    break;
                }

                try {
                    String text = new String(packet.getData(), 0, packet.getLength(), "UTF-8");
                    String location = header(text, "LOCATION");
                    if (location == null || location.isEmpty()) continue;

                    responseCount++;
                    handleLocation(location);
                } catch (Throwable parseError) {
                    log("SSDP packet ignored: " + parseError);
                }
            }
        } catch (Throwable t) {
            log("SSDP " + safe(ni == null ? "" : ni.getName()) + " failed " + t);
        } finally {
            if (socket != null) {
                try { socket.close(); } catch (Throwable ignore) { }
            }
        }
    }

    private static byte[] searchPacket(String target) {
        String request = "M-SEARCH * HTTP/1.1\r\n"
                + "HOST: " + SSDP_HOST + ":" + SSDP_PORT + "\r\n"
                + "MAN: \"ssdp:discover\"\r\n"
                + "MX: 3\r\n"
                + "ST: " + target + "\r\n"
                + "\r\n";
        try { return request.getBytes("US-ASCII"); }
        catch (Throwable ignore) { return request.getBytes(); }
    }

    /** Case-insensitive SSDP/HTTP header lookup. */
    private static String header(String text, String name) {
        String[] lines = text.split("\n");
        String prefix = name + ":";
        for (String raw : lines) {
            String line = raw.endsWith("\r") ? raw.substring(0, raw.length() - 1) : raw;
            if (line.regionMatches(true, 0, prefix, 0, prefix.length()))
                return line.substring(prefix.length()).trim();
        }
        return null;
    }

    private static void handleLocation(String location) {
        String key = location.trim();
        long now = System.currentTimeMillis();

        synchronized (deviceLock) {
            Long seen = seenLocations.get(key);
            if (seen != null && now - seen < 30000L) return;
            seenLocations.put(key, now);
        }

        try {
            HttpURLConnection connection = (HttpURLConnection) new URL(key).openConnection();
            connection.setConnectTimeout(3000);
            connection.setReadTimeout(5000);
            connection.setRequestProperty("User-Agent", "KuruPlayer/1.0 UPnP/1.0");
            connection.setInstanceFollowRedirects(true);

            InputStream stream = new BufferedInputStream(connection.getInputStream());
            Device root;
            try {
                root = new Device(stream);
            } finally {
                try { stream.close(); } catch (Throwable ignore) { }
                try { connection.disconnect(); } catch (Throwable ignore) { }
            }

            root.setLocation(key);
            registerDevices(root, key);
        } catch (Throwable t) {
            log("description failed " + key + " : " + t);
        }
    }

    /** Walks the root device and its nested devices, keeping media endpoints. */
    private static void registerDevices(Device root, String location) {
        if (root == null) return;

        String rootName = safe(root.getFriendlyName());
        if (rootName.isEmpty()) rootName = "UPnP device";

        List<Device> pending = new ArrayList<>();
        pending.add(root);

        synchronized (deviceLock) {
            while (!pending.isEmpty()) {
                Device device = pending.remove(pending.size() - 1);
                if (device == null) continue;

                String name = safe(device.getFriendlyName());
                if (name.isEmpty()) name = rootName;

                boolean isServer = device.getService(CD_SERVICE) != null ||
                        device.isDeviceType(MEDIA_SERVER);
                boolean isRenderer = device.getService(AVT_SERVICE) != null ||
                        device.isDeviceType(MEDIA_RENDERER);

                if (isServer) {
                    String udn = safe(device.getUDN());
                    if (!udn.isEmpty()) {
                        if (device.getLocation() == null || device.getLocation().isEmpty())
                            device.setLocation(location);
                        servers.put(udn, device);
                    }
                }

                if (isRenderer) {
                    String udn = safe(device.getUDN());
                    if (!udn.isEmpty()) {
                        if (device.getLocation() == null || device.getLocation().isEmpty())
                            device.setLocation(location);
                        renderers.put(udn, device);
                    }
                }

                DeviceList children = device.getDeviceList();
                for (int i = 0; children != null && i < children.size(); i++)
                    pending.add(children.getDevice(i));
            }
        }

        log("description ok " + rootName + " @ " + location +
                " (servers=" + serverCount() + ", renderers=" + rendererCount() + ")");
    }

    private static int serverCount() {
        synchronized (deviceLock) { return servers.size(); }
    }

    private static int rendererCount() {
        synchronized (deviceLock) { return renderers.size(); }
    }

    private static Device findServer(String udn) {
        synchronized (deviceLock) { return servers.get(udn); }
    }

    private static Device findRenderer(String udn) {
        synchronized (deviceLock) { return renderers.get(udn); }
    }

    /** {"servers":[{"udn","name"}],"renderers":[{"udn","name"}]} */
    public static String listDevices() {
        JSONObject result = new JSONObject();
        JSONArray serverArray = new JSONArray();
        JSONArray rendererArray = new JSONArray();

        try {
            synchronized (deviceLock) {
                for (Device device : servers.values()) addDevice(serverArray, device);
                for (Device device : renderers.values()) addDevice(rendererArray, device);
            }

            result.put("servers", serverArray);
            result.put("renderers", rendererArray);
            result.put("running", running);
            result.put("responses", responseCount);
            result.put("localIp", localAddresses);
            result.put("note", discoveryNote);
        } catch (Throwable t) {
            log("listDevices failed " + t);
            try {
                result.put("servers", serverArray);
                result.put("renderers", rendererArray);
                result.put("running", running);
                result.put("responses", responseCount);
                result.put("localIp", localAddresses);
                result.put("note", discoveryNote);
                result.put("error", t.getClass().getSimpleName());
            } catch (Throwable ignore) { }
        }

        return result.toString();
    }

    private static void addDevice(JSONArray target, Device device) {
        if (device == null) return;
        try {
            JSONObject entry = new JSONObject();
            entry.put("udn", device.getUDN() == null ? "" : device.getUDN());
            entry.put("name", device.getFriendlyName() == null ? "" : device.getFriendlyName());
            target.put(entry);
        } catch (Throwable t) { log("addDevice failed " + t); }
    }

    // --------------------------------------------------------------- browse

    /**
     * Browses one container on a worker thread. The caller polls
     * takeBrowse(token) until it returns non-null.
     */
    public static synchronized void browseAsync(final String udn, final String objectId, final int token) {
        browseToken = token;
        browseDone = false;
        browseResult = null;

        final MediaController browseController = controller;
        final java.util.concurrent.ExecutorService executor = browseExecutor;
        if (browseController == null || executor == null) {
            browseDone = true;
            browseResult = errorJson(token, "UPnP control point is not running");
            return;
        }

        try {
            executor.execute(new Runnable() {
                public void run() { doBrowse(browseController, udn, objectId, token); }
            });
        } catch (Throwable rejected) {
            browseDone = true;
            browseResult = errorJson(token, "Browse is unavailable");
        }
    }

    private static void doBrowse(MediaController browseController, String udn, String objectId, int token) {
        String json;
        try {
            Device server = findServer(udn);

            if (browseController == null) {
                json = errorJson(token, "UPnP control point is not running");
            } else if (server == null || server.getService(CD_SERVICE) == null) {
                json = errorJson(token, "Media server is no longer available");
            } else {
                String id = objectId == null || objectId.isEmpty() ? "0" : objectId;
                Node didl = browseController.browseDirectChildren(server, id, "*", 0, 0, "");
                json = buildBrowseJson(token, id, didl);
            }
        } catch (Throwable t) {
            log("browse failed " + fullStack(t));
            json = errorJson(token, t.getClass().getSimpleName() + ": " + t.getMessage());
        }

        synchronized (AmbientUpnpController.class) {
            if (browseToken == token) {
                browseResult = json;
                browseDone = true;
            }
        }
    }

    private static String buildBrowseJson(int token, String objectId, Node didl) {
        JSONArray items = new JSONArray();

        try {
            if (didl != null) {
                for (int i = 0; i < didl.getNNodes(); i++) {
                    Node child = didl.getNode(i);
                    if (child == null) continue;

                    String kind = localName(child.getName());

                    // A single malformed DIDL entry must not hide the rest of
                    // the folder, so each child is parsed defensively.
                    try {
                        String id = attribute(child, "id");
                        String parentId = attribute(child, "parentID");
                        String title = nodeTitle(child);

                        if ("container".equalsIgnoreCase(kind)) {
                            JSONObject entry = new JSONObject();
                            entry.put("id", id);
                            entry.put("parentId", parentId);
                            entry.put("title", title);
                            entry.put("container", true);
                            entry.put("childCount", intAttribute(child, "childCount"));
                            items.put(entry);
                        } else if ("item".equalsIgnoreCase(kind)) {
                            Node resource = resourceNode(child);
                            if (resource == null) continue;

                            JSONObject entry = new JSONObject();
                            entry.put("id", id);
                            entry.put("parentId", parentId);
                            entry.put("title", title);
                            entry.put("container", false);
                            entry.put("uri", resourceUrl(resource));
                            entry.put("mime", resourceMime(resource));
                            entry.put("protocol", attribute(resource, "protocolInfo"));
                            entry.put("size", longAttribute(resource, "size"));
                            entry.put("meta", didlMetadata(child, id, parentId, title, resource));
                            items.put(entry);
                        }
                    } catch (Throwable itemError) {
                        log("skip DIDL child '" + kind + "': " + itemError);
                    }
                }
            }

            JSONObject result = new JSONObject();
            result.put("token", token);
            result.put("ok", true);
            result.put("objectId", objectId);
            result.put("items", items);
            return result.toString();
        } catch (Throwable t) {
            log("buildBrowseJson failed " + t);
            return errorJson(token, t.getClass().getSimpleName() + ": " + t.getMessage());
        }
    }

    /** "dc:title" -> "title"; keeps unprefixed names untouched. */
    private static String localName(String name) {
        if (name == null) return "";
        int colon = name.lastIndexOf(':');
        return colon >= 0 ? name.substring(colon + 1) : name;
    }

    private static String attribute(Node node, String name) {
        try {
            String value = node.getAttributeValue(name);
            return value == null ? "" : value;
        } catch (Throwable ignore) { return ""; }
    }

    private static int intAttribute(Node node, String name) {
        try { return Integer.parseInt(attribute(node, name).trim()); }
        catch (Throwable ignore) { return 0; }
    }

    private static long longAttribute(Node node, String name) {
        try { return Long.parseLong(attribute(node, name).trim()); }
        catch (Throwable ignore) { return 0L; }
    }

    /**
     * Picks the resource to play: the first HTTP(S) one, since Windows also
     * advertises rtsp:// alternates that Android cannot open.
     */
    private static Node resourceNode(Node item) {
        Node fallback = null;

        try {
            for (int i = 0; i < item.getNNodes(); i++) {
                Node child = item.getNode(i);
                if (child == null) continue;
                if (!"res".equals(localName(child.getName()))) continue;

                String url = resourceUrl(child).toLowerCase(java.util.Locale.ROOT);
                if (url.isEmpty()) continue;
                if (url.startsWith("http://") || url.startsWith("https://")) return child;
                if (fallback == null) fallback = child;
            }
        } catch (Throwable ignore) { }

        return fallback;
    }

    private static String resourceUrl(Node resource) {
        String url = safe(resource.getValue()).trim();
        if (url.isEmpty()) url = attribute(resource, "url").trim();
        return url;
    }

    /** protocolInfo is "http-get:*:video/mp4:*"; take the MIME field. */
    private static String resourceMime(Node resource) {
        String protocol = attribute(resource, "protocolInfo");
        String[] parts = protocol.split(":");
        if (parts.length >= 3 && !parts[2].isEmpty() && !"*".equals(parts[2]))
            return parts[2];

        String url = resourceUrl(resource).toLowerCase(java.util.Locale.ROOT);
        if (url.endsWith(".mp4") || url.endsWith(".m4v")) return "video/mp4";
        if (url.endsWith(".mkv")) return "video/x-matroska";
        if (url.endsWith(".webm")) return "video/webm";
        if (url.endsWith(".ts")) return "video/mp2t";
        return "";
    }

    /** Minimal but valid DIDL metadata for SetAVTransportURI. */
    private static String didlMetadata(Node item, String id, String parentId,
            String title, Node resource) {
        try {
            String klass = "";
            try {
                Node classNode = item.getNode("upnp:class");
                if (classNode == null) classNode = item.getNodeEndsWith("class");
                if (classNode != null) klass = safe(classNode.getValue()).trim();
            } catch (Throwable ignore) { }

            String protocol = attribute(resource, "protocolInfo");

            StringBuilder xml = new StringBuilder(320);
            xml.append("<DIDL-Lite xmlns=\"urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/\"")
                    .append(" xmlns:dc=\"http://purl.org/dc/elements/1.1/\"")
                    .append(" xmlns:upnp=\"urn:schemas-upnp-org:metadata-1-0/upnp/\">")
                    .append("<item id=\"").append(xmlEscape(id))
                    .append("\" parentID=\"").append(xmlEscape(parentId))
                    .append("\" restricted=\"1\">")
                    .append("<dc:title>").append(xmlEscape(title)).append("</dc:title>")
                    .append("<upnp:class>")
                    .append(xmlEscape(klass.isEmpty() ? "object.item" : klass))
                    .append("</upnp:class>")
                    .append("<res");
            if (!protocol.isEmpty())
                xml.append(" protocolInfo=\"").append(xmlEscape(protocol)).append('"');
            xml.append('>').append(xmlEscape(resourceUrl(resource)))
                    .append("</res></item></DIDL-Lite>");
            return xml.toString();
        } catch (Throwable t) {
            return "";
        }
    }

    private static String xmlEscape(String value) {
        if (value == null) return "";
        StringBuilder escaped = new StringBuilder(value.length() + 16);
        for (int i = 0; i < value.length(); i++) {
            char c = value.charAt(i);
            switch (c) {
                case '&': escaped.append("&amp;"); break;
                case '<': escaped.append("&lt;"); break;
                case '>': escaped.append("&gt;"); break;
                case '"': escaped.append("&quot;"); break;
                case '\'': escaped.append("&apos;"); break;
                default: escaped.append(c); break;
            }
        }
        return escaped.toString();
    }

    private static String errorJson(int token, String message) {
        try {
            JSONObject result = new JSONObject();
            result.put("token", token);
            result.put("ok", false);
            result.put("error", message == null ? "Browse failed" : message);
            result.put("items", new JSONArray());
            return result.toString();
        } catch (Throwable t) {
            return "{\"ok\":false,\"items\":[]}";
        }
    }

    /** null while the job is pending; the JSON result once it is ready. */
    public static synchronized String takeBrowse(int token) {
        if (!browseDone || browseToken != token) return null;
        String result = browseResult;
        browseDone = false;
        browseResult = null;
        return result;
    }

    // ---------------------------------------------------------------- cast

    private static String statusText(Action action) {
        try {
            if (action == null) return "";
            org.cybergarage.upnp.UPnPStatus status = action.getControlStatus();
            if (status == null) return "";
            String description = safe(status.getDescription());
            return description.isEmpty() ? ("UPnP " + status.getCode()) : description;
        } catch (Throwable ignore) { return ""; }
    }

    private static boolean postTransportAction(Service avt, String actionName, String speed) {
        if (avt == null) return false;
        try {
            Action action = avt.getAction(actionName);
            if (action == null) return false;
            action.setArgumentValue("InstanceID", "0");
            if ("Play".equals(actionName) && speed != null)
                action.setArgumentValue("Speed", speed);
            boolean ok = action.postControlAction();
            if (!ok) log("transport " + actionName + " rejected: " + statusText(action));
            return ok;
        } catch (Throwable t) {
            log("transport " + actionName + " failed " + t);
            return false;
        }
    }

    private static String currentTransportState(Service avt) {
        if (avt == null) return "";
        try {
            Action info = avt.getAction("GetTransportInfo");
            if (info == null) return "";
            info.setArgumentValue("InstanceID", "0");
            if (!info.postControlAction()) return "";
            return safe(argumentValue(info, "CurrentTransportState")).trim();
        } catch (Throwable t) {
            return "";
        }
    }

    private static boolean isStoppedTransportState(String state) {
        return "STOPPED".equalsIgnoreCase(state) ||
                "NO_MEDIA_PRESENT".equalsIgnoreCase(state);
    }

    private static boolean isPlayingTransportState(String state) {
        return "PLAYING".equalsIgnoreCase(state) ||
                "TRANSITIONING".equalsIgnoreCase(state) ||
                "BUFFERING".equalsIgnoreCase(state);
    }

    private static void pauseQuietly(long milliseconds) {
        try { Thread.sleep(milliseconds); } catch (InterruptedException ignore) { }
    }

    // ---------------------------------------------------- control worker

    private static void publishControlResult(String action, String udn, boolean ok, String error) {
        String reason = safe(error);
        lastError = ok ? "" : (reason.isEmpty() ? "Action failed" : reason);
        try {
            JSONObject result = new JSONObject();
            result.put("action", safe(action));
            result.put("udn", safe(udn));
            result.put("ok", ok);
            result.put("error", ok ? "" : reason);
            lastControlResult = result.toString();
            controlResultReady = false;
        } catch (Throwable t) {
            lastControlResult = "{\"ok\":false,\"error\":\"Action failed\"}";
            controlResultReady = false;
        }
    }

    /** Latest remote-control result as JSON once (or null), used for UI error feedback. */
    public static synchronized String takeControlResult() {
        if (!controlResultReady) return null;
        String result = lastControlResult;
        lastControlResult = null;
        controlResultReady = false;
        return result;
    }

    private static void enqueueControl(final String actionName, final String udn, final Runnable work) {
        synchronized (workerLock) {
            if (!running || workerThread == null) {
                publishControlResult(actionName, udn, false, "UPnP control point is not running");
                controlResultReady = true;
                return;
            }
            controlQueue.addLast(new ControlCommand(actionName, udn, work));
            // A new command supersedes any pending poll; the worker refreshes
            // the snapshot itself right after the command finishes.
            pendingSnapshotUdn = null;
            workerLock.notifyAll();
        }
    }

    /**
     * Single-thread scheduler for all SOAP calls to the selected renderer.
     * Control commands have priority over status polls so taps never queue
     * behind a periodic snapshot; within commands the order is strict FIFO.
     */
    private static void controlWorkerLoop(int generation) {
        while (true) {
            ControlCommand command = null;
            String pollUdn = null;

            synchronized (workerLock) {
                while (generation == workerGeneration && running &&
                        controlQueue.isEmpty() && pendingSnapshotUdn == null) {
                    try { workerLock.wait(250L); }
                    catch (InterruptedException e) {
                        if (!running || generation != workerGeneration) return;
                    }
                }
                if (generation != workerGeneration) return;
                if (!running && controlQueue.isEmpty()) return;

                if (!controlQueue.isEmpty())
                    command = controlQueue.removeFirst();
                else {
                    pollUdn = pendingSnapshotUdn;
                    pendingSnapshotUdn = null;
                }
            }

            try {
                if (command != null) {
                    long waited = System.currentTimeMillis() - command.enqueuedAt;
                    long staleAfter = "PlayOn".equals(command.actionName) ? 30000L : 6000L;
                    if (waited > staleAfter) {
                        publishControlResult(command.actionName, command.udn, false,
                                "Renderer is not responding");
                        controlResultReady = true;
                        log("dropped stale " + command.actionName + " after " + waited + " ms");
                        continue;
                    }

                    command.work.run();
                    lastControlEndedAt = System.currentTimeMillis();

                    // Refresh while still on the single SOAP thread so the UI
                    // shows the real state at once and no poll can race the
                    // shared CyberLink Action objects.
                    if (!command.udn.isEmpty()) {
                        String snapshot = queryTransportState(command.udn);
                        if (snapshot != null && snapshot.indexOf("\"error\"") < 0) {
                            transportSnapshot = snapshot;
                            snapshotTargetUdn = command.udn;
                        }
                    }
                    controlResultReady = true;
                } else if (pollUdn != null) {
                    String snapshot = queryTransportState(pollUdn);
                    if (snapshot != null) {
                        transportSnapshot = snapshot;
                        snapshotTargetUdn = pollUdn;
                    }
                }
            } catch (Throwable t) {
                log("control worker failed " + fullStack(t));
                if (command != null) {
                    publishControlResult(command.actionName, command.udn, false,
                            t.getClass().getSimpleName() + ": " + t.getMessage());
                    controlResultReady = true;
                }
            }
        }
    }

    /**
     * Sets the URI and starts playback on a remote renderer.
     *
     * Switching to a second file needs more than a fire-and-forget Stop:
     * many renderers (LG webOS TVs in particular) silently ignore
     * SetAVTransportURI while the previous track is still PLAYING/PAUSED or
     * TRANSITIONING, and they drop back to the live tuner if Stop is repeated
     * in a storm. The sequence is therefore: one Stop (at most one resend)
     * and wait until the renderer reports a stopped state, one
     * SetAVTransportURI (retry only that step if it was rejected), Play, then
     * wait for PLAYING/BUFFERING. If the renderer still reports STOPPED a
     * single Play is re-sent - the URI is never reset and Stop is never sent
     * again at this stage.
     */
    public static void playOn(final String udn, final String uri, final String metadata) {
        enqueueControl("PlayOn", udn, new Runnable() {
            public void run() { castToRenderer(udn, uri, metadata); }
        });
    }

    private static void castToRenderer(String udn, String uri, String metadata) {
        Device renderer = findRenderer(udn);
        if (renderer == null) {
            publishControlResult("PlayOn", udn, false, "Renderer is no longer available");
            return;
        }

        Service avt = renderer.getService(AVT_SERVICE);
        if (avt == null) {
            publishControlResult("PlayOn", udn, false, "Renderer has no AVTransport service");
            return;
        }

        String state = currentTransportState(avt);
        if (!isStoppedTransportState(state)) {
            postTransportAction(avt, "Stop", null);
            long stopUntil = System.currentTimeMillis() + 2200L;
            boolean resentStop = false;
            pauseQuietly(200L);
            while (System.currentTimeMillis() < stopUntil) {
                state = currentTransportState(avt);
                if (isStoppedTransportState(state)) break;
                if (!resentStop && state.length() > 0 &&
                        System.currentTimeMillis() + 900L >= stopUntil) {
                    resentStop = true;
                    postTransportAction(avt, "Stop", null);
                }
                pauseQuietly(230L);
            }
            if (!isStoppedTransportState(state)) pauseQuietly(150L);
        }

        boolean setOk = false;
        String setError = "";
        for (int attempt = 0; attempt < 2 && !setOk; attempt++) {
            if (attempt > 0) pauseQuietly(450L);
            Action setUri = avt.getAction("SetAVTransportURI");
            if (setUri == null) {
                setError = "Action not found: SetAVTransportURI";
                break;
            }
            setUri.setArgumentValue("InstanceID", "0");
            setUri.setArgumentValue("CurrentURI", uri == null ? "" : uri);
            setUri.setArgumentValue("CurrentURIMetaData", metadata == null ? "" : metadata);
            setOk = setUri.postControlAction();
            if (!setOk) setError = statusText(setUri);
            log("cast setUri attempt " + (attempt + 1) + " -> " + setOk + " state=" + state);
        }
        if (!setOk) {
            publishControlResult("PlayOn", udn, false,
                    setError.isEmpty() ? "Renderer rejected the stream" : setError);
            return;
        }

        pauseQuietly(300L);
        boolean playOk = postTransportAction(avt, "Play", "1");
        long verifyUntil = System.currentTimeMillis() + 3600L;
        long resendAt = System.currentTimeMillis() + 1300L;
        boolean resentPlay = false;
        boolean played = false;
        pauseQuietly(250L);

        while (System.currentTimeMillis() < verifyUntil) {
            state = currentTransportState(avt);
            if (isPlayingTransportState(state) ||
                    "PAUSED_PLAYBACK".equalsIgnoreCase(state)) {
                played = true;
                break;
            }
            if (!resentPlay && System.currentTimeMillis() >= resendAt) {
                resentPlay = true;
                playOk = postTransportAction(avt, "Play", "1");
                log("cast resent Play -> " + playOk);
            }
            if (playOk && state.length() == 0 &&
                    System.currentTimeMillis() + 1400L >= verifyUntil) {
                // Renderer accepted Play but does not answer GetTransportInfo.
                played = true;
                break;
            }
            pauseQuietly(260L);
        }

        if (played) {
            log("cast ok to " + renderer.getFriendlyName());
            publishControlResult("PlayOn", udn, true, "");
        } else {
            log("cast failed to " + renderer.getFriendlyName() +
                    " state=" + state + " playOk=" + playOk);
            publishControlResult("PlayOn", udn, false,
                    "Renderer did not start playback" +
                    (state.isEmpty() ? "" : " (" + state + ")"));
        }
    }

    public static void pauseOn(final String udn) { transportAction(udn, "Pause"); }
    public static void stopOn(final String udn) { transportAction(udn, "Stop"); }

    // ------------------------------------------------- remote control actions
    // The UPnP window drives a selected target renderer through its
    // AVTransport / RenderingControl services, so play / pause / stop,
    // volume and seek all work on remote devices, not only the local one.

    private static final String RC_SERVICE = "urn:schemas-upnp-org:service:RenderingControl:1";

    public static void transportAction(final String udn, final String actionName) {
        if (actionName == null || actionName.isEmpty()) return;
        enqueueControl(actionName, udn, new Runnable() {
            public void run() {
                Device renderer = findRenderer(udn);
                if (renderer == null) {
                    publishControlResult(actionName, udn, false, "Renderer is no longer available");
                    return;
                }

                Service avt = renderer.getService(AVT_SERVICE);
                if (avt == null) {
                    publishControlResult(actionName, udn, false, "Renderer has no AVTransport service");
                    return;
                }

                Action action = avt.getAction(actionName);
                if (action == null) {
                    publishControlResult(actionName, udn, false, "Action not found: " + actionName);
                    return;
                }

                action.setArgumentValue("InstanceID", "0");
                if ("Play".equals(actionName))
                    action.setArgumentValue("Speed", "1");
                boolean ok = action.postControlAction();
                if (ok) log("transport " + actionName + " ok");
                String reason = ok ? "" : statusText(action);
                publishControlResult(actionName, udn, ok,
                        reason.isEmpty() ? "Renderer rejected " + actionName : reason);
            }
        });
    }

    public static void volumeSet(final String udn, final int percent) {
        final int safePercent = Math.max(0, Math.min(100, percent));
        enqueueControl("SetVolume", udn, new Runnable() {
            public void run() {
                Device renderer = findRenderer(udn);
                if (renderer == null) {
                    publishControlResult("SetVolume", udn, false, "Renderer is no longer available");
                    return;
                }

                Service rc = renderer.getService(RC_SERVICE);
                if (rc == null) {
                    publishControlResult("SetVolume", udn, false, "Renderer has no RenderingControl service");
                    return;
                }

                Action action = rc.getAction("SetVolume");
                if (action == null) {
                    publishControlResult("SetVolume", udn, false, "Action not found: SetVolume");
                    return;
                }

                action.setArgumentValue("InstanceID", "0");
                action.setArgumentValue("Channel", "Master");
                action.setArgumentValue("DesiredVolume", Integer.toString(safePercent));
                boolean ok = action.postControlAction();
                if (ok) {
                    // Flush the cached volume so the refreshed snapshot shows
                    // the new level immediately instead of after the 6 s TTL.
                    lastVolumeUdn = udn == null ? "" : udn;
                    lastVolume = Integer.toString(safePercent);
                    lastVolumeAt = System.currentTimeMillis();
                }
                String reason = ok ? "" : statusText(action);
                publishControlResult("SetVolume", udn, ok,
                        reason.isEmpty() ? "Renderer rejected the volume change" : reason);
            }
        });
    }

    private static boolean postSeek(Service avt, String unit, String target) {
        if (avt == null) return false;
        try {
            Action action = avt.getAction("Seek");
            if (action == null) return false;
            action.setArgumentValue("InstanceID", "0");
            action.setArgumentValue("Unit", unit);
            action.setArgumentValue("Target", target);
            boolean ok = action.postControlAction();
            log("seek " + unit + " " + target + " -> " + ok);
            return ok;
        } catch (Throwable t) {
            log("seek " + unit + " failed " + t);
            return false;
        }
    }

    /**
     * Seeks a remote renderer. REL_TIME is the standard AVTransport unit for
     * "position from the start of the track" and is what LG webOS accepts;
     * ABS_TIME is tried only as a fallback. Nothing is sent while the renderer
     * has no media loaded (a failed Seek could otherwise make the TV leave
     * the player).
     */
    public static void seekTo(final String udn, final double seconds) {
        final double safeSeconds = Math.max(0.0, seconds);
        enqueueControl("Seek", udn, new Runnable() {
            public void run() {
                Device renderer = findRenderer(udn);
                if (renderer == null) {
                    publishControlResult("Seek", udn, false, "Renderer is no longer available");
                    return;
                }

                Service avt = renderer.getService(AVT_SERVICE);
                if (avt == null) {
                    publishControlResult("Seek", udn, false, "Renderer has no AVTransport service");
                    return;
                }
                if (avt.getAction("Seek") == null) {
                    publishControlResult("Seek", udn, false, "Action not found: Seek");
                    return;
                }

                String state = currentTransportState(avt);
                if (isStoppedTransportState(state)) {
                    publishControlResult("Seek", udn, false, "Nothing is playing on the renderer");
                    log("seek skipped: transport state " + state);
                    return;
                }

                String target = clock(safeSeconds);
                boolean ok = postSeek(avt, "REL_TIME", target);
                if (!ok)
                    ok = postSeek(avt, "ABS_TIME", target);
                publishControlResult("Seek", udn, ok,
                        ok ? "" : "Renderer rejected the seek");
            }
        });
    }

    // The UPnP window polls a target renderer for transport state while it
    // is open. The actual SOAP query runs on the control worker above.

    private static volatile String transportSnapshot = "";
    private static volatile long transportRequestAt = 0L;
    private static volatile String lastVolumeUdn = "";
    private static volatile String lastVolume = "";
    private static volatile long lastVolumeAt = 0L;

    /**
     * Queues a background refresh of the cached transport snapshot. The
     * request is coalesced (only the newest poll is kept) and the worker
     * runs it only when no control command is waiting, so status polling can
     * never delay a tap or overlap it on the shared CyberLink actions.
     */
    public static void requestTransportState(final String udn) {
        long now = System.currentTimeMillis();
        if (now - transportRequestAt < 400L) return;
        transportRequestAt = now;

        final String target = safe(udn);
        synchronized (workerLock) {
            if (!running || workerThread == null) return;
            if (!target.equals(snapshotTargetUdn)) {
                snapshotTargetUdn = target;
                transportSnapshot = "";
                lastVolumeUdn = "";
                lastVolume = "";
                lastVolumeAt = 0L;
            }
            pendingSnapshotUdn = target;
            workerLock.notifyAll();
        }
    }

    /** Last transport snapshot produced by the control worker. */
    public static String takeTransportState() {
        return transportSnapshot;
    }

    /**
     * Synchronous snapshot of a target renderer's AVTransport state:
     * transport state, position and track duration, as JSON. Called only
     * from the single control worker, so the shared CyberLink Action objects
     * are never used concurrently.
     */
    public static String queryTransportState(final String udn) {
        try {
            Device renderer = findRenderer(udn);
            if (renderer == null) return "{\"error\":\"renderer not found\"}";

            Service avt = renderer.getService(AVT_SERVICE);
            if (avt == null) return "{\"error\":\"no AVTransport\"}";

            Action info = avt.getAction("GetTransportInfo");
            if (info == null) return "{\"error\":\"no GetTransportInfo\"}";
            info.setArgumentValue("InstanceID", "0");
            boolean infoOk = info.postControlAction();

            Action pos = avt.getAction("GetPositionInfo");
            String position = "";
            String duration = "";
            if (pos != null) {
                pos.setArgumentValue("InstanceID", "0");
                if (pos.postControlAction()) {
                    position = argumentValue(pos, "RelTime");
                    duration = argumentValue(pos, "TrackDuration");
                }
            }

            JSONObject result = new JSONObject();
            result.put("udn", udn == null ? "" : udn);
            result.put("transportState", infoOk ? argumentValue(info, "CurrentTransportState") : "");
            result.put("position", position);
            result.put("duration", duration);

            // Volume is only present when the target has a RenderingControl.
            // It rarely changes externally, so poll it every few seconds and
            // keep the rest of the snapshot requests light (LG TVs are fragile
            // under frequent SOAP polling while they play).
            Service rc = renderer.getService(RC_SERVICE);
            long now = System.currentTimeMillis();
            String vol = udn != null && udn.equals(lastVolumeUdn) ? lastVolume : "";
            if (rc != null && (vol.isEmpty() || now - lastVolumeAt > 6000L)) {
                Action volume = rc.getAction("GetVolume");
                if (volume != null) {
                    volume.setArgumentValue("InstanceID", "0");
                    volume.setArgumentValue("Channel", "Master");
                    if (volume.postControlAction()) {
                        vol = argumentValue(volume, "CurrentVolume");
                        if (vol == null) vol = "";
                        lastVolumeUdn = udn == null ? "" : udn;
                        lastVolume = vol;
                        lastVolumeAt = now;
                    }
                }
            }
            if (vol != null && !vol.isEmpty())
                result.put("volume", vol);

            return result.toString();
        } catch (Throwable t) {
            return "{\"error\":\"" + t + "\"}";
        }
    }

    private static String argumentValue(Action action, String name) {
        try {
            Argument argument = action.getArgument(name);
            if (argument == null) return "";
            return argument.getValue() == null ? "" : argument.getValue();
        } catch (Throwable ignore) { return ""; }
    }

    private static String clock(double seconds) {
        long total = (long) Math.max(0.0, seconds);
        return String.format("%02d:%02d:%02d",
                total / 3600, (total / 60) % 60, total % 60);
    }

    // ------------------------------------------------------------- utilities

    private static List<NetworkInterface> ipv4Interfaces() {
        List<NetworkInterface> result = new ArrayList<>();
        try {
            Enumeration<NetworkInterface> all = NetworkInterface.getNetworkInterfaces();
            if (all == null) return result;
            while (all.hasMoreElements()) {
                NetworkInterface ni = all.nextElement();
                if (ni == null || !ni.isUp() || ni.isLoopback()) continue;
                if (firstIpv4(ni) == null) continue;
                result.add(ni);
            }
        } catch (Throwable ignore) { }
        return result;
    }

    private static InetAddress firstIpv4(NetworkInterface ni) {
        try {
            Enumeration<InetAddress> addresses = ni.getInetAddresses();
            while (addresses != null && addresses.hasMoreElements()) {
                InetAddress address = addresses.nextElement();
                if (!(address instanceof Inet4Address)) continue;
                if (address.isLoopbackAddress() || address.isLinkLocalAddress()) continue;
                return address;
            }
        } catch (Throwable ignore) { }
        return null;
    }

    private static String safe(String value) { return value == null ? "" : value; }

    /** DIDL titles may keep or strip the dc: prefix depending on the parser. */
    private static String nodeTitle(Node node) {
        try {
            Node title = node.getNode("dc:title");
            if (title == null) title = node.getNodeEndsWith("title");
            if (title != null) return safe(title.getValue());
        } catch (Throwable ignore) { }
        return "";
    }

    private static android.content.Context context() {
        try {
            Class<?> up = Class.forName("com.unity3d.player.UnityPlayer");
            Object activity = up.getField("currentActivity").get(null);
            return activity instanceof android.content.Context ? (android.content.Context) activity : null;
        } catch (Throwable ignore) { return null; }
    }

    private static void acquireMulticastLock() {
        try {
            if (multicastLock != null && multicastLock.isHeld()) return;
            android.content.Context ctx = context();
            if (ctx == null) return;
            android.net.wifi.WifiManager wifi =
                    (android.net.wifi.WifiManager) ctx.getApplicationContext()
                            .getSystemService(android.content.Context.WIFI_SERVICE);
            if (wifi == null) return;
            multicastLock = wifi.createMulticastLock("AmbientDmc");
            multicastLock.setReferenceCounted(false);
            multicastLock.acquire();
            log("multicast lock acquired");
        } catch (Throwable t) { log("multicast lock failed " + t); }
    }

    private static void releaseMulticastLock() {
        try { if (multicastLock != null && multicastLock.isHeld()) multicastLock.release(); } catch (Throwable ignore) { }
        multicastLock = null;
    }

    private static void log(String message) { android.util.Log.i(TAG, message); }

    private static String fullStack(Throwable t) {
        if (t == null) return "";
        java.io.StringWriter sw = new java.io.StringWriter();
        java.io.PrintWriter pw = new java.io.PrintWriter(sw);
        try { t.printStackTrace(pw); pw.flush(); } catch (Throwable ignore) { }
        return sw.toString();
    }

    /**
     * Minimal replacement for org.cybergarage.xml.parser.JaxpParser.
     *
     * The library parser calls DocumentBuilderFactory.setFeature with the
     * Java SE "secure-processing" flag; Android throws for unknown features,
     * so every UPnP description failed to load. Android's pull parser reads
     * the same documents and fills the same CyberLink node tree, which is all
     * Device/Service need.
     */
    public static final class AndroidParser extends org.cybergarage.xml.Parser {
        @Override
        public org.cybergarage.xml.Node parse(InputStream in)
                throws org.cybergarage.xml.ParserException {
            try {
                org.xmlpull.v1.XmlPullParser pull = android.util.Xml.newPullParser();
                // Keep qualified names ("dc:title", "upnp:class"), the same
                // way DOM reports them, so CyberLink lookups still match.
                pull.setFeature(org.xmlpull.v1.XmlPullParser.FEATURE_PROCESS_NAMESPACES, false);
                pull.setInput(in, null);

                org.cybergarage.xml.Node root = null;
                ArrayList<org.cybergarage.xml.Node> stack = new ArrayList<>();

                int event = pull.getEventType();
                while (event != org.xmlpull.v1.XmlPullParser.END_DOCUMENT) {
                    if (event == org.xmlpull.v1.XmlPullParser.START_TAG) {
                        org.cybergarage.xml.Node node = new org.cybergarage.xml.Node();
                        node.setName(pull.getName());

                        for (int i = 0; i < pull.getAttributeCount(); i++)
                            node.setAttribute(pull.getAttributeName(i),
                                    pull.getAttributeValue(i));

                        if (stack.isEmpty()) {
                            root = node;
                        } else {
                            stack.get(stack.size() - 1).addNode(node);
                        }

                        stack.add(node);
                    } else if (event == org.xmlpull.v1.XmlPullParser.TEXT ||
                            event == org.xmlpull.v1.XmlPullParser.CDSECT) {
                        if (!stack.isEmpty()) {
                            String text = pull.getText();
                            if (text != null)
                                stack.get(stack.size() - 1).addValue(text);
                        }
                    } else if (event == org.xmlpull.v1.XmlPullParser.END_TAG) {
                        if (!stack.isEmpty())
                            stack.remove(stack.size() - 1);
                    }

                    event = pull.next();
                }

                if (root == null)
                    throw new org.cybergarage.xml.ParserException("empty description");

                return root;
            } catch (org.cybergarage.xml.ParserException already) {
                throw already;
            } catch (Throwable t) {
                throw new org.cybergarage.xml.ParserException(t.toString());
            }
        }
    }
}
